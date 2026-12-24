// <copyright file="OtlpBudgetTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NetMetric.Abstractions;
using NetMetric.Metrics.Gauge;
using NetMetric.Metrics.MultiGauge;
using NetMetric.OpenTelemetryBridge.Configurations;
using NetMetric.OpenTelemetryBridge.DependencyInjection;
using NetMetric.OpenTelemetryBridge.Internal;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class OtlpBudgetTests
{
    [Fact]
    public async Task SeriesBudgetIncludesEachMultiSamplePointAndRejectsBeforeSending()
    {
        var multi = new MultiGaugeMetric("queues", "queues", resetOnGet: false);
        multi.AddSibling("orders", "queue_depth", 5);
        multi.AddSibling("billing", "queue_depth", 2);
        var allowed = new RecordingHandler();
        using (var exporter = CreateExporter(allowed, new OtlpExporterOptions { MaxSeriesPerBatch = 2 }))
            await exporter.ExportAsync([multi]);

        Assert.Single(allowed.Bodies);

        var rejected = new RecordingHandler();
        using var limited = CreateExporter(rejected, new OtlpExporterOptions { MaxSeriesPerBatch = 1 });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => limited.ExportAsync([multi]));
        Assert.Contains("series limit of 1", error.Message);
        Assert.Empty(rejected.Bodies);
    }

    [Theory]
    [InlineData(OtlpExportProtocol.HttpJson)]
    [InlineData(OtlpExportProtocol.HttpProtobuf)]
    public async Task PayloadBudgetUsesEncodedBytesAndAllowsAnExactFit(OtlpExportProtocol protocol)
    {
        var metric = CreateMetric();
        var baseline = new RecordingHandler();
        using (var exporter = CreateExporter(baseline, new OtlpExporterOptions { Protocol = protocol }))
            await exporter.ExportAsync([metric]);

        var size = Assert.Single(baseline.Bodies).Length;
        var exact = new RecordingHandler();
        using (var exporter = CreateExporter(exact, new OtlpExporterOptions { Protocol = protocol, MaxPayloadBytes = size }))
            await exporter.ExportAsync([metric]);

        Assert.Equal(size, Assert.Single(exact.Bodies).Length);

        var rejected = new RecordingHandler();
        using var limited = CreateExporter(rejected, new OtlpExporterOptions { Protocol = protocol, MaxPayloadBytes = size - 1 });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => limited.ExportAsync([metric]));
        Assert.Contains("payload limit", error.Message);
        Assert.Empty(rejected.Bodies);
    }

    [Fact]
    public async Task GrpcPayloadIsCheckedBeforeCreatingACall()
    {
        var handler = new RecordingHandler();
        using var exporter = CreateExporter(handler, new OtlpExporterOptions
        {
            Protocol = OtlpExportProtocol.Grpc,
            MaxPayloadBytes = 1
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => exporter.ExportAsync([CreateMetric()]));
        Assert.Contains("payload limit", error.Message);
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task ActiveSeriesBudgetReusesExistingSlotsAndExpiresIdleSeriesAcrossBatches()
    {
        var time = new ManualTimeProvider();
        var handler = new RecordingHandler();
        using var exporter = new OtlpMetricExporter(new HttpClient(handler), new OtlpExporterOptions
        {
            MaxActiveSeries = 1,
            SeriesIdleTimeout = TimeSpan.FromMinutes(1)
        }, time);

        await exporter.ExportAsync([CreateSeries("orders")]);
        time.Advance(TimeSpan.FromSeconds(30));
        await exporter.ExportAsync([CreateSeries("orders", reverseTags: true)]);
        time.Advance(TimeSpan.FromSeconds(30));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => exporter.ExportAsync([CreateSeries("billing")]));
        Assert.Contains("active series limit", error.Message);
        Assert.Equal(2, handler.Bodies.Count);

        time.Advance(TimeSpan.FromSeconds(30));
        await exporter.ExportAsync([CreateSeries("billing")]);
        Assert.Equal(3, handler.Bodies.Count);
    }

    [Fact]
    public async Task RejectedActiveSeriesBatchDoesNotRefreshAnExistingSlot()
    {
        var time = new ManualTimeProvider();
        var handler = new RecordingHandler();
        using var exporter = new OtlpMetricExporter(new HttpClient(handler), new OtlpExporterOptions
        {
            MaxActiveSeries = 1,
            SeriesIdleTimeout = TimeSpan.FromMinutes(1)
        }, time);

        await exporter.ExportAsync([CreateSeries("orders")]);
        time.Advance(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => exporter.ExportAsync([CreateSeries("orders"), CreateSeries("billing")]));

        time.Advance(TimeSpan.FromSeconds(30));
        await exporter.ExportAsync([CreateSeries("billing")]);
        Assert.Equal(2, handler.Bodies.Count);
    }

    [Fact]
    public async Task OversizedPayloadDoesNotReserveAnActiveSeriesSlot()
    {
        var handler = new RecordingHandler();
        using var exporter = new OtlpMetricExporter(new HttpClient(handler), new OtlpExporterOptions
        {
            MaxActiveSeries = 1,
            MaxPayloadBytes = 700
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => exporter.ExportAsync([CreateSeries(new string('x', 1000))]));
        await exporter.ExportAsync([CreateSeries("orders")]);

        Assert.Single(handler.Bodies);
    }

    private static IMetric CreateSeries(string queue, bool reverseTags = false)
    {
        var tags = reverseTags
            ? new Dictionary<string, string> { ["queue"] = queue, ["region"] = "local" }
            : new Dictionary<string, string> { ["region"] = "local", ["queue"] = queue };
        var gauge = new GaugeMetric("queue_depth", "queue_depth", tags);
        gauge.SetValue(7);
        return gauge;
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan amount) => _timestamp += amount.Ticks;
    }

    [Fact]
    public void RejectsNonPositiveBudgetsOnRegistration()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricOtlpExporter(options => options.MaxSeriesPerBatch = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricOtlpExporter(options => options.MaxPayloadBytes = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricOtlpExporter(options => options.MaxActiveSeries = 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => services.AddNetMetricOtlpExporter(options => options.SeriesIdleTimeout = TimeSpan.Zero));
    }

    private static OtlpMetricExporter CreateExporter(RecordingHandler handler, OtlpExporterOptions options) =>
        new(new HttpClient(handler), options);

    private static IMetric CreateMetric()
    {
        var gauge = new GaugeMetric("queue_depth", "queue_depth",
            new Dictionary<string, string> { ["queue"] = "siparişler-日本語" });
        gauge.SetValue(7);
        return gauge;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<byte[]> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
