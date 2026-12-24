// <copyright file="PushDeliverySoakTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetMetric.Abstractions;
using NetMetric.DependencyInjection;
using NetMetric.Registry;
using Xunit;
using Xunit.Abstractions;

namespace NetMetric.Tests.Export;

public sealed class PushDeliverySoakTests(ITestOutputHelper output)
{
    private const int Capacity = 8;
    private const int PayloadBytes = 64 * 1024;
    private const int RequestsPerWindow = 128;
    private const int LatencySamples = 8192;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task SustainedOutageBoundsRetainedBatchesAndMeasuresRequestLatency()
    {
        var seconds = Environment.GetEnvironmentVariable("NETMETRIC_PUSH_SOAK_SECONDS") is { } configured
            ? int.Parse(configured, System.Globalization.CultureInfo.InvariantCulture) : 2;
        Assert.InRange(seconds, 1, 600);
        var duration = TimeSpan.FromSeconds(seconds);
        var baseline = await RunAsync(duration, outage: false);
        var queued = await RunAsync(duration, outage: true);

        output.WriteLine($"p99 change: {queued - baseline:+0.000;-0.000;0.000} ms");
    }

    private async Task<double> RunAsync(TimeSpan duration, bool outage)
    {
        var blocked = new BlockedExporter();
        var module = new LoadModule();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IModule>(module);
        builder.Services.AddNetMetricCore(options => options.Exporter = outage ? blocked : null);
        if (outage)
        {
            builder.Services.AddNetMetricPushDelivery(options =>
            {
                options.QueueCapacity = Capacity;
                options.ExportTimeout = duration + Deadline + Deadline;
                options.ShutdownTimeout = Deadline;
            });
        }

        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapGet("/work", async (HttpContext context, MetricManager manager) =>
        {
            var result = await manager.CollectAndExportAllAsync(context.RequestAborted);
            return Results.Ok(result.IsSuccess);
        });
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = Deadline };

        try
        {
            module.Track = true;
            await RequestAsync();
            if (outage)
                await blocked.Started.Task.WaitAsync(Deadline);

            for (var i = 0; i < RequestsPerWindow; i++)
                await RequestAsync();


            var warmupPayloads = module.Payloads.ToArray();
            module.Payloads.Clear();
            await AssertRetainedAsync(warmupPayloads, outage ? Capacity + 1 : 0);
            var initialHeap = System.GC.GetTotalMemory(false);
            var peakHeap = initialHeap;
            var samples = new double[LatencySamples];
            var requests = 0;
            var started = Stopwatch.GetTimestamp();
            do
            {
                module.Track = true;
                for (var i = 0; i < RequestsPerWindow; i++)
                {
                    var elapsed = await RequestAsync();
                    samples[requests % samples.Length] = elapsed;
                    requests++;
                }
                module.Track = false;

                await AssertRetainedAsync(module.Payloads, 0);
                Assert.Equal(outage ? Capacity + 1 : 0, CountAlive(warmupPayloads));
                peakHeap = Math.Max(peakHeap, System.GC.GetTotalMemory(false));
                module.Payloads.Clear();
            }
            while (Stopwatch.GetElapsedTime(started) < duration);

            if (outage)
            {
                Assert.Equal(1, blocked.Delivered);
                blocked.Release.TrySetResult();
            }

            await app.StopAsync().WaitAsync(Deadline);
            if (outage)
                Assert.Equal(Capacity + 1, blocked.Delivered);

            var count = Math.Min(samples.Length, requests);
            Array.Sort(samples, 0, count);
            double Percentile(double quantile) => samples[(int)Math.Ceiling(count * quantile) - 1];
            output.WriteLine($"{(outage ? "outage" : "baseline")}: {requests} requests, last {count} sampled, " +
                $"p50={Percentile(0.50):F3} ms, p95={Percentile(0.95):F3} ms, p99={Percentile(0.99):F3} ms, " +
                $"post-GC heap start={initialHeap:N0} B, peak={peakHeap:N0} B");
            return Percentile(0.99);
        }
        finally
        {
            blocked.Release.TrySetResult();
        }

        async Task<double> RequestAsync()
        {
            var start = Stopwatch.GetTimestamp();
            using var response = await client.GetAsync("/work");
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }

    private static async Task AssertRetainedAsync(IEnumerable<WeakReference<byte[]>> payloads, int expected)
    {
        // A client can finish reading the response before server request cleanup completes.
        var start = Stopwatch.GetTimestamp();
        int alive;
        do
        {
            System.GC.Collect(System.GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            alive = CountAlive(payloads);
            if (alive <= expected)
                break;

            await Task.Delay(20);
        }
        while (Stopwatch.GetElapsedTime(start) < Deadline);

        Assert.Equal(expected, alive);
    }

    private static int CountAlive(IEnumerable<WeakReference<byte[]>> payloads) =>
        payloads.Count(reference => reference.TryGetTarget(out _));

    private sealed class BlockedExporter : IMetricExporter
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Delivered { get; private set; }

        public async Task ExportAsync(IEnumerable<IMetric> metrics, CancellationToken ct = default)
        {
            Delivered++;
            Started.TrySetResult();
            await Release.Task.WaitAsync(ct);
        }
    }

    private sealed class LoadModule : IModule, IMetricCollector
    {
        public string Name => "soak";
        public bool Track { get; set; }
        public List<WeakReference<byte[]>> Payloads { get; } = [];

        public IEnumerable<IMetricCollector> GetCollectors() => [this];

        public Task<IMetric?> CollectAsync(CancellationToken ct = default)
        {
            var payload = new byte[PayloadBytes];
            if (Track)
                Payloads.Add(new WeakReference<byte[]>(payload));

            return Task.FromResult<IMetric?>(new PayloadMetric(payload));
        }

        public ISummaryMetric CreateSummary(string id, string name, IEnumerable<double> quantiles,
            IReadOnlyDictionary<string, string>? tags = null, bool resetOnGet = false) => throw new NotSupportedException();

        public IBucketHistogramMetric CreateBucketHistogram(string id, string name, IEnumerable<double> bucketUpperBounds,
            IReadOnlyDictionary<string, string>? tags = null) => throw new NotSupportedException();
    }

    private sealed class PayloadMetric(byte[] payload) : MetricBase("soak", "soak", InstrumentKind.Gauge)
    {
        public override object GetValue() => payload;
    }
}
