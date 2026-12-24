// <copyright file="MetricExportDeadline.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Abstractions;

/// <summary>
/// Applies a send deadline while keeping one outstanding operation per sender.
/// </summary>
internal static class MetricExportDeadline
{
    public static async Task<bool> ExecuteAsync(
        Func<CancellationToken, Task> send, TimeSpan duration, Action onTimeout, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(duration);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        // Some exporters do work synchronously before returning their task.
        var operation = Task.Run(() => send(budget.Token), budget.Token);
        try
        {
            await operation.WaitAsync(budget.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _ = ObserveAsync(operation);
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            onTimeout();
            // Keep this sender occupied if the transport ignores cancellation.
            await ObserveAsync(operation).WaitAsync(ct).ConfigureAwait(false);
            return false;
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The deadline or shutdown already accounted for this send.
        }
    }
}
