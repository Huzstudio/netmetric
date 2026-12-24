// <copyright file="SeriesPolicyTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.DependencyInjection;
using NetMetric.Metrics.Factories;
using NetMetric.Metrics.Gauge;
using NetMetric.Metrics.MultiGauge;
using NetMetric.Registry;
using Xunit;

namespace NetMetric.Tests.Metrics;

public sealed class SeriesPolicyTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch.AddHours(1);

    [Fact]
    public void EmptyAllowListRemovesParentAndNestedApplicationTagsWithoutMutatingTheSnapshot()
    {
        var policy = new MetricSeriesPolicy(new MetricOptions { TagAllowList = [] });
        var child = new MultiSampleItem("child", "Child", Tags("password", "child-secret"), new GaugeValue(1));
        var item = new MultiSampleItem("parent", "Parent", Tags("password", "parent-secret"), new MultiSampleValue([child]));
        var original = MetricSnapshot.Capture(new Sample("nested", new MultiSampleValue([item]), Tags("token", "root-secret")), Start);

        var filtered = Assert.Single(policy.Apply([original], Start, default), metric => metric.Name == "nested");
        var filteredItem = Assert.Single(Assert.IsType<MultiSampleValue>(filtered.GetValue()).Items);
        var filteredChild = Assert.Single(Assert.IsType<MultiSampleValue>(filteredItem.Value).Items);

        Assert.Empty(filtered.Tags);
        Assert.Empty(filteredItem.Tags);
        Assert.Empty(filteredChild.Tags);
        Assert.Equal("root-secret", original.Tags["token"]);
        Assert.Equal("child-secret", child.Tags["password"]);
        Assert.Equal(Start, Assert.IsType<MetricSnapshot>(filtered).TimestampUtc);
    }

    [Fact]
    public void MasksBothOriginalAndBuilderShortenedKeys()
    {
        var options = new MetricOptions { SensitiveTagKeys = ["api_token"], MaxTagKeyLength = 5 };
        var factory = new DefaultMetricFactory(Options.Create(options));
        var built = factory.Gauge("from_builder", "from_builder").WithTag("api_token", "builder-secret").Build();
        var external = new GaugeMetric("external", "external", Tags("api_token", "external-secret"));
        var policy = new MetricSeriesPolicy(options);

        var batch = Apply(policy, Start, built, external);

        Assert.Equal("[REDACTED]", Assert.Single(batch, metric => metric.Name == "from_builder").Tags["api_t"]);
        Assert.Equal("[REDACTED]", Assert.Single(batch, metric => metric.Name == "external").Tags["api_token"]);
        Assert.Equal("builder-secret", built.Tags["api_t"]);
        Assert.Equal("external-secret", external.Tags["api_token"]);
    }

    [Fact]
    public void DropsAllCollidingPointsAndAdmitsAnUnrelatedPointWithinTheBudget()
    {
        var policy = new MetricSeriesPolicy(new MetricOptions
        {
            TagAllowList = ["token", "route"],
            SensitiveTagKeys = ["token"],
            MaxActiveSeries = 1
        });
        var metric = new MultiGaugeMetric("work", "work", Tags("route", "parent"));
        metric.AddSibling("shared", "Work", 1, Tags("token", "first"));
        metric.AddSibling("shared", "Work", 2, Tags("token", "second"));
        metric.AddSibling("shared", "Work", 3, Tags("route", "other"));

        var batch = Apply(policy, Start, metric);

        var root = Assert.Single(batch, sample => sample.Name == "work");
        var survivor = Assert.Single(Assert.IsType<MultiSampleValue>(root.GetValue()).Items);
        Assert.Equal("other", survivor.Tags["route"]);
        Assert.Equal(3, Assert.IsType<GaugeValue>(survivor.Value).Value);
        Assert.Equal(2, Drops(batch, "collision"));
        Assert.Equal(0, Drops(batch, "budget"));
        Assert.Equal(1, Active(batch));
    }

    [Fact]
    public void DropsOverlappingScalarSeriesWhenAllowListRemovesTheirOnlyDistinction()
    {
        var policy = new MetricSeriesPolicy(new MetricOptions { TagAllowList = [] });
        var first = new GaugeMetric("first", "work", Tags("tenant", "first"));
        var second = new GaugeMetric("second", "work", Tags("tenant", "second"));

        var batch = Apply(policy, Start, first, second);

        Assert.DoesNotContain(batch, metric => metric.Name == "work");
        Assert.Equal(2, Drops(batch, "collision"));
    }

    [Fact]
    public void RetainsActiveSeriesAndReclaimsIdleSlotsAtTheExactBoundary()
    {
        var policy = new MetricSeriesPolicy(new MetricOptions
        {
            MaxActiveSeries = 2,
            SeriesIdleTimeout = TimeSpan.FromSeconds(10)
        });
        var first = Gauge("a");
        var second = Gauge("b");
        var newcomer = Gauge("c");

        var initial = Apply(policy, Start, first, second);
        Assert.Equal(["a", "b"], Routes(initial));
        Assert.Equal(2, Active(initial));

        var nearExpiry = Apply(policy, Start.AddSeconds(9), newcomer, first);
        Assert.Equal(["a"], Routes(nearExpiry));
        Assert.Equal(1, Drops(nearExpiry, "budget"));
        Assert.Equal(2, Active(nearExpiry));

        var clockRollback = Apply(policy, Start.AddSeconds(4), newcomer);
        Assert.Empty(Routes(clockRollback));
        Assert.Equal(2, Drops(clockRollback, "budget"));

        var atExpiry = Apply(policy, Start.AddSeconds(10), newcomer);
        Assert.Equal(["c"], Routes(atExpiry));
        Assert.Equal(2, Active(atExpiry));
        Assert.Equal(2, Drops(atExpiry, "budget"));

        var empty = Apply(policy, Start.AddSeconds(20));
        Assert.Equal(0, Active(empty));
        Assert.Equal(2, Drops(empty, "budget"));
    }

    [Fact]
    public void DroppingAnEntireMultiSampleDoesNotEmitAnEmptyMetric()
    {
        var policy = new MetricSeriesPolicy(new MetricOptions { MaxActiveSeries = 1, EnableSelfMetrics = false });
        Assert.Single(Apply(policy, Start, Gauge("known")));
        var metric = new MultiGaugeMetric("work", "work");
        metric.AddSibling("a", "Work", 1);
        metric.AddSibling("b", "Work", 2);

        var batch = Apply(policy, Start, metric);

        Assert.Empty(batch);
    }

    [Fact]
    public void CancellationDoesNotCommitNewSeriesOrIncrementDropCounters()
    {
        var policy = new MetricSeriesPolicy(new MetricOptions { MaxActiveSeries = 1 });
        using var cancellation = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() => policy.Apply(CancelWhileEnumerating(), Start, cancellation.Token));
        var batch = Apply(policy, Start, Gauge("next"));

        Assert.Equal(["next"], Routes(batch));
        Assert.Equal(0, Drops(batch, "budget"));

        IEnumerable<MetricSnapshot> CancelWhileEnumerating()
        {
            yield return MetricSnapshot.Capture(Gauge("cancelled"), Start);
            cancellation.Cancel();
        }
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(-1, 5)]
    [InlineData(10, 0)]
    public void RejectsInvalidSeriesConfiguration(int maximum, int seconds)
    {
        using var services = new ServiceCollection().AddNetMetricCore(options =>
        {
            options.MaxActiveSeries = maximum;
            options.SeriesIdleTimeout = TimeSpan.FromSeconds(seconds);
        }).BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IOptions<MetricOptions>>().Value);
    }

    private static IReadOnlyList<IMetric> Apply(MetricSeriesPolicy policy, DateTime time, params IMetric[] metrics) =>
        policy.Apply(metrics.Select(metric => MetricSnapshot.Capture(metric, time)), time, default);

    private static GaugeMetric Gauge(string route) => new("queue_depth", "queue_depth", Tags("route", route));

    private static Dictionary<string, string> Tags(string key, string value) => new() { [key] = value };

    private static string[] Routes(IEnumerable<IMetric> batch) =>
        batch.Where(metric => metric.Name == "queue_depth").Select(metric => metric.Tags["route"]).Order().ToArray();

    private static long Drops(IEnumerable<IMetric> batch, string reason) =>
        Assert.IsType<CounterValue>(Assert.Single(batch, metric =>
            metric.Name == "netmetric_series_dropped" && metric.Tags["reason"] == reason).GetValue()).Value;

    private static double Active(IEnumerable<IMetric> batch) =>
        Assert.IsType<GaugeValue>(Assert.Single(batch, metric => metric.Name == "netmetric_series_active").GetValue()).Value;

    private sealed class Sample(string name, MetricValue value, IReadOnlyDictionary<string, string> tags)
        : MetricBase(name, name, InstrumentKind.MultiSample, tags)
    {
        public override object GetValue() => value;
    }
}
