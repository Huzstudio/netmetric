// <copyright file="Internals.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("NetMetric")]
[assembly: InternalsVisibleTo("NetMetric.Export")]
[assembly: InternalsVisibleTo("NetMetric.AWS")]
[assembly: InternalsVisibleTo("NetMetric.Export.AzureMonitor")]
[assembly: InternalsVisibleTo("NetMetric.Export.CloudWatch")]
[assembly: InternalsVisibleTo("NetMetric.Export.Elastic")]
[assembly: InternalsVisibleTo("NetMetric.Export.InfluxDB")]
[assembly: InternalsVisibleTo("NetMetric.Export.Stackdriver")]
[assembly: InternalsVisibleTo("NetMetric.OpenTelemetryBridge")]
