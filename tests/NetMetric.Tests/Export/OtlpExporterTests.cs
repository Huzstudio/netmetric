// <copyright file="OtlpExporterTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using NetMetric.Abstractions;
using NetMetric.DependencyInjection;
using NetMetric.Export.Prometheus.AspNetCore;
using NetMetric.Export.Prometheus.DependencyInjection;
using NetMetric.Metrics.BucketHistogram;
using NetMetric.Metrics.MultiGauge;
using NetMetric.OpenTelemetryBridge.Configurations;
using NetMetric.OpenTelemetryBridge.DependencyInjection;
using NetMetric.Registry;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Metrics.V1;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class OtlpExporterTests
{
    [Fact]
    public async Task PrometheusScrapeAndPushPreserveTheSameHistogramDistribution()
    {
        var received = Channel.CreateUnbounded<JsonElement>();
        var receiverBuilder = WebApplication.CreateSlimBuilder();
        await using var receiver = receiverBuilder.Build();
        receiver.Urls.Add("http://127.0.0.1:0");
        receiver.MapPost("/v1/metrics", async (HttpContext context) =>
        {
            Assert.Equal("application/json", context.Request.ContentType);
            using var json = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            await received.Writer.WriteAsync(json.RootElement.Clone(), context.RequestAborted);
            return Results.Json(new { });
        });
        await receiver.StartAsync();

        var histogram = new BucketHistogramMetric("latency", "request_latency", [1d, 2d],
            new Dictionary<string, string> { ["route"] = "/orders" });
        for (var i = 0; i < 70; i++)
            histogram.Observe(0.25);
        histogram.Observe(1);
        histogram.Observe(2);
        histogram.Observe(3);
        var module = new CountingMetricModule(histogram);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IModule>(module);
        builder.Services.AddNetMetricOtlpExporter(options =>
        {
            options.Endpoint = new Uri(new Uri(receiver.Urls.Single()), "/v1/metrics");
            options.Resource = new ResourceAttributes("orders");
        });
        builder.Services.AddNetMetricPrometheusScraping(options => options.ExportOnScrape = true);

        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapNetMetricPrometheus();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync("/metrics");
        var exposition = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("request_latency_bucket{le=\"1\",route=\"/orders\"} 71\n", exposition);
        Assert.Contains("request_latency_bucket{le=\"2\",route=\"/orders\"} 72\n", exposition);
        Assert.Contains("request_latency_bucket{le=\"+Inf\",route=\"/orders\"} 73\n", exposition);
        Assert.Contains("request_latency_sum{route=\"/orders\"} 23.5\n", exposition);
        Assert.Equal(1, module.ReadCount);

        Assert.True(received.Reader.TryRead(out var firstPayload));
        var firstPoint = AssertHistogram(firstPayload, ["71", "1", "1"], "73", 23.5, 3);

        var manager = app.Services.GetRequiredService<MetricManager>();
        Assert.True((await manager.CollectAndExportAllAsync()).IsSuccess);
        Assert.Equal(2, module.ReadCount);
        Assert.True(received.Reader.TryRead(out var repeatedPayload));
        var repeatedPoint = AssertHistogram(repeatedPayload, ["71", "1", "1"], "73", 23.5, 3);
        Assert.Equal(firstPoint.GetProperty("startTimeUnixNano").GetString(),
            repeatedPoint.GetProperty("startTimeUnixNano").GetString());

        histogram.Observe(4);
        Assert.True((await manager.CollectAndExportAllAsync()).IsSuccess);
        Assert.True(received.Reader.TryRead(out var nextPayload));
        AssertHistogram(nextPayload, ["71", "1", "2"], "74", 27.5, 4);
    }

    [Fact]
    public async Task ScrapeAndOtlpShareRedactedTagsAndSeriesAdmission()
    {
        var received = Channel.CreateUnbounded<JsonElement>();
        await using var receiver = WebApplication.CreateSlimBuilder().Build();
        receiver.Urls.Add("http://127.0.0.1:0");
        receiver.MapPost("/v1/metrics", async (HttpContext context) =>
        {
            using var json = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            await received.Writer.WriteAsync(json.RootElement.Clone(), context.RequestAborted);
            return Results.Json(new { });
        });
        await receiver.StartAsync();

        var metric = new MultiGaugeMetric("queue_depth", "queue_depth", new Dictionary<string, string>
        {
            ["token"] = "parent-credential",
            ["region"] = "eu"
        });
        var module = new CountingMetricModule(metric);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IModule>(module);
        builder.Services.AddNetMetricCore(options =>
        {
            options.TagAllowList = ["route", "region", "token"];
            options.SensitiveTagKeys = ["token"];
            options.MaxActiveSeries = 1;
        });
        builder.Services.AddNetMetricOtlpExporter(options =>
            options.Endpoint = new Uri(new Uri(receiver.Urls.Single()), "/v1/metrics"));
        builder.Services.AddNetMetricPrometheusScraping(options => options.ExportOnScrape = true);

        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapNetMetricPrometheus();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        AddOrders(7, "first-credential");
        await AssertBatchAsync(7, overflow: 0);

        AddOrders(9, "second-credential");
        metric.AddSibling("payments", "queue_size", 3, new Dictionary<string, string> { ["route"] = "/payments" });
        await AssertBatchAsync(9, overflow: 1);
        Assert.Equal(2, module.ReadCount);

        void AddOrders(int value, string secret) => metric.AddSibling("orders", "queue_size", value,
            new Dictionary<string, string> { ["route"] = "/orders", ["token"] = secret, ["ROUTE"] = "blocked-tag" });

        async Task AssertBatchAsync(int value, int overflow)
        {
            var scrape = await client.GetStringAsync("/metrics");
            Assert.Contains($"queue_depth{{id=\"orders\",name=\"queue_size\",region=\"eu\",route=\"/orders\",token=\"[REDACTED]\"}} {value}\n", scrape);
            Assert.Contains($"netmetric_series_dropped_total{{reason=\"budget\"}} {overflow}\n", scrape);
            Assert.DoesNotContain("credential", scrape);
            Assert.DoesNotContain("blocked-tag", scrape);
            Assert.DoesNotContain("payments", scrape);
            await PromtoolCheck.ValidateWhenConfiguredAsync(scrape);

            Assert.True(received.Reader.TryRead(out var payload));
            var raw = payload.GetRawText();
            Assert.DoesNotContain("credential", raw);
            Assert.DoesNotContain("blocked-tag", raw);
            Assert.DoesNotContain("payments", raw);

            var metrics = payload.GetProperty("resourceMetrics")[0].GetProperty("scopeMetrics")[0].GetProperty("metrics");
            var series = Assert.Single(metrics.EnumerateArray(), metric => metric.GetProperty("name").GetString() == "queue_size");
            var point = Assert.Single(series.GetProperty("gauge").GetProperty("dataPoints").EnumerateArray());
            Assert.Equal(value, point.GetProperty("asDouble").GetDouble());
            var tags = point.GetProperty("attributes").EnumerateArray().ToDictionary(tag => tag.GetProperty("key").GetString()!,
                tag => tag.GetProperty("value").GetProperty("stringValue").GetString());
            Assert.Equal(4, tags.Count);
            Assert.Equal("[REDACTED]", tags["token"]);
            Assert.Equal("/orders", tags["route"]);
            Assert.Equal("eu", tags["region"]);

            var dropped = Assert.Single(metrics.EnumerateArray(), metric =>
                metric.GetProperty("name").GetString() == "netmetric_series_dropped");
            var budget = Assert.Single(dropped.GetProperty("sum").GetProperty("dataPoints").EnumerateArray(), dataPoint =>
                dataPoint.GetProperty("attributes")[0].GetProperty("value").GetProperty("stringValue").GetString() == "budget");
            Assert.Equal(overflow.ToString(CultureInfo.InvariantCulture), budget.GetProperty("asInt").GetString());
        }
    }

    [Theory]
    [InlineData(OtlpExportProtocol.HttpProtobuf)]
    [InlineData(OtlpExportProtocol.Grpc)]
    public async Task BinaryTransportsPreserveHistogramAndReportPartialRejection(OtlpExportProtocol protocol)
    {
        const string grpcPath = "/opentelemetry.proto.collector.metrics.v1.MetricsService/Export";
        var grpc = protocol == OtlpExportProtocol.Grpc;
        var received = Channel.CreateUnbounded<ExportMetricsServiceRequest>();
        var calls = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listen =>
            listen.Protocols = grpc ? HttpProtocols.Http2 : HttpProtocols.Http1));

        await using var receiver = builder.Build();
        receiver.MapPost(grpc ? grpcPath : "/v1/metrics", async (HttpContext context) =>
        {
            var cancellation = context.RequestAborted;
            var contentType = grpc ? "application/grpc" : "application/x-protobuf";
            Assert.StartsWith(contentType, context.Request.ContentType!);
            Assert.Equal("Bearer test-token", context.Request.Headers.Authorization.ToString());

            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, cancellation);
            var payload = body.ToArray();
            if (grpc)
            {
                Assert.Equal("HTTP/2", context.Request.Protocol);
                Assert.Equal(0, payload[0]);
                Assert.Equal(payload.Length - 5, BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(1, 4)));
            }

            var request = ExportMetricsServiceRequest.Parser.ParseFrom(payload, grpc ? 5 : 0, payload.Length - (grpc ? 5 : 0));
            await received.Writer.WriteAsync(request, cancellation);
            var reply = Interlocked.Increment(ref calls) == 2
                ? new ExportMetricsServiceResponse { PartialSuccess = new ExportMetricsPartialSuccess { RejectedDataPoints = 1 } }
                : new ExportMetricsServiceResponse();

            context.Response.ContentType = contentType;
            var bytes = reply.ToByteArray();
            if (grpc)
            {
                var frame = new byte[5];
                BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), bytes.Length);
                await context.Response.Body.WriteAsync(frame, cancellation);
            }
            await context.Response.Body.WriteAsync(bytes, cancellation);
            if (grpc)
                context.Response.AppendTrailer("grpc-status", "0");
        });
        await receiver.StartAsync();

        var histogram = new BucketHistogramMetric("latency", "request_latency", [1d, 2d],
            new Dictionary<string, string> { ["route"] = "/orders" });
        for (var i = 0; i < 70; i++)
            histogram.Observe(0.25);
        histogram.Observe(1);
        histogram.Observe(2);
        histogram.Observe(3);

        var endpoint = new Uri(receiver.Urls.Single());
        var services = new ServiceCollection();
        services.AddSingleton<IModule>(new CountingMetricModule(histogram));
        services.AddNetMetricPushDelivery();
        services.AddNetMetricOtlpExporter(options =>
        {
            options.Protocol = protocol;
            options.Endpoint = grpc ? endpoint : new Uri(endpoint, "/v1/metrics");
            options.Resource = new ResourceAttributes("orders");
        }, client => client.DefaultRequestHeaders.Authorization = new("Bearer", "test-token"));

        using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<MetricManager>();
        Assert.True((await manager.CollectAndExportAllAsync()).IsSuccess);
        Assert.True(received.Reader.TryRead(out var first));
        var point = AssertBinaryHistogram(first, [71UL, 1UL, 1UL], 73, 23.5);

        histogram.Observe(4);
        var rejected = await manager.CollectAndExportAllAsync();
        Assert.False(rejected.IsSuccess);
        Assert.Contains("rejected 1 metric data points", rejected.Error);
        Assert.True(received.Reader.TryRead(out var second));
        var next = AssertBinaryHistogram(second, [71UL, 1UL, 2UL], 74, 27.5);
        Assert.Equal(point.StartTimeUnixNano, next.StartTimeUnixNano);
        Assert.InRange(next.TimeUnixNano, point.TimeUnixNano, ulong.MaxValue);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void UsesTheStandardEndpointForTheSelectedProtocol()
    {
        var options = new OtlpExporterOptions();
        Assert.Equal(new Uri("http://localhost:4318/v1/metrics"), options.Endpoint);
        options.Protocol = OtlpExportProtocol.HttpProtobuf;
        Assert.Equal(new Uri("http://localhost:4318/v1/metrics"), options.Endpoint);
        options.Protocol = OtlpExportProtocol.Grpc;
        Assert.Equal(new Uri("http://localhost:4317"), options.Endpoint);
    }

    private static HistogramDataPoint AssertBinaryHistogram(
        ExportMetricsServiceRequest payload, ulong[] counts, ulong total, double sum)
    {
        var resource = Assert.Single(payload.ResourceMetrics);
        var serviceName = Assert.Single(resource.Resource.Attributes);
        Assert.Equal("service.name", serviceName.Key);
        Assert.Equal("orders", serviceName.Value.StringValue);

        var metric = Assert.Single(Assert.Single(resource.ScopeMetrics).Metrics);
        Assert.Equal("request_latency", metric.Name);
        Assert.Equal(AggregationTemporality.Cumulative, metric.Histogram.AggregationTemporality);
        var point = Assert.Single(metric.Histogram.DataPoints);
        Assert.Equal(counts, point.BucketCounts);
        Assert.Equal([1d, 2d], point.ExplicitBounds);
        Assert.Equal(total, point.Count);
        Assert.True(point.HasSum);
        Assert.Equal(sum, point.Sum);
        Assert.Equal(0.25, point.Min);
        Assert.Equal(total == 73 ? 3 : 4, point.Max);
        Assert.InRange(point.StartTimeUnixNano, 1UL, point.TimeUnixNano);
        var route = Assert.Single(point.Attributes);
        Assert.Equal("route", route.Key);
        Assert.Equal("/orders", route.Value.StringValue);
        return point;
    }

    private static JsonElement AssertHistogram(
        JsonElement payload, string[] counts, string total, double sum, double max)
    {
        var resourceMetrics = payload.GetProperty("resourceMetrics")[0];
        var resource = resourceMetrics.GetProperty("resource").GetProperty("attributes")[0];
        Assert.Equal("service.name", resource.GetProperty("key").GetString());
        Assert.Equal("orders", resource.GetProperty("value").GetProperty("stringValue").GetString());

        var metric = resourceMetrics.GetProperty("scopeMetrics")[0].GetProperty("metrics")[0];
        Assert.Equal("request_latency", metric.GetProperty("name").GetString());
        var histogram = metric.GetProperty("histogram");
        Assert.Equal(2, histogram.GetProperty("aggregationTemporality").GetInt32());

        var point = Assert.Single(histogram.GetProperty("dataPoints").EnumerateArray());
        Assert.Equal(counts, point.GetProperty("bucketCounts").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal([1d, 2d], point.GetProperty("explicitBounds").EnumerateArray().Select(item => item.GetDouble()));
        Assert.Equal(total, point.GetProperty("count").GetString());
        Assert.Equal(sum, point.GetProperty("sum").GetDouble());
        Assert.Equal(0.25, point.GetProperty("min").GetDouble());
        Assert.Equal(max, point.GetProperty("max").GetDouble());

        var route = Assert.Single(point.GetProperty("attributes").EnumerateArray());
        Assert.Equal("route", route.GetProperty("key").GetString());
        Assert.Equal("/orders", route.GetProperty("value").GetProperty("stringValue").GetString());
        var start = ulong.Parse(point.GetProperty("startTimeUnixNano").GetString()!, CultureInfo.InvariantCulture);
        var end = ulong.Parse(point.GetProperty("timeUnixNano").GetString()!, CultureInfo.InvariantCulture);
        Assert.InRange(start, 1UL, end);
        return point;
    }

    private sealed class CountingMetricModule(IMetric metric) : IModule, IMetricCollector, IMetric
    {
        public string Id => metric.Id;
        public string Name => metric.Name;
        public IReadOnlyDictionary<string, string> Tags => metric.Tags;
        public int ReadCount { get; private set; }

        public IEnumerable<IMetricCollector> GetCollectors() => [this];

        public Task<IMetric?> CollectAsync(CancellationToken ct = default) => Task.FromResult<IMetric?>(this);

        public object? GetValue()
        {
            ReadCount++;
            return metric.GetValue();
        }

        public ISummaryMetric CreateSummary(string id, string name, IEnumerable<double> quantiles,
            IReadOnlyDictionary<string, string>? tags = null, bool resetOnGet = false) =>
            throw new NotSupportedException();

        public IBucketHistogramMetric CreateBucketHistogram(string id, string name,
            IEnumerable<double> bucketUpperBounds, IReadOnlyDictionary<string, string>? tags = null) =>
            throw new NotSupportedException();
    }
}
