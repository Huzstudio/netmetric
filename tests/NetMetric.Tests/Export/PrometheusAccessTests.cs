// <copyright file="PrometheusAccessTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Export.Prometheus.AspNetCore;
using NetMetric.Export.Prometheus.DependencyInjection;
using NetMetric.Export.Prometheus.Options;
using NetMetric.Metrics.Gauge;
using Xunit;

namespace NetMetric.Tests.Export;

public sealed class PrometheusAccessTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("cHJvbTp3cm9uZw==")]
    public async Task BothMethodsRequireBasicCredentialsAndReturnTheSameChallenge(string? credentials)
    {
        await using var app = await StartAsync(new PrometheusExporterOptions
        {
            RequireBasicAuth = true,
            BasicAuthUsername = "prom",
            BasicAuthPassword = "local-test"
        });
        using var client = CreateClient(app);

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var request = new HttpRequestMessage(method, "/metrics");
            if (credentials is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);

            using var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var challenge = Assert.Single(response.Headers.WwwAuthenticate);
            Assert.Equal("Basic", challenge.Scheme);
            Assert.Equal("realm=\"NetMetric Prometheus\"", challenge.Parameter);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }
    }

    [Fact]
    public async Task AuthorizedHeadReturnsHeadersWithoutCollecting()
    {
        var module = new CountingModule();
        await using var app = await StartAsync(new PrometheusExporterOptions
        {
            RequireBasicAuth = true,
            BasicAuthUsername = "prom",
            BasicAuthPassword = "local-test"
        }, module);
        using var client = CreateClient(app);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String("prom:local-test"u8));

        using var headRequest = new HttpRequestMessage(HttpMethod.Head, "/metrics");
        using var head = await client.SendAsync(headRequest);

        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal(0, module.Collections);

        using var get = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(get.Content.Headers.ContentType, head.Content.Headers.ContentType);
        Assert.True(head.Headers.CacheControl?.NoStore);
        Assert.True(get.Headers.CacheControl?.NoStore);
        Assert.Contains("access_test_metric ", await get.Content.ReadAsStringAsync());
        Assert.Equal(1, module.Collections);
    }

    [Theory]
    [InlineData("host", HttpStatusCode.Forbidden)]
    [InlineData("network", HttpStatusCode.Forbidden)]
    [InlineData("forwarded-proto", HttpStatusCode.BadRequest)]
    [InlineData("certificate", HttpStatusCode.Unauthorized)]
    public async Task BothMethodsEnforceEndpointRestrictions(string restriction, HttpStatusCode expected)
    {
        var options = restriction switch
        {
            "host" => new PrometheusExporterOptions { AllowedHosts = ["metrics.example.test"] },
            "network" => new PrometheusExporterOptions { AllowedNetworks = ["192.0.2.0/24"] },
            "forwarded-proto" => new PrometheusExporterOptions
            {
                ExpectedForwardedProto = "https",
                TrustedProxyNetworks = ["127.0.0.0/8"]
            },
            "certificate" => new PrometheusExporterOptions { RequireClientCertificate = true },
            _ => throw new ArgumentOutOfRangeException(nameof(restriction))
        };
        await using var app = await StartAsync(options);
        using var client = CreateClient(app);
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "http");

        using var get = await client.GetAsync("/metrics");
        using var headRequest = new HttpRequestMessage(HttpMethod.Head, "/metrics");
        using var head = await client.SendAsync(headRequest);

        Assert.Equal(expected, get.StatusCode);
        Assert.Equal(expected, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        if (restriction == "forwarded-proto")
            Assert.Equal("# invalid forwarded proto", await get.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false, false, HttpStatusCode.TooManyRequests)]
    [InlineData(true, true, HttpStatusCode.ServiceUnavailable)]
    public async Task BothMethodsShareTheSameRateLimitBucket(bool getFirst, bool return503, HttpStatusCode expected)
    {
        await using var app = await StartAsync(new PrometheusExporterOptions
        {
            RateLimitBucketCapacity = 1,
            RateLimitRefillRatePerSecond = 0,
            RateLimitReturn503 = return503
        });
        using var client = CreateClient(app);
        using var firstRequest = new HttpRequestMessage(getFirst ? HttpMethod.Get : HttpMethod.Head, "/metrics");
        using var secondRequest = new HttpRequestMessage(getFirst ? HttpMethod.Head : HttpMethod.Get, "/metrics");
        using var first = await client.SendAsync(firstRequest);
        using var second = await client.SendAsync(secondRequest);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(expected, second.StatusCode);
    }

    [Fact]
    public async Task RequireAuthorizationConventionAppliesToBothMethods()
    {
        await using var app = await StartAsync(new PrometheusExporterOptions(), authorize: true);
        using var client = CreateClient(app);

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var noClaim = new HttpRequestMessage(method, "/metrics");
            using var denied = await client.SendAsync(noClaim);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

            using var hasClaim = new HttpRequestMessage(method, "/metrics");
            hasClaim.Headers.Add("X-Test-Metrics-Claim", "read");
            using var allowed = await client.SendAsync(hasClaim);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }
    }

    private static async Task<WebApplication> StartAsync(
        PrometheusExporterOptions options, IModule? module = null, bool authorize = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton(options);
        builder.Services.AddNetMetricPrometheusScraping();
        if (module is not null)
            builder.Services.AddSingleton(module);

        if (authorize)
        {
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, MetricsTestAuthHandler>("test", _ => { });
            builder.Services.AddAuthorization(options => options.AddPolicy("metrics", policy => policy.RequireClaim("metrics", "read")));
        }

        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        var endpoint = app.MapNetMetricPrometheus();
        if (authorize)
            endpoint.RequireAuthorization("metrics");

        await app.StartAsync();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app) => new() { BaseAddress = new Uri(app.Urls.Single()) };

    private sealed class CountingModule : IModule
    {
        private int _collections;

        public string Name => "access_test";

        public int Collections => Volatile.Read(ref _collections);

        public IEnumerable<IMetricCollector> GetCollectors() => [];

        public IEnumerable<IMetric> GetMetrics()
        {
            Interlocked.Increment(ref _collections);
            return [new GaugeMetric("access_test_metric", "access_test_metric")];
        }
    }

    private sealed class MetricsTestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(Scheme.Name);
            if (Request.Headers["X-Test-Metrics-Claim"] == "read")
                identity.AddClaim(new Claim("metrics", "read"));

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
