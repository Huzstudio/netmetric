// <copyright file="HistogramObserveBenchmarks.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.Metrics;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Metrics.Factories;

namespace NetMetric.Benchmarks;

[MemoryDiagnoser]
public class HistogramObserveBenchmarks
{
    private static readonly double[] BucketBounds = [1, 5, 10, 50, 100];

    private Meter _meter = null!;
    private MeterListener _listener = null!;
    private Histogram<double> _systemHistogram = null!;
    private IBucketHistogramMetric _netMetricHistogram = null!;

    [GlobalSetup]
    public void Setup()
    {
        _meter = new Meter("NetMetric.Benchmarks.Histogram");
        _systemHistogram = _meter.CreateHistogram<double>("benchmark.histogram");
        _netMetricHistogram = new DefaultMetricFactory(Options.Create(new MetricOptions()))
            .Histogram("benchmark.histogram", "Benchmark Histogram")
            .WithBounds(BucketBounds)
            .Build();

        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter, _meter))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        _listener.SetMeasurementEventCallback<double>(IgnoreMeasurement);
        _listener.Start();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _listener.Dispose();
        _meter.Dispose();
    }

    [Benchmark(Baseline = true)]
    public void SystemDiagnosticsMetrics() => _systemHistogram.Record(42);

    [Benchmark]
    public void NetMetric() => _netMetricHistogram.Observe(42);

    private static void IgnoreMeasurement(
        Instrument instrument,
        double measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
    {
        _ = instrument;
        _ = measurement;
        _ = tags;
        _ = state;
    }
}
