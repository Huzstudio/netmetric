// <copyright file="CloudWatchFlushService.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NetMetric.AWS.Hosting;

/// <summary>
/// A hosted background service that continuously reads metrics from the
/// buffered exporter channel and periodically flushes them to Amazon CloudWatch.
/// </summary>
/// <remarks>
/// <para>
/// <b>How it works</b><br/>
/// This service polls the <see cref="CloudWatchBufferedExporter"/> channel for pending
/// <see cref="IMetric"/> instances, aggregates them into in-memory batches, and delegates
/// the actual upload to <see cref="CloudWatchMetricExporter"/>. Batching cadence and size
/// are controlled by <see cref="CloudWatchExporterOptions.FlushIntervalMs"/> and
/// <see cref="CloudWatchExporterOptions.MaxFlushBatch"/> (falling back to
/// <see cref="CloudWatchExporterOptions.MaxBatchSize"/> when <c>MaxFlushBatch</c> is not set).
/// </para>
/// <para>
/// <b>Shutdown behavior</b><br/>
/// During application shutdown (i.e., when
/// <see cref="IHostedService.StopAsync(System.Threading.CancellationToken)"/> is invoked),
/// the service performs a best-effort <i>graceful drain</i>: it empties the channel and flushes any
/// remaining metrics within the configured shutdown deadline. Request retries are handled by the exporter.
/// </para>
/// <para>
/// <b>Thread-safety &amp; performance</b><br/>
/// A single background reader consumes from the channel (<c>SingleReader = true</c>),
/// while multiple producers may write concurrently. The batching loop avoids busy-waiting by
/// leveraging a periodic delay and short back-off sleeps when the channel is temporarily empty.
/// </para>
/// <para>
/// <b>Logging</b><br/>
/// An optional <see cref="ILogger{TCategoryName}"/> can be supplied to record operational
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// // Program.cs (minimal hosting)
/// var builder = Host.CreateDefaultBuilder(args)
///     .ConfigureServices(services =>
///     {
///         // register options (CloudWatchExporterOptions)
///         services.Configure&lt;CloudWatchExporterOptions&gt;(o =>
///         {
///             o.Namespace = "MyCompany.MyService";
///             o.FlushIntervalMs = 1000;
///             o.MaxBatchSize = 20; // CloudWatch limit
///         });
///
///         // register exporter components
///         services.AddSingleton(new CloudWatchExporterOptions()); // or IOptions&lt;&gt;
///         services.AddSingleton&lt;CloudWatchMetricExporter&gt;();
///         services.AddSingleton&lt;CloudWatchBufferedExporter&gt;();
///
///         // register the background flush service
///         services.AddHostedService&lt;CloudWatchFlushService&gt;();
///     });
///
/// await builder.Build().RunAsync();
/// </code>
/// </example>
public sealed partial class CloudWatchFlushService : BackgroundService
{
    private readonly CloudWatchBufferedExporter _buffered;
    private readonly CloudWatchMetricExporter _inner;
    private readonly CloudWatchExporterOptions _opts;
    private readonly ILogger<CloudWatchFlushService>? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CloudWatchFlushService"/> class.
    /// </summary>
    /// <param name="buffered">
    /// The buffered exporter that holds metrics in an in-memory channel prior to flush.
    /// Must not be <see langword="null"/>.
    /// </param>
    /// <param name="inner">
    /// The underlying exporter that sends metric batches to Amazon CloudWatch.
    /// Must not be <see langword="null"/>.
    /// </param>
    /// <param name="opts">
    /// The exporter options controlling flush cadence, batch sizes, buffering, and retry behavior.
    /// Must not be <see langword="null"/>.
    /// </param>
    /// <param name="logger">
    /// Optional logger for operational diagnostics. If <see langword="null"/>, logging is disabled.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="buffered"/>, <paramref name="inner"/>, or <paramref name="opts"/> is <see langword="null"/>.
    /// </exception>
    public CloudWatchFlushService(
        CloudWatchBufferedExporter buffered,
        CloudWatchMetricExporter inner,
        CloudWatchExporterOptions opts,
        ILogger<CloudWatchFlushService>? logger = null)
    {
        _buffered = buffered ?? throw new ArgumentNullException(nameof(buffered));
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _opts = opts ?? throw new ArgumentNullException(nameof(opts));
        _logger = logger;
    }

    /// <summary>
    /// Executes the background loop that reads from the channel and flushes metrics to CloudWatch.
    /// </summary>
    /// <param name="stoppingToken">A token that is signaled when the host is shutting down.</param>
    /// <remarks>
    /// <para>
    /// The loop awaits a periodic delay for cadence and opportunistically drains the channel in between.
    /// If <paramref name="stoppingToken"/> is signaled, the method exits the loop and performs a final
    /// best-effort drain and flush.
    /// </para>
    /// <para>
    /// The exporter retries transient request failures within the flush deadline. Failed flushes are reported
    /// and the sender continues with the next batch.
    /// </para>
    /// </remarks>
    /// <exception cref="OperationCanceledException">
    /// Thrown when <paramref name="stoppingToken"/> is canceled during delay operations.
    /// </exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026",
        Justification = "Exporter (CloudWatchMetricExporter.ExportAsync) may rely on reflection. Either guard members with DynamicDependency in the exporter or disable trimming for that assembly.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = _buffered.Reader;
        var period = TimeSpan.FromMilliseconds(Math.Max(250, _opts.FlushIntervalMs));
        var maxFlush = _opts.MaxFlushBatch > 0 ? _opts.MaxFlushBatch : Math.Max(1, _opts.MaxBatchSize);
        var batch = new List<IMetric>();
        try
        {
            while (await reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                FillBatch();
                if (batch.Count < maxFlush)
                {
                    await Task.WhenAny(Task.Delay(period, stoppingToken), _buffered.Closing)
                        .WaitAsync(stoppingToken).ConfigureAwait(false);
                    FillBatch();
                }

                var pending = Array.AsReadOnly(batch.ToArray());
                batch.Clear();
                try
                {
                    await MetricExportDeadline.ExecuteAsync(token => _inner.ExportAsync(pending, token),
                        TimeSpan.FromMilliseconds(_opts.FlushTimeoutMs), LogTimeout, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogFailure(ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Release metrics remaining after the host's drain deadline.
            while (reader.TryRead(out _))
            {
            }
        }

        void FillBatch()
        {
            while (batch.Count < maxFlush && reader.TryRead(out var metric))
                batch.Add(metric);
        }
    }

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _buffered.Complete();
        if (ExecuteTask is not { } worker)
            return;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_opts.ShutdownDrainTimeoutMs);
        try
        {
            await worker.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            await base.StopAsync(deadline.Token).ConfigureAwait(false);
        }
    }

    private void LogTimeout()
    {
        if (_logger is not null)
            LogFlushTimeout(_logger);
    }

    private void LogFailure(Exception exception)
    {
        if (_logger is not null)
            LogFlushFailure(_logger, exception);
    }

    [LoggerMessage(1, LogLevel.Warning, "CloudWatch flush exceeded its delivery time budget.")]
    private static partial void LogFlushTimeout(ILogger logger);

    [LoggerMessage(2, LogLevel.Warning, "CloudWatch flush failed.")]
    private static partial void LogFlushFailure(ILogger logger, Exception exception);
}
