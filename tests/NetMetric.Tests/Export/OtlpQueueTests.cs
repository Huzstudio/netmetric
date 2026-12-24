// <copyright file="OtlpQueueTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetMetric.Abstractions;
using NetMetric.OpenTelemetryBridge.Configurations;
using NetMetric.OpenTelemetryBridge.DependencyInjection;
using NetMetric.OpenTelemetryBridge.Internal;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class OtlpQueueTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task FullQueueBackpressuresBeforeReadingTheNextBatchAndPreservesFifo()
    {
        var handler = new BlockingHandler();
        await using var exporter = CreateExporter(handler);
        using var test = new CancellationTokenSource(TestTimeout);

        await exporter.ExportAsync([new TestMetric(1)], test.Token);
        Assert.Equal(1, await handler.ReadNextAsync(test.Token));
        await exporter.ExportAsync([new TestMetric(2)], test.Token);
        var waitingMetric = new TestMetric(3);
        var pending = exporter.ExportAsync([waitingMetric], test.Token);

        Assert.False(pending.IsCompleted);
        Assert.Equal(0, waitingMetric.ReadCount);
        Assert.Equal(1, handler.Calls);

        handler.ReleaseFirst.TrySetResult();
        await pending.WaitAsync(test.Token);
        Assert.Equal(1, waitingMetric.ReadCount);
        Assert.Equal(2, await handler.ReadNextAsync(test.Token));
        Assert.Equal(3, await handler.ReadNextAsync(test.Token));
    }

    [Fact]
    public async Task FullQueueTimesOutWithoutReadingOrReservingTheRejectedSeries()
    {
        var handler = new BlockingHandler();
        var options = QueueOptions();
        options.QueueEnqueueTimeout = TimeSpan.FromMilliseconds(100);
        options.MaxActiveSeries = 3;
        await using var exporter = CreateExporter(handler, options);
        using var test = new CancellationTokenSource(TestTimeout);

        await exporter.ExportAsync([new TestMetric(1)], test.Token);
        Assert.Equal(1, await handler.ReadNextAsync(test.Token));
        await exporter.ExportAsync([new TestMetric(2)], test.Token);
        var rejected = new TestMetric(3);

        var error = await Assert.ThrowsAsync<TimeoutException>(() => exporter.ExportAsync([rejected], test.Token));
        Assert.Contains("enqueue deadline", error.Message);
        Assert.Equal(0, rejected.ReadCount);

        handler.ReleaseFirst.TrySetResult();
        Assert.Equal(2, await handler.ReadNextAsync(test.Token));
        await exporter.ExportAsync([new TestMetric(4)], test.Token);
        Assert.Equal(4, await handler.ReadNextAsync(test.Token));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task CancellationBeforeAdmissionDoesNotCancelAcceptedBatches()
    {
        var handler = new BlockingHandler();
        await using var exporter = CreateExporter(handler);
        using var test = new CancellationTokenSource(TestTimeout);
        using var accepted = new CancellationTokenSource();
        using var waiting = new CancellationTokenSource();

        await exporter.ExportAsync([new TestMetric(1)], test.Token);
        Assert.Equal(1, await handler.ReadNextAsync(test.Token));
        await exporter.ExportAsync([new TestMetric(2)], accepted.Token);
        accepted.Cancel();

        var rejected = new TestMetric(3);
        var pending = exporter.ExportAsync([rejected], waiting.Token);
        Assert.False(pending.IsCompleted);
        waiting.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(test.Token));

        Assert.Equal(0, rejected.ReadCount);
        handler.ReleaseFirst.TrySetResult();
        Assert.Equal(2, await handler.ReadNextAsync(test.Token));
        await exporter.StopQueueAsync(test.Token);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ActiveSeriesBudgetAppliesToBatchesWaitingInTheQueue()
    {
        var handler = new BlockingHandler();
        var options = QueueOptions();
        options.QueueCapacity = 2;
        options.MaxActiveSeries = 2;
        await using var exporter = CreateExporter(handler, options);
        using var test = new CancellationTokenSource(TestTimeout);

        await exporter.ExportAsync([new TestMetric(1, "orders")], test.Token);
        Assert.Equal(1, await handler.ReadNextAsync(test.Token));
        await exporter.ExportAsync([new TestMetric(2, "billing")], test.Token);
        await exporter.ExportAsync([new TestMetric(3, "orders")], test.Token);

        handler.ReleaseFirst.TrySetResult();
        Assert.Equal(2, await handler.ReadNextAsync(test.Token));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => exporter.ExportAsync([new TestMetric(4, "support")], test.Token));
        Assert.Contains("active series limit", error.Message);
        Assert.Equal(3, await handler.ReadNextAsync(test.Token));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task HostStopClosesAdmissionAndDrainsAcceptedBatches()
    {
        var handler = new BlockingHandler();
        var services = new ServiceCollection();
        services.AddNetMetricOtlpExporter(options => options.QueueCapacity = 1);
        services.AddHttpClient("NetMetric.Otlp").ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();
        var lifecycle = Assert.Single(provider.GetServices<IHostedService>());
        var exporter = Assert.Single(provider.GetServices<IMetricExporter>());
        using var test = new CancellationTokenSource(TestTimeout);

        await lifecycle.StartAsync(test.Token);
        await exporter.ExportAsync([new TestMetric(1)], test.Token);
        Assert.Equal(1, await handler.ReadNextAsync(test.Token));
        await exporter.ExportAsync([new TestMetric(2)], test.Token);
        var waitingMetric = new TestMetric(3);
        var pending = exporter.ExportAsync([waitingMetric], test.Token);

        var stop = lifecycle.StopAsync(test.Token);
        Assert.False(stop.IsCompleted);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => pending.WaitAsync(test.Token));
        Assert.Contains("closed for shutdown", error.Message);
        Assert.Equal(0, waitingMetric.ReadCount);

        handler.ReleaseFirst.TrySetResult();
        Assert.Equal(2, await handler.ReadNextAsync(test.Token));
        await stop.WaitAsync(test.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => exporter.ExportAsync([new TestMetric(4)], test.Token));
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForcedShutdownCancelsTheInFlightRequestAndDiscardsPendingBatches(bool cancelHost)
    {
        var handler = new BlockingHandler();
        var options = QueueOptions();
        options.QueueShutdownTimeout = cancelHost ? TestTimeout : TimeSpan.FromMilliseconds(100);
        var reports = new ConcurrentQueue<string>();
        await using var exporter = CreateExporter(handler, options, reports.Enqueue);
        using var test = new CancellationTokenSource(TestTimeout);
        using var host = new CancellationTokenSource();

        await exporter.ExportAsync([new TestMetric(1)], test.Token);
        Assert.Equal(1, await handler.ReadNextAsync(test.Token));
        await exporter.ExportAsync([new TestMetric(2)], test.Token);

        var stop = exporter.StopQueueAsync(host.Token);
        if (cancelHost)
            host.Cancel();

        await stop.WaitAsync(test.Token);
        await handler.FirstCancelled.Task.WaitAsync(test.Token);
        Assert.Contains(reports, report => report.Contains("discarded 1 queued", StringComparison.Ordinal));
        Assert.Equal(1, handler.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => exporter.ExportAsync([new TestMetric(3)], test.Token));
    }

    [Fact]
    public async Task ShutdownDoesNotWaitForAnUncooperativeTransport()
    {
        var handler = new BlockingHandler(ignoreFirstCancellation: true);
        var options = QueueOptions();
        options.QueueShutdownTimeout = TimeSpan.FromMilliseconds(100);
        var reports = new ConcurrentQueue<string>();
        await using var exporter = CreateExporter(handler, options, reports.Enqueue);
        using var test = new CancellationTokenSource(TestTimeout);

        try
        {
            await exporter.ExportAsync([new TestMetric(1)], test.Token);
            Assert.Equal(1, await handler.ReadNextAsync(test.Token));
            await exporter.ExportAsync([new TestMetric(2)], test.Token);

            await exporter.StopQueueAsync(test.Token);

            Assert.False(handler.ReleaseFirst.Task.IsCompleted);
            Assert.Contains(reports, report => report.Contains("discarded 1 queued", StringComparison.Ordinal));
            Assert.Equal(1, handler.Calls);
        }
        finally
        {
            handler.ReleaseFirst.TrySetResult();
        }
    }

    [Fact]
    public async Task QueuedDeliveryFailureIsReportedAndTheNextBatchStillSends()
    {
        var handler = new BlockingHandler(HttpStatusCode.BadRequest);
        var reports = new ConcurrentQueue<string>();
        await using var exporter = CreateExporter(handler, report: reports.Enqueue);
        using var test = new CancellationTokenSource(TestTimeout);

        await exporter.ExportAsync([new TestMetric(1)], test.Token);
        Assert.Equal(1, await handler.ReadNextAsync(test.Token));
        await exporter.ExportAsync([new TestMetric(2)], test.Token);
        handler.ReleaseFirst.TrySetResult();

        Assert.Equal(2, await handler.ReadNextAsync(test.Token));
        await exporter.StopQueueAsync(test.Token);
        Assert.Contains(reports, report => report.Contains("Queued OTLP export failed", StringComparison.Ordinal));
    }

    private static OtlpExporterOptions QueueOptions() => new()
    {
        QueueCapacity = 1,
        QueueEnqueueTimeout = TestTimeout,
        QueueShutdownTimeout = TestTimeout,
        MaxAttempts = 1
    };

    private static OtlpMetricExporter CreateExporter(
        BlockingHandler handler, OtlpExporterOptions? options = null, Action<string>? report = null) =>
        new(new HttpClient(handler), options ?? QueueOptions(), reportQueueError: report);

    private sealed class TestMetric(int value, string? series = null) : IMetric
    {
        public string Id => "queue_size";
        public string Name => "queue_size";
        public IReadOnlyDictionary<string, string> Tags { get; } =
            new Dictionary<string, string> { ["queue"] = series ?? "orders" };
        public int ReadCount { get; private set; }

        public object GetValue()
        {
            ReadCount++;
            return new GaugeValue(value);
        }
    }

    private sealed class BlockingHandler(
        HttpStatusCode firstStatus = HttpStatusCode.OK, bool ignoreFirstCancellation = false) : HttpMessageHandler
    {
        private readonly Channel<int> _received = Channel.CreateUnbounded<int>();
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);
        public TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<int> ReadNextAsync(CancellationToken ct) => _received.Reader.ReadAsync(ct).AsTask();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _calls);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            var scope = body.RootElement.GetProperty("resourceMetrics")[0].GetProperty("scopeMetrics")[0];
            var point = scope.GetProperty("metrics")[0].GetProperty("gauge").GetProperty("dataPoints")[0];
            await _received.Writer.WriteAsync(point.GetProperty("asDouble").GetInt32(), cancellationToken);
            if (call != 1)
                return new HttpResponseMessage(HttpStatusCode.OK);

            try
            {
                await ReleaseFirst.Task.WaitAsync(ignoreFirstCancellation ? CancellationToken.None : cancellationToken);
                return new HttpResponseMessage(firstStatus);
            }
            catch (OperationCanceledException)
            {
                FirstCancelled.TrySetResult();
                throw;
            }
        }
    }
}
