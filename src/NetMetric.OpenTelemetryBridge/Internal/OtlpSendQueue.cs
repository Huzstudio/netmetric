// <copyright file="OtlpSendQueue.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Threading.Channels;
using OpenTelemetry.Proto.Collector.Metrics.V1;

namespace NetMetric.OpenTelemetryBridge.Internal;

/// <summary>
/// Serializes bounded queue admission and drains accepted batches with a single sender.
/// </summary>
internal sealed class OtlpSendQueue
{
    private static readonly TimeSpan MaximumTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private readonly Channel<QueuedBatch> _batches;
    private readonly SemaphoreSlim _enqueueGate = new(1);
    private readonly CancellationTokenSource _closed = new();
    private readonly CancellationTokenSource _abort = new();
    private readonly TimeSpan _enqueueTimeout;
    private readonly TimeSpan _shutdownTimeout;
    private readonly TimeProvider _timeProvider;
    private readonly OtlpActiveSeriesBudget _seriesBudget;
    private readonly Action<string>? _reportError;
    private readonly OtlpExporterMetrics _diagnostics;
    private readonly Lock _deliveryGate = new();
    private readonly Task _worker;
    private QueuedBatch? _inFlight;
    private int _aborted;

    public OtlpSendQueue(OtlpExporterOptions options, TimeProvider timeProvider, OtlpActiveSeriesBudget seriesBudget,
        OtlpExporterMetrics diagnostics, Func<OtlpExportBatch, CancellationToken, Task> send, Action<string>? reportError)
    {
        _batches = Channel.CreateBounded<QueuedBatch>(new BoundedChannelOptions(options.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait
        });
        _enqueueTimeout = options.QueueEnqueueTimeout;
        _shutdownTimeout = options.QueueShutdownTimeout;
        _timeProvider = timeProvider;
        _seriesBudget = seriesBudget;
        _diagnostics = diagnostics;
        _reportError = reportError;
        _worker = SendAsync(send);
    }

    public int Count => _batches.Reader.Count;

    public static void Validate(OtlpExporterOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.QueueCapacity);
        if (options.QueueEnqueueTimeout <= TimeSpan.Zero || options.QueueEnqueueTimeout > MaximumTimerDelay)
            throw new ArgumentOutOfRangeException(nameof(options.QueueEnqueueTimeout));
        if (options.QueueShutdownTimeout <= TimeSpan.Zero || options.QueueShutdownTimeout > MaximumTimerDelay)
            throw new ArgumentOutOfRangeException(nameof(options.QueueShutdownTimeout));
    }

    /// <summary>
    /// Waits for space before preparing the batch. A successful write transfers ownership to the sender.
    /// </summary>
    public async Task EnqueueAsync(Func<CancellationToken, OtlpExportBatch?> prepare, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_closed.IsCancellationRequested)
            throw QueueClosed();

        using var timeout = new CancellationTokenSource(_enqueueTimeout, _timeProvider);
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token, timeout.Token);
        try
        {
            await _enqueueGate.WaitAsync(admission.Token).ConfigureAwait(false);
            try
            {
                if (!await _batches.Writer.WaitToWriteAsync(admission.Token).ConfigureAwait(false))
                    throw QueueClosed();

                var batch = prepare(admission.Token);
                if (batch is not null)
                {
                    _seriesBudget.Admit(batch.Request, admission.Token, () =>
                    {
                        admission.Token.ThrowIfCancellationRequested();
                        if (!_batches.Writer.TryWrite(new QueuedBatch(batch, _diagnostics.GetTimestamp())))
                            throw QueueClosed();
                    });
                }
            }
            finally
            {
                _enqueueGate.Release();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && _closed.IsCancellationRequested)
        {
            throw QueueClosed();
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException("The OTLP send queue did not admit the batch before its enqueue deadline.", ex);
        }
    }

    /// <summary>
    /// Stops admission, then drains outstanding batches until the shutdown deadline.
    /// </summary>
    public async Task StopAsync(CancellationToken ct)
    {
        if (_batches.Writer.TryComplete())
            _closed.Cancel();

        if (_abort.IsCancellationRequested)
            return;

        try
        {
            await _worker.WaitAsync(_shutdownTimeout, _timeProvider, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Abort();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Abort();
        }
    }

    private async Task SendAsync(Func<OtlpExportBatch, CancellationToken, Task> send)
    {
        try
        {
            while (await _batches.Reader.WaitToReadAsync(_abort.Token).ConfigureAwait(false) && TryTake(out var batch))
            {
                try
                {
                    _abort.Token.ThrowIfCancellationRequested();
                    await send(batch.Payload, _abort.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_abort.IsCancellationRequested)
                {
                    // Abort owns the terminal outcome of this in-flight batch.
                    return;
                }
                catch (Exception ex)
                {
                    if (TryFinish(batch))
                    {
                        _diagnostics.Dropped("delivery_failed");
                        Report($"Queued OTLP export failed: {ex.Message}");
                    }
                    continue;
                }

                if (TryFinish(batch))
                    _diagnostics.Delivered(batch.AdmittedAt);
            }
        }
        catch (OperationCanceledException) when (_abort.IsCancellationRequested)
        {
            // The queue was idle when shutdown cancelled the reader.
        }
    }

    private bool TryTake([NotNullWhen(true)] out QueuedBatch? batch)
    {
        lock (_deliveryGate)
        {
            if (Volatile.Read(ref _aborted) != 0 || !_batches.Reader.TryRead(out batch))
            {
                batch = null;
                return false;
            }

            _inFlight = batch;
            return true;
        }
    }

    private bool TryFinish(QueuedBatch batch)
    {
        lock (_deliveryGate)
        {
            if (!ReferenceEquals(_inFlight, batch))
                return false;

            _inFlight = null;
            return true;
        }
    }

    private void Abort()
    {
        if (Interlocked.Exchange(ref _aborted, 1) != 0)
            return;

        int discarded = 0;
        bool cancelledInFlight;
        // Claim all shutdown drops before cancelling transport, so a late response
        // cannot also record a successful delivery for the same batch.
        lock (_deliveryGate)
        {
            cancelledInFlight = _inFlight is not null;
            _inFlight = null;
            while (_batches.Reader.TryRead(out _))
                discarded++;
        }

        var lost = (long)discarded + (cancelledInFlight ? 1 : 0);
        if (lost > 0)
            _diagnostics.Dropped("shutdown", lost);

        _ = CancelTransportAsync();

        if (cancelledInFlight)
            Report("OTLP shutdown cancelled an in-flight batch.");
        if (discarded > 0)
            Report($"OTLP shutdown discarded {discarded} queued batch(es).");
    }

    private async Task CancelTransportAsync()
    {
        try
        {
            await _abort.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException ex)
        {
            Report($"OTLP transport cancellation reported an error: {ex.Message}");
        }
    }

    private void Report(string message)
    {
        try
        {
            if (_reportError is null)
                System.Diagnostics.Trace.TraceWarning("{0}", message);
            else
                _reportError(message);
        }
        catch (Exception)
        {
            // Diagnostics must not prevent the queue from draining.
        }
    }

    private static InvalidOperationException QueueClosed() =>
        new("The OTLP send queue is closed for shutdown.");

    private sealed record QueuedBatch(OtlpExportBatch Payload, long AdmittedAt);
}

internal sealed record OtlpExportBatch(ExportMetricsServiceRequest Request, byte[]? HttpPayload);
