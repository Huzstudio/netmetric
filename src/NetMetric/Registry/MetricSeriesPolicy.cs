// <copyright file="MetricSeriesPolicy.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Security.Cryptography;
using System.Text;

namespace NetMetric.Registry;

/// <summary>
/// Enforces tag and series rules on a captured batch before any exporter can read it.
/// </summary>
internal sealed class MetricSeriesPolicy
{
    private readonly TagPolicy _tags;
    private readonly ActiveSeriesBudget? _budget;
    private readonly CounterMetric? _budgetDrops;
    private readonly CounterMetric? _collisionDrops;
    private readonly GaugeMetric? _activeSeries;

    public MetricSeriesPolicy(MetricOptions options)
    {
        Options = options;
        _tags = new TagPolicy(options);
        if (options.MaxActiveSeries is { } limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.SeriesIdleTimeout, TimeSpan.Zero);
            _budget = new ActiveSeriesBudget(limit, options.SeriesIdleTimeout);
        }

        if (options.EnableSelfMetrics)
        {
            var prefix = string.IsNullOrWhiteSpace(options.SelfMetricsPrefix) ? "netmetric" : options.SelfMetricsPrefix;
            _collisionDrops = Drops(prefix, "collision");
            if (_budget is not null)
            {
                _budgetDrops = Drops(prefix, "budget");
                _activeSeries = new GaugeMetric($"{prefix}.series.active", $"{prefix}_series_active");
            }
        }
    }

    public MetricOptions Options { get; }

    public static bool IsEnabled(MetricOptions options) =>
        options.TagAllowList is not null || options.SensitiveTagKeys is { Count: > 0 } || options.MaxActiveSeries is not null;

    public IReadOnlyList<IMetric> Apply(IEnumerable<MetricSnapshot> metrics, DateTime timestamp, CancellationToken ct)
    {
        var groups = new List<SeriesGroup>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var collisions = new HashSet<string>(StringComparer.Ordinal);

        foreach (var metric in metrics)
        {
            ct.ThrowIfCancellationRequested();
            var tags = _tags.Apply(metric.Tags);
            var value = metric.GetValue();
            if (value is MultiSampleValue { Items.Count: > 0 } multi)
            {
                var items = new SeriesItem[multi.Items.Count];
                for (var i = 0; i < items.Length; i++)
                {
                    var item = _tags.Apply(multi.Items[i], ct);
                    var effectiveTags = new Dictionary<string, string>(tags, StringComparer.Ordinal)
                    {
                        ["id"] = item.Id,
                        ["name"] = item.Name
                    };
                    foreach (var tag in item.Tags)
                        effectiveTags[tag.Key] = tag.Value;

                    var key = Track(Key(metric, effectiveTags, item.Value, isItem: true));
                    items[i] = new SeriesItem(key, item);
                }

                groups.Add(new SeriesGroup(metric, tags, null, items));
            }
            else
            {
                var key = Track(Key(metric, tags, value));
                groups.Add(new SeriesGroup(metric, tags, key, []));
            }
        }

        var admitted = _budget?.Select(keys.Except(collisions), timestamp, ct);
        var result = new List<IMetric>(groups.Count);
        long collisionCount = 0;
        long overflowCount = 0;

        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (group.Key is { } key)
            {
                if (Keep(key))
                    result.Add(group.Metric.With(group.Tags, group.Metric.GetValue()));

                continue;
            }

            var items = new List<MultiSampleItem>(group.Items.Length);
            foreach (var item in group.Items)
            {
                ct.ThrowIfCancellationRequested();
                if (Keep(item.Key))
                    items.Add(item.Value);
            }

            if (items.Count > 0)
                result.Add(group.Metric.With(group.Tags, new MultiSampleValue(items.AsReadOnly())));
        }

        ct.ThrowIfCancellationRequested();
        if (_budget is not null)
        {
            _budget.Record(admitted!);
            _activeSeries?.SetValue(_budget.Count);
        }

        _collisionDrops?.Increment(collisionCount);
        _budgetDrops?.Increment(overflowCount);
        AddDiagnostic(_collisionDrops);
        AddDiagnostic(_budgetDrops);
        AddDiagnostic(_activeSeries);
        return result.AsReadOnly();

        string Track(string key)
        {
            if (!keys.Add(key))
                collisions.Add(key);

            return key;
        }

        bool Keep(string key)
        {
            if (collisions.Contains(key))
            {
                collisionCount++;
                return false;
            }

            if (admitted is not null && !admitted.Contains(key))
            {
                overflowCount++;
                return false;
            }

            return true;
        }

        void AddDiagnostic(IMetric? metric)
        {
            if (metric is not null)
                result.Add(MetricSnapshot.Capture(metric, timestamp));
        }
    }

    private static CounterMetric Drops(string prefix, string reason) =>
        new($"{prefix}.series.dropped", $"{prefix}_series_dropped",
            new Dictionary<string, string> { ["reason"] = reason });

    private static string Key(MetricSnapshot metric, IReadOnlyDictionary<string, string> tags, object? value, bool isItem = false)
    {
        var key = new StringBuilder();
        Append(metric.Name);
        Append(metric.Unit);
        key.Append(isItem ? '1' : '0');
        Append(value switch
        {
            CounterValue => "counter",
            BucketHistogramValue => "histogram",
            SummaryValue or DistributionValue => "summary",
            MultiSampleValue => "multi",
            _ => "gauge"
        });

        foreach (var (name, tagValue) in tags.OrderBy(tag => tag.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrEmpty(tagValue))
                continue;

            Append(name);
            Append(tagValue);
        }

        // Keep a fixed-size fingerprint for each active series in the registry.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString())));

        void Append(string? text)
        {
            text ??= string.Empty;
            key.Append(text.Length).Append(':').Append(text);
        }
    }

    private sealed record SeriesGroup(
        MetricSnapshot Metric, IReadOnlyDictionary<string, string> Tags, string? Key, SeriesItem[] Items);

    private readonly record struct SeriesItem(string Key, MultiSampleItem Value);
}
