// <copyright file="CompositeExporter.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Export.Exporters;

/// <summary>
/// Forwards metrics to multiple underlying exporters in the specified order.
/// </summary>
/// <remarks>
/// <para>
/// Use <see cref="CompositeExporter"/> when a single process must publish metrics to more
/// than one backend (for example, to expose a Prometheus scrape endpoint while also pushing
/// to Google Cloud Monitoring).
/// </para>
/// <para>
/// Export calls are executed <strong>sequentially</strong> in the order the exporters were
/// provided to the constructor. Each exporter is awaited before the next one runs to ensure
/// predictable ordering and to avoid overwhelming downstream systems.
/// </para>
/// <para>
/// Failures are aggregated after the remaining destinations have been attempted.
/// Caller cancellation ends the export immediately.
/// </para>
/// <para>
/// Thread safety:
/// this type holds only an immutable snapshot of exporters and performs no shared mutable state
/// updates; it is safe to share across threads. However, the thread-safety of individual
/// exporters is implementation-specific.
/// </para>
/// <para>
/// Trimming/AOT:
/// some exporters may rely on reflection over metric types. When publishing a trimmed build,
/// ensure those exporters and the metric implementations preserve required members (for example,
/// by using <see cref="DynamicallyAccessedMembersAttribute"/> on public properties or linker
/// descriptors).
/// </para>
/// <example>
/// <code language="csharp"><![CDATA[
/// using NetMetric.Abstractions;
/// using NetMetric.Export.Exporters;
/// using NetMetric.Export.Prometheus.Exporters;
/// using NetMetric.Export.Stackdriver.Exporters;
///
/// IMetricExporter prometheus = new PrometheusExporter(/* options */);
/// IMetricExporter stackdriver = new StackdriverExporter(/* options */);
///
/// // Export to Prometheus first, then Stackdriver (order is preserved).
/// IMetricExporter exporter = new CompositeExporter(prometheus, stackdriver);
///
/// // Somewhere in your pipeline:
/// await exporter.ExportAsync(metrics, cancellationToken);
/// ]]></code>
/// </example>
/// </remarks>
/// <seealso cref="IMetricExporter"/>
public sealed class CompositeExporter : ICompositeMetricExporter
{
    private readonly IReadOnlyList<IMetricExporter> _exporters;

    IReadOnlyList<IMetricExporter> ICompositeMetricExporter.Destinations => _exporters;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeExporter"/> class.
    /// </summary>
    /// <param name="exporters">
    /// The exporters to wrap, in the order they should be invoked.
    /// May be <see langword="null"/> or empty, in which case <see cref="ExportAsync(IEnumerable{IMetric}, CancellationToken)"/>
    /// becomes a no-op.
    /// </param>
    /// <remarks>
    /// The provided array is copied to an immutable snapshot to avoid later modification.
    /// </remarks>
    public CompositeExporter(params IMetricExporter[] exporters)
        => _exporters = exporters?.ToArray() ?? Array.Empty<IMetricExporter>();

    /// <summary>
    /// Exports the specified metrics by invoking each underlying exporter sequentially.
    /// </summary>
    /// <param name="metrics">The metrics to export. Must be a finite, forward-only enumerable.</param>
    /// <param name="ct">A token to observe cancellation.</param>
    /// <returns>
    /// A task that completes when all exporters have finished processing the metrics.
    /// </returns>
    /// <exception cref="AggregateException">Thrown after all destinations are attempted if any failed.</exception>
    /// <exception cref="OperationCanceledException">Thrown if <paramref name="ct"/> is canceled.</exception>
    [RequiresUnreferencedCode("Some exporters reflect over metric types. When trimming is enabled, ensure public properties/methods of the concrete metric implementations are preserved (DynamicDependency/DynamicallyAccessedMembers or a linker descriptor).")]
    public async Task ExportAsync(IEnumerable<IMetric> metrics, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ct.ThrowIfCancellationRequested();
        if (_exporters.Count == 0)
            return;

        var batch = _exporters.Count > 1 && metrics is not IReadOnlyCollection<IMetric>
            ? metrics.ToArray()
            : metrics;
        var failures = await MetricExportFanOut.ExportAsync(_exporters, batch, ct).ConfigureAwait(false);
        if (failures.Count != 0)
            throw new AggregateException("One or more metric exporters failed.", failures);
    }
}
