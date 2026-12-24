// <copyright file="IModuleMetricSource.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.CodeAnalysis;

namespace NetMetric.Abstractions;

/// <summary>
/// Adapts a module that does not expose collectors through the standard module contract.
/// </summary>
public interface IModuleMetricSource
{
    /// <summary>
    /// Returns metrics from a supported module, or an empty sequence if the module is unsupported.
    /// </summary>
    [RequiresUnreferencedCode("A compatibility adapter may discover members through reflection.")]
    Task<IEnumerable<IMetric>> CollectAsync(IModule module, CancellationToken ct);
}
