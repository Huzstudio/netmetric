// <copyright file="Program.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.DependencyInjection;
using NetMetric.Examples;
using NetMetric.Registry;

var services = new ServiceCollection();
ExampleMetrics.AddTo(services, "netmetric-console");

await using var provider = services.BuildServiceProvider();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
var result = await provider.GetRequiredService<MetricManager>().CollectAndExportAllAsync(timeout.Token);
if (!result.IsSuccess)
{
    Console.Error.WriteLine(result.Error);
    return 1;
}

Console.WriteLine("Exported netmetric_example_up.");
return 0;
