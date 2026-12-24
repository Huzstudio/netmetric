// <copyright file="PushDeliveryOptions.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Abstractions;

/// <summary>
/// Configures the shared sender for non-OTLP push exporters using the collection pipeline.
/// </summary>
public sealed record PushDeliveryOptions
{
    /// <summary>Maximum number of waiting batches per destination, excluding the active send.</summary>
    public int QueueCapacity { get; set; } = 16;

    /// <summary>Maximum number of source samples in a batch admitted to a shared queue.</summary>
    public int MaxSamplesPerBatch { get; set; } = 10_000;

    /// <summary>Total time available for a batch's send attempts and retry delays.</summary>
    public TimeSpan ExportTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Maximum number of attempts, including the first, for exporters without request-level retry.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Initial delay before a retry.</summary>
    public TimeSpan RetryInitialDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Upper bound on the delay between retries.</summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Maximum time to drain accepted batches during shutdown.</summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);
}
