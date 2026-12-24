// <copyright file="LegacyPrometheusModuleSource.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics.CodeAnalysis;
using NetMetric.Abstractions;

namespace NetMetric.Export.Prometheus.AspNetCore.Services;

/// <summary>
/// Preserves support for Prometheus modules that predate the collector contract.
/// </summary>
public sealed class LegacyPrometheusModuleSource : IModuleMetricSource
{
    /// <inheritdoc/>
    [RequiresUnreferencedCode("Legacy module collection methods are discovered through reflection.")]
    public async Task<IEnumerable<IMetric>> CollectAsync(IModule module, CancellationToken ct)
    {
        var type = module.GetType();
        if (TryInvokeSync(module, type, "GetMetrics", out var metrics)
            || TryInvokeSync(module, type, "Collect", out metrics)
            || TryInvokeSync(module, type, "Snapshot", out metrics)
            || TryInvokeSync(module, type, "Enumerate", out metrics))
            return metrics ?? [];

        if (TryInvokeAsync(module, type, "CollectAsync", ct, out var task)
            || TryInvokeAsync(module, type, "CaptureAsync", ct, out task))
            return await task!.ConfigureAwait(false) ?? [];

        return [];
    }

    /// <summary>
    /// Tries to invoke a synchronous, parameterless method returning <see cref="IEnumerable{T}"/> of <see cref="IMetric"/>.
    /// </summary>
    /// <param name="module">The module instance to invoke on.</param>
    /// <param name="type">The runtime type of <paramref name="module"/>. Public methods must be preserved when trimming.</param>
    /// <param name="methodName">The public instance method name to invoke.</param>
    /// <param name="result">Returned metrics if the call succeeded; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the method was found and returned a compatible result; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="module"/> or <paramref name="type"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="methodName"/> is <see langword="null"/> or empty.</exception>
    [RequiresUnreferencedCode("Uses reflection. Ensure the target public method is preserved under trimming.")]
    private static bool TryInvokeSync(
        IModule module,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
        string methodName,
        out IEnumerable<IMetric>? result)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentException.ThrowIfNullOrEmpty(methodName);

        result = null;

        var mi = type.GetMethod(methodName, Type.EmptyTypes);
        if (mi is null || !typeof(IEnumerable<IMetric>).IsAssignableFrom(mi.ReturnType))
        {
            return false;
        }

        var ret = mi.Invoke(module, null);
        result = ret as IEnumerable<IMetric>;
        return result is not null;
    }

    /// <summary>
    /// Tries to invoke an asynchronous method returning <see cref="Task{TResult}"/> where <c>TResult</c> is
    /// <see cref="IEnumerable{T}"/> of <see cref="IMetric"/>, optionally accepting a single <see cref="CancellationToken"/>.
    /// </summary>
    /// <param name="module">The module instance to invoke on.</param>
    /// <param name="type">The runtime type of <paramref name="module"/>. Public methods must be preserved when trimming.</param>
    /// <param name="methodName">The public instance method name to invoke.</param>
    /// <param name="ct">Cancellation token to pass if the method declares a single <see cref="CancellationToken"/> parameter.</param>
    /// <param name="result">Returned task if the call succeeded; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the method was found and returned a compatible task; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="module"/> or <paramref name="type"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="methodName"/> is <see langword="null"/> or empty.</exception>
    [RequiresUnreferencedCode("Uses reflection. Ensure the target public method is preserved under trimming.")]
    private static bool TryInvokeAsync(
        IModule module,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
        string methodName,
        CancellationToken ct,
        out Task<IEnumerable<IMetric>>? result)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentException.ThrowIfNullOrEmpty(methodName);

        result = null;

        var mi = type.GetMethod(methodName, [typeof(CancellationToken)])
            ?? type.GetMethod(methodName, Type.EmptyTypes);
        if (mi is null || !typeof(Task<IEnumerable<IMetric>>).IsAssignableFrom(mi.ReturnType))
            return false;

        var args = mi.GetParameters().Length == 0 ? null : new object[] { ct };
        var ret = mi.Invoke(module, args);
        result = ret as Task<IEnumerable<IMetric>>;
        return result is not null;
    }

}
