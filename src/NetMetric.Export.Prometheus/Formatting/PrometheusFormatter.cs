// <copyright file="PrometheusFormatter.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.CodeAnalysis;

namespace NetMetric.Export.Prometheus.Formatting;

/// <summary>
/// Formats NetMetric metric families in the Prometheus 0.0.4 text exposition format.
/// </summary>
/// <remarks>
/// Use <see cref="WriteAsync"/> to validate and group a complete scrape. When using individual
/// visitors, supply each family contiguously. Instances are not thread-safe.
/// </remarks>
public sealed class PrometheusFormatter
{
    private readonly TextWriter _writer;
    private readonly PrometheusExporterOptions _options;
    private readonly PrometheusExposition _visits;

    /// <summary>
    /// Initializes a formatter for the supplied text writer.
    /// </summary>
    public PrometheusFormatter(TextWriter writer, PrometheusExporterOptions? options = null)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _options = options ?? new PrometheusExporterOptions();
        _visits = new PrometheusExposition(_options);
    }

    /// <summary>
    /// Validates a complete metric batch, then writes its families in contiguous groups.
    /// </summary>
    [RequiresUnreferencedCode("Legacy metrics can expose values and descriptions through reflection.")]
    public async Task WriteAsync(IEnumerable<IMetric> metrics, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        var exposition = new PrometheusExposition(_options);

        foreach (var metric in metrics)
        {
            ct.ThrowIfCancellationRequested();
            if (metric is not null && TryReadValue(metric) is { } value)
                AddMetric(exposition, metric, value, TryGetDescription(metric));
        }

        foreach (var line in exposition.TakeLines())
        {
            ct.ThrowIfCancellationRequested();
            await _writer.WriteAsync(line.AsMemory(), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Writes a gauge sample.</summary>
    public void Visit(GaugeValue v, IMetric m) => WriteVisit(v, m);

    /// <summary>Writes a counter sample.</summary>
    public void Visit(CounterValue v, IMetric m) => WriteVisit(v, m);

    /// <summary>Writes a distribution as a summary family and auxiliary gauges.</summary>
    public void Visit(DistributionValue v, IMetric m) => WriteVisit(v, m);

    /// <summary>Writes a summary family and auxiliary gauges.</summary>
    public void Visit(SummaryValue v, IMetric m) => WriteVisit(v, m);

    /// <summary>Writes a cumulative histogram family and auxiliary gauges.</summary>
    public void Visit(BucketHistogramValue v, IMetric m) => WriteVisit(v, m);

    /// <summary>Writes a multi-sample value by grouping its items by metric type.</summary>
    public void Visit(MultiSampleValue v, IMetric m) => WriteVisit(v, m);

    /// <summary>Dispatches a value to its metric family.</summary>
    public void Visit(MetricValue v, IMetric m) => WriteVisit(v, m);

    private void WriteVisit(MetricValue value, IMetric metric)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(metric);

        AddMetric(_visits, metric, value, GetDescription(metric));
        foreach (var line in _visits.TakeLines())
            _writer.Write(line);
    }

    private void AddMetric(PrometheusExposition exposition, IMetric metric, MetricValue value, string? description)
    {
        var source = metric.Name ?? metric.Id ?? "netmetric_unnamed";
        var name = PrometheusName.SanitizeMetricName(source, _options.AsciiOnlyMetricNames);
        long? timestamp = _options.IncludeTimestamps
            ? new DateTimeOffset(metric is MetricSnapshot snapshot ? snapshot.TimestampUtc : DateTime.UtcNow).ToUnixTimeMilliseconds()
            : null;

        if (value is not MultiSampleValue multi)
        {
            AddValue(exposition, name, source, "metric", description, Labels(metric.Tags), value, timestamp);
            return;
        }

        AddGauge(exposition, name + "_items", source, "item count", description, Labels(metric.Tags),
            multi.Items.Count.ToString(CultureInfo.InvariantCulture), timestamp);

        foreach (var item in multi.Items)
        {
            var labels = Labels(metric.Tags, item);

            // Keep gauges and counters at their existing names, while giving
            // structured nested values stable families independent of other items.
            var itemName = item.Value switch
            {
                BucketHistogramValue => name + "_buckets",
                DistributionValue or SummaryValue => name + "_quantiles",
                _ => name
            };
            AddValue(exposition, itemName, source, "item", description, labels, item.Value, timestamp);
        }
    }

    private void AddValue(PrometheusExposition exposition, string name, string source, string role, string? description,
        SortedDictionary<string, string> labels, MetricValue value, long? timestamp)
    {
        switch (value)
        {
            case GaugeValue gauge:
                AddGauge(exposition, name, source, role, description, labels, FormatNumber(gauge.Value), timestamp);
                break;
            case CounterValue counter:
                var counterName = name.EndsWith("_total", StringComparison.Ordinal) ? name : name + "_total";
                var counterFamily = new PrometheusFamily(counterName, "counter", source, role, description);
                exposition.Add(counterFamily, counterName, labels, counter.Value.ToString(CultureInfo.InvariantCulture), timestamp);
                break;
            case BucketHistogramValue histogram:
                AddHistogram(exposition, new PrometheusFamily(NonCounterName(name), "histogram", source, role, description),
                    labels, histogram, timestamp);
                break;
            case SummaryValue summary:
                AddSummary(exposition, new PrometheusFamily(NonCounterName(name), "summary", source, role, description),
                    labels, summary.Count, summary.Min, summary.Max, summary.Quantiles, timestamp);
                break;
            case DistributionValue distribution:
                AddSummary(exposition, new PrometheusFamily(NonCounterName(name), "summary", source, role, description),
                    labels, distribution.Count, distribution.Min, distribution.Max,
                    [new(0.5, distribution.P50), new(0.9, distribution.P90), new(0.99, distribution.P99)], timestamp);
                break;
            default:
                AddGauge(exposition, name, source, role, description, labels, "0", timestamp);
                break;
        }
    }

    private static void AddGauge(PrometheusExposition exposition, string name, string source, string role, string? description,
        SortedDictionary<string, string> labels, string value, long? timestamp)
    {
        name = NonCounterName(name);
        exposition.Add(new PrometheusFamily(name, "gauge", source, role, description), name, labels, value, timestamp);
    }

    private static void AddHistogram(PrometheusExposition exposition, PrometheusFamily family,
        SortedDictionary<string, string> labels, BucketHistogramValue value, long? timestamp)
    {
        if (value.Count < 0 || value.Counts.Count != value.Buckets.Count + 1)
            throw new InvalidOperationException($"Prometheus histogram '{family.Name}' has invalid bucket counts.");

        var bucketLabels = new SortedDictionary<string, string>(labels, StringComparer.Ordinal);
        var previous = double.NegativeInfinity;
        long cumulative = 0;
        for (var i = 0; i < value.Buckets.Count; i++)
        {
            var bound = value.Buckets[i];
            if (!double.IsFinite(bound) || bound <= previous)
                throw new InvalidOperationException($"Prometheus histogram '{family.Name}' has non-increasing or non-finite bounds.");

            previous = bound;
            var count = value.Counts[i];
            if (count < 0 || count > value.Count - cumulative)
                throw new InvalidOperationException($"Prometheus histogram '{family.Name}' has invalid bucket counts.");

            cumulative += count;
            bucketLabels["le"] = FormatNumber(bound == 0 ? 0 : bound);
            exposition.Add(family, family.Name + "_bucket", bucketLabels, cumulative.ToString(CultureInfo.InvariantCulture), timestamp);
        }

        if (value.Counts[^1] != value.Count - cumulative)
            throw new InvalidOperationException($"Prometheus histogram '{family.Name}' buckets do not match its count.");

        bucketLabels["le"] = "+Inf";
        var total = value.Count.ToString(CultureInfo.InvariantCulture);
        exposition.Add(family, family.Name + "_bucket", bucketLabels, total, timestamp);
        exposition.Add(family, family.Name + "_sum", labels, FormatNumber(value.Sum), timestamp);
        exposition.Add(family, family.Name + "_count", labels, total, timestamp);
        AddExtrema(exposition, family, labels, value.Min, value.Max, timestamp);
    }

    private void AddSummary(PrometheusExposition exposition, PrometheusFamily family, SortedDictionary<string, string> labels,
        long count, double min, double max, IEnumerable<KeyValuePair<double, double>> quantiles, long? timestamp)
    {
        if (count < 0)
            throw new InvalidOperationException($"Prometheus summary '{family.Name}' has a negative count.");

        exposition.Add(family, family.Name + "_count", labels, count.ToString(CultureInfo.InvariantCulture), timestamp);
        var quantileLabels = new SortedDictionary<string, string>(labels, StringComparer.Ordinal);
        foreach (var (quantile, value) in quantiles.OrderBy(point => point.Key))
        {
            if (!double.IsFinite(quantile) || quantile < 0 || quantile > 1)
                throw new InvalidOperationException($"Prometheus summary '{family.Name}' has an invalid quantile.");

            quantileLabels["quantile"] = FormatQuantile(quantile);
            exposition.Add(family, family.Name, quantileLabels, FormatNumber(value), timestamp);
        }

        AddExtrema(exposition, family, labels, min, max, timestamp);
    }

    private static void AddExtrema(PrometheusExposition exposition, PrometheusFamily family,
        SortedDictionary<string, string> labels, double min, double max, long? timestamp)
    {
        AddGauge(exposition, family.Name + "_min", family.Source, family.Role + " minimum", null,
            labels, FormatNumber(min), timestamp);
        AddGauge(exposition, family.Name + "_max", family.Source, family.Role + " maximum", null,
            labels, FormatNumber(max), timestamp);
    }

    private static SortedDictionary<string, string> Labels(
        IReadOnlyDictionary<string, string> parent, MultiSampleItem? item = null)
    {
        var raw = new Dictionary<string, string>(parent, StringComparer.Ordinal);
        if (item is not null)
        {
            raw["id"] = item.Id;
            raw["name"] = item.Name;
            if (item.Tags is { Count: > 0 })
            {
                foreach (var (key, value) in item.Tags)
                    raw[key] = value;
            }
        }

        var labels = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in raw)
        {
            var normalized = PrometheusName.SanitizeLabelName(key);
            if (!labels.TryAdd(normalized, value))
                throw new InvalidOperationException($"Prometheus label '{normalized}' collides after normalization.");
        }

        return labels;
    }

    private static string NonCounterName(string name) =>
        name.EndsWith("_total", StringComparison.Ordinal) ? name + "_value" : name;

    private static string FormatNumber(double value) => value switch
    {
        double.NaN => "NaN",
        double.PositiveInfinity => "+Inf",
        double.NegativeInfinity => "-Inf",
        _ => value.ToString("R", CultureInfo.InvariantCulture)
    };

    private string FormatQuantile(double quantile)
    {
        if (quantile == 0)
            return "0";

        var culture = CultureInfo.InvariantCulture;
        var precision = Math.Clamp(_options.QuantileLabelPrecision, 0, 17);
        var compact = quantile.ToString("0." + new string('#', precision), culture);
        return double.Parse(compact, culture) == quantile ? compact : quantile.ToString("R", culture);
    }

    private static string? GetDescription(IMetric metric) =>
        (metric as IMetricMetadata)?.Description ?? (metric as MetricBase)?.Description;

    /// <summary>
    /// Uses reflection to retrieve a public instance property by name.
    /// </summary>
    /// <param name="t">The declaring <see cref="Type"/>.</param>
    /// <param name="name">The property name.</param>
    /// <returns>The <see cref="PropertyInfo"/> if found; otherwise <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown if <paramref name="t"/> or <paramref name="name"/> is <see langword="null"/>.
    /// </exception>
    private static PropertyInfo? GetPublicProperty(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type t,
        string name)
    {
        ArgumentNullException.ThrowIfNull(t);
        ArgumentNullException.ThrowIfNull(name);

        return t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
    }

    /// <summary>
    /// Uses reflection to retrieve a public instance method by name and signature.
    /// </summary>
    /// <param name="t">The declaring <see cref="Type"/>.</param>
    /// <param name="name">The method name.</param>
    /// <param name="parameters">Optional parameter types; <see langword="null"/> or empty for parameterless.</param>
    /// <returns>The <see cref="MethodInfo"/> if found; otherwise <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown if <paramref name="t"/> or <paramref name="name"/> is <see langword="null"/>.
    /// </exception>
    private static MethodInfo? GetPublicMethod(Type t, string name, Type[]? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(t);
        ArgumentNullException.ThrowIfNull(name);

        [UnconditionalSuppressMessage("Trimming", "IL2070",
            Justification = "Members are preserved by linker configuration in publish-trim scenarios.")]
        static MethodInfo? GetMethCore(Type tt, string nn, Type[]? pars)
            => tt.GetMethod(nn,
                            BindingFlags.Instance | BindingFlags.Public,
                            binder: null,
                            types: pars ?? Type.EmptyTypes,
                            modifiers: null);
        return GetMethCore(t, name, parameters);
    }

    /// <summary>
    /// Reads a <see cref="MetricValue"/> through the metric contract or a legacy value member.
    /// </summary>
    /// <param name="m">The metric to inspect.</param>
    /// <returns>
    /// A concrete <see cref="MetricValue"/> if a supported member is found; otherwise <see langword="null"/>.
    /// </returns>
    /// <remarks>
    /// After calling <see cref="IMetric.GetValue"/>, the following legacy members are checked:
    /// <list type="number">
    /// <item><description>Public instance property <c>Value</c> of type <see cref="MetricValue"/>.</description></item>
    /// <item><description>Parameterless methods <c>ReadValue</c> or <c>Snapshot</c> returning <see cref="MetricValue"/>.</description></item>
    /// </list>
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="m"/> is <see langword="null"/>.</exception>
    [RequiresUnreferencedCode(
        "Reflection is used on IMetric. Legacy members such as 'Value', 'ReadValue', or 'Snapshot' are accessed via reflection.")]
    private static MetricValue? TryReadValue(IMetric m)
    {
        ArgumentNullException.ThrowIfNull(m);

        if (m.GetValue() is MetricValue value)
            return value;

        var t = m.GetType();
        var p = GetPublicProperty(t, "Value");
        if (p is not null && typeof(MetricValue).IsAssignableFrom(p.PropertyType))
            return (MetricValue?)p.GetValue(m);

        foreach (var name in new[] { "ReadValue", "Snapshot" })
        {
            var mi = GetPublicMethod(t, name, Type.EmptyTypes);
            if (mi is not null && typeof(MetricValue).IsAssignableFrom(mi.ReturnType))
                return (MetricValue?)mi.Invoke(m, null);
        }
        return null;
    }

    /// <summary>
    /// Attempts to obtain a human-readable description for the metric if exposed by the type.
    /// </summary>
    /// <param name="m">The metric instance.</param>
    /// <returns>
    /// A description string if found (via <c>Description</c> or <c>Metadata.Description</c>); otherwise <see langword="null"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="m"/> is <see langword="null"/>.</exception>
    [RequiresUnreferencedCode(
        "Reflection is used on IMetric. The members 'Description' or 'Metadata.Description' are accessed via reflection.")]
    private static string? TryGetDescription(IMetric m)
    {
        ArgumentNullException.ThrowIfNull(m);

        if (GetDescription(m) is { } description)
            return description;

        var t = m.GetType();
        var pd = GetPublicProperty(t, "Description");
        if (pd is not null && pd.PropertyType == typeof(string))
            return (string?)pd.GetValue(m);

        var pm = GetPublicProperty(t, "Metadata");
        if (pm is not null)
        {
            var metaType = pm.PropertyType;
            var desc = GetPublicProperty(metaType, "Description");
            if (desc is not null)
            {
                var meta = pm.GetValue(m);
                return (string?)desc.GetValue(meta);
            }
        }
        return null;
    }

}
