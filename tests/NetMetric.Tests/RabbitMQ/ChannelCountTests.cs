// <copyright file="ChannelCountTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;
using System.Reflection;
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

public sealed class ChannelCountTests
{
    [Fact]
    public async Task ManagementApiAddsClusterWideOpenChannelCount()
    {
        using var client = new HttpClient(new OverviewApi((request, _) =>
        {
            Assert.Equal("https://rabbit.example/management/api/overview", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"object_totals":{"channels":37}}""")
            });
        }));
        await using var provider = new ConnectionProvider();
        using var module = new RabbitMqModule(CreateFactory(), new RabbitMqModuleOptions
        {
            EnableConnectionHealth = false,
            EnableChannelCount = true,
            EnableQueueDepth = false,
            EnablePublishConfirmLatency = false,
            EnableConsumerRate = false,
            ManagementApiEndpoint = new Uri("https://rabbit.example/management/")
        }, provider, client);

        var metric = await Assert.Single(module.GetCollectors()).CollectAsync();
        var samples = Assert.IsType<MultiSampleValue>(metric!.GetValue()).Items;
        var open = Assert.Single(samples, item => item.Id == "rabbitmq.channels.open");

        Assert.Equal(37d, Assert.IsType<GaugeValue>(open.Value).Value);
        Assert.Equal("cluster", open.Tags["scope"]);
    }

    [Fact]
    public async Task MissingManagementChannelTotalKeepsConnectionMetrics()
    {
        using var client = new HttpClient(new OverviewApi((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") })));
        await using var provider = new ConnectionProvider();
        var collector = new ChannelCountCollector(CreateFactory(), provider, client,
            new Uri("https://rabbit.example/management"));

        var metric = await collector.CollectAsync();
        var samples = Assert.IsType<MultiSampleValue>(metric!.GetValue()).Items;

        Assert.Contains(samples, item => item.Id == "rabbitmq.channels.connection_open");
        Assert.Contains(samples, item => item.Id == "rabbitmq.channels.channel_max");
        Assert.DoesNotContain(samples, item => item.Id == "rabbitmq.channels.open");
    }

    private static DefaultMetricFactory CreateFactory() => new(Options.Create(new MetricOptions()));

    private sealed class OverviewApi(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class ConnectionProvider : IRabbitMqConnectionProvider
    {
        private readonly IConnection _connection = DispatchProxy.Create<IConnection, ConnectionProxy>();

        public Task<IConnection> GetOrCreateConnectionAsync(CancellationToken ct = default) => Task.FromResult(_connection);

        public Task<IChannel> CreateChannelAsync(CreateChannelOptions? options = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("Unexpected AMQP channel.");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class ConnectionProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_IsOpen" => true,
            "get_ChannelMax" => (ushort)256,
            _ => null
        };
    }
}
