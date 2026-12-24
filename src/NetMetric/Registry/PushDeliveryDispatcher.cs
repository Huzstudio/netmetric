// <copyright file="PushDeliveryDispatcher.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.CodeAnalysis;

namespace NetMetric.Registry;

/// <summary>
/// Owns the bounded per-destination delivery queues for the shared pipeline.
/// </summary>
internal sealed class PushDeliveryDispatcher
{
    private static readonly TimeSpan MaximumTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private readonly Lock _gate = new();
    private readonly Dictionary<IMetricExporter, PushDeliveryQueue> _queues = new(ReferenceEqualityComparer.Instance);
    private readonly PushDeliveryOptions _options;
    private readonly Action<string> _report;
    private readonly PushDeliveryMetrics _metrics;
    private bool _closed;

    public PushDeliveryDispatcher(PushDeliveryOptions options, Action<string> report)
    {
        _options = options;
        _report = report;
        _metrics = new PushDeliveryMetrics(GetQueues);
    }

    private PushDeliveryQueue[] GetQueues()
    {
        lock (_gate)
            return _queues.Values.ToArray();
    }

    public static void Validate(PushDeliveryOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.QueueCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSamplesPerBatch);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxAttempts);
        if (options.ExportTimeout <= TimeSpan.Zero || options.ExportTimeout > MaximumTimerDelay)
            throw new ArgumentOutOfRangeException(nameof(options.ExportTimeout));

        if (options.ShutdownTimeout <= TimeSpan.Zero || options.ShutdownTimeout > MaximumTimerDelay)
            throw new ArgumentOutOfRangeException(nameof(options.ShutdownTimeout));

        if (options.RetryInitialDelay < TimeSpan.Zero || options.RetryInitialDelay > options.RetryMaxDelay ||
            options.RetryMaxDelay > MaximumTimerDelay)
            throw new ArgumentOutOfRangeException(nameof(options.RetryMaxDelay));
    }

    [RequiresUnreferencedCode("Configured exporters may use reflection over metric metadata.")]
    public Task<IReadOnlyList<Exception>> ExportAsync(
        IEnumerable<IMetricExporter> targets, IReadOnlyList<IMetric> batch, CancellationToken ct)
    {
        var destinations = GetDestinations(targets).ToArray();
        var active = new HashSet<IMetricExporter>(destinations, ReferenceEqualityComparer.Instance);
        List<PushDeliveryQueue> retired = [];
        lock (_gate)
        {
            if (!_closed)
            {
                foreach (var target in _queues.Keys.Where(target => !active.Contains(target)).ToArray())
                {
                    retired.Add(_queues[target]);
                    _queues.Remove(target);
                }
            }
        }

        foreach (var queue in retired)
            queue.Abort();

        bool? fitsBudget = null;
        return MetricExportFanOut.ExportAsync(destinations, batch, ct, SendAsync);

        Task SendAsync(IMetricExporter target, IEnumerable<IMetric> metrics, CancellationToken token)
        {
            if (target is IManagedMetricExporter)
                return target.ExportAsync(metrics, token);

            if (batch.Count == 0)
                return Task.CompletedTask;

            fitsBudget ??= FitsBudget(batch, _options.MaxSamplesPerBatch, token);

            PushDeliveryQueue queue;
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (_closed)
                    throw new InvalidOperationException("The push delivery queues have stopped accepting batches.");

                if (!_queues.TryGetValue(target, out queue!))
                {
                    queue = new PushDeliveryQueue(target, _options, _report, _metrics, PushDeliveryMetrics.NextDestination());
                    _queues.Add(target, queue);
                }

                if (fitsBudget.Value && queue.TryEnqueue(batch))
                    return Task.CompletedTask;
            }

            queue.Drop(fitsBudget.Value ? "queue_full" : "sample_limit");
            throw new InvalidOperationException(fitsBudget.Value
                ? "The push delivery queue is full."
                : $"Push batch exceeds the configured sample limit of {_options.MaxSamplesPerBatch}.");
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        PushDeliveryQueue[] queues;
        lock (_gate)
        {
            _closed = true;
            queues = _queues.Values.ToArray();
            foreach (var queue in queues)
                queue.Complete();
        }

        try
        {
            await Task.WhenAll(queues.Select(queue => queue.Completion))
                .WaitAsync(_options.ShutdownTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException || ex is OperationCanceledException && ct.IsCancellationRequested)
        {
            foreach (var queue in queues)
            {
                if (!queue.Completion.IsCompleted)
                    queue.Abort();
            }
        }
    }

    public void Dispose() => _metrics.Dispose();

    private static IEnumerable<IMetricExporter> GetDestinations(IEnumerable<IMetricExporter> exporters)
    {
        foreach (var exporter in exporters)
        {
            if (exporter is ICompositeMetricExporter composite)
            {
                foreach (var destination in GetDestinations(composite.Destinations))
                    yield return destination;
            }
            else
            {
                yield return exporter;
            }
        }
    }

    private static bool FitsBudget(IReadOnlyList<IMetric> batch, int remaining, CancellationToken ct)
    {
        if (batch.Count > remaining)
            return false;

        foreach (var metric in batch)
        {
            ct.ThrowIfCancellationRequested();
            if (!Consume(metric.GetValue(), ref remaining, ct))
                return false;
        }

        return true;
    }

    private static bool Consume(object? value, ref int remaining, CancellationToken ct)
    {
        if (value is not MultiSampleValue { Items.Count: > 0 } multi)
            return --remaining >= 0;

        foreach (var item in multi.Items)
        {
            ct.ThrowIfCancellationRequested();
            if (!Consume(item.Value, ref remaining, ct))
                return false;
        }

        return true;
    }
}
