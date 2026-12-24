// <copyright file="Program.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using BenchmarkDotNet.Running;
using NetMetric.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(CounterUpdateBenchmarks).Assembly).Run(args);
