// <copyright file="PrometheusName.cs" company="NetMetric">
// Copyright (c) 2025 NetMetric.
// SPDX-License-Identifier: Apache-2.0
// Version: 1.0.0
// </copyright>

namespace NetMetric.Export.Prometheus.Formatting;

using System.Text;

/// <summary>
/// Normalizes identifiers and escapes values for Prometheus text format 0.0.4.
/// </summary>
internal static class PrometheusName
{
    /// <summary>
    /// Normalizes a metric name to ASCII. When requested, lowercases and encodes non-ASCII
    /// letters and digits by code point so distinct names can retain their identities.
    /// </summary>
    internal static string SanitizeMetricName(string? raw, bool asciiOnly) =>
        Normalize(raw ?? "", "netmetric_unnamed", !asciiOnly);

    /// <summary>
    /// Normalizes a label name and renames user labels reserved by the exposition format.
    /// </summary>
    internal static string SanitizeLabelName(string raw)
    {
        var name = Normalize(raw, "label", encodeUnicode: false);
        return name.StartsWith("__", StringComparison.Ordinal) || name is "le" or "quantile"
            ? "netmetric_" + name
            : name;
    }

    private static string Normalize(string raw, string fallback, bool encodeUnicode)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        var name = new StringBuilder(raw.Length);
        foreach (var rune in raw.EnumerateRunes())
        {
            var character = encodeUnicode ? Rune.ToLowerInvariant(rune) : rune;
            if (character.Value is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_')
                name.Append((char)character.Value);
            else if (character.Value is >= '0' and <= '9')
            {
                if (name.Length == 0)
                    name.Append('_');
                name.Append((char)character.Value);
            }
            else if (encodeUnicode && !character.IsAscii && Rune.IsLetterOrDigit(character))
                name.Append("_u").Append(character.Value.ToString("x", CultureInfo.InvariantCulture)).Append('_');
            else
                name.Append('_');
        }

        return name.ToString();
    }

    /// <summary>
    /// Escapes a label value for safe inclusion in the Prometheus text exposition format.
    /// </summary>
    /// <param name="value">The raw label value. If <see langword="null"/>, an empty string is returned.</param>
    /// <param name="maxLen">
    /// The maximum allowed length for the returned string. Values longer than this
    /// are truncated to <paramref name="maxLen"/> characters. Specify <c>&lt;= 0</c> to disable truncation.
    /// </param>
    /// <returns>
    /// An escaped label value where backslashes (<c>\</c>), newlines, and double quotes are encoded
    /// as <c>"\\\\"</c>, <c>"\\n"</c>, and <c>"\\\""</c> respectively.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Prometheus requires label values to be quoted, with special characters escaped.
    /// This helper performs the minimal escaping necessary for the text format.
    /// </para>
    /// <para>
    /// Truncation (when enabled) occurs before escaping. If you need to guarantee a
    /// post-escape maximum length, consider truncating the result of this method.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp"><![CDATA[
    /// var raw   = "path=\"/api/v1\"\nstatus=200";
    /// var safe  = PrometheusName.EscapeLabelValue(raw, maxLen: 0);
    /// // safe == "path=\\\"/api/v1\\\"\\nstatus=200"
    ///
    /// var short = PrometheusName.EscapeLabelValue("0123456789", maxLen: 5);
    /// // short == "01234"
    /// ]]></code>
    /// </example>
    internal static string EscapeLabelValue(string? value, int maxLen)
    {
        if (value is null)
        {
            return string.Empty;
        }

        if (maxLen > 0 && value.Length > maxLen)
        {
            var length = char.IsSurrogatePair(value, maxLen - 1) ? maxLen - 1 : maxLen;
            value = value[..length];
        }

        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
    }

    /// <summary>
    /// Escapes metric HELP text for the Prometheus text exposition format.
    /// </summary>
    /// <param name="s">The raw HELP text. May be <see langword="null"/>.</param>
    /// <returns>
    /// The escaped HELP text string. If <paramref name="s"/> is <see langword="null"/>,
    /// an empty string is returned.
    /// </returns>
    /// <remarks>
    /// <para>
    /// In the text format, HELP lines must escape backslashes and newlines.
    /// Double quotes are not required to be escaped in HELP (unlike in label values),
    /// but escaping backslashes and newlines is mandatory.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp"><![CDATA[
    /// var help = "Total requests processed\nacross all endpoints.";
    /// var safe = PrometheusName.EscapeHelp(help);
    /// // safe == "Total requests processed\\nacross all endpoints."
    /// ]]></code>
    /// </example>
    internal static string EscapeHelp(string? s)
    {
        return s?
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            ?? string.Empty;
    }
}
