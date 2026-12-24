// <copyright file="RedisIntegrationTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Metrics.Factories;
using NetMetric.Redis.Abstractions;
using NetMetric.Redis.DependencyInjection;
using NetMetric.Tests.Integration;
using StackExchange.Redis;
using Xunit;

namespace NetMetric.Tests.Redis;

[Trait("Category", "BackendIntegration")]
public sealed class RedisIntegrationTests
{
    private const string ConnectionStringSetting = "NETMETRIC_REDIS_CONNECTION_STRING";

    [BackendFact(ConnectionStringSetting)]
    public async Task CollectsRealServerAndKeyspaceMetrics()
    {
        var connectionString = BackendFactAttribute.GetSetting(ConnectionStringSetting);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;

        var services = new ServiceCollection();
        services.AddSingleton<IMetricFactory>(_ => new DefaultMetricFactory(Options.Create(new MetricOptions())));
        services.AddNetMetricRedis(options =>
        {
            options.ConnectionString = connectionString;
            options.ConnectTimeoutMs = 5_000;
            options.CommandTimeoutMs = 5_000;
            options.AllowAdmin = true;
            options.EnableLatency = true;
            options.EnableSlowlog = true;
        });

        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IRedisClient>();
        Assert.True(await client.PingAsync(ct));

        using var writer = await ConnectionMultiplexer.ConnectAsync(connectionString);
        var database = writer.GetDatabase();
        var key = $"netmetric:integration:{Guid.NewGuid():N}";
        Assert.True(await database.StringSetAsync(key, "value", TimeSpan.FromMinutes(1)));

        try
        {
            var module = provider.GetRequiredService<IEnumerable<IModule>>().Single();
            var metrics = new Dictionary<string, IMetric>(StringComparer.Ordinal);
            foreach (var collector in module.GetCollectors())
            {
                var metric = await collector.CollectAsync(ct);
                Assert.NotNull(metric);
                metrics.Add(metric.Id, metric);
            }

            Assert.Contains("redis.endpoints.discovered_total", metrics.Keys);
            Assert.Contains("redis.ping.latency_ms", metrics.Keys);

            var clients = Assert.IsType<GaugeValue>(metrics["redis.clients.connected"].GetValue());
            Assert.True(clients.Value >= 1);

            var keyspace = Assert.IsType<MultiSampleValue>(metrics["redis.keyspace"].GetValue());
            var keys = Assert.Single(keyspace.Items, item => item.Id == "redis.keys.total" && item.Tags["db"] == "db0");
            var expires = Assert.Single(keyspace.Items, item => item.Id == "redis.expires.total" && item.Tags["db"] == "db0");
            Assert.True(Assert.IsType<GaugeValue>(keys.Value).Value >= 1);
            Assert.True(Assert.IsType<GaugeValue>(expires.Value).Value >= 1);

            Assert.Contains("redis.op.latency_ms", metrics.Keys);
            Assert.Contains("redis.slowlog.len", metrics.Keys);
        }
        finally
        {
            await database.KeyDeleteAsync(key);
        }
    }
}
