// <copyright file="ConsumerRateCollector.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Text.Json;

namespace NetMetric.RabbitMQ.Collectors;

/// <summary>
/// Collects the broker-reported per-queue message delivery rate in messages per second.
/// </summary>
/// <remarks>
/// The RabbitMQ management plugin reports a combined rate for deliveries to consumers and
/// messages fetched by polling clients. Redeliveries are included. Queues with unavailable
/// statistics are omitted from the collection.
/// </remarks>
public sealed class ConsumerRateCollector : IMetricCollector, IModuleLifecycle
{
    private static readonly double[] DefaultQuantiles = { 0.5, 0.9, 0.99 };

    private readonly IMetricFactory _factory;
    private readonly string _prefix;
    private readonly HttpClient? _client;
    private readonly (string Name, Uri Endpoint)[] _queues = [];

    /// <summary>
    /// Initializes a compatibility collector that returns no samples.
    /// </summary>
    /// <param name="f">The metric factory.</param>
    /// <param name="provider">The legacy AMQP connection provider.</param>
    /// <param name="prefix">The metric identifier prefix.</param>
    /// <param name="queues">The configured queues.</param>
    [Obsolete("Configure the RabbitMQ management HTTP endpoint to collect message delivery rates.")]
    public ConsumerRateCollector(IMetricFactory f, IRabbitMqConnectionProvider provider, string prefix, IEnumerable<string> queues)
    {
        _factory = f ?? throw new ArgumentNullException(nameof(f));
        ArgumentNullException.ThrowIfNull(provider);
        _prefix = string.IsNullOrWhiteSpace(prefix) ? "rabbitmq" : prefix;
    }

    /// <summary>
    /// Initializes a collector that reads queue statistics from the RabbitMQ management plugin.
    /// </summary>
    /// <param name="f">The metric factory.</param>
    /// <param name="client">The caller-owned HTTP client configured with management API credentials.</param>
    /// <param name="managementEndpoint">The management base URI, including any proxy path prefix.</param>
    /// <param name="virtualHost">The virtual host containing the queues.</param>
    /// <param name="prefix">The metric identifier prefix.</param>
    /// <param name="queues">The configured queues.</param>
    public ConsumerRateCollector(IMetricFactory f, HttpClient client, Uri managementEndpoint, string virtualHost,
        string prefix, IEnumerable<string> queues)
    {
        _factory = f ?? throw new ArgumentNullException(nameof(f));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        ArgumentNullException.ThrowIfNull(managementEndpoint);
        ArgumentException.ThrowIfNullOrEmpty(virtualHost);
        ArgumentNullException.ThrowIfNull(queues);

        if (!managementEndpoint.IsAbsoluteUri || managementEndpoint.Scheme is not ("http" or "https") ||
            managementEndpoint.UserInfo.Length != 0 || managementEndpoint.Query.Length != 0 || managementEndpoint.Fragment.Length != 0)
        {
            throw new ArgumentException("Expected an HTTP(S) base URI without credentials, query or fragment.", nameof(managementEndpoint));
        }

        _prefix = string.IsNullOrWhiteSpace(prefix) ? "rabbitmq" : prefix;
        var basePath = managementEndpoint.AbsoluteUri.TrimEnd('/') + "/api/queues/" + EscapeSegment(virtualHost);
        var uriOptions = new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true };
        _queues = queues.Where(q => !string.IsNullOrWhiteSpace(q)).Distinct(StringComparer.Ordinal)
            .Select(q => (q, new Uri(basePath + "/" + EscapeSegment(q), uriOptions))).ToArray();
    }

    /// <inheritdoc/>
    public void OnInit() { }

    /// <inheritdoc/>
    public void OnBeforeCollect() { }

    /// <inheritdoc/>
    public void OnAfterCollect() { }

    /// <inheritdoc/>
    public void OnDispose() { }

    /// <summary>
    /// Samples the available delivery rates for the configured queues.
    /// </summary>
    /// <param name="ct">A token to observe for cancellation.</param>
    /// <returns>A multi-gauge with the available rates, or <see langword="null"/> if none are available.</returns>
    public async Task<IMetric?> CollectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_client is null)
            return null;

        IMultiGauge? rates = null;
        foreach (var (queue, endpoint) in _queues)
        {
            var rate = await ReadRateAsync(_client, endpoint, ct).ConfigureAwait(false);
            if (rate is not { } value)
                continue;

            rates ??= _factory.MultiGauge($"{_prefix}.consumer.rate", "RabbitMQ Consumer Rate (msg/s)")
                .WithResetOnGet(false).Build();
            rates.AddSibling($"{_prefix}.consumer.rate.{queue}", $"Consumer Rate {queue}", value,
                new Dictionary<string, string> { [RabbitMqTagKeys.Queue] = queue });
        }

        ct.ThrowIfCancellationRequested();
        return rates;
    }

    private static async Task<double?> ReadRateAsync(HttpClient client, Uri endpoint, CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync(endpoint, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);

            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message_stats", out var stats) &&
                stats.ValueKind == JsonValueKind.Object && stats.TryGetProperty("deliver_get_details", out var details) &&
                details.ValueKind == JsonValueKind.Object && details.TryGetProperty("rate", out var rate) &&
                rate.ValueKind == JsonValueKind.Number && rate.TryGetDouble(out var value) && double.IsFinite(value) && value >= 0
                ? value : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static string EscapeSegment(string value) =>
        value is "." or ".." ? value.Replace(".", "%2E", StringComparison.Ordinal) : Uri.EscapeDataString(value);

    /// <summary>
    /// Creates a summary metric with the specified quantiles.
    /// </summary>
    /// <param name="id">The metric identifier.</param>
    /// <param name="name">The human-readable metric name.</param>
    /// <param name="quantiles">The requested quantiles (defaults to 0.5/0.9/0.99 when null).</param>
    /// <param name="tags">Optional tags to associate with the metric.</param>
    /// <param name="resetOnGet">Whether the metric should reset on scrape.</param>
    /// <returns>A configured <see cref="ISummaryMetric"/> instance.</returns>
    /// <remarks>
    /// This helper delegates to <see cref="IMetricFactory.Summary(string, string)"/> and applies the provided
    /// quantiles. The <paramref name="tags"/> and <paramref name="resetOnGet"/> parameters are accepted to satisfy
    /// the <see cref="IMetricCollector"/> contract; their handling depends on the factory implementation.
    /// </remarks>
    ISummaryMetric IMetricCollector.CreateSummary(
        string id,
        string name,
        IEnumerable<double> quantiles,
        IReadOnlyDictionary<string, string>? tags,
        bool resetOnGet)
    {
        var q = quantiles?.ToArray() ?? DefaultQuantiles;
        return _factory.Summary(id, name).WithQuantiles(q).Build();
    }

    /// <summary>
    /// Creates a bucket histogram metric with the specified upper bounds.
    /// </summary>
    /// <param name="id">The metric identifier.</param>
    /// <param name="name">The human-readable metric name.</param>
    /// <param name="bucketUpperBounds">Inclusive upper bounds for buckets, in ascending order.</param>
    /// <param name="tags">Optional tags to associate with the metric.</param>
    /// <returns>A configured <see cref="IBucketHistogramMetric"/> instance.</returns>
    /// <remarks>
    /// This helper delegates to <see cref="IMetricFactory.Histogram(string, string)"/> and applies the provided bounds.
    /// The handling of <paramref name="tags"/> depends on the factory implementation.
    /// </remarks>
    IBucketHistogramMetric IMetricCollector.CreateBucketHistogram(
        string id,
        string name,
        IEnumerable<double> bucketUpperBounds,
        IReadOnlyDictionary<string, string>? tags)
    {
        var bounds = bucketUpperBounds?.ToArray() ?? Array.Empty<double>();
        return _factory.Histogram(id, name).WithBounds(bounds).Build();
    }
}
