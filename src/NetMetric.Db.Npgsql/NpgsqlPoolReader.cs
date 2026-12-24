// <copyright file="NpgsqlPoolReader.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.Metrics;
using NetMetric.Abstractions;
using NetMetric.Db.Modules;
using Npgsql;

namespace NetMetric.Db.Npgsql;

/// <summary>
/// Samples named Npgsql connection pools through the driver's observable meter instruments.
/// </summary>
/// <remarks>
/// Assign each data source a unique name with <c>NpgsqlDataSourceBuilder.Name</c>.
/// Only the caller's logical pool name is published with NetMetric samples.
/// </remarks>
public sealed class NpgsqlPoolReader
{
    private const string LegacyUsage = "db.client.connections.usage";
    private const string LegacyMax = "db.client.connections.max";
    private const string ConnectionCount = "db.client.connection.count";
    private const string ConnectionMax = "db.client.connection.max";

    private readonly DbMetricsModule _module;

    /// <summary>
    /// Initializes the reader for the database metrics module that publishes pool statistics.
    /// </summary>
    /// <param name="module">The database metrics module.</param>
    public NpgsqlPoolReader(DbMetricsModule module) =>
        _module = module ?? throw new ArgumentNullException(nameof(module));

    /// <summary>
    /// Samples idle, in-use, total and maximum connections for a named pool.
    /// </summary>
    /// <param name="poolName">The unique name assigned to the data source builder.</param>
    /// <param name="logicalName">The name to export. Defaults to <paramref name="poolName"/>.</param>
    /// <returns>Whether a complete and unambiguous snapshot was available.</returns>
    public bool SamplePool(string poolName, string? logicalName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(poolName);
        logicalName ??= poolName;
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalName);
        if (!_module.PoolMetricsEnabled)
            return false;

        var readings = new Dictionary<string, int>(StringComparer.Ordinal);
        var ambiguous = false;
        using var listener = new MeterListener();
        listener.InstrumentPublished = static (instrument, target) =>
        {
            if (instrument is ObservableUpDownCounter<int> && instrument.Meter.Name == "Npgsql" &&
                instrument.Name is LegacyUsage or LegacyMax or ConnectionCount or ConnectionMax)
            {
                target.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) =>
        {
            string? name = null;
            string? state = null;
            foreach (var tag in tags)
            {
                if (tag.Key is "pool.name" or "db.client.connection.pool.name")
                    name = tag.Value as string;
                else if (tag.Key is "state" or "db.client.connection.state")
                    state = tag.Value as string;
            }

            if (!string.Equals(name, poolName, StringComparison.Ordinal))
                return;

            var kind = instrument.Name is LegacyMax or ConnectionMax ? "max" : state switch
            {
                "idle" => "idle",
                "used" => "in_use",
                _ => null
            };
            if (kind is not null && (value < 0 || !readings.TryAdd(kind, value)))
                ambiguous = true;
        });

        listener.Start();
        listener.RecordObservableInstruments();

        if (ambiguous || !readings.TryGetValue("idle", out var idle) ||
            !readings.TryGetValue("in_use", out var used) || !readings.TryGetValue("max", out var maximum) ||
            (long)idle + used > maximum)
        {
            _module.SetPoolSamples(logicalName, []);
            return false;
        }

        var tags = new Dictionary<string, string> { ["db.system"] = "postgresql", ["pool.name"] = logicalName };
        _module.SetPoolSamples(logicalName,
        [
            SampleValue("idle", idle),
            SampleValue("in_use", used),
            SampleValue("size", (long)idle + used),
            SampleValue("max", maximum)
        ]);
        return true;

        MultiSampleItem SampleValue(string name, long value) =>
            new($"{logicalName}.{name}", name, tags, new GaugeValue(value));
    }

    /// <summary>
    /// Retains the legacy static sampling entry point.
    /// </summary>
    /// <param name="ds">The legacy data source argument.</param>
    /// <param name="logicalName">The legacy pool name argument.</param>
    [Obsolete("Use an NpgsqlPoolReader instance and SamplePool with the data source builder's explicit name.")]
    public static void Sample(NpgsqlDataSource ds, string? logicalName = null)
    {
        _ = (ds, logicalName);
    }
}
