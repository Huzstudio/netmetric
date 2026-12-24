// <copyright file="BucketHistogramTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using NetMetric.Abstractions;
using NetMetric.Metrics.BucketHistogram;
using Xunit;

namespace NetMetric.Tests.Metrics;

public sealed class BucketHistogramTests
{
    [Fact]
    public void ExpiredWindowStartsASeparateAccumulationEvenWithoutNewObservations()
    {
        var clock = new TestClock { UtcNow = DateTime.UnixEpoch.AddHours(1) };
        var start = clock.UtcNow;
        var metric = new BucketHistogramMetric("histogram", "histogram", [1d, 2d],
            window: MetricWindowPolicy.Tumbling(TimeSpan.FromMinutes(1)), clock: clock);
        metric.Observe(1);
        metric.Observe(3);
        var original = Assert.IsType<BucketHistogramValue>(metric.GetValue());

        clock.UtcNow = start.AddMinutes(1);
        var expired = Assert.IsType<BucketHistogramValue>(metric.GetValue());
        metric.Observe(2);
        var current = Assert.IsType<BucketHistogramValue>(metric.GetValue());

        Assert.Equal(start, original.StartTimeUtc);
        Assert.Equal([1L, 0L, 1L], original.Counts);
        Assert.Equal(4, original.Sum);
        Assert.Equal(clock.UtcNow, expired.StartTimeUtc);
        Assert.Equal([0L, 0L, 0L], expired.Counts);
        Assert.Equal(expired.StartTimeUtc, current.StartTimeUtc);
        Assert.Equal([0L, 1L, 0L], current.Counts);
        Assert.Equal(2, current.Sum);
    }

    [Fact]
    public void ParallelSnapshotsKeepTotalsAndBucketCountsConsistent()
    {
        var metric = new BucketHistogramMetric("histogram", "histogram", [1d, 2d]);
        Parallel.For(0, 4096, _ =>
        {
            metric.Observe(2);
            var value = Assert.IsType<BucketHistogramValue>(metric.GetValue());
            Assert.Equal([0L, value.Count, 0L], value.Counts);
            Assert.Equal(value.Count * 2, value.Sum);
            Assert.Equal(2, value.Min);
            Assert.Equal(2, value.Max);
        });
        Assert.Equal(4096, Assert.IsType<BucketHistogramValue>(metric.GetValue()).Count);
    }

    private sealed class TestClock : ITimeProvider
    {
        public DateTime UtcNow { get; set; }
    }
}
