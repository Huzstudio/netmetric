// <copyright file="OtlpDiagnosticsTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using NetMetric.Abstractions;
using NetMetric.OpenTelemetryBridge.Configurations;
using NetMetric.OpenTelemetryBridge.Internal;
using Xunit;

namespace NetMetric.Tests.Export;

[CollectionDefinition("OTLP diagnostics", DisableParallelization = true)]
public sealed class OtlpDiagnosticsCollection;

[Collection("OTLP diagnostics")]
public sealed class OtlpDiagnosticsTests
{
    private const string Depth = "netmetric.otlp.queue.depth";
    private const string Duration = "netmetric.otlp.delivery.duration";
    private const string Drops = "netmetric.otlp.batches.dropped";
    private const string Retries = "netmetric.otlp.retries";
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task DirectDeliveryRecordsOneLatencyAndOneRetryAfterSuccess()
    {
        using var probe = new MetricProbe();
        var clock = new TestTimeProvider();
        var handler = new ResponseHandler((attempt, _) =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(attempt == 1 ? 125 : 375));
            return Task.FromResult(new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        });
        var options = ImmediateRetries();
        options.Protocol = OtlpExportProtocol.HttpProtobuf;
        using var exporter = new OtlpMetricExporter(new HttpClient(handler), options, clock);

        await exporter.ExportAsync([new TestMetric()]);

        var duration = Assert.Single(probe.For(Duration));
        Assert.Equal(0.5, duration.Value);
        Assert.Equal("s", duration.Unit);
        Assert.Equal("http_protobuf", duration.Tags["otlp.protocol"]);
        Assert.Equal(1, Assert.Single(probe.For(Retries)).Value);
        Assert.Equal(0, probe.ObserveDepth());
        Assert.Empty(probe.For(Drops));
    }

    [Fact]
    public async Task RejectedDeliveryCountsOneDroppedBatchWithoutRecordingSuccessfulLatency()
    {
        using var probe = new MetricProbe();
        var handler = new ResponseHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"partialSuccess":{"rejectedDataPoints":"1"}}""")
        }));
        using var exporter = new OtlpMetricExporter(new HttpClient(handler), ImmediateRetries());

        await Assert.ThrowsAsync<HttpRequestException>(() => exporter.ExportAsync([new TestMetric()]));

        AssertDrop(probe, "delivery_failed", 1);
        Assert.Empty(probe.For(Retries));
        Assert.Empty(probe.For(Duration));
    }

    [Fact]
    public async Task CancellingBackoffDoesNotCountAnAttemptThatNeverStarted()
    {
        using var probe = new MetricProbe();
        using var source = new CancellationTokenSource();
        var clock = new TestTimeProvider { WatchedDelay = TimeSpan.FromSeconds(2) };
        var handler = new ResponseHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
            return Task.FromResult(response);
        });
        var options = ImmediateRetries();
        options.RetryMaxDelay = TimeSpan.FromSeconds(2);
        using var exporter = new OtlpMetricExporter(new HttpClient(handler), options, clock);

        var pending = exporter.ExportAsync([new TestMetric()], source.Token);
        await clock.TimerCreated.Task.WaitAsync(TestTimeout);
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TestTimeout));
        AssertDrop(probe, "caller_cancelled", 1);
        Assert.Empty(probe.For(Retries));
        Assert.Empty(probe.For(Duration));
    }

    [Fact]
    public async Task QueueDepthExcludesInFlightBatchAndLatencyIncludesTimeSpentWaiting()
    {
        using var probe = new MetricProbe();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var clock = new TestTimeProvider();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ResponseHandler(async (attempt, ct) =>
        {
            if (attempt == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.WaitAsync(ct);
            }
            else
            {
                secondStarted.TrySetResult();
                await releaseSecond.Task.WaitAsync(ct);
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await using var exporter = new OtlpMetricExporter(new HttpClient(handler), QueueOptions(), clock);
        try
        {
            await exporter.ExportAsync([new TestMetric()], timeout.Token);
            await firstStarted.Task.WaitAsync(timeout.Token);
            Assert.Equal(0, probe.ObserveDepth());

            clock.Advance(TimeSpan.FromMilliseconds(250));
            await exporter.ExportAsync([new TestMetric()], timeout.Token);
            Assert.Equal(1, probe.ObserveDepth());

            clock.Advance(TimeSpan.FromMilliseconds(750));
            releaseFirst.TrySetResult();
            await secondStarted.Task.WaitAsync(timeout.Token);
            Assert.Equal(0, probe.ObserveDepth());
            Assert.Equal(1.0, Assert.Single(probe.For(Duration)).Value);

            clock.Advance(TimeSpan.FromMilliseconds(500));
            releaseSecond.TrySetResult();
            await exporter.StopQueueAsync(timeout.Token);

            Assert.Equal([1.0, 1.25], probe.For(Duration).Select(point => point.Value));
            Assert.Empty(probe.For(Drops));
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
        }
    }

    [Fact]
    public async Task ShutdownCountsPendingAndInFlightBatchesOnceAndDepthReturnsToZero()
    {
        using var probe = new MetricProbe();
        using var timeout = new CancellationTokenSource(TestTimeout);
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ResponseHandler(async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await using var exporter = new OtlpMetricExporter(new HttpClient(handler), QueueOptions());
        try
        {
            await exporter.ExportAsync([new TestMetric()], timeout.Token);
            await started.Task.WaitAsync(timeout.Token);
            await exporter.ExportAsync([new TestMetric()], timeout.Token);
            Assert.Equal(1, probe.ObserveDepth());

            stop.Cancel();
            await exporter.StopQueueAsync(stop.Token);
            await exporter.StopQueueAsync(stop.Token);

            Assert.Equal(0, probe.ObserveDepth());
            AssertDrop(probe, "shutdown", 2);
            Assert.Empty(probe.For(Duration));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task ExhaustedQueuedDeliveryCountsOneDropAndAllowsASecondBatchThrough()
    {
        using var probe = new MetricProbe();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var handler = new ResponseHandler((attempt, _) =>
            Task.FromResult(new HttpResponseMessage(attempt <= 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));
        var options = QueueOptions();
        options.MaxAttempts = 2;
        await using var exporter = new OtlpMetricExporter(new HttpClient(handler), options);

        await exporter.ExportAsync([new TestMetric()], timeout.Token);
        await exporter.ExportAsync([new TestMetric()], timeout.Token);
        await exporter.StopQueueAsync(timeout.Token);

        AssertDrop(probe, "delivery_failed", 1);
        Assert.Equal(1, Assert.Single(probe.For(Retries)).Value);
        Assert.Single(probe.For(Duration));
        Assert.Equal(0, probe.ObserveDepth());
    }

    [Fact]
    public async Task AdmissionTimeoutCountsOneDropWithoutChangingQueueDepth()
    {
        using var probe = new MetricProbe();
        using var timeout = new CancellationTokenSource(TestTimeout);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ResponseHandler(async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var options = QueueOptions();
        options.QueueEnqueueTimeout = TimeSpan.FromMilliseconds(100);
        await using var exporter = new OtlpMetricExporter(new HttpClient(handler), options);
        try
        {
            await exporter.ExportAsync([new TestMetric()], timeout.Token);
            await started.Task.WaitAsync(timeout.Token);
            await exporter.ExportAsync([new TestMetric()], timeout.Token);

            await Assert.ThrowsAsync<TimeoutException>(() => exporter.ExportAsync([new TestMetric()], timeout.Token));
            Assert.Equal(1, probe.ObserveDepth());
            AssertDrop(probe, "admission_timeout", 1);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static OtlpExporterOptions QueueOptions()
    {
        var options = ImmediateRetries();
        options.QueueCapacity = 1;
        options.QueueEnqueueTimeout = TestTimeout;
        options.QueueShutdownTimeout = TestTimeout;
        return options;
    }

    private static void AssertDrop(MetricProbe probe, string reason, double count)
    {
        var point = Assert.Single(probe.For(Drops), point => Equals(point.Tags["reason"], reason));
        Assert.Equal(count, point.Value);
    }

    private static OtlpExporterOptions ImmediateRetries() => new()
    {
        RetryInitialDelay = TimeSpan.Zero,
        RetryMaxDelay = TimeSpan.Zero
    };

    private sealed class TestMetric : IMetric
    {
        public string Id => "sample";
        public string Name => "sample";
        public IReadOnlyDictionary<string, string> Tags { get; } = new Dictionary<string, string>();

        public object GetValue() => new GaugeValue(1);
    }

    private sealed class ResponseHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(Interlocked.Increment(ref _calls), cancellationToken);
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public TimeSpan? WatchedDelay { get; init; }
        public TaskCompletionSource TimerCreated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

        public void Advance(TimeSpan amount) => Interlocked.Add(ref _timestamp, amount.Ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == WatchedDelay)
                TimerCreated.TrySetResult();

            return timer;
        }
    }

    private sealed class MetricProbe : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<MetricPoint> _points = new();

        public MetricProbe()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == OtlpExporterMetrics.MeterName)
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
            _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
            _listener.Start();
        }

        public MetricPoint[] For(string name) => _points.Where(point => point.Name == name).ToArray();

        public double ObserveDepth()
        {
            _listener.RecordObservableInstruments();
            return For(Depth).Last().Value;
        }

        private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            _points.Enqueue(new MetricPoint(instrument.Name, instrument.Unit, value, tags.ToArray().ToDictionary()));

        public void Dispose() => _listener.Dispose();
    }

    private sealed record MetricPoint(string Name, string? Unit, double Value, Dictionary<string, object?> Tags);
}
