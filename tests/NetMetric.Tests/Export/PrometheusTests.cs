// <copyright file="PrometheusTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NetMetric.Abstractions;
using NetMetric.DependencyInjection;
using NetMetric.Export.DependencyInjection;
using NetMetric.Export.Exporters;
using NetMetric.Export.Prometheus.AspNetCore;
using NetMetric.Export.Prometheus.DependencyInjection;
using NetMetric.Export.Prometheus.Formatting;
using NetMetric.Metrics.BucketHistogram;
using NetMetric.Metrics.Counter;
using NetMetric.Metrics.Gauge;
using NetMetric.Metrics.MultiGauge;
using NetMetric.Registry;
using NetMetric.OpenTelemetryBridge.DependencyInjection;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class PrometheusTests
{
    [Fact]
    public async Task FormatterWritesCumulativeBucketsAndPreservesMetricLabels()
    {
        var metric = new BucketHistogramMetric("latency", "request_latency_seconds", [1, 2],
            new Dictionary<string, string> { ["route"] = "/example" });
        metric.Observe(0.5);
        metric.Observe(1.5);
        metric.Observe(3);

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        await new PrometheusFormatter(writer).WriteAsync([metric]);
        var output = writer.ToString();

        Assert.Contains("request_latency_seconds_bucket{le=\"1\",route=\"/example\"} 1\n", output);
        Assert.Contains("request_latency_seconds_bucket{le=\"2\",route=\"/example\"} 2\n", output);
        Assert.Contains("request_latency_seconds_bucket{le=\"+Inf\",route=\"/example\"} 3\n", output);
        Assert.Contains("request_latency_seconds_count{route=\"/example\"} 3\n", output);
    }

    [Fact]
    public async Task FormatterGroupsSeriesAndPreservesLargeCounterValues()
    {
        var first = new CounterMetric("requests", "requests",
            new Dictionary<string, string> { ["status"] = "ok" });
        var second = new CounterMetric("requests", "requests",
            new Dictionary<string, string> { ["status"] = "error" });
        var other = new CounterMetric("retries", "retries");
        first.Increment(9007199254740993L);
        second.Increment();
        other.Increment();

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        await new PrometheusFormatter(writer).WriteAsync([first, other, second]);

        Assert.Equal(
            "# HELP requests_total NetMetric requests (metric).\n" +
            "# TYPE requests_total counter\n" +
            "requests_total{status=\"ok\"} 9007199254740993\n" +
            "requests_total{status=\"error\"} 1\n" +
            "# HELP retries_total NetMetric retries (metric).\n" +
            "# TYPE retries_total counter\n" +
            "retries_total 1\n",
            writer.ToString());
    }

    [Fact]
    public async Task ScrapeReturnsMetricsFromRegisteredCollectorsWithDefaultOptions()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IModule, SampleModule>();
        builder.Services.AddNetMetricPrometheusScraping();

        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapNetMetricPrometheus();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync("/metrics");
        var output = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // The payload exceeds the writer buffer and exercises Kestrel's default async I/O path.
        Assert.Contains("example_requests_total{route=\"/example/99\"} 100\n", output);
        Assert.Equal(1, output.Split('\n').Count(line => line == "# TYPE example_requests_total counter"));
        await PromtoolCheck.ValidateWhenConfiguredAsync(output);
    }

    [Fact]
    public async Task SelfMetricCollisionFailsTheScrapeBeforeWritingSamples()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IModule, SelfMetricCollisionModule>();
        builder.Services.AddNetMetricPrometheusScraping();

        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapNetMetricPrometheus();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    private sealed class SelfMetricCollisionModule : IModule
    {
        public string Name => "self_metric_collision";

        public IEnumerable<IMetricCollector> GetCollectors() => [];

        public IEnumerable<IMetric> GetMetrics() =>
            [new GaugeMetric("netmetric_exporter_last_scrape_size_bytes", "netmetric_exporter_last_scrape_size_bytes")];
    }

    [Fact]
    public async Task ScrapeAndScheduledPushUseTheSharedPipeline()
    {
        var metric = new MultiGaugeMetric("queue_depth", "queue_depth");
        var module = new SnapshotModule(metric);
        var exporter = new SnapshotExporter();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IModule>(module);
        builder.Services.AddSingleton<IMetricExporter>(exporter);
        builder.Services.AddNetMetricPrometheusScraping(options => options.ExportOnScrape = true);

        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapNetMetricPrometheus();
        await app.StartAsync();

        metric.SetValue(7);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var output = await client.GetStringAsync("/metrics");
        Assert.Contains("} 7\n", output);
        Assert.Equal([7d], exporter.Values);

        metric.SetValue(9);
        var result = await app.Services.GetRequiredService<MetricManager>().CollectAndExportAllAsync();
        Assert.True(result.IsSuccess);
        Assert.Equal([7d, 9d], exporter.Values);
        Assert.Equal(2, module.CollectionCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPushDoesNotDiscardScrapeOrSkipLaterTarget(bool useComposite)
    {
        var healthy = new SnapshotExporter();
        var failed = new FailingExporter();
        var metric = new MultiGaugeMetric("queue_depth", "queue_depth");
        var module = new SnapshotModule(metric);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IModule>(module);
        if (useComposite)
            builder.Services.AddNetMetricCore(options => options.Exporter = new CompositeExporter(failed, healthy));
        else
        {
            builder.Services.AddSingleton<IMetricExporter>(failed);
            builder.Services.AddSingleton<IMetricExporter>(healthy);
        }

        builder.Services.AddNetMetricPrometheusScraping(options => options.ExportOnScrape = true);

        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapNetMetricPrometheus();
        await app.StartAsync();

        metric.SetValue(7);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var scrape = await client.GetStringAsync("/metrics");

        Assert.Contains("} 7\n", scrape);
        Assert.Equal([7d], healthy.Values);

        metric.SetValue(9);
        var result = await app.Services.GetRequiredService<MetricManager>().CollectAndExportAllAsync();
        Assert.False(result.IsSuccess);
        Assert.Contains("receiver failed", result.Error);
        Assert.Equal([7d, 9d], healthy.Values);
    }

    [Fact]
    public async Task CallerCancellationStopsExporterFanOut()
    {
        using var cancellation = new CancellationTokenSource();
        var healthy = new SnapshotExporter();
        var composite = new CompositeExporter(new FailingExporter(cancellation), healthy);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => composite.ExportAsync([], cancellation.Token));

        Assert.Empty(healthy.Values);
    }

    private sealed class FailingExporter(CancellationTokenSource? cancellation = null) : IMetricExporter
    {
        public Task ExportAsync(IEnumerable<IMetric> metrics, CancellationToken ct = default)
        {
            cancellation?.Cancel();
            throw new HttpRequestException("The receiver failed.");
        }
    }

    [Fact]
    public async Task SharedPipelineRetainsLegacyModulesWithoutTypedCollectors()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IModule, LegacyModule>();
        services.AddNetMetricPrometheusScraping();

        using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<MetricManager>();
        var batch = await manager.CollectSnapshotAsync();

        var metric = Assert.Single(batch);
        Assert.Equal("legacy_requests", metric.Name);
        Assert.Equal(3, Assert.IsType<CounterValue>(metric.GetValue()).Value);
    }

    private sealed class LegacyModule : IModule
    {
        public string Name => "legacy";

        public IEnumerable<IMetricCollector> GetCollectors() => [];

        public IEnumerable<IMetric> GetMetrics()
        {
            var metric = new CounterMetric("legacy_requests", "legacy_requests");
            metric.Increment(3);
            return [metric];
        }
    }

    private sealed class SnapshotModule(MultiGaugeMetric metric) : IModule, IMetricCollector
    {
        public string Name => "snapshot";
        public int CollectionCount { get; private set; }

        public IEnumerable<IMetricCollector> GetCollectors() => [this];

        public Task<IMetric?> CollectAsync(CancellationToken ct = default)
        {
            CollectionCount++;
            return Task.FromResult<IMetric?>(metric);
        }

        public ISummaryMetric CreateSummary(string id, string name, IEnumerable<double> quantiles,
            IReadOnlyDictionary<string, string>? tags = null, bool resetOnGet = false) =>
            throw new NotSupportedException();

        public IBucketHistogramMetric CreateBucketHistogram(string id, string name,
            IEnumerable<double> bucketUpperBounds, IReadOnlyDictionary<string, string>? tags = null) =>
            throw new NotSupportedException();
    }

    private sealed class SnapshotExporter : IMetricExporter
    {
        public List<double> Values { get; } = [];

        public Task ExportAsync(IEnumerable<IMetric> metrics, CancellationToken ct = default)
        {
            var metric = Assert.Single(metrics);
            var first = Assert.IsType<MultiSampleValue>(metric.GetValue());
            Assert.Same(first, metric.GetValue());
            Values.Add(Assert.IsType<GaugeValue>(Assert.Single(first.Items).Value).Value);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ExporterRegistrationsCoexistAndKnownTypesAreIdempotent()
    {
        var filePath = Path.Combine(Path.GetTempPath(), $"netmetric-{Guid.NewGuid():N}.jsonl");
        try
        {
            var services = new ServiceCollection();
            for (var i = 0; i < 2; i++)
            {
                services.AddNetMetricPrometheusExporter(_ => TextWriter.Null);
                services.AddNetMetricJsonLinesExporter(filePath);
                services.AddNetMetricOpenTelemetryBridge();
            }

            await using var provider = services.BuildServiceProvider();
            Assert.Equal(3, provider.GetServices<IMetricExporter>().Count());
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    private sealed class SampleModule : IModule
    {
        public string Name => "sample";

        public IEnumerable<IMetricCollector> GetCollectors() =>
            Enumerable.Range(0, 100).Select(index => new SampleCollector(index));
    }

    private sealed class SampleCollector(int index) : IMetricCollector
    {
        public Task<IMetric?> CollectAsync(CancellationToken ct = default)
        {
            var metric = new CounterMetric("requests", "example_requests",
                new Dictionary<string, string> { ["route"] = $"/example/{index}" });
            metric.Increment(index + 1);
            return Task.FromResult<IMetric?>(metric);
        }

        public ISummaryMetric CreateSummary(string id, string name, IEnumerable<double> quantiles,
            IReadOnlyDictionary<string, string>? tags = null, bool resetOnGet = false) =>
            throw new NotSupportedException();

        public IBucketHistogramMetric CreateBucketHistogram(string id, string name,
            IEnumerable<double> bucketUpperBounds, IReadOnlyDictionary<string, string>? tags = null) =>
            throw new NotSupportedException();
    }
}
