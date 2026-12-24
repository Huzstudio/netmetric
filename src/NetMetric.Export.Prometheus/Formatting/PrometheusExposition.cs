// <copyright file="PrometheusExposition.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Export.Prometheus.Formatting;

/// <summary>
/// Collects grouped samples and validates their wire identities before a scrape is written.
/// </summary>
internal sealed class PrometheusExposition(PrometheusExporterOptions options)
{
    private readonly Dictionary<string, Family> _families = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sampleOwners = new(StringComparer.Ordinal);
    private readonly HashSet<string> _series = new(StringComparer.Ordinal);
    private readonly List<Family> _pending = [];
    private Family? _lastWritten;

    public void Add(
        PrometheusFamily definition, string sample, SortedDictionary<string, string> labels,
        string value, long? timestamp)
    {
        if (!_families.TryGetValue(definition.Name, out var family))
        {
            ClaimSample(definition.Name, definition.Name);
            switch (definition.Type)
            {
                case "histogram":
                    ClaimSample(definition.Name + "_bucket", definition.Name);
                    goto case "summary";
                case "summary":
                    ClaimSample(definition.Name + "_count", definition.Name);
                    ClaimSample(definition.Name + "_sum", definition.Name);
                    break;
            }

            family = new Family(definition);
            _families.Add(definition.Name, family);
        }
        else if (family.Definition.Source != definition.Source
            || family.Definition.Role != definition.Role || family.Definition.Type != definition.Type)
        {
            throw new InvalidOperationException(
                $"Prometheus metric family '{definition.Name}' is shared by conflicting metrics.");
        }

        if (!family.Written && string.IsNullOrWhiteSpace(family.Description))
            family.Description = definition.Description;

        ClaimSample(sample, definition.Name);
        var identity = FormatSeries(sample, labels);
        if (!_series.Add(identity))
            throw new InvalidOperationException($"Prometheus sample '{sample}' has duplicate series labels.");

        if (family.Lines.Count == 0)
            _pending.Add(family);

        var line = timestamp.HasValue
            ? $"{identity} {value} {timestamp.Value.ToString(CultureInfo.InvariantCulture)}\n"
            : $"{identity} {value}\n";
        family.Lines.Add(line);
    }

    /// <summary>
    /// Returns each family's metadata and all pending samples as a contiguous group.
    /// </summary>
    public IEnumerable<string> TakeLines()
    {
        var previous = _lastWritten;
        foreach (var family in _pending)
        {
            if (family.Written && !ReferenceEquals(family, previous))
                throw new InvalidOperationException(
                    $"Prometheus metric family '{family.Definition.Name}' must be written contiguously.");

            previous = family;
        }

        foreach (var family in _pending)
        {
            if (!family.Written && options.IncludeMetaLines)
            {
                var description = options.DeriveHelpFromDescription && !string.IsNullOrWhiteSpace(family.Description)
                    ? family.Description
                    : $"NetMetric {family.Definition.Source} ({family.Definition.Role}).";
                yield return $"# HELP {family.Definition.Name} {PrometheusName.EscapeHelp(description)}\n";
                yield return $"# TYPE {family.Definition.Name} {family.Definition.Type}\n";
            }

            foreach (var line in family.Lines)
                yield return line;

            family.Written = true;
            family.Lines.Clear();
            _lastWritten = family;
        }

        _pending.Clear();
    }

    private void ClaimSample(string sample, string owner)
    {
        if (_sampleOwners.TryGetValue(sample, out var existing) && existing != owner)
            throw new InvalidOperationException(
                $"Prometheus sample '{sample}' is shared by metric families '{existing}' and '{owner}'.");

        _sampleOwners[sample] = owner;
    }

    private string FormatSeries(string sample, SortedDictionary<string, string> labels)
    {
        if (labels.Count == 0)
            return sample;

        var parts = new List<string>(labels.Count);
        foreach (var (key, value) in labels)
        {
            var limit = key is "le" or "quantile" ? 0 : options.LabelMaxLength;
            var escaped = PrometheusName.EscapeLabelValue(value, limit);
            if (escaped.Length > 0)
                parts.Add($"{key}=\"{escaped}\"");
        }

        return parts.Count == 0 ? sample : $"{sample}{{{string.Join(',', parts)}}}";
    }

    private sealed class Family(PrometheusFamily definition)
    {
        public PrometheusFamily Definition { get; } = definition;
        public string? Description { get; set; } = definition.Description;
        public List<string> Lines { get; } = [];
        public bool Written { get; set; }
    }
}

internal readonly record struct PrometheusFamily(string Name, string Type, string Source, string Role, string? Description);
