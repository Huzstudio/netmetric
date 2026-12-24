// <copyright file="MetricExportFanOut.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Abstractions;

/// <summary>
/// Attempts each configured destination in order and preserves its failure for the caller.
/// </summary>
internal static class MetricExportFanOut
{
    [RequiresUnreferencedCode("Configured exporters may use reflection over metric metadata.")]
    public static async Task<IReadOnlyList<Exception>> ExportAsync(
        IEnumerable<IMetricExporter> exporters, IEnumerable<IMetric> batch, CancellationToken ct,
        Func<IMetricExporter, IEnumerable<IMetric>, CancellationToken, Task>? send = null)
    {
        List<Exception>? failures = null;
        foreach (var exporter in exporters)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await (send is null ? exporter.ExportAsync(batch, ct) : send(exporter, batch, ct)).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                ct.ThrowIfCancellationRequested();
                failures ??= [];
                if (exception is AggregateException aggregate)
                    failures.AddRange(aggregate.Flatten().InnerExceptions);
                else
                    failures.Add(new InvalidOperationException(
                        $"Exporter {exporter.GetType().Name}: {exception.Message}", exception));
            }
        }

        ct.ThrowIfCancellationRequested();
        return failures is null ? [] : failures;
    }
}
