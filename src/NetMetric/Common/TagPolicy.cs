// <copyright file="TagPolicy.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Common;

/// <summary>
/// Filters and masks application tags on captured metric values.
/// </summary>
internal sealed class TagPolicy
{
    private const string Redacted = "[REDACTED]";

    private readonly FrozenSet<string>? _allowed;
    private readonly FrozenSet<string> _sensitive;

    public TagPolicy(MetricOptions options)
    {
        _allowed = options.TagAllowList?.ToFrozenSet(StringComparer.Ordinal);

        var sensitive = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in options.SensitiveTagKeys ?? [])
        {
            sensitive.Add(key);
            // Instrument builders may already have shortened a configured sensitive key.
            if (options.MaxTagKeyLength > 0 && key.Length > options.MaxTagKeyLength)
                sensitive.Add(key[..options.MaxTagKeyLength]);
        }

        _sensitive = sensitive.ToFrozenSet(StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, string> Apply(IReadOnlyDictionary<string, string> tags)
    {
        if (tags.Count == 0 || (_allowed is null && _sensitive.Count == 0))
            return tags;

        var filtered = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in tags)
        {
            if (_allowed?.Contains(key) is false)
                continue;

            filtered.Add(key, _sensitive.Contains(key) ? Redacted : value);
        }

        return filtered.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public MultiSampleItem Apply(MultiSampleItem item, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var value = item.Value is MultiSampleValue nested
            ? new MultiSampleValue(Array.AsReadOnly(nested.Items.Select(child => Apply(child, ct)).ToArray()))
            : item.Value;
        return item with { Tags = Apply(item.Tags), Value = value };
    }
}
