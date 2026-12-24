// <copyright file="BufferedPushTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Threading.Channels;
using Amazon;
using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.AWS.Exporters;
using NetMetric.AWS.Hosting;
using NetMetric.AWS.Options;
using NetMetric.Export.AzureMonitor.Abstractions;
using NetMetric.Export.AzureMonitor.Hosted;
using NetMetric.Export.AzureMonitor.Internal;
using NetMetric.Export.AzureMonitor.Options;
using NetMetric.Metrics.Gauge;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class BufferedPushTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(BoundedChannelFullMode.DropOldest, "second")]
    [InlineData(BoundedChannelFullMode.DropWrite, "first")]
    public async Task AzureDrainsTheBoundedQueueAndRetriesFlushWithoutRetracking(
        BoundedChannelFullMode mode, string expected)
    {
        var attempts = 0;
        await using var client = new AzureClient(_ =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
                throw new HttpRequestException("Throttled", null, HttpStatusCode.TooManyRequests);

            return Task.CompletedTask;
        });
        var diagnostics = new AzureMonitorDiagnostics();
        await using var queue = new AzureMonitorChannel(1, mode, diagnostics);
        queue.TryWrite(new TelemetryEnvelope(new MetricTelemetry("first", 1)));
        queue.TryWrite(new TelemetryEnvelope(new MetricTelemetry("second", 2)));
        using var sender = AzureSender(client, queue, diagnostics);

        await sender.StartAsync(default);
        await sender.StopAsync(default).WaitAsync(TestTimeout);

        Assert.Equal([expected], client.Tracked);
        Assert.Equal(2, attempts);
        Assert.Equal(1, diagnostics.Dropped);
        Assert.Equal(1, diagnostics.Retries);
        Assert.Equal(0, queue.ApproximateCount);
        Assert.False(queue.TryWrite(new TelemetryEnvelope(new MetricTelemetry("closed", 3))));
    }

    [Fact]
    public async Task AzureTimesOutAFlushAndSendsTheNextBatch()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        await using var client = new AzureClient(async ct =>
        {
            if (Interlocked.Increment(ref attempts) != 1)
                return;

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
        });
        var diagnostics = new AzureMonitorDiagnostics();
        await using var queue = new AzureMonitorChannel(2, BoundedChannelFullMode.DropWrite, diagnostics);
        queue.TryWrite(new TelemetryEnvelope(new MetricTelemetry("first", 1)));
        queue.TryWrite(new TelemetryEnvelope(new MetricTelemetry("second", 2)));
        using var sender = AzureSender(client, queue, diagnostics, TimeSpan.FromMilliseconds(100));

        await sender.StartAsync(default);
        await cancelled.Task.WaitAsync(TestTimeout);
        await sender.StopAsync(default).WaitAsync(TestTimeout);

        Assert.Equal(["first", "second"], client.Tracked);
        Assert.Equal(2, attempts);
        Assert.Equal(1, diagnostics.SendFailures);
        Assert.Equal(0, diagnostics.Retries);
    }

    [Fact]
    public async Task CloudWatchHonorsBufferCapacityAndDrainsWithBoundedRequestRetries()
    {
        var attempts = new ConcurrentQueue<double>();
        using var client = new CloudWatchClient((request, _) =>
        {
            attempts.Enqueue(Convert.ToDouble(Assert.Single(request.MetricData).Value, CultureInfo.InvariantCulture));
            if (attempts.Count == 1)
                throw new AmazonCloudWatchException("Busy") { StatusCode = HttpStatusCode.ServiceUnavailable };

            return Task.FromResult(new PutMetricDataResponse());
        });
        var options = new CloudWatchExporterOptions { BufferCapacity = 1, MaxRetries = 1, BaseDelayMs = 1 };
        using var buffered = new CloudWatchBufferedExporter(options);
        using var exporter = new CloudWatchMetricExporter(client, options);
        using var sender = new CloudWatchFlushService(buffered, exporter, options);

        await buffered.ExportAsync([Gauge(1), Gauge(2)]);
        await sender.StartAsync(default);
        await sender.StopAsync(default).WaitAsync(TestTimeout);

        Assert.Equal([2d, 2d], attempts);
        await Assert.ThrowsAsync<InvalidOperationException>(() => buffered.ExportAsync([Gauge(3)]));
    }

    [Fact]
    public async Task CloudWatchShutdownDeadlineCancelsTheActiveRequestAndAbandonsWaitingMetrics()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        using var client = new CloudWatchClient(async (_, ct) =>
        {
            Interlocked.Increment(ref attempts);
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new PutMetricDataResponse();
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
        });
        var options = new CloudWatchExporterOptions
        {
            BufferCapacity = 2,
            MaxFlushBatch = 1,
            ShutdownDrainTimeoutMs = 100
        };
        using var buffered = new CloudWatchBufferedExporter(options);
        using var exporter = new CloudWatchMetricExporter(client, options);
        using var sender = new CloudWatchFlushService(buffered, exporter, options);

        await buffered.ExportAsync([Gauge(1)]);
        await sender.StartAsync(default);
        await started.Task.WaitAsync(TestTimeout);
        await buffered.ExportAsync([Gauge(2)]);
        await sender.StopAsync(default).WaitAsync(TestTimeout);
        await cancelled.Task.WaitAsync(TestTimeout);

        Assert.Equal(1, Volatile.Read(ref attempts));
    }

    private static AzureMonitorSender AzureSender(AzureClient client, AzureMonitorChannel queue,
        AzureMonitorDiagnostics diagnostics, TimeSpan? exportTimeout = null) =>
        new(client, queue, diagnostics, Options.Create(new AzureMonitorExporterOptions
        {
            MaxBatchSize = 1,
            EnableSelfMetrics = false,
            MaxRetryAttempts = 1,
            BaseDelay = TimeSpan.Zero,
            MaxDelay = TimeSpan.Zero,
            ExportTimeout = exportTimeout ?? TimeSpan.FromSeconds(1),
            ShutdownDrainTimeout = TimeSpan.FromSeconds(2)
        }));

    private static MetricSnapshot Gauge(double value)
    {
        var gauge = new GaugeMetric("test", "test");
        gauge.SetValue(value);
        return MetricSnapshot.Capture(gauge, DateTime.UtcNow);
    }

    private sealed class CloudWatchClient(Func<PutMetricDataRequest, CancellationToken, Task<PutMetricDataResponse>> put)
        : AmazonCloudWatchClient("fake", "fake", RegionEndpoint.USEast1)
    {
        public override Task<PutMetricDataResponse> PutMetricDataAsync(PutMetricDataRequest request,
            CancellationToken cancellationToken = default) => put(request, cancellationToken);
    }

    private sealed class AzureClient(Func<CancellationToken, Task> flush) : IAzureMonitorDirectClient
    {
        public ConcurrentQueue<string> Tracked { get; } = new();

        public ValueTask TrackMetricTelemetryAsync(MetricTelemetry telemetry, CancellationToken ct = default)
        {
            Tracked.Enqueue(telemetry.Name);
            return ValueTask.CompletedTask;
        }

        public ValueTask FlushAsync(CancellationToken ct = default) => new(flush(ct));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public ValueTask TrackMetricAsync(string name, double value, IReadOnlyDictionary<string, string> tags,
            string? unit, string? description, CancellationToken ct = default) => throw new NotSupportedException();

        public ValueTask TrackMetricAggregateAsync(string name, long count, double min, double max,
            double? p50, double? p90, double? p99, double? sum, IReadOnlyList<double>? buckets, IReadOnlyList<long>? counts,
            IReadOnlyDictionary<string, string> tags, string? unit, string? description, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
