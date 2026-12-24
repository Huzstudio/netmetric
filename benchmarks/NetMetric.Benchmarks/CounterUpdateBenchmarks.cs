// <copyright file="CounterUpdateBenchmarks.cs" company="NetMetric">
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
public class CounterUpdateBenchmarks
{
    private Meter _meter = null!;
    private MeterListener _listener = null!;
    private Counter<long> _systemCounter = null!;
    private ICounterMetric _netMetricCounter = null!;

    [GlobalSetup]
    public void Setup()
    {
        _meter = new Meter("NetMetric.Benchmarks.Counter");
        _systemCounter = _meter.CreateCounter<long>("benchmark.counter");
        _netMetricCounter = new DefaultMetricFactory(Options.Create(new MetricOptions()))
            .Counter("benchmark.counter", "Benchmark Counter")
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
        _listener.SetMeasurementEventCallback<long>(IgnoreMeasurement);
        _listener.Start();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _listener.Dispose();
        _meter.Dispose();
    }

    [Benchmark(Baseline = true)]
    public void SystemDiagnosticsMetrics() => _systemCounter.Add(1);

    [Benchmark]
    public void NetMetric() => _netMetricCounter.Increment();

    private static void IgnoreMeasurement(
        Instrument instrument,
        long measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
    {
        _ = instrument;
        _ = measurement;
        _ = tags;
        _ = state;
    }
}
