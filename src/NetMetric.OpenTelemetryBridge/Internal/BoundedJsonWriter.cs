// <copyright file="BoundedJsonWriter.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

using System.Globalization;
using System.Text;

namespace NetMetric.OpenTelemetryBridge.Internal;

/// <summary>
/// Caps JSON formatting before allocating the UTF-8 request body.
/// </summary>
internal sealed class BoundedJsonWriter(int maxBytes) : StringWriter(CultureInfo.InvariantCulture)
{
    public override void Write(char value)
    {
        CheckLength(1);
        base.Write(value);
    }

    public override void Write(string? value)
    {
        CheckLength(value?.Length ?? 0);
        base.Write(value);
    }

    public override void Write(char[] buffer, int index, int count)
    {
        CheckLength(count);
        base.Write(buffer, index, count);
    }

    public override void Write(ReadOnlySpan<char> buffer)
    {
        CheckLength(buffer.Length);
        base.Write(buffer);
    }

    public byte[] ToUtf8()
    {
        var contents = ToString();
        if (Encoding.UTF8.GetByteCount(contents) > maxBytes)
            throw PayloadLimitExceeded();

        return Encoding.UTF8.GetBytes(contents);
    }

    private void CheckLength(int count)
    {
        // UTF-8 can only reach the byte budget sooner than the UTF-16 character count.
        if (count > maxBytes - GetStringBuilder().Length)
            throw PayloadLimitExceeded();
    }

    private InvalidOperationException PayloadLimitExceeded() =>
        new($"The OTLP request exceeds the configured payload limit of {maxBytes} bytes.");
}
