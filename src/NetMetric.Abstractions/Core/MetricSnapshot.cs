// <copyright file="MetricSnapshot.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Abstractions;

/// <summary>
/// Captures a metric's metadata and value for reuse by multiple exporters.
/// </summary>
public sealed class MetricSnapshot : MetricBase
{
    private readonly object? _value;

    /// <summary>
    /// Gets the UTC timestamp assigned to the collection batch.
    /// </summary>
    public DateTime TimestampUtc { get; }

    private MetricSnapshot(IMetric metric, DateTime timestampUtc)
        : base(metric.Id, metric.Name, GetKind(metric), metric.Tags,
            (metric as IMetricMetadata)?.Unit ?? (metric as MetricBase)?.Unit,
            (metric as IMetricMetadata)?.Description ?? (metric as MetricBase)?.Description)
    {
        TimestampUtc = timestampUtc;
        _value = FreezeValue(metric.GetValue());
    }

    private MetricSnapshot(MetricSnapshot original, IReadOnlyDictionary<string, string> tags, object? value)
        : base(original.Id, original.Name, original.Kind, tags, original.Unit, original.Description)
    {
        TimestampUtc = original.TimestampUtc;
        _value = value;
    }

    /// <summary>
    /// Reads the metric once and copies the variable-length parts of built-in metric values.
    /// </summary>
    public static MetricSnapshot Capture(IMetric metric, DateTime timestampUtc)
    {
        ArgumentNullException.ThrowIfNull(metric);
        return metric as MetricSnapshot ?? new MetricSnapshot(metric, timestampUtc);
    }

    internal MetricSnapshot With(IReadOnlyDictionary<string, string> tags, object? value) =>
        new(this, tags, value);

    /// <inheritdoc/>
    public override object? GetValue() => _value;

    private static InstrumentKind GetKind(IMetric metric) =>
        (metric as IMetricMetadata)?.Kind ?? (metric as MetricBase)?.Kind ?? InstrumentKind.Gauge;

    private static object? FreezeValue(object? value) => value switch
    {
        BucketHistogramValue histogram => histogram with
        {
            Buckets = Array.AsReadOnly(histogram.Buckets.ToArray()),
            Counts = Array.AsReadOnly(histogram.Counts.ToArray())
        },
        SummaryValue summary => summary with { Quantiles = summary.Quantiles.ToFrozenDictionary() },
        MultiSampleValue multi => new MultiSampleValue(Array.AsReadOnly(multi.Items.Select(item => item with
        {
            Tags = item.Tags.ToFrozenDictionary(StringComparer.Ordinal),
            Value = (MetricValue)FreezeValue(item.Value)!
        }).ToArray())),
        _ => value
    };
}
