// <copyright file="PoolCollector.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Db.Collectors;

/// <summary>
/// Publishes the most recent connection pool samples supplied by provider readers.
/// </summary>
internal sealed class PoolCollector : IMetricCollector
{
    private readonly DbMetricsModule _module;

    /// <summary>
    /// Initializes a collector for the supplied database metrics module.
    /// </summary>
    public PoolCollector(DbMetricsModule module) => _module = module;

    /// <inheritdoc/>
    public Task<IMetric?> CollectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_module.CollectPoolSamples());
    }

    /// <summary>
    /// Not supported for <see cref="PoolCollector"/>.
    /// </summary>
    /// <param name="id">The metric identifier.</param>
    /// <param name="name">The metric name.</param>
    /// <param name="quantiles">Requested quantiles.</param>
    /// <param name="tags">Optional metric tags.</param>
    /// <param name="resetOnGet">Whether the summary resets on retrieval.</param>
    /// <returns>Never returns; this method always throws.</returns>
    /// <exception cref="System.NotSupportedException">
    /// Thrown because <see cref="PoolCollector"/> does not create summaries.
    /// </exception>
    ISummaryMetric IMetricCollector.CreateSummary(
        string id, string name, IEnumerable<double> quantiles,
        IReadOnlyDictionary<string, string>? tags, bool resetOnGet)
        => throw new System.NotSupportedException("PoolCollector does not create summaries.");

    /// <summary>
    /// Not supported for <see cref="PoolCollector"/>.
    /// </summary>
    /// <param name="id">The metric identifier.</param>
    /// <param name="name">The metric name.</param>
    /// <param name="bucketUpperBounds">Bucket upper bounds.</param>
    /// <param name="tags">Optional metric tags.</param>
    /// <returns>Never returns; this method always throws.</returns>
    /// <exception cref="System.NotSupportedException">
    /// Thrown because <see cref="PoolCollector"/> does not create bucket histograms.
    /// </exception>
    IBucketHistogramMetric IMetricCollector.CreateBucketHistogram(
        string id, string name, IEnumerable<double> bucketUpperBounds,
        IReadOnlyDictionary<string, string>? tags)
        => throw new System.NotSupportedException("PoolCollector does not create bucket histograms.");
}
