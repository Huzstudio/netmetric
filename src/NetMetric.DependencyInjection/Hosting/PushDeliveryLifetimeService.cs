// <copyright file="PushDeliveryLifetimeService.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.Hosting;

namespace NetMetric.DependencyInjection.Hosting;

/// <summary>
/// Closes shared push queue admission and drains accepted batches when the host stops.
/// </summary>
internal sealed class PushDeliveryLifetimeService(MetricManager manager) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => manager.StopPushDeliveryAsync(cancellationToken);
}
