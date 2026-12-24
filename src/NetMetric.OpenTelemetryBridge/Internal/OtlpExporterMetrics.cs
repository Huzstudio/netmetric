// <copyright file="OtlpExporterMetrics.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.OpenTelemetryBridge.Internal;

/// <summary>
/// Publishes delivery diagnostics independently of the exporter being measured.
/// </summary>
internal sealed class OtlpExporterMetrics : IDisposable
{
    internal const string MeterName = "NetMetric.Otlp";
    private readonly Meter _meter = new(MeterName);
    private readonly TimeProvider _timeProvider;
    private readonly string _protocol;
    private readonly Histogram<double> _deliveryDuration;
    private readonly Counter<long> _droppedBatches;
    private readonly Counter<long> _retries;

    public OtlpExporterMetrics(OtlpExportProtocol protocol, TimeProvider timeProvider, Func<int> queueDepth)
    {
        _timeProvider = timeProvider;
        _protocol = protocol switch
        {
            OtlpExportProtocol.HttpJson => "http_json",
            OtlpExportProtocol.HttpProtobuf => "http_protobuf",
            OtlpExportProtocol.Grpc => "grpc",
            _ => "unknown"
        };

        _meter.CreateObservableGauge("netmetric.otlp.queue.depth", () => new Measurement<int>(
            queueDepth(), new KeyValuePair<string, object?>("otlp.protocol", _protocol)),
            "{batch}", "Accepted batches waiting to be sent.");
        _deliveryDuration = _meter.CreateHistogram<double>("netmetric.otlp.delivery.duration", "s",
            "Time from queue admission or direct send to successful delivery.");
        _droppedBatches = _meter.CreateCounter<long>("netmetric.otlp.batches.dropped", "{batch}",
            "Batches not fully delivered.");
        _retries = _meter.CreateCounter<long>("netmetric.otlp.retries", "{attempt}",
            "Transport attempts started after the initial attempt.");
    }

    public long GetTimestamp() => _timeProvider.GetTimestamp();

    public void Delivered(long start) =>
        _deliveryDuration.Record(_timeProvider.GetElapsedTime(start).TotalSeconds,
            new KeyValuePair<string, object?>("otlp.protocol", _protocol));

    public void Dropped(string reason, long count = 1) =>
        _droppedBatches.Add(count,
            new KeyValuePair<string, object?>("otlp.protocol", _protocol),
            new KeyValuePair<string, object?>("reason", reason));

    public void RetryStarted() =>
        _retries.Add(1, new KeyValuePair<string, object?>("otlp.protocol", _protocol));

    public void Dispose() => _meter.Dispose();
}
