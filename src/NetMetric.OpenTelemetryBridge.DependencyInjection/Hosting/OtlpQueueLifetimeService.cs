// <copyright file="OtlpQueueLifetimeService.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.Hosting;
using NetMetric.OpenTelemetryBridge.Internal;

namespace NetMetric.OpenTelemetryBridge.DependencyInjection.Hosting;

/// <summary>
/// Drains the OTLP sender before the host disposes its transport.
/// </summary>
internal sealed class OtlpQueueLifetimeService(OtlpMetricExporter exporter) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => exporter.StopQueueAsync(cancellationToken);
}
