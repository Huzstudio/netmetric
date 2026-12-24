// <copyright file="OtlpActiveSeriesBudget.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Security.Cryptography;
using System.Text;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Metrics.V1;

namespace NetMetric.OpenTelemetryBridge.Internal;

/// <summary>
/// Tracks distinct series across admitted batches using a bounded, idle-expiring registry.
/// </summary>
internal sealed class OtlpActiveSeriesBudget(OtlpExporterOptions options, TimeProvider timeProvider)
{
    private readonly int _limit = options.MaxActiveSeries;
    private readonly TimeSpan _idleTimeout = options.SeriesIdleTimeout;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<ActiveSeries>> _byKey = new(StringComparer.Ordinal);
    private readonly LinkedList<ActiveSeries> _byLastUse = new();

    public static void Validate(OtlpExporterOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxActiveSeries);
        if (options.SeriesIdleTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options.SeriesIdleTimeout));
    }

    /// <summary>
    /// Admits all series in a batch together. A failed admission does not refresh or add series.
    /// </summary>
    public void Admit(ExportMetricsServiceRequest request, CancellationToken ct, Action? accept = null)
    {
        var keys = GetSeriesKeys(request, ct);
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            var now = timeProvider.GetTimestamp();
            while (_byLastUse.First is { } entry && timeProvider.GetElapsedTime(entry.Value.LastUse, now) >= _idleTimeout)
            {
                _byKey.Remove(entry.Value.Key);
                _byLastUse.RemoveFirst();
            }

            var newSeries = keys.Count(key => !_byKey.ContainsKey(key));
            if (newSeries > _limit - _byKey.Count)
                throw new InvalidOperationException($"The OTLP batch exceeds the configured active series limit of {_limit}.");

            accept?.Invoke();

            foreach (var key in keys)
            {
                if (_byKey.TryGetValue(key, out var existing))
                {
                    _byLastUse.Remove(existing);
                    existing.Value = new ActiveSeries(key, now);
                    _byLastUse.AddLast(existing);
                }
                else
                {
                    _byKey.Add(key, _byLastUse.AddLast(new ActiveSeries(key, now)));
                }
            }
        }
    }

    private static HashSet<string> GetSeriesKeys(ExportMetricsServiceRequest request, CancellationToken ct)
    {
        // The mapper uses a single resource and instrumentation scope per exporter.
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var metric in request.ResourceMetrics[0].ScopeMetrics[0].Metrics)
        {
            var points = metric.DataCase switch
            {
                Metric.DataOneofCase.Gauge => metric.Gauge.DataPoints.Select(point => point.Attributes),
                Metric.DataOneofCase.Sum => metric.Sum.DataPoints.Select(point => point.Attributes),
                Metric.DataOneofCase.Histogram => metric.Histogram.DataPoints.Select(point => point.Attributes),
                _ => Enumerable.Empty<Google.Protobuf.Collections.RepeatedField<KeyValue>>()
            };

            foreach (var attributes in points)
            {
                ct.ThrowIfCancellationRequested();
                keys.Add(GetKey(metric, attributes));
            }
        }
        return keys;
    }

    private static string GetKey(Metric metric, IEnumerable<KeyValue> attributes)
    {
        var key = new StringBuilder();
        Append(metric.Name);
        Append(metric.Unit);
        key.Append((int)metric.DataCase).Append(':');
        foreach (var attribute in attributes.OrderBy(attribute => attribute.Key, StringComparer.Ordinal))
        {
            Append(attribute.Key);
            Append(attribute.Value.StringValue);
        }

        // Retain a fixed-size fingerprint in the registry even for long attribute values.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString())));

        void Append(string text) => key.Append(text.Length).Append(':').Append(text);
    }

    private readonly record struct ActiveSeries(string Key, long LastUse);
}
