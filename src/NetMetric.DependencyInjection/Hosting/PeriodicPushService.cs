// <copyright file="PeriodicPushService.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NetMetric.DependencyInjection.Hosting;

/// <summary>
/// Runs NetMetric's configured push pipeline at an opt-in interval.
/// </summary>
internal sealed partial class PeriodicPushService(
    MetricManager manager,
    TimeSpan interval,
    TimeProvider timeProvider,
    ILogger<PeriodicPushService> logger) : BackgroundService
{
    /// <inheritdoc/>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "The opt-in AddNetMetricPeriodicPush registration declares the same trimming requirement.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    var result = await manager.CollectAndExportAllAsync(stoppingToken).ConfigureAwait(false);
                    if (!result.IsSuccess && !stoppingToken.IsCancellationRequested)
                        LogPushFailure(result.Error);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogPushException(ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stopped while waiting for the next interval.
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "Periodic NetMetric push failed: {Error}")]
    private partial void LogPushFailure(string? error);

    [LoggerMessage(2, LogLevel.Warning, "Periodic NetMetric push failed with an exception.")]
    private partial void LogPushException(Exception exception);
}
