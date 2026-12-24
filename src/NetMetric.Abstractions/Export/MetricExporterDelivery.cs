// <copyright file="MetricExporterDelivery.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Abstractions;

/// <summary>
/// Identifies exporters with a transport or queue lifecycle of their own.
/// </summary>
internal interface IManagedMetricExporter : IMetricExporter;

/// <summary>
/// Identifies exporters that already retry at request granularity. A shared sender must not replay their entire batch.
/// </summary>
internal interface IRequestRetryMetricExporter : IMetricExporter;

internal interface ICompositeMetricExporter : IMetricExporter
{
    IReadOnlyList<IMetricExporter> Destinations { get; }
}
