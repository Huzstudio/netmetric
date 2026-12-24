// <copyright file="ConsumerRateTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Net;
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

public sealed class ConsumerRateTests
{
    [Fact]
    public async Task ModuleReadsBrokerRateIndependentOfBacklogAndConsumerCount()
    {
        var calls = new List<string>();
        var replies = new Queue<string>(
        [
            """{"messages_ready":10,"consumers":2,"message_stats":{"deliver_get":100,"deliver_get_details":{"rate":12.5}}}""",
            """{"messages_ready":99,"consumers":20,"message_stats":{"deliver_get":3,"deliver_get_details":{"rate":0}}}"""
        ]);
        using var client = new HttpClient(new QueueApi((request, _) =>
        {
            calls.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Reply(replies.Dequeue()));
        }));
        await using var provider = new UnusedConnectionProvider();
        using var module = new RabbitMqModule(CreateFactory(), ModuleOptions(["in/out #1", "in/out #1"]), provider, client);
        var collector = Assert.IsType<ConsumerRateCollector>(Assert.Single(module.GetCollectors()));

        var first = await collector.CollectAsync();
        var second = await collector.CollectAsync();

        Assert.Equal("rabbitmq.consumer.rate", first!.Id);
        Assert.Equal(12.5, Value(Item(first)));
        Assert.Equal(0d, Value(Item(second)));
        Assert.Equal("in/out #1", Item(first).Tags[RabbitMqTagKeys.Queue]);
        Assert.Equal(2, calls.Count);
        Assert.All(calls, uri => Assert.Equal("https://rabbit.example/management/api/queues/%2F/in%2Fout%20%231", uri));
    }

    [Fact]
    public async Task UnavailableQueuesDoNotHideHealthyQueues()
    {
        using var client = new HttpClient(new QueueApi((request, _) => Task.FromResult(
            request.RequestUri!.AbsoluteUri.Split('/')[^1] switch
            {
                "missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "invalid" => Reply("{broken"),
                "nostats" => Reply("""{"messages_ready":42,"message_stats":{}}"""),
                "negative" => Reply("""{"message_stats":{"deliver_get_details":{"rate":-5}}}"""),
                "healthy" => Reply("""{"message_stats":{"deliver_get_details":{"rate":3.25}}}"""),
                _ => throw new InvalidOperationException()
            })));
        await using var provider = new UnusedConnectionProvider();
        using var module = new RabbitMqModule(CreateFactory(),
            ModuleOptions(["missing", "invalid", "nostats", "negative", "healthy"]), provider, client);

        var collector = Assert.Single(module.GetCollectors());
        var item = Item(await collector.CollectAsync());

        Assert.Equal(3.25, Value(item));
        Assert.Equal("healthy", item.Tags[RabbitMqTagKeys.Queue]);
    }

    [Fact]
    public async Task MissingStatisticsAfterSuccessProduceNoMetricAndCancellationPropagates()
    {
        var call = 0;
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new QueueApi(async (_, ct) =>
        {
            switch (++call)
            {
                case 1:
                    return Reply("""{"message_stats":{"deliver_get_details":{"rate":2}}}""");
                case 2:
                    throw new HttpRequestException("Management endpoint disconnected.");
                default:
                    requestStarted.SetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    throw new InvalidOperationException();
            }
        }));
        await using var provider = new UnusedConnectionProvider();
        using var module = new RabbitMqModule(CreateFactory(), ModuleOptions(["orders"]), provider, client);
        var collector = Assert.Single(module.GetCollectors());

        Assert.NotNull(await collector.CollectAsync());
        Assert.Null(await collector.CollectAsync());

        using var cancellation = new CancellationTokenSource();
        var pending = collector.CollectAsync(cancellation.Token);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task ModuleOmitsConsumerRateWithoutManagementEndpoint()
    {
        await using var provider = new UnusedConnectionProvider();
        using var module = new RabbitMqModule(CreateFactory(), ModuleOptions(["orders"], configureManagement: false), provider);

        Assert.Empty(module.GetCollectors());
    }

    private static DefaultMetricFactory CreateFactory() => new(Options.Create(new MetricOptions()));

    private static RabbitMqModuleOptions ModuleOptions(string[] queues, bool configureManagement = true) => new()
    {
        EnableConnectionHealth = false,
        EnableChannelCount = false,
        EnableQueueDepth = false,
        EnablePublishConfirmLatency = false,
        ConsumerRateManagementEndpoint = configureManagement ? new Uri("https://rabbit.example/management/") : null,
        QueueNames = queues
    };

    private static MultiSampleItem Item(IMetric? metric) =>
        Assert.Single(Assert.IsType<MultiSampleValue>(metric!.GetValue()).Items);

    private static double Value(MultiSampleItem item) => Assert.IsType<GaugeValue>(item.Value).Value;

    private static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json)
    };

    private sealed class QueueApi(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class UnusedConnectionProvider : IRabbitMqConnectionProvider
    {
        public Task<IConnection> GetOrCreateConnectionAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("Unexpected AMQP connection.");

        public Task<IChannel> CreateChannelAsync(CreateChannelOptions? options = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("Unexpected AMQP channel.");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
