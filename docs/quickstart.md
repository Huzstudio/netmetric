# Quickstart

## Prerequisites

This documentation targets the .NET 10 build of NetMetric. Install the .NET 10 SDK and check the target framework and version of the packages you install from [NuGet](https://www.nuget.org/packages/NetMetric/).

## Record a measurement

Add the core package to a console project.

```bash
dotnet new console -f net10.0
dotnet add package NetMetric
```

A timer records elapsed time when its scope is disposed. Keep the metric instance for subsequent operations under the same identity.

```csharp
using Microsoft.Extensions.Options;
using NetMetric.Abstractions;
using NetMetric.Metrics.Factories;

var metrics = new DefaultMetricFactory(
    Options.Create(new MetricOptions()));
var timer = metrics
    .Timer("app.request.duration", "Request duration")
    .Build();

using (timer.Start())
{
    await Task.Delay(42);
}
```

## Export the first metric

The timer example records a measurement in process. Use the [ASP.NET Core sample](../examples/NetMetric.Examples.AspNetCore/) for a full pipeline with a registered module, an OTLP exporter, and a Prometheus endpoint. The [Console sample](../examples/NetMetric.Examples.Console/) shows how to collect once and check the result. Use the [Worker sample](../examples/NetMetric.Examples.Worker/) for periodic collection.
