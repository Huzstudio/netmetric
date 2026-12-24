// <copyright file="ExampleMetrics.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.DependencyInjection;
using NetMetric.Abstractions;
using NetMetric.Metrics.Gauge;
using NetMetric.OpenTelemetryBridge.DependencyInjection;

namespace NetMetric.Examples;

/// <summary>
/// Registers a single readiness sample so each host exposes a predictable first metric.
/// </summary>
internal sealed class ExampleMetrics : IModule, IMetricCollector
{
    private readonly GaugeMetric _ready = new("netmetric.example.up", "netmetric_example_up",
        description: "Whether the NetMetric example is running.");

    public ExampleMetrics() => _ready.SetValue(1);

    public string Name => "NetMetric.Examples";

    public static void AddTo(IServiceCollection services, string serviceName)
    {
        services.AddSingleton<IModule, ExampleMetrics>();
        services.AddNetMetricOtlpExporter(options =>
        {
            var endpoint = Environment.GetEnvironmentVariable("NETMETRIC_OTLP_ENDPOINT");
            options.Endpoint = new Uri(string.IsNullOrWhiteSpace(endpoint)
                ? "http://127.0.0.1:14318/v1/metrics" : endpoint, UriKind.Absolute);

            options.Resource = new ResourceAttributes(serviceName);
        });
    }

    public IEnumerable<IMetricCollector> GetCollectors() => [this];

    public Task<IMetric?> CollectAsync(CancellationToken ct = default) => Task.FromResult<IMetric?>(_ready);

    public ISummaryMetric CreateSummary(string id, string name, IEnumerable<double> quantiles,
        IReadOnlyDictionary<string, string>? tags = null, bool resetOnGet = false) => throw new NotSupportedException();

    public IBucketHistogramMetric CreateBucketHistogram(string id, string name, IEnumerable<double> bucketUpperBounds,
        IReadOnlyDictionary<string, string>? tags = null) => throw new NotSupportedException();
}
