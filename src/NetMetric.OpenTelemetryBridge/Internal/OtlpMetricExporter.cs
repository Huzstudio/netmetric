// <copyright file="OtlpMetricExporter.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using OpenTelemetry.Proto.Collector.Metrics.V1;

namespace NetMetric.OpenTelemetryBridge.Internal;

/// <summary>
/// Transports aggregated OTLP samples without re-recording observations.
/// </summary>
internal sealed class OtlpMetricExporter : IManagedMetricExporter, IDisposable, IAsyncDisposable
{
    private static readonly JsonFormatter JsonFormatter = new(JsonFormatter.Settings.Default.WithFormatEnumsAsIntegers(true));
    private static readonly JsonParser JsonParser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));
    private readonly HttpClient _client;
    private readonly Uri _endpoint;
    private readonly OtlpExportProtocol _protocol;
    private readonly ResourceAttributes _resource;
    private readonly int _maxSeries;
    private readonly int _maxPayloadBytes;
    private readonly TimeProvider _timeProvider;
    private readonly OtlpRetryPolicy _retry;
    private readonly OtlpExporterMetrics _diagnostics;
    private readonly OtlpActiveSeriesBudget _activeSeries;
    private readonly GrpcChannel? _channel;
    private readonly MetricsService.MetricsServiceClient? _grpcClient;
    private readonly OtlpSendQueue? _queue;
    private readonly Lock _disposeGate = new();
    private Task? _disposeTask;
    private int _disposeStarted;

    public OtlpMetricExporter(HttpClient client, OtlpExporterOptions options, TimeProvider? timeProvider = null,
        Action<string>? reportQueueError = null)
    {
        _client = client;
        _endpoint = options.Endpoint;
        _protocol = options.Protocol;
        _resource = options.Resource;
        _maxSeries = options.MaxSeriesPerBatch;
        _maxPayloadBytes = options.MaxPayloadBytes;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _activeSeries = new OtlpActiveSeriesBudget(options, _timeProvider);

        if (_protocol == OtlpExportProtocol.Grpc)
        {
            _channel = GrpcChannel.ForAddress(_endpoint, new GrpcChannelOptions
            {
                HttpClient = _client,
                MaxReceiveMessageSize = 65536,
                MaxRetryAttempts = 1
            });
            _grpcClient = new MetricsService.MetricsServiceClient(_channel);
        }

        _diagnostics = new OtlpExporterMetrics(_protocol, _timeProvider, () => _queue?.Count ?? 0);
        _retry = new OtlpRetryPolicy(options, _timeProvider, _diagnostics);

        if (options.QueueCapacity > 0)
            _queue = new OtlpSendQueue(options, _timeProvider, _activeSeries, _diagnostics, SendBatchAsync, reportQueueError);
    }

    /// <inheritdoc/>
    [RequiresUnreferencedCode("The exporter interface permits exporters that use reflection.")]
    public async Task ExportAsync(IEnumerable<IMetric> metrics, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);

        var sending = false;
        try
        {
            if (_queue is not null)
            {
                await _queue.EnqueueAsync(token => PrepareBatch(metrics, token), ct).ConfigureAwait(false);
                return;
            }

            var batch = PrepareBatch(metrics, ct);
            if (batch is null)
                return;

            _activeSeries.Admit(batch.Request, ct);
            sending = true;
            var start = _diagnostics.GetTimestamp();
            await SendBatchAsync(batch, ct).ConfigureAwait(false);
            _diagnostics.Delivered(start);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _diagnostics.Dropped("caller_cancelled");
            throw;
        }
        catch (TimeoutException) when (_queue is not null)
        {
            _diagnostics.Dropped("admission_timeout");
            throw;
        }
        catch
        {
            _diagnostics.Dropped(sending ? "delivery_failed" : "admission_rejected");
            throw;
        }
    }

    public Task StopQueueAsync(CancellationToken ct) => _queue?.StopAsync(ct) ?? Task.CompletedTask;

    private OtlpExportBatch? PrepareBatch(IEnumerable<IMetric> metrics, CancellationToken ct)
    {
        var request = OtlpMetricMapper.CreateRequest(metrics, _resource, _maxSeries, ct);
        return request.ResourceMetrics.Count == 0 ? null : new OtlpExportBatch(request, PreparePayload(request));
    }

    private async Task SendBatchAsync(OtlpExportBatch batch, CancellationToken ct)
    {
        var response = await _retry.ExecuteAsync(
            token => _grpcClient is null
                ? SendHttpAsync(batch.HttpPayload!, token)
                : SendGrpcAsync(_grpcClient, batch.Request, token), ct).ConfigureAwait(false);

        if (response.PartialSuccess?.RejectedDataPoints is > 0 and var rejected)
            throw new HttpRequestException($"The OTLP receiver rejected {rejected} metric data points.");
    }

    private byte[]? PreparePayload(ExportMetricsServiceRequest request)
    {
        if (_protocol == OtlpExportProtocol.HttpJson)
        {
            using var buffer = new BoundedJsonWriter(_maxPayloadBytes);
            JsonFormatter.Format(request, buffer);
            return buffer.ToUtf8();
        }

        if (request.CalculateSize() > _maxPayloadBytes)
            throw new InvalidOperationException($"The OTLP request exceeds the configured payload limit of {_maxPayloadBytes} bytes.");

        return _protocol == OtlpExportProtocol.Grpc ? null : request.ToByteArray();
    }

    private async Task<ExportMetricsServiceResponse> SendHttpAsync(byte[] payload, CancellationToken ct)
    {
        var protobuf = _protocol == OtlpExportProtocol.HttpProtobuf;
        using var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue(protobuf ? "application/x-protobuf" : "application/json");

        using var response = await PostHttpAsync(content, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
        {
            var after = response.Headers.RetryAfter;
            var delay = after?.Delta ?? after?.Date - _timeProvider.GetUtcNow();
            throw new OtlpRetryableException($"The OTLP HTTP metrics request failed with status {(int)response.StatusCode}.",
                delay, statusCode: response.StatusCode);
        }

        response.EnsureSuccessStatusCode();

        var reply = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (reply.Length == 0)
            return new ExportMetricsServiceResponse();

        try
        {
            return protobuf
                ? ExportMetricsServiceResponse.Parser.ParseFrom(reply)
                : JsonParser.Parse<ExportMetricsServiceResponse>(Encoding.UTF8.GetString(reply));
        }
        catch (Exception ex) when (ex is InvalidProtocolBufferException or InvalidJsonException)
        {
            throw new HttpRequestException("The OTLP receiver returned an invalid metrics response.", ex);
        }
    }

    private async Task<HttpResponseMessage> PostHttpAsync(HttpContent content, CancellationToken ct)
    {
        try
        {
            return await _client.PostAsync(_endpoint, content, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.ConnectionError
            or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded)
        {
            throw new OtlpRetryableException("The OTLP HTTP connection failed.", innerException: ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OtlpRetryableException("The OTLP HTTP attempt timed out.", innerException: ex);
        }
    }

    private async Task<ExportMetricsServiceResponse> SendGrpcAsync(
        MetricsService.MetricsServiceClient client, ExportMetricsServiceRequest request, CancellationToken ct)
    {
        DateTime? deadline = _client.Timeout == Timeout.InfiniteTimeSpan ? null : DateTime.UtcNow.Add(_client.Timeout);
        try
        {
            using var call = client.ExportAsync(request, deadline: deadline, cancellationToken: ct);
            return await call.ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException ex)
        {
            ct.ThrowIfCancellationRequested();
            var delay = ReadGrpcRetryDelay(ex.Trailers);
            var message = $"The OTLP gRPC metrics request failed with status {ex.StatusCode}.";
            if (ex.StatusCode is StatusCode.Cancelled or StatusCode.DeadlineExceeded or StatusCode.Aborted
                or StatusCode.OutOfRange or StatusCode.Unavailable or StatusCode.DataLoss
                || (ex.StatusCode == StatusCode.ResourceExhausted && delay.HasValue))
                throw new OtlpRetryableException(message, delay, ex);

            throw new HttpRequestException(message, ex);
        }
    }

    private static TimeSpan? ReadGrpcRetryDelay(Metadata trailers)
    {
        var bytes = trailers.GetValueBytes("grpc-status-details-bin");
        if (bytes is not { Length: > 0 })
            return null;

        try
        {
            var status = Google.Rpc.Status.Parser.ParseFrom(bytes);
            foreach (var detail in status.Details)
            {
                if (detail.TryUnpack<Google.Rpc.RetryInfo>(out var info)
                    && info.RetryDelay is { Seconds: >= 0 and <= 315576000000, Nanos: >= 0 and < 1000000000 } delay)
                    return TimeSpan.FromSeconds(delay.Seconds) + TimeSpan.FromTicks((delay.Nanos + 99L) / 100);
            }
        }
        catch (InvalidProtocolBufferException)
        {
            // Invalid rich status details do not make the response retryable.
        }

        return null;
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            Volatile.Write(ref _disposeStarted, 1);
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            await StopQueueAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _channel?.Dispose();
            _client.Dispose();
            _diagnostics.Dispose();
        }
    }
}
