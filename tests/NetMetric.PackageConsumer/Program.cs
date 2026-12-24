// <copyright file="Program.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Metrics.Factories;

var factory = new DefaultMetricFactory(Options.Create(new MetricOptions()));
var readiness = factory.Gauge("package.consumer.ready", "Package Consumer Ready").WithUnit("1").Build();
readiness.SetValue(1);

if (readiness.GetValue() is not GaugeValue { Value: 1 })
{
    return 1;
}

Console.WriteLine("NetMetric package consumer smoke passed.");
return 0;
