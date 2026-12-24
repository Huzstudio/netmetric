// <copyright file="OtlpMetricMapper.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Metrics.V1;
using OpenTelemetry.Proto.Resource.V1;

namespace NetMetric.OpenTelemetryBridge.Internal;

/// <summary>
/// Maps collected snapshots to the common OTLP request used by all transports.
/// </summary>
internal static class OtlpMetricMapper
{
    public static ExportMetricsServiceRequest CreateRequest(
        IEnumerable<IMetric> metrics, ResourceAttributes resource, int maxSeries, CancellationToken ct)
    {
        var request = new ExportMetricsServiceRequest();
        var scope = new ScopeMetrics { Scope = new InstrumentationScope { Name = "NetMetric" } };
        var families = new Dictionary<(string Name, Metric.DataOneofCase Kind, string? Unit), Metric>();
        var timestamp = DateTime.UtcNow;
        var budget = new SeriesBudget(maxSeries);

        foreach (var metric in metrics)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = MetricSnapshot.Capture(metric, timestamp);
            switch (snapshot.GetValue())
            {
                case MultiSampleValue multi:
                    foreach (var item in multi.Items)
                    {
                        ct.ThrowIfCancellationRequested();
                        var tags = new Dictionary<string, string>(snapshot.Tags, StringComparer.Ordinal);
                        foreach (var tag in item.Tags)
                            tags[tag.Key] = tag.Value;

                        tags["nm.id"] = item.Id;
                        AddPoint(families, scope, snapshot, item.Name, tags, item.Value, budget);
                    }
                    break;
                case MetricValue value:
                    AddPoint(families, scope, snapshot, snapshot.Name, snapshot.Tags, value, budget);
                    break;
            }
        }

        if (scope.Metrics.Count > 0)
        {
            var producer = new Resource();
            producer.Attributes.Add(GetResourceAttributes(resource));
            var resourceMetrics = new ResourceMetrics { Resource = producer };
            resourceMetrics.ScopeMetrics.Add(scope);
            request.ResourceMetrics.Add(resourceMetrics);
        }

        return request;
    }

    private static void AddPoint(
        Dictionary<(string Name, Metric.DataOneofCase Kind, string? Unit), Metric> families, ScopeMetrics scope,
        MetricSnapshot snapshot, string name, IReadOnlyDictionary<string, string> tags, MetricValue value, SeriesBudget budget)
    {
        var kind = value switch
        {
            GaugeValue => Metric.DataOneofCase.Gauge,
            CounterValue => Metric.DataOneofCase.Sum,
            BucketHistogramValue => Metric.DataOneofCase.Histogram,
            _ => Metric.DataOneofCase.None
        };

        if (kind == Metric.DataOneofCase.None)
            return;

        budget.Consume();
        var key = (name, kind, snapshot.Unit);
        if (!families.TryGetValue(key, out var family))
        {
            family = new Metric { Name = name, Description = snapshot.Description ?? "", Unit = snapshot.Unit ?? "" };
            switch (kind)
            {
                case Metric.DataOneofCase.Gauge:
                    family.Gauge = new Gauge();
                    break;
                case Metric.DataOneofCase.Sum:
                    family.Sum = new Sum { AggregationTemporality = AggregationTemporality.Cumulative, IsMonotonic = true };
                    break;
                case Metric.DataOneofCase.Histogram:
                    family.Histogram = new Histogram { AggregationTemporality = AggregationTemporality.Cumulative };
                    break;
            }

            families.Add(key, family);
            scope.Metrics.Add(family);
        }

        var end = snapshot.TimestampUtc;
        switch (value)
        {
            case GaugeValue gauge:
                var gaugePoint = new NumberDataPoint { TimeUnixNano = ToUnixNano(end), AsDouble = gauge.Value };
                gaugePoint.Attributes.Add(ToAttributes(tags));
                family.Gauge.DataPoints.Add(gaugePoint);
                break;
            case CounterValue counter:
                var sumPoint = new NumberDataPoint
                {
                    TimeUnixNano = ToUnixNano(end),
                    StartTimeUnixNano = GetStartTime(counter.StartTimeUtc, end),
                    AsInt = counter.Value
                };
                sumPoint.Attributes.Add(ToAttributes(tags));
                family.Sum.DataPoints.Add(sumPoint);
                break;
            case BucketHistogramValue histogram:
                family.Histogram.DataPoints.Add(CreateHistogram(histogram, end, tags));
                break;
        }
    }

    private static HistogramDataPoint CreateHistogram(
        BucketHistogramValue histogram, DateTime timestamp, IReadOnlyDictionary<string, string> tags)
    {
        if (histogram.Counts.Count != histogram.Buckets.Count + 1
            || histogram.Counts.Any(count => count < 0)
            || histogram.Counts.Sum() != histogram.Count)
            throw new InvalidOperationException("Histogram counts do not match its explicit bounds and total count.");

        var point = new HistogramDataPoint
        {
            TimeUnixNano = ToUnixNano(timestamp),
            StartTimeUnixNano = GetStartTime(histogram.StartTimeUtc, timestamp),
            Count = (ulong)histogram.Count
        };

        if (histogram.Min >= 0 && double.IsFinite(histogram.Sum))
            point.Sum = histogram.Sum;
        if (histogram.Count > 0)
        {
            point.Min = histogram.Min;
            point.Max = histogram.Max;
        }

        point.Attributes.Add(ToAttributes(tags));
        foreach (var count in histogram.Counts)
            point.BucketCounts.Add((ulong)count);

        var previous = double.NegativeInfinity;
        foreach (var bound in histogram.Buckets)
        {
            if (!double.IsFinite(bound) || bound <= previous)
                throw new InvalidOperationException("Histogram bounds must be finite and strictly increasing.");

            point.ExplicitBounds.Add(bound);
            previous = bound;
        }

        return point;
    }

    private static ulong GetStartTime(DateTime? start, DateTime end) =>
        start is { } value && value >= DateTime.UnixEpoch && value <= end ? ToUnixNano(value) : 0;

    private static ulong ToUnixNano(DateTime timestamp) =>
        checked((ulong)(timestamp.ToUniversalTime().Ticks - DateTime.UnixEpoch.Ticks) * 100);

    private static IEnumerable<KeyValue> ToAttributes(IEnumerable<KeyValuePair<string, string>> attributes) =>
        attributes.Select(attribute => new KeyValue
        {
            Key = attribute.Key,
            Value = new AnyValue { StringValue = attribute.Value }
        });

    private static IEnumerable<KeyValue> GetResourceAttributes(ResourceAttributes resource)
    {
        var attributes = resource.Additional is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(resource.Additional, StringComparer.Ordinal);

        attributes["service.name"] = resource.ServiceName;
        if (resource.ServiceVersion is { } version)
            attributes["service.version"] = version;
        if (resource.DeploymentEnvironment is { } environment)
            attributes["deployment.environment.name"] = environment;
        if (resource.HostName is { } host)
            attributes["host.name"] = host;

        return ToAttributes(attributes);
    }

    private sealed class SeriesBudget(int maxSeries)
    {
        private readonly int _limit = maxSeries;
        private int _remaining = maxSeries;

        public void Consume()
        {
            if (_remaining == 0)
                throw new InvalidOperationException($"The OTLP batch exceeds the configured series limit of {_limit}.");

            _remaining--;
        }
    }
}
