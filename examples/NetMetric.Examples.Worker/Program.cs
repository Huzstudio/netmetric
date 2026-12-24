// <copyright file="Program.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.Hosting;
using NetMetric.DependencyInjection;
using NetMetric.Examples;

var builder = Host.CreateApplicationBuilder(args);
ExampleMetrics.AddTo(builder.Services, "netmetric-worker");
builder.Services.AddNetMetricPeriodicPush(TimeSpan.FromSeconds(2));

using var host = builder.Build();
await host.RunAsync();
