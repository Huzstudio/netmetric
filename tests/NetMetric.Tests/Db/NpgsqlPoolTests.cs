// <copyright file="NpgsqlPoolTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Db.Abstractions;
using NetMetric.Db.Modules;
using NetMetric.Db.Npgsql;
using NetMetric.Metrics.Factories;
using NetMetric.Tests.Integration;
using Npgsql;
using Xunit;

namespace NetMetric.Tests.Db;

public sealed class NpgsqlPoolTests
{
    private const string ConnectionStringSetting = "NETMETRIC_POSTGRES_CONNECTION_STRING";

    [Trait("Category", "BackendIntegration")]
    [BackendFact(ConnectionStringSetting)]
    public async Task TracksRealConnectionLeasesAndPoolReuse()
    {
        var settings = new NpgsqlConnectionStringBuilder(BackendFactAttribute.GetSetting(ConnectionStringSetting))
        {
            Pooling = true,
            Multiplexing = false,
            MinPoolSize = 0,
            MaxPoolSize = 2
        };
        var pool = $"netmetric-integration-{Guid.NewGuid():N}";
        await using var source = new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = pool }.Build();
        var module = CreateModule();
        var reader = new NpgsqlPoolReader(module);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await CheckPoolAsync(idle: 0, used: 0);

        await using var first = await source.OpenConnectionAsync(timeout.Token);
        await using var second = await source.OpenConnectionAsync(timeout.Token);
        var firstBackend = await BackendPidAsync(first, timeout.Token);
        Assert.NotEqual(firstBackend, await BackendPidAsync(second, timeout.Token));
        await CheckPoolAsync(idle: 0, used: 2);

        await first.CloseAsync();
        await CheckPoolAsync(idle: 1, used: 1);

        await first.OpenAsync(timeout.Token);
        Assert.Equal(firstBackend, await BackendPidAsync(first, timeout.Token));
        await CheckPoolAsync(idle: 0, used: 2);

        await first.CloseAsync();
        await second.CloseAsync();
        await CheckPoolAsync(idle: 2, used: 0);

        async Task CheckPoolAsync(int idle, int used)
        {
            Assert.True(reader.SamplePool(pool));
            var (_, snapshot) = await CollectPoolAsync(module);
            AssertPool(snapshot, pool, idle, used, maximum: 2);
        }
    }

    private static async Task<int> BackendPidAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT pg_backend_pid()", connection);
        return Assert.IsType<int>(await command.ExecuteScalarAsync(ct));
    }

    [Fact]
    public async Task SamplesRealNpgsqlMeterForNamedDataSourcesWithoutOpeningConnections()
    {
        using var first = DataSource("primary-pool", 17);
        using var second = DataSource("reporting-pool", 43);
        using var unpooled = DataSource("unpooled", 100, pooling: false);
        var module = CreateModule();
        var reader = new NpgsqlPoolReader(module);

        Assert.True(reader.SamplePool("primary-pool", "orders"));
        Assert.True(reader.SamplePool("reporting-pool", "reports"));
        Assert.False(reader.SamplePool("unpooled"));
        Assert.False(reader.SamplePool("unknown-pool"));

        var (metric, value) = await CollectPoolAsync(module);
        Assert.Equal(8, value.Items.Count);
        AssertPool(value, "orders", idle: 0, used: 0, maximum: 17);
        AssertPool(value, "reports", idle: 0, used: 0, maximum: 43);
        Assert.Equal("test", metric.Tags["environment"]);
        Assert.All(value.Items, item => Assert.Equal("postgresql", item.Tags["db.system"]));
        Assert.Equal(8, Assert.IsType<MultiSampleValue>(metric.GetValue()).Items.Count);
        Assert.Null(await PoolCollector(module).CollectAsync());
    }

    [Fact]
    public async Task ReplacesPendingValuesWhenConnectionsMoveBetweenStates()
    {
        var module = CreateModule();
        var reader = new NpgsqlPoolReader(module);
        using var meter = new Meter("Npgsql");
        const string pool = "state-transition";
        var idle = 0;
        var used = 2;
        meter.CreateObservableUpDownCounter("db.client.connection.count", () => new[]
        {
            new Measurement<int>(idle, new KeyValuePair<string, object?>("db.client.connection.pool.name", pool),
                new KeyValuePair<string, object?>("db.client.connection.state", "idle")),
            new Measurement<int>(used, new KeyValuePair<string, object?>("db.client.connection.pool.name", pool),
                new KeyValuePair<string, object?>("db.client.connection.state", "used"))
        });
        meter.CreateObservableUpDownCounter("db.client.connection.max", () =>
            new Measurement<int>(5, new KeyValuePair<string, object?>("db.client.connection.pool.name", pool)));

        Assert.True(reader.SamplePool(pool));
        var (_, first) = await CollectPoolAsync(module);
        AssertPool(first, pool, idle: 0, used: 2, maximum: 5);

        Assert.True(reader.SamplePool(pool));
        idle = 2;
        used = 0;
        Assert.True(reader.SamplePool(pool));
        var (_, second) = await CollectPoolAsync(module);

        Assert.Equal(4, second.Items.Count);
        AssertPool(second, pool, idle: 2, used: 0, maximum: 5);

        Assert.True(reader.SamplePool(pool));
        used = 4;
        Assert.False(reader.SamplePool(pool));
        Assert.Null(await PoolCollector(module).CollectAsync());
    }

    [Fact]
    public async Task DuplicateOrDisposedDataSourceNeverPublishesAnAmbiguousOrPendingSnapshot()
    {
        var module = CreateModule();
        var reader = new NpgsqlPoolReader(module);

        using (DataSource("duplicate", 2))
        {
            Assert.True(reader.SamplePool("duplicate", "alias"));
            using (DataSource("duplicate", 4))
            {
                Assert.False(reader.SamplePool("duplicate", "alias"));
                Assert.Null(await PoolCollector(module).CollectAsync());
            }

            Assert.True(reader.SamplePool("duplicate", "alias"));
        }

        Assert.False(reader.SamplePool("duplicate", "alias"));
        Assert.Null(await PoolCollector(module).CollectAsync());
    }

    [Fact]
    public void DisabledPoolSamplingOmitsTheCollectorAndSamples()
    {
        using var source = DataSource("disabled", 2);
        var module = CreateModule(poolSamplePeriodMs: 0);

        Assert.False(new NpgsqlPoolReader(module).SamplePool("disabled"));
        Assert.Equal(3, module.GetCollectors().Count());
    }

    private static DbMetricsModule CreateModule(int poolSamplePeriodMs = 5000) => new(
        new DefaultMetricFactory(Options.Create(new MetricOptions())), Options.Create(new DbMetricsOptions
    {
        PoolSamplePeriodMs = poolSamplePeriodMs,
        DefaultTags = new Dictionary<string, string> { ["environment"] = "test" }
    }));

    private static NpgsqlDataSource DataSource(string name, int maxConnections, bool pooling = true) =>
        new NpgsqlDataSourceBuilder($"Host=localhost;Username=test;Database=test;Pooling={pooling};Maximum Pool Size={maxConnections}")
        {
            Name = name
        }.Build();

    private static IMetricCollector PoolCollector(DbMetricsModule module) => module.GetCollectors().ElementAt(1);

    private static async Task<(IMetric Metric, MultiSampleValue Value)> CollectPoolAsync(DbMetricsModule module)
    {
        var metric = Assert.IsAssignableFrom<IMetric>(await PoolCollector(module).CollectAsync());
        Assert.Equal("db.client.pool", metric.Id);
        return (metric, Assert.IsType<MultiSampleValue>(metric.GetValue()));
    }

    private static void AssertPool(MultiSampleValue value, string pool, int idle, int used, int maximum)
    {
        var samples = value.Items.Where(item => item.Tags["pool.name"] == pool)
            .ToDictionary(item => item.Name, item => Assert.IsType<GaugeValue>(item.Value).Value);

        Assert.Equal(4, samples.Count);
        Assert.Equal(idle, samples["idle"]);
        Assert.Equal(used, samples["in_use"]);
        Assert.Equal(idle + used, samples["size"]);
        Assert.Equal(maximum, samples["max"]);
    }
}
