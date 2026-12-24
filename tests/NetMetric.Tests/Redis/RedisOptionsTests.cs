// <copyright file="RedisOptionsTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Metrics.Factories;
using NetMetric.Redis.Abstractions;
using NetMetric.Redis.Modules;
using NetMetric.Redis.Options;
using Xunit;

namespace NetMetric.Tests.Redis;

public sealed class RedisOptionsTests
{
    [Fact]
    public async Task AdministrativeCommandsAreDisabledByDefault()
    {
        var options = new RedisOptions();
        var client = new RecordingRedisClient();
        var module = CreateModule(options, client);

        Assert.False(options.AllowAdmin);

        foreach (var collector in module.GetCollectors())
        {
            await collector.CollectAsync();
        }

        Assert.Equal(1, client.PingCalls);
        Assert.Equal(0, client.InfoCalls);
        Assert.Equal(0, client.LatencyCalls);
        Assert.Equal(0, client.SlowlogCalls);
    }

    [Fact]
    public async Task AdministrativeCollectorsCanBeEnabledExplicitly()
    {
        var options = new RedisOptions
        {
            AllowAdmin = true,
            EnableLatency = true,
            EnableSlowlog = true
        };
        var client = new RecordingRedisClient();
        var module = CreateModule(options, client);

        foreach (var collector in module.GetCollectors())
        {
            await collector.CollectAsync();
        }

        Assert.True(client.InfoCalls > 0);
        Assert.Equal(1, client.LatencyCalls);
        Assert.Equal(1, client.SlowlogCalls);
    }

    private static RedisModule CreateModule(RedisOptions options, IRedisClient client)
    {
        var factory = new DefaultMetricFactory(Options.Create(new MetricOptions()));
        return new RedisModule(factory, client, Options.Create(options));
    }

    private sealed class RecordingRedisClient : IRedisClient
    {
        private static readonly EndPoint[] RedisEndpoints = [new IPEndPoint(IPAddress.Loopback, 6379)];

        public int PingCalls { get; private set; }

        public int InfoCalls { get; private set; }

        public int LatencyCalls { get; private set; }

        public int SlowlogCalls { get; private set; }

        public Task<bool> PingAsync(CancellationToken ct)
        {
            PingCalls++;
            return Task.FromResult(true);
        }

        public Task<string> InfoAsync(string section, CancellationToken ct)
        {
            InfoCalls++;
            return Task.FromResult("redis_version:7.0.0");
        }

        public Task<string> InfoAsyncAt(string section, EndPoint endpoint, CancellationToken ct)
        {
            InfoCalls++;
            return Task.FromResult(section == "keyspace"
                ? "db0:keys=1,expires=0,avg_ttl=0"
                : "# Server\nredis_version:7.0.0\n# Clients\nconnected_clients:1\n# Stats\nuptime_in_seconds:1\n# Memory\nused_memory:1\nused_memory_rss:1\nrole:master");
        }

        public Task<long?> SlowlogLenAsync(CancellationToken ct)
        {
            SlowlogCalls++;
            return Task.FromResult<long?>(1);
        }

        public Task<long?> SlowlogLenAtAsync(EndPoint endpoint, CancellationToken ct)
        {
            SlowlogCalls++;
            return Task.FromResult<long?>(1);
        }

        public Task<IReadOnlyList<(string Event, double Ms)>> LatencyLatestAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<(string Event, double Ms)>>(Array.Empty<(string Event, double Ms)>());

        public Task<IReadOnlyList<(string Event, double Ms)>> LatencyLatestAtAsync(EndPoint endpoint, CancellationToken ct)
        {
            LatencyCalls++;
            return Task.FromResult<IReadOnlyList<(string Event, double Ms)>>(Array.Empty<(string Event, double Ms)>());
        }

        public IReadOnlyList<EndPoint> Endpoints() => RedisEndpoints;

        public Task AllowAdmin(bool allow, CancellationToken ct) => Task.CompletedTask;

        public Task SetCommandTimeout(int milliseconds, CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
