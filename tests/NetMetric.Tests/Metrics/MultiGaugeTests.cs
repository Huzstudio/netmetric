// <copyright file="MultiGaugeTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Collections.Concurrent;
using NetMetric.Abstractions;
using NetMetric.Metrics.MultiGauge;
using Xunit;

namespace NetMetric.Tests.Metrics;

public sealed class MultiGaugeTests
{
    [Fact]
    public void ConcurrentSnapshotsConsumeEverySampleExactlyOnce()
    {
        const int sampleCount = 4096;
        var gauge = new MultiGaugeMetric("queues", "Queues");
        var seen = new ConcurrentBag<int>();

        Parallel.For(0, sampleCount, index =>
        {
            gauge.SetValue(index);
            if (index % 8 == 0)
                Drain();
        });
        Drain();

        Assert.Equal(Enumerable.Range(0, sampleCount), seen.Order());

        void Drain()
        {
            var snapshot = Assert.IsType<MultiSampleValue>(gauge.GetValue());
            foreach (var sample in snapshot.Items)
                seen.Add((int)Assert.IsType<GaugeValue>(sample.Value).Value);
        }
    }
}
