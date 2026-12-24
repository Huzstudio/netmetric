// <copyright file="OtlpExporterOptions.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.OpenTelemetryBridge.Configurations;

/// <summary>
/// Configures direct OTLP export of collected metric snapshots.
/// </summary>
public sealed class OtlpExporterOptions
{
    private static readonly Uri HttpEndpoint = new("http://localhost:4318/v1/metrics");
    private static readonly Uri GrpcEndpoint = new("http://localhost:4317");
    private Uri? _endpoint;

    /// <summary>
    /// Gets or sets the transport and encoding. The default is HTTP JSON.
    /// </summary>
    public OtlpExportProtocol Protocol { get; set; }

    /// <summary>
    /// Gets or sets the full metrics URL for HTTP or the collector origin for gRPC.
    /// Defaults to the standard localhost endpoint for the selected protocol.
    /// </summary>
    public Uri Endpoint
    {
        get => _endpoint ?? (Protocol == OtlpExportProtocol.Grpc ? GrpcEndpoint : HttpEndpoint);
        set => _endpoint = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Gets or sets the resource identifying the application that owns the metrics.
    /// </summary>
    public ResourceAttributes Resource { get; set; } = new("unknown_service");

    /// <summary>
    /// Gets or sets the series budget per export batch. Each emitted point consumes one slot.
    /// </summary>
    public int MaxSeriesPerBatch { get; set; } = 2000;

    /// <summary>
    /// Gets or sets the maximum number of distinct active series admitted by this exporter.
    /// </summary>
    public int MaxActiveSeries { get; set; } = 10000;

    /// <summary>
    /// Gets or sets how long a series retains its slot after its last admitted batch.
    /// </summary>
    public TimeSpan SeriesIdleTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Gets or sets the maximum encoded request message size, excluding transport framing.
    /// </summary>
    public int MaxPayloadBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Gets or sets the total number of transport attempts, including the initial attempt.
    /// Set to one to disable retries.
    /// </summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>
    /// Gets or sets the initial exponential backoff before jitter is applied.
    /// </summary>
    public TimeSpan RetryInitialDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Gets or sets the maximum backoff. A longer receiver-imposed delay ends the current export.
    /// </summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Gets or sets the total time budget for transport attempts and backoff.
    /// </summary>
    public TimeSpan ExportTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Gets or sets the number of batches that can wait behind an in-flight export.
    /// Zero keeps the direct, delivery-acknowledged export path.
    /// </summary>
    public int QueueCapacity { get; set; }

    /// <summary>
    /// Gets or sets how long a publisher can wait for queue admission.
    /// </summary>
    public TimeSpan QueueEnqueueTimeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Gets or sets the maximum graceful drain period when a queued exporter stops.
    /// </summary>
    public TimeSpan QueueShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);
}
