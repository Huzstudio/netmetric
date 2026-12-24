// <copyright file="PromtoolCheck.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Diagnostics;
using System.Text;
using Xunit;

namespace NetMetric.Tests.Export;

/// <summary>
/// Validates the same scrape text against the official Prometheus parser and linter.
/// </summary>
internal static class PromtoolCheck
{
    public static async Task ValidateWhenConfiguredAsync(string text)
    {
        var executable = Environment.GetEnvironmentVariable("NETMETRIC_PROMTOOL");
        if (string.IsNullOrWhiteSpace(executable))
            return;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                ArgumentList = { "check", "metrics" },
                RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };

        Assert.True(process.Start(), "Could not start promtool.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(text.AsMemory(), timeout.Token);
            await process.StandardInput.DisposeAsync();
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(process.ExitCode == 0, $"promtool exited with {process.ExitCode}:\n{await output}\n{await errors}");
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }
}
