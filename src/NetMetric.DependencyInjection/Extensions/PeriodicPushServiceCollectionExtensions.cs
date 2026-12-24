// <copyright file="PeriodicPushServiceCollectionExtensions.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetMetric.DependencyInjection.Hosting;

namespace NetMetric.DependencyInjection;

/// <summary>
/// Adds scheduled push to a host using the existing NetMetric collection pipeline.
/// </summary>
public static class PeriodicPushServiceCollectionExtensions
{
    /// <summary>
    /// Schedules a NetMetric collection and export at the configured interval.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="interval">The interval between ticks. The first push waits for the initial tick.</param>
    /// <returns>The same service collection.</returns>
    /// <remarks>
    /// Register a push exporter separately. A slow push never overlaps another scheduled push.
    /// Repeated registrations retain the first interval.
    /// </remarks>
    [RequiresUnreferencedCode("Configured NetMetric exporters or module adapters may use reflection.")]
    public static IServiceCollection AddNetMetricPeriodicPush(this IServiceCollection services, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (interval.TotalMilliseconds < 1 || interval.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(interval), "The interval must fit the supported timer range.");

        services.AddNetMetricCore();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PeriodicPushService>(provider =>
            new PeriodicPushService(
                provider.GetRequiredService<MetricManager>(),
                interval,
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                provider.GetService<ILogger<PeriodicPushService>>() ?? NullLogger<PeriodicPushService>.Instance)));
        return services;
    }
}
