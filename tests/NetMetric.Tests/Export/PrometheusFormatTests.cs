// <copyright file="PrometheusFormatTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Globalization;
using NetMetric.Abstractions;
using NetMetric.Export.Prometheus.Formatting;
using NetMetric.Export.Prometheus.Options;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class PrometheusFormatTests
{
    [Fact]
    public async Task PromtoolAcceptsMixedFamiliesAndCanonicalFloatingPointValues()
    {
        var metrics = new IMetric[]
        {
            new Sample("Cache-Hit", new CounterValue(7), description: "Hits\nvia \\cache"),
            new Sample("Math.Value", new GaugeValue(double.NaN), new Dictionary<string, string> { ["probe:id"] = "unknown" }),
            new Sample("time_seconds", Histogram(1), new Dictionary<string, string> { ["le"] = "custom" }),
            new Sample("Math.Value", new GaugeValue(double.PositiveInfinity), new Dictionary<string, string> { ["probe:id"] = "upper" }),
            new Sample("Math.Value", new GaugeValue(double.NegativeInfinity), new Dictionary<string, string> { ["probe:id"] = "lower" }),
            new Sample("snapshot", new MultiSampleValue([
                new MultiSampleItem("size", "Size", new Dictionary<string, string> { ["le"] = "note" }, new GaugeValue(9)),
                new MultiSampleItem("count", "Count", new Dictionary<string, string>(), new CounterValue(3)),
                new MultiSampleItem("latency", "Latency", new Dictionary<string, string>(), Histogram(1)),
                new MultiSampleItem("quantiles", "Quantiles", new Dictionary<string, string>(),
                    new SummaryValue(1, 1, 1, new Dictionary<double, double> { [0.501] = 1, [0.504] = 1 }))
            ])),
            new Sample("café", new GaugeValue(3)),
            new Sample("size_total", new GaugeValue(4))
        };
        var output = await FormatAsync(metrics, new PrometheusExporterOptions
        {
            AsciiOnlyMetricNames = false,
            LabelMaxLength = 8
        });

        await PromtoolCheck.ValidateWhenConfiguredAsync(output);
        Assert.Contains("# HELP cache_hit_total Hits\\nvia \\\\cache\n# TYPE cache_hit_total counter\n", output);
        Assert.Contains("math_value{probe_id=\"unknown\"} NaN\nmath_value{probe_id=\"upper\"} +Inf\nmath_value{probe_id=\"lower\"} -Inf\n", output);
        Assert.Contains("time_seconds_bucket{le=\"+Inf\",netmetric_le=\"custom\"} 1\n", output);
        Assert.Contains("# TYPE snapshot_items gauge\n", output);
        Assert.Contains("# TYPE snapshot_total counter\n", output);
        Assert.Contains("# TYPE snapshot_buckets histogram\n", output);
        Assert.Contains("# TYPE snapshot_quantiles summary\n", output);
        Assert.Contains("quantile=\"0.501\"} 1\n", output);
        Assert.Contains("quantile=\"0.504\"} 1\n", output);
        Assert.Contains("\ncaf_ue9_ 3\n", output);
        Assert.Contains("\nsize_total_value 4\n", output);
    }

    [Fact]
    public async Task HistogramBoundsAreNotTruncatedWithUserLabelValues()
    {
        var metric = new Sample("latency_seconds", Histogram(0.001234));
        var text = await FormatAsync([metric], new PrometheusExporterOptions { LabelMaxLength = 1 });

        await PromtoolCheck.ValidateWhenConfiguredAsync(text);
        Assert.Contains("latency_seconds_bucket{le=\"0.001234\"} 1\n", text);
        Assert.Contains("latency_seconds_bucket{le=\"+Inf\"} 1\n", text);
    }

    [Fact]
    public async Task NormalizedMetricNameCollisionIsRejectedBeforeEmittingOutput()
    {
        await AssertRejectedAsync([
            new Sample("work.queue", new GaugeValue(1)),
            new Sample("work-queue", new GaugeValue(2), new Dictionary<string, string> { ["site"] = "a" })
        ], "work_queue");
    }

    [Fact]
    public async Task HistogramSuffixCannotBeReusedByAnotherFamily()
    {
        await AssertRejectedAsync([
            new Sample("latency_seconds", Histogram(1)),
            new Sample("latency_seconds_count", new GaugeValue(2))
        ], "latency_seconds_count");
    }

    [Fact]
    public async Task LabelNamesCannotCollapseAfterNormalization()
    {
        await AssertRejectedAsync([
            new Sample("load_value", new GaugeValue(1), new Dictionary<string, string>
            {
                ["host:name"] = "first",
                ["host-name"] = "second"
            })
        ], "host_name");
    }

    [Fact]
    public async Task DefaultNamesPreserveAsciiCaseAndMultiSampleLabelPrecedence()
    {
        var metric = new Sample("Build.Time", new MultiSampleValue([
            new MultiSampleItem("compile", "Compile", new Dictionary<string, string> { ["name"] = "custom" }, new GaugeValue(1))
        ]), new Dictionary<string, string> { ["id"] = "parent", ["Zone"] = "local" });

        var output = await FormatAsync([metric]);

        await PromtoolCheck.ValidateWhenConfiguredAsync(output);
        Assert.Contains("Build_Time{Zone=\"local\",id=\"compile\",name=\"custom\"} 1\n", output);
    }

    [Fact]
    public async Task AUserLabelCannotShadowTheRemappedReservedLabel()
    {
        await AssertRejectedAsync([
            new Sample("load_value", new GaugeValue(1), new Dictionary<string, string>
            {
                ["quantile"] = "0.9",
                ["netmetric_quantile"] = "other"
            })
        ], "netmetric_quantile");
    }

    [Fact]
    public async Task EmptyLabelsAndTruncatedLabelsCannotProduceDuplicateSeries()
    {
        await AssertRejectedAsync([
            new Sample("duplicate_value", new GaugeValue(1), new Dictionary<string, string> { ["empty"] = "" }),
            new Sample("duplicate_value", new GaugeValue(2))
        ], "duplicate");

        await AssertRejectedAsync([
            new Sample("duplicate_value", new GaugeValue(1), new Dictionary<string, string> { ["route"] = "/foo" }),
            new Sample("duplicate_value", new GaugeValue(2), new Dictionary<string, string> { ["route"] = "/bar" })
        ], "duplicate", new PrometheusExporterOptions { LabelMaxLength = 1 });
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task RejectsNonFiniteHistogramBounds(double bound)
    {
        await AssertRejectedAsync([new Sample("latency_seconds", Histogram(bound))], "bounds");
    }

    [Fact]
    public async Task RejectsInconsistentHistogramCounts()
    {
        var value = Histogram(1) with { Count = 3 };
        await AssertRejectedAsync([new Sample("latency_seconds", value)], "buckets do not match");
    }

    private static BucketHistogramValue Histogram(double bound) =>
        new(1, 1, 1, [bound], [1, 0], 1);

    private static async Task<string> FormatAsync(IMetric[] metrics, PrometheusExporterOptions? options = null)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        await new PrometheusFormatter(writer, options).WriteAsync(metrics);
        return writer.ToString();
    }

    private static async Task AssertRejectedAsync(IMetric[] metrics, string message, PrometheusExporterOptions? options = null)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new PrometheusFormatter(writer, options).WriteAsync(metrics));
        Assert.Contains(message, ex.Message);
        Assert.Empty(writer.ToString());
    }

    private sealed class Sample(
        string name, MetricValue value, IReadOnlyDictionary<string, string>? tags = null, string? description = null)
        : MetricBase(name, name, InstrumentKind.Gauge, tags, description: description)
    {
        public override object GetValue() => value;
    }
}
