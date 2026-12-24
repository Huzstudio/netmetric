// <copyright file="OpenTelemetryBridgeTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using NetMetric.Abstractions;
using NetMetric.Metrics.Counter;
using NetMetric.OpenTelemetryBridge.DependencyInjection;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class OpenTelemetryBridgeTests
{
    [Fact]
    public async Task CounterPublishesLatestCumulativeValueAfterEachExport()
    {
        var name = $"netmetric.regression.{Guid.NewGuid():N}";
        var measurements = new List<long>();

        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Name == name)
                owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => measurements.Add(value));
        listener.Start();

        var services = new ServiceCollection();
        services.AddNetMetricOpenTelemetryBridge();
        using var provider = services.BuildServiceProvider();
        var exporter = provider.GetRequiredService<IMetricExporter>();

        var counter = new CounterMetric(name, name);
        counter.Increment(5);
        await exporter.ExportAsync([counter]);
        listener.RecordObservableInstruments();

        counter.Increment(2);
        await exporter.ExportAsync([counter]);
        listener.RecordObservableInstruments();

        await exporter.ExportAsync([counter]);
        listener.RecordObservableInstruments();

        var reset = new CounterMetric(name, name);
        reset.Increment(1);
        await exporter.ExportAsync([reset]);
        listener.RecordObservableInstruments();

        Assert.Equal([5L, 7L, 7L, 1L], measurements);
    }
}
