// <copyright file="MetricManagerTimeoutTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Metrics.Factories;
using NetMetric.Registry;
using Xunit;

namespace NetMetric.Tests.Registry;

public sealed class MetricManagerTimeoutTests
{
    [Fact]
    public async Task TimedOutCollectorDoesNotBlockOtherModulesOrRestartUntilItFinishes()
    {
        var registry = new MetricRegistry();
        var stuckModule = new StuckModule();
        var healthyModule = new HealthyModule();
        var logMessages = new ConcurrentQueue<string>();

        var options = new MetricOptions
        {
            CollectorTimeoutMs = 100,
            LogError = logMessages.Enqueue,
        };

        Assert.True(registry.RegisterModule(stuckModule).IsSuccess);
        Assert.True(registry.RegisterModule(healthyModule).IsSuccess);

        using var manager = new MetricManager(
            registry,
            new StaticOptionsMonitor(options),
            factory: new DefaultMetricFactory(Options.Create(options)));

        try
        {
            var firstRun = await manager.CollectAndExportAllAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await stuckModule.FirstCollectionStarted.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(firstRun.IsSuccess);
            Assert.Equal(1, stuckModule.CollectionCount);
            Assert.Equal(1, healthyModule.CollectionCount);
            Assert.Equal(0, stuckModule.AfterCollectCount);

            var secondRun = await manager.CollectAndExportAllAsync().WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(secondRun.IsSuccess);
            Assert.Equal(1, stuckModule.CollectionCount);
            Assert.Equal(2, healthyModule.CollectionCount);
            Assert.Equal(0, stuckModule.AfterCollectCount);
            Assert.Contains(logMessages, message => message.Contains("[CollectSkipped] Module stuck", StringComparison.Ordinal));

            stuckModule.CompleteCollection();
            await stuckModule.FirstAfterCollect.WaitAsync(TimeSpan.FromSeconds(2));

            for (var attempt = 0; attempt < 10 && stuckModule.CollectionCount == 1; attempt++)
            {
                await Task.Delay(10);
                var retryRun = await manager.CollectAndExportAllAsync().WaitAsync(TimeSpan.FromSeconds(2));
                Assert.True(retryRun.IsSuccess);
            }

            Assert.Equal(2, stuckModule.CollectionCount);
            Assert.True(healthyModule.CollectionCount >= 3);
            Assert.Equal(2, stuckModule.AfterCollectCount);
        }
        finally
        {
            stuckModule.CompleteCollection();
            await stuckModule.FirstAfterCollect.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    private sealed class StaticOptionsMonitor(MetricOptions value) : IOptionsMonitor<MetricOptions>
    {
        public MetricOptions CurrentValue => value;

        public MetricOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<MetricOptions, string?> listener) => null;
    }

    private sealed class StuckModule : IModule, IModuleLifecycle
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstCollectionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstAfterCollect = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _collectionCount;
        private int _afterCollectCount;

        public string Name => "stuck";

        public int CollectionCount => Volatile.Read(ref _collectionCount);

        public int AfterCollectCount => Volatile.Read(ref _afterCollectCount);

        public Task FirstCollectionStarted => _firstCollectionStarted.Task;

        public Task FirstAfterCollect => _firstAfterCollect.Task;

        public IEnumerable<IMetricCollector> GetCollectors() => [new StuckCollector(this)];

        public void CompleteCollection() => _release.TrySetResult();

        public void OnInit()
        {
        }

        public void OnBeforeCollect()
        {
        }

        public void OnAfterCollect()
        {
            Interlocked.Increment(ref _afterCollectCount);
            _firstAfterCollect.TrySetResult();
        }

        public void OnDispose()
        {
        }

        private Task<IMetric?> CollectAsync()
        {
            Interlocked.Increment(ref _collectionCount);
            _firstCollectionStarted.TrySetResult();
            _release.Task.GetAwaiter().GetResult();
            return Task.FromResult<IMetric?>(null);
        }

        private sealed class StuckCollector(StuckModule module) : TestCollector
        {
            public override Task<IMetric?> CollectAsync(CancellationToken ct = default) => module.CollectAsync();
        }
    }

    private sealed class HealthyModule : IModule
    {
        private int _collectionCount;

        public string Name => "healthy";

        public int CollectionCount => Volatile.Read(ref _collectionCount);

        public IEnumerable<IMetricCollector> GetCollectors() => [new HealthyCollector(this)];

        private Task<IMetric?> CollectAsync()
        {
            Interlocked.Increment(ref _collectionCount);
            return Task.FromResult<IMetric?>(null);
        }

        private sealed class HealthyCollector(HealthyModule module) : TestCollector
        {
            public override Task<IMetric?> CollectAsync(CancellationToken ct = default) => module.CollectAsync();
        }
    }

    private abstract class TestCollector : IMetricCollector
    {
        public abstract Task<IMetric?> CollectAsync(CancellationToken ct = default);

        public ISummaryMetric CreateSummary(
            string id,
            string name,
            IEnumerable<double> quantiles,
            IReadOnlyDictionary<string, string>? tags = null,
            bool resetOnGet = false) => throw new NotSupportedException();

        public IBucketHistogramMetric CreateBucketHistogram(
            string id,
            string name,
            IEnumerable<double> bucketUpperBounds,
            IReadOnlyDictionary<string, string>? tags = null) => throw new NotSupportedException();
    }
}
