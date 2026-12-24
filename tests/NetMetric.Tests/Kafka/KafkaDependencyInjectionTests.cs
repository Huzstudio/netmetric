// <copyright file="KafkaDependencyInjectionTests.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Kafka.DependencyInjection;
using NetMetric.Kafka.Modules;
using NetMetric.Metrics.Factories;
using Xunit;

namespace NetMetric.Tests.Kafka;

public sealed class KafkaDependencyInjectionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RegistersKafkaAlongsideExistingModulesAndOnlyOnce(bool registerExistingFirst)
    {
        var services = new ServiceCollection();
        var existingModule = new ExistingModule();
        services.AddSingleton<IMetricFactory>(_ => new DefaultMetricFactory(Options.Create(new MetricOptions())));

        if (registerExistingFirst)
        {
            services.AddSingleton<IModule>(existingModule);
        }

        services.AddNetMetricKafka();

        if (!registerExistingFirst)
        {
            services.AddSingleton<IModule>(existingModule);
        }

        services.AddNetMetricKafka();

        using var provider = services.BuildServiceProvider();
        var modules = provider.GetServices<IModule>().ToArray();

        Assert.Equal(2, modules.Length);
        Assert.Contains(existingModule, modules);
        Assert.IsType<KafkaModule>(Assert.Single(modules.OfType<KafkaModule>()));
    }

    private sealed class ExistingModule : IModule
    {
        public string Name => "existing";

        public IEnumerable<IMetricCollector> GetCollectors() => Array.Empty<IMetricCollector>();
    }
}
