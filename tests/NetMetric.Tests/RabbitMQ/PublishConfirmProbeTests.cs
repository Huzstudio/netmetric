// <copyright file="PublishConfirmProbeTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Metrics.Factories;
using NetMetric.RabbitMQ.Abstractions;
using NetMetric.RabbitMQ.Collectors;
using NetMetric.RabbitMQ.Configurations;
using NetMetric.RabbitMQ.Modules;
using RabbitMQ.Client;
using Xunit;

namespace NetMetric.Tests.RabbitMQ;

public sealed class PublishConfirmProbeTests
{
    [Fact]
    public void PublisherConfirmProbeIsDisabledByDefault()
    {
        var options = new RabbitMqModuleOptions
        {
            EnableConnectionHealth = false,
            EnableChannelCount = false,
            EnableQueueDepth = false,
            EnableConsumerRate = false
        };
        using var module = new RabbitMqModule(CreateFactory(), options, new UnusedConnectionProvider());

        Assert.False(options.EnablePublishConfirmLatency);
        Assert.Empty(module.GetCollectors());
    }

    [Fact]
    public void PublisherConfirmProbeCanBeEnabledExplicitly()
    {
        var options = new RabbitMqModuleOptions
        {
            EnableConnectionHealth = false,
            EnableChannelCount = false,
            EnableQueueDepth = false,
            EnablePublishConfirmLatency = true,
            EnableConsumerRate = false
        };
        using var module = new RabbitMqModule(CreateFactory(), options, new UnusedConnectionProvider());

        Assert.IsType<PublishConfirmLatencyCollector>(Assert.Single(module.GetCollectors()));
    }

    private static DefaultMetricFactory CreateFactory() => new(Options.Create(new MetricOptions()));

    private sealed class UnusedConnectionProvider : IRabbitMqConnectionProvider
    {
        public Task<IConnection> GetOrCreateConnectionAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("Unexpected AMQP connection.");

        public Task<IChannel> CreateChannelAsync(CreateChannelOptions? options = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("Unexpected AMQP channel.");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
