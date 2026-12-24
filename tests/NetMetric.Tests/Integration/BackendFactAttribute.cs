// <copyright file="BackendFactAttribute.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Xunit;

namespace NetMetric.Tests.Integration;

/// <summary>
/// Skips a backend test on workstations without its connection settings.
/// </summary>
internal sealed class BackendFactAttribute : FactAttribute
{
    public BackendFactAttribute(params string[] settings)
    {
        if (Environment.GetEnvironmentVariable("NETMETRIC_REQUIRE_BACKEND_TESTS") == "1")
            return;

        var missing = settings.Where(setting => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(setting))).ToArray();
        if (missing.Length > 0)
            Skip = "Set " + string.Join(", ", missing) + " to run this backend test.";
    }

    public static string GetSetting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"The backend test requires {name}.")
            : value;
    }
}
