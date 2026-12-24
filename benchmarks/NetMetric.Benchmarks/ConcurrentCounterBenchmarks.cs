// <copyright file="ConcurrentCounterBenchmarks.cs" company="NetMetric">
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
public class ConcurrentCounterBenchmarks
{
    private const int OperationsPerInvoke = 16_384;

    private Meter _meter = null!;
    private MeterListener _listener = null!;
    private Counter<long> _systemCounter = null!;
    private ICounterMetric _netMetricCounter = null!;
    private ParallelOptions _parallelOptions = null!;

    [Params(1, 8, 32)]
    public int WriterCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = WriterCount };
        _meter = new Meter("NetMetric.Benchmarks.ConcurrentCounter");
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

    [Benchmark(Baseline = true, OperationsPerInvoke = OperationsPerInvoke)]
    public void SystemDiagnosticsMetricsBatch()
        => Parallel.For(0, OperationsPerInvoke, _parallelOptions, _ => _systemCounter.Add(1));

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public void NetMetricBatch()
        => Parallel.For(0, OperationsPerInvoke, _parallelOptions, _ => _netMetricCounter.Increment());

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
