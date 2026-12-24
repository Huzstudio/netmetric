// <copyright file="Program.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using NetMetric.Examples;
using NetMetric.Export.Prometheus.AspNetCore;
using NetMetric.Export.Prometheus.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);
ExampleMetrics.AddTo(builder.Services, "netmetric-aspnetcore");
builder.Services.AddNetMetricPrometheusScraping(options => options.ExportOnScrape = true);

var app = builder.Build();
app.MapNetMetricPrometheus();
await app.RunAsync();
