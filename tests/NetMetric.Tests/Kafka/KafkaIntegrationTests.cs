// <copyright file="KafkaIntegrationTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Confluent.Kafka;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Kafka.Adapters;
using NetMetric.Kafka.Collectors;
using NetMetric.Kafka.Configurations;
using NetMetric.Kafka.DependencyInjection;
using NetMetric.Kafka.Statistics;
using NetMetric.Metrics.Factories;
using NetMetric.Tests.Integration;
using Xunit;

namespace NetMetric.Tests.Kafka;

[Trait("Category", "BackendIntegration")]
public sealed class KafkaIntegrationTests
{
    private const string BootstrapServersSetting = "NETMETRIC_KAFKA_BOOTSTRAP_SERVERS";
    private const string ClientId = "netmetric-integration-producer";

    [BackendFact(BootstrapServersSetting)]
    public async Task CollectsRealProducerStatistics()
    {
        var bootstrapServers = BackendFactAttribute.GetSetting(BootstrapServersSetting);
        var startedAt = DateTimeOffset.UtcNow;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var sink = new KafkaStatisticsSink();
        var topic = $"netmetric.integration.{Guid.NewGuid():N}";

        var config = new ProducerConfig
        {
            BootstrapServers = bootstrapServers,
            ClientId = ClientId,
            StatisticsIntervalMs = 1_000,
            MessageTimeoutMs = 5_000,
            SocketTimeoutMs = 5_000
        };

        using var producer = new ProducerBuilder<Null, string>(config)
            .WithNetMetricStatistics(sink)
            .Build();

        var delivery = await producer.ProduceAsync(topic, new Message<Null, string> { Value = "integration" }, ct);
        Assert.Equal(PersistenceStatus.Persisted, delivery.Status);

        while (!sink.TryGet(out _, out _))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }

        var source = new ConfluentKafkaStatsSource(ClientId, "producer", sink);
        var snapshot = source.TryGetSnapshot();
        Assert.NotNull(snapshot);
        Assert.True(snapshot.Timestamp >= startedAt);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.BrokerName));
        Assert.NotEqual("?", snapshot.BrokerName);

        var collector = new KafkaClientStatsCollector(
            source,
            new DefaultMetricFactory(Options.Create(new MetricOptions())),
            new KafkaModuleOptions());
        var metric = await collector.CollectAsync(ct);

        Assert.NotNull(metric);
        Assert.Equal($"kafka.producer.{ClientId}.latency.p95", metric.Id);
        Assert.IsType<GaugeValue>(metric.GetValue());
    }
}
