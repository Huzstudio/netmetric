// <copyright file="PushDeliveryServiceCollectionExtensions.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.DependencyInjection;
using NetMetric.DependencyInjection.Hosting;

namespace NetMetric.DependencyInjection;

/// <summary>
/// Enables bounded delivery for the shared non-OTLP push pipeline.
/// </summary>
public static class PushDeliveryServiceCollectionExtensions
{
    /// <summary>
    /// Configures the shared push queues and registers their host lifetime.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional delivery limits.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddNetMetricPushDelivery(
        this IServiceCollection services, Action<PushDeliveryOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new PushDeliveryOptions();
        configure?.Invoke(options);
        PushDeliveryDispatcher.Validate(options);

        services.AddNetMetricCore(metrics => metrics.PushDelivery = options);
        services.AddHostedService<PushDeliveryLifetimeService>();
        return services;
    }
}
