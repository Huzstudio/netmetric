// <copyright file="PeriodicPushTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetMetric.Abstractions;
using NetMetric.DependencyInjection;
using NetMetric.Metrics.Counter;
using NetMetric.OpenTelemetryBridge.DependencyInjection;
using Xunit;

namespace NetMetric.Tests.Hosting;

public sealed class PeriodicPushTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void RegisteringOtlpAloneDoesNotSchedulePush()
    {
        var services = new ServiceCollection();
        services.AddNetMetricOtlpExporter();
        using var provider = services.BuildServiceProvider();

        Assert.Empty(provider.GetServices<IHostedService>());
    }

    [Fact]
    public void RejectsAnIntervalOutsideTheTimerRange()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricPeriodicPush(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricPeriodicPush(TimeSpan.MaxValue));
    }

    [Fact]
    public async Task WaitsForTicksSerializesPushesAndCancelsOnShutdown()
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        var timeProvider = new ManualTimeProvider();
        var exporter = new BlockingExporter();
        var interval = TimeSpan.FromSeconds(30);
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(timeProvider);
        services.AddSingleton<IModule, CounterModule>();
        services.AddSingleton<IMetricExporter>(exporter);
        services.AddNetMetricPeriodicPush(interval);
        services.AddNetMetricPeriodicPush(TimeSpan.FromMinutes(1));

        using var provider = services.BuildServiceProvider();
        var worker = Assert.Single(provider.GetServices<IHostedService>());
        await worker.StartAsync(timeout.Token);

        try
        {
            var timer = await timeProvider.Created.Task.WaitAsync(timeout.Token);
            Assert.Equal(interval, timer.DueTime);
            Assert.Equal(interval, timer.Period);
            Assert.Equal(0, exporter.Calls);

            timer.Tick();
            await exporter.FirstPush.Task.WaitAsync(timeout.Token);

            timer.Tick();
            timer.Tick();
            Assert.Equal(1, exporter.Calls);

            exporter.AllowFirstFailure.TrySetResult();
            await exporter.SecondPush.Task.WaitAsync(timeout.Token);
            Assert.Equal(2, exporter.Calls);
        }
        finally
        {
            await worker.StopAsync(timeout.Token);
        }

        Assert.True(exporter.SecondPushCancelled.Task.IsCompletedSuccessfully);
        Assert.Equal(2, exporter.Calls);
    }

    private sealed class BlockingExporter : IMetricExporter
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);
        public TaskCompletionSource FirstPush { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowFirstFailure { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondPush { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondPushCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task ExportAsync(IEnumerable<IMetric> metrics, CancellationToken ct = default)
        {
            var metric = Assert.IsType<MetricSnapshot>(Assert.Single(metrics));
            Assert.Equal(1L, Assert.IsType<CounterValue>(metric.GetValue()).Value);

            if (Interlocked.Increment(ref _calls) == 1)
            {
                FirstPush.TrySetResult();
                await AllowFirstFailure.Task.WaitAsync(ct);
                throw new HttpRequestException("The receiver is temporarily unavailable.");
            }

            SecondPush.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                SecondPushCancelled.TrySetResult();
                throw;
            }
        }
    }

    private sealed class CounterModule : IModule, IMetricCollector
    {
        public string Name => "periodic_push_test";

        public IEnumerable<IMetricCollector> GetCollectors() => [this];

        public Task<IMetric?> CollectAsync(CancellationToken ct = default)
        {
            var metric = new CounterMetric(Name, Name);
            metric.Increment();
            return Task.FromResult<IMetric?>(metric);
        }

        public ISummaryMetric CreateSummary(string id, string name, IEnumerable<double> quantiles,
            IReadOnlyDictionary<string, string>? tags = null, bool resetOnGet = false) =>
            throw new NotSupportedException();

        public IBucketHistogramMetric CreateBucketHistogram(string id, string name,
            IEnumerable<double> bucketUpperBounds, IReadOnlyDictionary<string, string>? tags = null) =>
            throw new NotSupportedException();
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public TaskCompletionSource<ManualTimer> Created { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state, dueTime, period);
            Created.SetResult(timer);
            return timer;
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) : ITimer
    {
        public TimeSpan DueTime => dueTime;
        public TimeSpan Period => period;

        public void Tick() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
