// <copyright file="GcModuleTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.GC.Collectors;
using NetMetric.GC.Modules;
using NetMetric.GC.Runtime;
using NetMetric.Metrics.Factories;
using Xunit;

namespace NetMetric.Tests.Runtime;

public sealed class GcModuleTests
{
    [Fact]
    public void RegistersCollectorsOnceAndKeepsDistinctHeapRateMetrics()
    {
        var module = new GcModule(
            new DefaultMetricFactory(Options.Create(new MetricOptions())),
            new StubRuntimeGcMetricsSource());

        var collectors = module.GetCollectors().ToArray();

        Assert.Equal(collectors.Length, collectors.Select(collector => collector.GetType()).Distinct().Count());
        Assert.Single(collectors.OfType<GcRuntimeFlagsCollector>());
        Assert.Single(collectors.OfType<GcHeapGrowthRateHistogramCollector>());
        Assert.Single(collectors.OfType<GcHeapShrinkRateHistogramCollector>());
        Assert.Empty(collectors.OfType<GcHeapChangeRateHistogramCollector>());
    }

    private sealed class StubRuntimeGcMetricsSource : IRuntimeGcMetricsSource
    {
        public double[] SnapshotTimeInGcPercent() => [];

        public double? CurrentHeapBytes() => 0;

        public (double? gen0, double? gen1, double? gen2) CurrentGenCounts() => (0, 0, 0);

        public void Dispose()
        {
        }
    }
}
