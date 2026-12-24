// <copyright file="PushDeliveryTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetMetric.Abstractions;
using NetMetric.DependencyInjection;
using NetMetric.Export.Exporters;
using NetMetric.Metrics.Gauge;
using NetMetric.Metrics.MultiGauge;
using NetMetric.Registry;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class PushDeliveryTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, true, 3)]
    [InlineData(HttpStatusCode.TooManyRequests, false, 3)]
    [InlineData(HttpStatusCode.BadRequest, false, 1)]
    public async Task RetriesOnlyTransientFailuresWithinTheAttemptBudget(HttpStatusCode status, bool succeeds, int expectedAttempts)
    {
        var attempts = 0;
        var exporter = new CallbackExporter((_, _) =>
        {
            if (Interlocked.Increment(ref attempts) < 3 || !succeeds)
                throw new HttpRequestException("test receiver failed", null, status);

            return Task.CompletedTask;
        });
        using var host = CreateHost(new GaugeMetric("test", "test"), [exporter]);

        await host.StartAsync();
        Assert.True((await Manager(host).CollectAndExportAllAsync()).IsSuccess);
        await host.StopAsync().WaitAsync(TestTimeout);

        Assert.Equal(expectedAttempts, attempts);
    }

    [Fact]
    public async Task FullQueueRejectsOnlyThatDestinationAndShutdownDrainsAcceptedSnapshots()
    {
        var gauge = new GaugeMetric("test", "test");
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstHealthyDelivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondHealthy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyCount = 0;
        var slowValues = new ConcurrentQueue<double>();
        var healthyValues = new ConcurrentQueue<double>();
        var slow = new CallbackExporter(async (batch, ct) =>
        {
            slowValues.Enqueue(Value(batch));
            if (slowValues.Count == 1)
            {
                firstStarted.SetResult();
                await releaseFirst.Task.WaitAsync(ct);
            }
        });
        var healthy = new CallbackExporter((batch, _) =>
        {
            var count = Interlocked.Increment(ref healthyCount);
            healthyValues.Enqueue(Value(batch));
            if (count == 1)
                firstHealthyDelivered.TrySetResult();
            else if (count == 2)
                secondHealthy.SetResult();

            return Task.CompletedTask;
        });

        using var host = CreateHost(gauge, [new CompositeExporter(slow, healthy)]);
        await host.StartAsync();
        var manager = Manager(host);
        gauge.SetValue(1);
        Assert.True((await manager.CollectAndExportAllAsync()).IsSuccess);
        await firstStarted.Task.WaitAsync(TestTimeout);
        await firstHealthyDelivered.Task.WaitAsync(TestTimeout);

        gauge.SetValue(2);
        Assert.True((await manager.CollectAndExportAllAsync()).IsSuccess);
        await secondHealthy.Task.WaitAsync(TestTimeout);

        gauge.SetValue(3);
        var rejected = await manager.CollectAndExportAllAsync();
        Assert.False(rejected.IsSuccess);
        Assert.Contains("queue is full", rejected.Error);

        var stop = host.StopAsync();
        Assert.False(stop.IsCompleted);
        releaseFirst.SetResult();
        await stop.WaitAsync(TestTimeout);

        Assert.Equal([1d, 2d], slowValues);
        Assert.Equal([1d, 2d, 3d], healthyValues);
        Assert.Contains("stopped accepting", (await manager.CollectAndExportAllAsync()).Error);
    }

    [Fact]
    public async Task TimedOutNonCooperativeSendDoesNotOverlapAndShutdownDiscardsItsBacklog()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timedOut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var exporter = new CallbackExporter(async (_, ct) =>
        {
            using var registration = ct.Register(() => timedOut.TrySetResult());
            Interlocked.Increment(ref attempts);
            started.TrySetResult();
            await release.Task;
        });
        using var host = CreateHost(new GaugeMetric("test", "test"), [exporter],
            options =>
            {
                options.ExportTimeout = TimeSpan.FromMilliseconds(100);
                options.ShutdownTimeout = TimeSpan.FromMilliseconds(100);
            });
        await host.StartAsync();
        var manager = Manager(host);
        Assert.True((await manager.CollectAndExportAllAsync()).IsSuccess);

        try
        {
            await started.Task.WaitAsync(TestTimeout);
            await timedOut.Task.WaitAsync(TestTimeout);
            Assert.True((await manager.CollectAndExportAllAsync()).IsSuccess);
            Assert.False((await manager.CollectAndExportAllAsync()).IsSuccess);

            await host.StopAsync().WaitAsync(TestTimeout);

            Assert.Equal(1, Volatile.Read(ref attempts));
            Assert.Contains("stopped accepting", (await manager.CollectAndExportAllAsync()).Error);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task ShutdownCancelsAResilientExporterAndDoesNotRetryItsCancelledBatch()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var exporter = new CallbackExporter(async (_, ct) =>
        {
            Interlocked.Increment(ref attempts);
            started.TrySetResult();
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
        using var host = CreateHost(new GaugeMetric("test", "test"), [exporter],
            options => options.ShutdownTimeout = TimeSpan.FromMilliseconds(100));

        await host.StartAsync();
        Assert.True((await Manager(host).CollectAndExportAllAsync()).IsSuccess);
        await started.Task.WaitAsync(TestTimeout);
        await host.StopAsync().WaitAsync(TestTimeout);
        await cancelled.Task.WaitAsync(TestTimeout);

        Assert.Equal(1, Volatile.Read(ref attempts));
    }

    [Fact]
    public async Task RejectsBatchesThatExceedTheSourceSampleBudget()
    {
        var metric = new MultiGaugeMetric("test", "test");
        metric.AddSibling("a", "a", 1);
        metric.AddSibling("b", "b", 2);
        var attempts = 0;
        var exporter = new CallbackExporter((_, _) =>
        {
            Interlocked.Increment(ref attempts);
            return Task.CompletedTask;
        });
        using var host = CreateHost(metric, [exporter], options => options.MaxSamplesPerBatch = 1);

        await host.StartAsync();
        var result = await Manager(host).CollectAndExportAllAsync();
        await host.StopAsync().WaitAsync(TestTimeout);

        Assert.False(result.IsSuccess);
        Assert.Contains("sample limit of 1", result.Error);
        Assert.Equal(0, attempts);
    }

    [Fact]
    public async Task DeliveryMetricsTrackOutageAndRecoveryPerDestination()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var measurements = new ConcurrentQueue<(string Name, double Value, long Destination, string? Reason)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, active) =>
        {
            if (instrument.Meter.Name == "NetMetric.Push")
                active.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        listener.Start();

        var healthyDelivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyCount = 0;
        var attempts = 0;
        var slow = new CallbackExporter(async (_, token) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
                throw new HttpRequestException("Unavailable", null, HttpStatusCode.ServiceUnavailable);
            }
        });
        var healthyFirstDelivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthy = new CallbackExporter((_, _) =>
        {
            var count = Interlocked.Increment(ref healthyCount);
            if (count == 1)
                healthyFirstDelivered.SetResult();
            if (count == 2)
                healthyDelivered.SetResult();

            return Task.CompletedTask;
        });
        using var host = CreateHost(new GaugeMetric("delivery", "delivery"), [slow, healthy],
            options => options.ExportTimeout = TestTimeout);
        await host.StartAsync();
        var manager = Manager(host);
        await manager.CollectAndExportAllAsync();
        await started.Task.WaitAsync(TestTimeout);
        await healthyFirstDelivered.Task.WaitAsync(TestTimeout);
        await manager.CollectAndExportAllAsync();
        await healthyDelivered.Task.WaitAsync(TestTimeout);
        Assert.False((await manager.CollectAndExportAllAsync()).IsSuccess);

        listener.RecordObservableInstruments();
        var blocked = Assert.Single(measurements, metric => metric.Name == "netmetric.push.queue.oldest.age" && metric.Value > 0 &&
            measurements.Any(drop => drop.Reason == "queue_full" && drop.Destination == metric.Destination));
        Assert.Contains(measurements, metric => metric.Destination == blocked.Destination &&
            metric.Name == "netmetric.push.queue.depth" && metric.Value == 1);
        Assert.Contains(measurements, metric => metric.Destination == blocked.Destination &&
            metric.Name == "netmetric.push.queue.oldest.age" && metric.Value > 0);
        Assert.DoesNotContain(measurements, metric => metric.Destination == blocked.Destination &&
            metric.Name == "netmetric.push.last.success");

        release.SetResult();
        await host.StopAsync().WaitAsync(TestTimeout);
        listener.RecordObservableInstruments();

        Assert.Equal(3, attempts);
        Assert.Contains(measurements, metric => metric.Destination == blocked.Destination &&
            metric.Name == "netmetric.push.retries" && metric.Value == 1);
        Assert.Contains(measurements, metric => metric.Destination == blocked.Destination &&
            metric.Name == "netmetric.push.last.success" && metric.Value > 0);
        Assert.Contains(measurements, metric => metric.Destination != blocked.Destination &&
            metric.Name == "netmetric.push.last.success" && metric.Value > 0);

        void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            long destination = 0;
            string? reason = null;
            foreach (var (key, tagValue) in tags)
            {
                if (key == "destination" && tagValue is long id)
                    destination = id;
                else if (key == "reason")
                    reason = tagValue as string;
            }

            measurements.Enqueue((instrument.Name, value, destination, reason));
        }
    }

    private static IHost CreateHost(IMetric metric, IMetricExporter[] exporters,
        Action<PushDeliveryOptions>? configure = null) =>
        new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton<IModule>(new Module(metric));
            foreach (var exporter in exporters)
                services.AddSingleton(exporter);

            services.AddNetMetricPushDelivery(options =>
            {
                options.QueueCapacity = 1;
                options.RetryInitialDelay = TimeSpan.Zero;
                options.RetryMaxDelay = TimeSpan.Zero;
                configure?.Invoke(options);
            });
        }).Build();

    private static MetricManager Manager(IHost host) => host.Services.GetRequiredService<MetricManager>();

    private static double Value(IEnumerable<IMetric> batch) =>
        Assert.IsType<GaugeValue>(Assert.Single(batch).GetValue()).Value;

    private sealed class CallbackExporter(Func<IEnumerable<IMetric>, CancellationToken, Task> send) : IMetricExporter
    {
        public Task ExportAsync(IEnumerable<IMetric> metrics, CancellationToken ct = default) => send(metrics, ct);
    }

    private sealed class Module(IMetric metric) : IModule, IMetricCollector
    {
        public string Name => "test";

        public IEnumerable<IMetricCollector> GetCollectors() => [this];

        public Task<IMetric?> CollectAsync(CancellationToken ct = default) => Task.FromResult<IMetric?>(metric);

        public ISummaryMetric CreateSummary(string id, string name, IEnumerable<double> quantiles,
            IReadOnlyDictionary<string, string>? tags = null, bool resetOnGet = false) => throw new NotSupportedException();

        public IBucketHistogramMetric CreateBucketHistogram(string id, string name, IEnumerable<double> bucketUpperBounds,
            IReadOnlyDictionary<string, string>? tags = null) => throw new NotSupportedException();
    }
}
