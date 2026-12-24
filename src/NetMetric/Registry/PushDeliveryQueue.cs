// <copyright file="PushDeliveryQueue.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Threading.Channels;

using TagList = System.Diagnostics.TagList;


namespace NetMetric.Registry;

/// <summary>
/// Sends each destination's accepted batches in order without blocking collection or other destinations.
/// </summary>
internal sealed class PushDeliveryQueue
{
    private readonly Channel<QueuedBatch> _batches;
    private readonly CancellationTokenSource _abort = new();
    private readonly IMetricExporter _exporter;
    private readonly PushDeliveryOptions _options;
    private readonly Action<string> _report;
    private readonly PushDeliveryMetrics _metrics;
    private readonly TagList _tags;
    private long _lastSuccess;
    private int _aborted;

    public PushDeliveryQueue(IMetricExporter exporter, PushDeliveryOptions options, Action<string> report, PushDeliveryMetrics metrics, long destination)
    {
        _exporter = exporter;
        _options = options;
        _report = report;
        _metrics = metrics;
        _tags = new TagList { { "exporter", exporter.GetType().Name }, { "destination", destination } };
        _batches = Channel.CreateBounded<QueuedBatch>(options.QueueCapacity);
        Completion = ConsumeAsync();
    }

    public Task Completion { get; }

    public TagList Tags => _tags;

    public int Depth => _batches.Reader.Count;

    public double OldestAgeSeconds => _batches.Reader.TryPeek(out var batch)
        ? Stopwatch.GetElapsedTime(batch.EnqueuedAt).TotalSeconds : 0;

    public long LastSuccess => Interlocked.Read(ref _lastSuccess);

    public bool TryEnqueue(IReadOnlyList<IMetric> batch) =>
        _batches.Writer.TryWrite(new QueuedBatch(batch, Stopwatch.GetTimestamp()));

    public void Drop(string reason, int count = 1) => _metrics.Drop(_tags, reason, count);

    public void Complete() => _batches.Writer.TryComplete();

    public void Abort()
    {
        Complete();
        if (Interlocked.Exchange(ref _aborted, 1) != 0)
            return;

        _ = ObserveAsync(_abort.CancelAsync());
        var discarded = 0;
        while (_batches.Reader.TryRead(out _))
            discarded++;

        if (discarded > 0)
            Drop("shutdown", discarded);

        Report($"Stopped the push queue and discarded {discarded} waiting batches.");
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "The queued exporter has the same trimming requirements as the collection entry point.")]
    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (var batch in _batches.Reader.ReadAllAsync(_abort.Token).ConfigureAwait(false))
            {
                if (Volatile.Read(ref _aborted) != 0)
                {
                    Drop("shutdown");
                    return;
                }

                await SendWithDeadlineAsync(batch.Metrics).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_abort.IsCancellationRequested)
        {
            // Shutdown owns cancellation of the sender.
        }
    }

    [RequiresUnreferencedCode("Configured exporters may use reflection over metric metadata.")]
    private async Task SendWithDeadlineAsync(IReadOnlyList<IMetric> batch)
    {
        var timedOut = false;
        try
        {
            if (await MetricExportDeadline.ExecuteAsync(token => SendWithRetryAsync(batch, token), _options.ExportTimeout,
                () =>
                {
                    timedOut = true;
                    Drop("timeout");
                    Report("The push batch exceeded its delivery time budget.");
                }, _abort.Token).ConfigureAwait(false))
            {
                Interlocked.Exchange(ref _lastSuccess, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
        }
        catch (OperationCanceledException) when (_abort.IsCancellationRequested)
        {
            if (!timedOut)
                Drop("shutdown");

            throw;
        }
        catch (Exception ex)
        {
            Drop("delivery_failed");
            Report($"Push batch failed: {ex.Message}");
        }
    }

    [RequiresUnreferencedCode("Configured exporters may use reflection over metric metadata.")]
    private async Task SendWithRetryAsync(IReadOnlyList<IMetric> batch, CancellationToken ct)
    {
        var maxAttempts = _exporter is IRequestRetryMetricExporter ? 1 : _options.MaxAttempts;
        var delay = _options.RetryInitialDelay.TotalMilliseconds;
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (attempt > 1)
                _metrics.Retry(_tags);

            try
            {
                await _exporter.ExportAsync(batch, ct).ConfigureAwait(false);
                return;
            }
            catch (HttpRequestException ex) when (attempt < maxAttempts && !ct.IsCancellationRequested && IsTransient(ex))
            {
                var jittered = TimeSpan.FromMilliseconds(delay * (0.5 + Random.Shared.NextDouble() * 0.5));
                await Task.Delay(jittered, ct).ConfigureAwait(false);
                delay = Math.Min(delay * 2, _options.RetryMaxDelay.TotalMilliseconds);
            }
        }
    }

    private static bool IsTransient(HttpRequestException exception) =>
        exception.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout ||
        exception.StatusCode is null &&
            exception.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError;

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The timeout or shutdown has already been reported to the caller's diagnostics.
        }
    }

    private sealed record QueuedBatch(IReadOnlyList<IMetric> Metrics, long EnqueuedAt);

    private void Report(string message)
    {
        try
        {
            _report($"Exporter {_exporter.GetType().Name}: {message}");
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Push diagnostic callback failed: {0}", ex.Message);
        }
    }
}
