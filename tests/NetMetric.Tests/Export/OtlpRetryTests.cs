// <copyright file="OtlpRetryTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;
using System.Net.Http.Headers;
using System.Threading.Channels;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using NetMetric.Abstractions;
using NetMetric.OpenTelemetryBridge.Configurations;
using NetMetric.OpenTelemetryBridge.DependencyInjection;
using NetMetric.OpenTelemetryBridge.Internal;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class OtlpRetryTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task HttpRetriesTransientStatusesWithoutReadingTheMetricAgain(HttpStatusCode status)
    {
        var metric = new CountingMetric();
        var handler = new RecordingHandler((attempt, _) => Response(attempt == 1 ? status : HttpStatusCode.OK));
        using var exporter = CreateExporter(handler);

        await exporter.ExportAsync([metric]);

        Assert.Equal(1, metric.ReadCount);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Equal(handler.Bodies[0], handler.Bodies[1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task HttpDoesNotRetryPermanentStatuses(HttpStatusCode status)
    {
        var handler = new RecordingHandler((_, _) => Response(status));
        using var exporter = CreateExporter(handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => exporter.ExportAsync([new CountingMetric()]));

        Assert.Equal(status, error.StatusCode);
        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task PartialSuccessIsReportedWithoutReplayingAcceptedPoints()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"partialSuccess":{"rejectedDataPoints":"1"}}""")
        }));
        using var exporter = CreateExporter(handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => exporter.ExportAsync([new CountingMetric()]));

        Assert.Contains("rejected 1", error.Message);
        Assert.Single(handler.Bodies);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task TransientNetworkFailuresStopAtTheAttemptLimit(int maxAttempts)
    {
        var handler = new RecordingHandler((_, _) =>
            throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection interrupted."));
        var options = ImmediateRetries();
        options.MaxAttempts = maxAttempts;
        using var exporter = CreateExporter(handler, options);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => exporter.ExportAsync([new CountingMetric()]));

        Assert.Equal(maxAttempts, handler.Bodies.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpWaitsForRetryAfterDeltaOrDate(bool useDate)
    {
        var timeProvider = new ControlledTimeProvider();
        var minimum = TimeSpan.FromSeconds(1);
        var handler = new RecordingHandler((attempt, _) =>
        {
            var response = new HttpResponseMessage(attempt == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
            if (attempt == 1)
            {
                response.Headers.RetryAfter = useDate
                    ? new RetryConditionHeaderValue(timeProvider.GetUtcNow() + minimum)
                    : new RetryConditionHeaderValue(minimum);
            }
            return Task.FromResult(response);
        });
        var options = ImmediateRetries();
        options.RetryMaxDelay = TimeSpan.FromSeconds(2);
        using var exporter = CreateExporter(handler, options, timeProvider);

        var pending = exporter.ExportAsync([new CountingMetric()]);
        Assert.Equal(options.ExportTimeout, (await timeProvider.NextTimerAsync()).Due);
        var retry = await timeProvider.NextTimerAsync();
        Assert.Equal(minimum, retry.Due);
        Assert.Single(handler.Bodies);

        retry.Fire();
        await pending.WaitAsync(TestTimeout);

        Assert.Equal(2, handler.Bodies.Count);
    }

    [Fact]
    public async Task DelayAboveTheRetryBudgetDoesNotTriggerAnEarlyRetry()
    {
        var handler = new RecordingHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
            return Task.FromResult(response);
        });
        using var exporter = CreateExporter(handler);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => exporter.ExportAsync([new CountingMetric()]));

        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task CallerCancellationDuringBackoffStopsTheRetry()
    {
        var timeProvider = new ControlledTimeProvider();
        var options = ImmediateRetries();
        options.RetryInitialDelay = options.RetryMaxDelay = TimeSpan.FromSeconds(1);
        var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.ServiceUnavailable));
        using var exporter = CreateExporter(handler, options, timeProvider);
        using var cancellation = new CancellationTokenSource();

        var pending = exporter.ExportAsync([new CountingMetric()], cancellation.Token);
        await timeProvider.NextTimerAsync();
        var retry = await timeProvider.NextTimerAsync();
        Assert.InRange(retry.Due, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TestTimeout));
        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task TotalTransportBudgetCancelsAnInFlightAttempt()
    {
        var timeProvider = new ControlledTimeProvider();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RecordingHandler(async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var exporter = CreateExporter(handler, timeProvider: timeProvider);

        var pending = exporter.ExportAsync([new CountingMetric()]);
        await entered.Task.WaitAsync(TestTimeout);
        (await timeProvider.NextTimerAsync()).Fire();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => pending.WaitAsync(TestTimeout));
        Assert.Contains("total transport time budget", error.Message);
        Assert.Single(handler.Bodies);
    }

    [Theory]
    [InlineData(StatusCode.Unavailable, -1, true)]
    [InlineData(StatusCode.ResourceExhausted, 0, true)]
    [InlineData(StatusCode.ResourceExhausted, -1, false)]
    [InlineData(StatusCode.Unavailable, 30, false)]
    [InlineData(StatusCode.InvalidArgument, -1, false)]
    public async Task GrpcRetriesOnlyRecoverableFailuresWithinItsDelayBudget(
        StatusCode status, int retryDelaySeconds, bool recover)
    {
        var calls = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listen =>
            listen.Protocols = HttpProtocols.Http2));

        await using var receiver = builder.Build();
        receiver.MapPost("/opentelemetry.proto.collector.metrics.v1.MetricsService/Export", async (HttpContext context) =>
        {
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            context.Response.ContentType = "application/grpc";
            if (Interlocked.Increment(ref calls) == 1)
            {
                context.Response.Headers["grpc-status"] = ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (retryDelaySeconds >= 0)
                {
                    var detail = new Google.Rpc.Status { Code = (int)status };
                    detail.Details.Add(Any.Pack(new Google.Rpc.RetryInfo
                    {
                        RetryDelay = new Duration { Seconds = retryDelaySeconds }
                    }));
                    context.Response.Headers["grpc-status-details-bin"] = Convert.ToBase64String(detail.ToByteArray());
                }
                return;
            }

            await context.Response.Body.WriteAsync(new byte[5], context.RequestAborted);
            context.Response.AppendTrailer("grpc-status", "0");
        });
        await receiver.StartAsync();

        var options = ImmediateRetries();
        options.Protocol = OtlpExportProtocol.Grpc;
        options.Endpoint = new Uri(receiver.Urls.Single());
        using var exporter = new OtlpMetricExporter(new HttpClient(), options);
        using var ct = new CancellationTokenSource(TestTimeout);

        if (recover)
            await exporter.ExportAsync([new CountingMetric()], ct.Token);
        else
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => exporter.ExportAsync([new CountingMetric()], ct.Token));

        Assert.Equal(recover ? 2 : 1, calls);
    }

    [Fact]
    public void RejectsInvalidRetrySettingsOnRegistration()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricOtlpExporter(options => options.MaxAttempts = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricOtlpExporter(options => options.ExportTimeout = TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricOtlpExporter(options => options.RetryMaxDelay = TimeSpan.Zero));
    }

    private static OtlpExporterOptions ImmediateRetries() => new()
    {
        RetryInitialDelay = TimeSpan.Zero,
        RetryMaxDelay = TimeSpan.Zero
    };

    private static OtlpMetricExporter CreateExporter(
        RecordingHandler handler, OtlpExporterOptions? options = null, TimeProvider? timeProvider = null) =>
        new(new HttpClient(handler), options ?? ImmediateRetries(), timeProvider);

    private static Task<HttpResponseMessage> Response(HttpStatusCode status) =>
        Task.FromResult(new HttpResponseMessage(status));

    private sealed class CountingMetric : IMetric
    {
        public string Id => "queue_depth";
        public string Name => "queue_depth";
        public IReadOnlyDictionary<string, string> Tags { get; } = new Dictionary<string, string>();
        public int ReadCount { get; private set; }

        public object GetValue() => new GaugeValue(++ReadCount);
    }

    private sealed class RecordingHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        public List<byte[]> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            return await respond(Bodies.Count, cancellationToken);
        }
    }

    private sealed class ControlledTimeProvider : TimeProvider
    {
        private readonly Channel<ControlledTimer> _timers = Channel.CreateUnbounded<ControlledTimer>();

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;

        public async Task<ControlledTimer> NextTimerAsync() =>
            await _timers.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ControlledTimer(callback, state, dueTime);
            _timers.Writer.TryWrite(timer);
            return timer;
        }
    }

    private sealed class ControlledTimer(TimerCallback callback, object? state, TimeSpan due) : ITimer
    {
        public TimeSpan Due => due;

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
