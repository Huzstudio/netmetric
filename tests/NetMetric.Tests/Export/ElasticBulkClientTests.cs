// <copyright file="ElasticBulkClientTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Options;
using NetMetric.Export.Elastic.Configurations;
using NetMetric.Export.Elastic.Internal;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class ElasticBulkClientTests
{
    private static readonly string[] BulkLines = ["{\"index\":{}}", "{\"value\":1}"];

    [Fact]
    public async Task SendBulkAsyncRetriesTransientFailureWithTheSamePayload()
    {
        var requestCount = 0;
        var payloads = new ConcurrentQueue<string>();
        using var http = new HttpClient(new DelegateHandler(async (request, cancellationToken) =>
        {
            payloads.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken));
            var attempt = Interlocked.Increment(ref requestCount);
            return new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        }));
        var client = CreateClient(http, maxRetries: 1);

        await client.SendBulkAsync("netmetric", BulkLines, CancellationToken.None);

        Assert.Equal(2, requestCount);
        Assert.Equal(
            new[] { "{\"index\":{}}\n{\"value\":1}\n", "{\"index\":{}}\n{\"value\":1}\n" },
            payloads.ToArray());
    }

    [Fact]
    public async Task SendBulkAsyncDoesNotRetryPermanentFailureAndIncludesResponseBody()
    {
        var requestCount = 0;
        using var http = new HttpClient(new DelegateHandler((_, _) =>
        {
            Interlocked.Increment(ref requestCount);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("index is read only")
            });
        }));
        var client = CreateClient(http, maxRetries: 3);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SendBulkAsync("netmetric", BulkLines, CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Contains("index is read only", error.Message);
        Assert.Equal(1, requestCount);
    }

    private static ElasticBulkClient CreateClient(HttpClient http, int maxRetries) =>
        new(http, Options.Create(new ElasticExportOptions
        {
            Endpoint = new Uri("http://localhost/"),
            MaxRetries = maxRetries,
            RetryBaseDelayMs = 0
        }));

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
