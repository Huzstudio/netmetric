// <copyright file="InfluxExporterTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Export.InfluxDB.Configurations;
using NetMetric.Export.InfluxDB.Exporters;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class InfluxExporterTests
{
    [Fact]
    public async Task ExportAsyncLimitsConcurrentRequestsToMaxInFlight()
    {
        const int expectedRequests = 8;
        var activeRequests = 0;
        var maxActiveRequests = 0;
        var requestCount = 0;

        using var client = new HttpClient(new DelegateHandler(async (_, cancellationToken) =>
        {
            var active = Interlocked.Increment(ref activeRequests);
            UpdateMaximum(ref maxActiveRequests, active);
            Interlocked.Increment(ref requestCount);

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            finally
            {
                Interlocked.Decrement(ref activeRequests);
            }
        }));

        var exporter = CreateExporter(client, maxInFlight: 2, maxRetries: 0);
        var metrics = Enumerable.Range(0, expectedRequests)
            .Select(index => (IMetric)new Sample($"metric_{index}", new GaugeValue(index)))
            .ToArray();

        await Task.WhenAll(
            exporter.ExportAsync(metrics.Take(expectedRequests / 2)),
            exporter.ExportAsync(metrics.Skip(expectedRequests / 2)));

        Assert.Equal(expectedRequests, requestCount);
        Assert.Equal(2, maxActiveRequests);
    }

    [Fact]
    public async Task ExportAsyncDoesNotRetryPermanentHttpFailures()
    {
        var requestCount = 0;
        using var client = new HttpClient(new DelegateHandler((_, _) =>
        {
            Interlocked.Increment(ref requestCount);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("invalid metric")
            });
        }));

        var exporter = CreateExporter(client, maxInFlight: 1, maxRetries: 3);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            exporter.ExportAsync([new Sample("request_total", new GaugeValue(1))]));

        Assert.Contains("400", error.Message);
        Assert.Contains("invalid metric", error.Message);
        Assert.Equal(1, requestCount);
    }

    private static InfluxLineProtocolExporter CreateExporter(HttpClient client, int maxInFlight, int maxRetries) =>
        new(
            new TestHttpClientFactory(client),
            Options.Create(new InfluxExporterOptions
            {
                BaseAddress = new Uri("http://localhost"),
                Org = "test-org",
                Bucket = "test-bucket",
                Token = "test-token",
                BatchSize = 1,
                MaxBatchBytes = 0,
                MaxInFlight = maxInFlight,
                MaxRetries = maxRetries,
                BaseRetryDelay = TimeSpan.Zero,
                EnableGzip = false
            }));

    private static void UpdateMaximum(ref int maximum, int value)
    {
        int current;
        do
        {
            current = Volatile.Read(ref maximum);
            if (current >= value)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref maximum, value, current) != current);
    }

    private sealed class Sample(string name, MetricValue value)
        : MetricBase(name, name, InstrumentKind.Gauge)
    {
        public override object GetValue() => value;
    }

    private sealed class TestHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
