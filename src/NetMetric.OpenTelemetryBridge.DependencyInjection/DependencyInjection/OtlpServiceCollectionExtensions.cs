// <copyright file="OtlpServiceCollectionExtensions.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetMetric.Abstractions;
using NetMetric.DependencyInjection;
using NetMetric.OpenTelemetryBridge.Configurations;
using NetMetric.OpenTelemetryBridge.DependencyInjection.Hosting;
using NetMetric.OpenTelemetryBridge.Internal;

namespace NetMetric.OpenTelemetryBridge.DependencyInjection;

/// <summary>
/// Registers direct OTLP export for the NetMetric collection pipeline.
/// </summary>
public static class OtlpServiceCollectionExtensions
{
    private const string ClientName = "NetMetric.Otlp";
    private static readonly Action<ILogger, string, Exception?> QueueWarning = LoggerMessage.Define<string>(
        LogLevel.Warning, new EventId(1, "OtlpQueueWarning"), "{QueueMessage}");

    /// <summary>
    /// Adds a direct OTLP exporter for the configured NetMetric metric manager.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Configures the metrics endpoint and resource.</param>
    /// <param name="configureClient">Optionally configures the HTTP client, including authentication headers.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddNetMetricOtlpExporter(
        this IServiceCollection services,
        Action<OtlpExporterOptions>? configure = null,
        Action<HttpClient>? configureClient = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(OtlpMetricExporter)))
            return services;

        var options = new OtlpExporterOptions();
        configure?.Invoke(options);
        if (!Enum.IsDefined(options.Protocol))
            throw new ArgumentException("The OTLP protocol is not supported.", nameof(configure));
        if (options.Endpoint is not { IsAbsoluteUri: true, Scheme: "http" or "https" } endpoint)
            throw new ArgumentException("An absolute HTTP or HTTPS metrics endpoint is required.", nameof(configure));
        if (options.Protocol == OtlpExportProtocol.Grpc && endpoint.PathAndQuery != "/")
            throw new ArgumentException("The gRPC endpoint must be a collector origin without a path or query.", nameof(configure));
        ArgumentNullException.ThrowIfNull(options.Resource);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSeriesPerBatch);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxPayloadBytes);
        OtlpRetryPolicy.Validate(options);
        OtlpActiveSeriesBudget.Validate(options);
        OtlpSendQueue.Validate(options);

        services.AddNetMetricCore();
        services.AddHttpClient(ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.MaxResponseContentBufferSize = 65536;
            configureClient?.Invoke(client);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

        services.TryAddSingleton(provider =>
        {
            var logger = provider.GetService<ILogger<OtlpMetricExporter>>();
            return new OtlpMetricExporter(provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName), options,
                provider.GetService<TimeProvider>(), logger is null ? null : message => QueueWarning(logger, message, null));
        });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMetricExporter, OtlpMetricExporter>(
            provider => provider.GetRequiredService<OtlpMetricExporter>()));
        if (options.QueueCapacity > 0)
            services.AddHostedService<OtlpQueueLifetimeService>();

        return services;
    }
}
