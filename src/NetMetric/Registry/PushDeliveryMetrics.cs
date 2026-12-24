// <copyright file="PushDeliveryMetrics.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.Metrics;

using TagList = System.Diagnostics.TagList;


namespace NetMetric.Registry;

/// <summary>
/// Publishes delivery diagnostics for shared push queues through the .NET metrics API.
/// </summary>
internal sealed class PushDeliveryMetrics : IDisposable
{
    private static long _nextDestination;
    private readonly Meter _meter = new("NetMetric.Push");
    private readonly Counter<long> _drops;
    private readonly Counter<long> _retries;

    public PushDeliveryMetrics(Func<PushDeliveryQueue[]> queues)
    {
        _drops = _meter.CreateCounter<long>("netmetric.push.batches.dropped");
        _retries = _meter.CreateCounter<long>("netmetric.push.retries");
        _meter.CreateObservableGauge("netmetric.push.queue.depth",
            () => queues().Select(queue => new Measurement<int>(queue.Depth, queue.Tags)));
        _meter.CreateObservableGauge("netmetric.push.queue.oldest.age",
            () => queues().Select(queue => new Measurement<double>(queue.OldestAgeSeconds, queue.Tags)), "s");
        _meter.CreateObservableGauge("netmetric.push.last.success",
            () => queues().Where(queue => queue.LastSuccess != 0)
                .Select(queue => new Measurement<long>(queue.LastSuccess, queue.Tags)), "s");
    }

    public static long NextDestination() => Interlocked.Increment(ref _nextDestination);

    public void Drop(TagList tags, string reason, int count)
    {
        tags.Add("reason", reason);
        _drops.Add(count, tags);
    }

    public void Retry(TagList tags) => _retries.Add(1, tags);

    public void Dispose() => _meter.Dispose();
}
