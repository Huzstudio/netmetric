// <copyright file="OtlpRetryPolicy.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;

namespace NetMetric.OpenTelemetryBridge.Internal;

/// <summary>
/// Bounds retries and backoff for a single OTLP request.
/// </summary>
internal sealed class OtlpRetryPolicy(OtlpExporterOptions options, TimeProvider timeProvider, OtlpExporterMetrics metrics)
{
    private static readonly TimeSpan MaximumTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private readonly int _maxAttempts = options.MaxAttempts;
    private readonly TimeSpan _initialDelay = options.RetryInitialDelay;
    private readonly TimeSpan _maxDelay = options.RetryMaxDelay;
    private readonly TimeSpan _timeout = options.ExportTimeout;

    public static void Validate(OtlpExporterOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxAttempts);
        if (options.RetryInitialDelay < TimeSpan.Zero || options.RetryInitialDelay > options.RetryMaxDelay)
            throw new ArgumentOutOfRangeException(nameof(options.RetryInitialDelay));

        if (options.RetryMaxDelay > MaximumTimerDelay)
            throw new ArgumentOutOfRangeException(nameof(options.RetryMaxDelay));

        if (options.ExportTimeout <= TimeSpan.Zero || options.ExportTimeout > MaximumTimerDelay)
            throw new ArgumentOutOfRangeException(nameof(options.ExportTimeout));
    }

    public async Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> send, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(_timeout, timeProvider);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                budget.Token.ThrowIfCancellationRequested();
                if (attempt > 1)
                    metrics.RetryStarted();

                try
                {
                    return await send(budget.Token).ConfigureAwait(false);
                }
                catch (OtlpRetryableException ex) when (attempt < _maxAttempts)
                {
                    if (ex.MinimumDelay > _maxDelay)
                        throw;

                    var delay = GetBackoff(attempt);
                    if (ex.MinimumDelay is { } minimum && minimum > delay)
                        delay = minimum;

                    await Task.Delay(delay, timeProvider, budget.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new HttpRequestException("The OTLP export exceeded its total transport time budget.", ex);
        }
    }

    private TimeSpan GetBackoff(int attempt)
    {
        if (_initialDelay == TimeSpan.Zero)
            return TimeSpan.Zero;

        var ceiling = Math.Min(_maxDelay.TotalMilliseconds, _initialDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
        return TimeSpan.FromMilliseconds(ceiling * (0.5 + Random.Shared.NextDouble() * 0.5));
    }
}

/// <summary>
/// Marks a transient transport failure and carries any receiver-requested delay.
/// </summary>
internal sealed class OtlpRetryableException(
    string message,
    TimeSpan? minimumDelay = null,
    Exception? innerException = null,
    HttpStatusCode? statusCode = null) : HttpRequestException(message, innerException, statusCode)
{
    public TimeSpan? MinimumDelay { get; } = minimumDelay;
}
