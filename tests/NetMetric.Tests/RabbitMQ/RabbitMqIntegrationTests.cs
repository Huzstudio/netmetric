// <copyright file="RabbitMqIntegrationTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Metrics.Factories;
using NetMetric.RabbitMQ.Abstractions;
using NetMetric.RabbitMQ.Collectors;
using NetMetric.RabbitMQ.Configurations;
using NetMetric.RabbitMQ.Modules;
using NetMetric.Tests.Integration;
using RabbitMQ.Client;
using Xunit;

namespace NetMetric.Tests.RabbitMQ;

[Trait("Category", "BackendIntegration")]
public sealed class RabbitMqIntegrationTests
{
    private const string AmqpUriSetting = "NETMETRIC_RABBITMQ_AMQP_URI";
    private const string ManagementUriSetting = "NETMETRIC_RABBITMQ_MANAGEMENT_URI";

    [BackendFact(AmqpUriSetting, ManagementUriSetting)]
    public async Task ExportsDeliveryRateAfterFetchingAndAcknowledgingRealMessages()
    {
        var connectionFactory = new ConnectionFactory
        {
            Uri = new Uri(BackendFactAttribute.GetSetting(AmqpUriSetting)),
            AutomaticRecoveryEnabled = false
        };
        var managementUri = new Uri(BackendFactAttribute.GetSetting(ManagementUriSetting));
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var credentials = $"{connectionFactory.UserName}:{connectionFactory.Password}";
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        await using var connection = await connectionFactory.CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        var queue = $"netmetric.integration.{Guid.NewGuid():N}";
        await channel.QueueDeclareAsync(queue, durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);

        var collector = new ConsumerRateCollector(new DefaultMetricFactory(Options.Create(new MetricOptions())),
            client, managementUri, connectionFactory.VirtualHost, "rabbitmq", [queue]);
        var payload = "netmetric delivery"u8.ToArray();
        var started = Stopwatch.GetTimestamp();

        // Management rates are updated periodically. Keep deliveries active while the broker samples them.
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(45))
        {
            await channel.BasicPublishAsync(string.Empty, queue, payload, ct);
            var delivery = await channel.BasicGetAsync(queue, autoAck: false, cancellationToken: ct);
            Assert.NotNull(delivery);
            Assert.Equal(payload, delivery.Body.ToArray());
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken: ct);

            var metric = await collector.CollectAsync(ct);
            if (metric is not null)
            {
                Assert.Equal("rabbitmq.consumer.rate", metric.Id);
                var sample = Assert.Single(Assert.IsType<MultiSampleValue>(metric.GetValue()).Items);
                Assert.Equal(queue, sample.Tags[RabbitMqTagKeys.Queue]);
                var value = Assert.IsType<GaugeValue>(sample.Value).Value;
                Assert.True(double.IsFinite(value) && value >= 0);
                if (value > 0)
                    return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }

        Assert.Fail("The management API did not report a positive queue delivery rate after live AMQP traffic.");
    }

    [BackendFact(AmqpUriSetting)]
    public async Task PublisherConfirmProbePublishesToAndDeletesTemporaryQueue()
    {
        var connectionFactory = new ConnectionFactory
        {
            Uri = new Uri(BackendFactAttribute.GetSetting(AmqpUriSetting)),
            AutomaticRecoveryEnabled = false
        };
        await using var connection = await connectionFactory.CreateConnectionAsync();
        await using var provider = new ExistingConnectionProvider(connection);
        using var module = new RabbitMqModule(new DefaultMetricFactory(Options.Create(new MetricOptions())),
            new RabbitMqModuleOptions
            {
                EnableConnectionHealth = false,
                EnableChannelCount = false,
                EnableQueueDepth = false,
                EnablePublishConfirmLatency = true,
                EnableConsumerRate = false
            }, provider);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var metric = await Assert.Single(module.GetCollectors()).CollectAsync(timeout.Token);

        Assert.Equal("rabbitmq.publish.confirm.last_ms", metric!.Id);
        var value = Assert.IsType<GaugeValue>(metric.GetValue()).Value;
        Assert.True(double.IsFinite(value) && value > 0);
    }

    [BackendFact(AmqpUriSetting, ManagementUriSetting)]
    public async Task ReportsOpenChannelCountFromManagementApi()
    {
        var connectionFactory = new ConnectionFactory
        {
            Uri = new Uri(BackendFactAttribute.GetSetting(AmqpUriSetting)),
            AutomaticRecoveryEnabled = false
        };
        var managementUri = new Uri(BackendFactAttribute.GetSetting(ManagementUriSetting));
        var credentials = $"{connectionFactory.UserName}:{connectionFactory.Password}";
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));

        await using var connection = await connectionFactory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        await using var provider = new ExistingConnectionProvider(connection);
        using var module = new RabbitMqModule(new DefaultMetricFactory(Options.Create(new MetricOptions())),
            new RabbitMqModuleOptions
            {
                EnableConnectionHealth = false,
                EnableChannelCount = true,
                EnableQueueDepth = false,
                EnablePublishConfirmLatency = false,
                EnableConsumerRate = false,
                ManagementApiEndpoint = managementUri
            }, provider, client);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var collector = Assert.Single(module.GetCollectors());
        var started = Stopwatch.GetTimestamp();
        var openChannelCount = 0d;
        var scope = string.Empty;
        do
        {
            var metric = await collector.CollectAsync(timeout.Token);
            var openChannels = Assert.Single(Assert.IsType<MultiSampleValue>(metric!.GetValue()).Items,
                item => item.Id == "rabbitmq.channels.open");
            openChannelCount = Assert.IsType<GaugeValue>(openChannels.Value).Value;
            scope = openChannels.Tags["scope"];

            if (openChannelCount >= 1)
                break;

            // The Management API overview totals are refreshed periodically after new connections open.
            await Task.Delay(TimeSpan.FromMilliseconds(250), timeout.Token);
        }
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10));

        Assert.True(openChannelCount >= 1);
        Assert.Equal("cluster", scope);
    }

    private sealed class ExistingConnectionProvider(IConnection connection) : IRabbitMqConnectionProvider
    {
        public Task<IConnection> GetOrCreateConnectionAsync(CancellationToken ct = default) => Task.FromResult(connection);

        public Task<IChannel> CreateChannelAsync(CreateChannelOptions? options = null, CancellationToken ct = default) =>
            connection.CreateChannelAsync(options, ct);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
