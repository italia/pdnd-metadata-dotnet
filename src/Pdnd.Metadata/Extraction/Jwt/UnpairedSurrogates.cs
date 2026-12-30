// (c) 2026 Francesco Del Re <francesco.delre.87@gmail.com>
// This code is licensed under MIT license (see LICENSE for details)
using System.Globalization;
using System.Text;

namespace Pdnd.Metadata.Extraction.Jwt;

/// <summary>
/// Handles the JSON strings that have no .NET value. An escape such as <c>"\ud800"</c> without
/// its other half is valid JSON (RFC 8259 §8.2), but System.Text.Json throws when it is read.
/// </summary>
internal static class UnpairedSurrogates
{
    /// <summary>
    /// Empties every JSON string, name or value, that has an unpaired surrogate escape, so that
    /// it is read as absent and does not take the rest of the token with it.
    /// </summary>
    /// <remarks>
    /// A single pass that never throws: tokens are not verified, so an attacker chooses how many
    /// of these strings there are. Malformed JSON is returned as it is, for the parser to reject.
    /// </remarks>
    internal static string Blank(string json)
    {
        if (!json.Contains("\\u", StringComparison.Ordinal))
            return json;

        StringBuilder? result = null;
        var copied = 0;
        var i = 0;

        while (i < json.Length)
        {
            if (json[i++] != '"')
                continue;

            var start = i;
            if (!TrySkipString(json, ref i, out var unpaired))
                return json;

            if (unpaired)
            {
                result ??= new StringBuilder(json.Length);
                result.Append(json, copied, start - copied);
                copied = i - 1;
            }
        }

        return result is null ? json : result.Append(json, copied, json.Length - copied).ToString();
    }

    /// <summary>Moves past the closing quote; <c>false</c> if the string is not valid JSON.</summary>
    private static bool TrySkipString(string json, ref int i, out bool unpaired)
    {
        unpaired = false;
        var pendingHigh = false;

        while (i < json.Length)
        {
            var c = json[i++];
            var unit = '\0';

            if (c == '"')
            {
                unpaired |= pendingHigh;
                return true;
            }

            if (c < ' ')
                return false;

            if (c == '\\')
            {
                if (i == json.Length)
                    return false;

                var escape = json[i++];
                if (escape == 'u')
                {
                    if (!TryReadHex(json, i, out unit))
                        return false;

                    i += 4;
                }
                else if (!"\"\\/bfnrt".Contains(escape))
                {
                    return false;
                }
            }

            // A high surrogate must be followed at once by a low one, which must follow a high one.
            unpaired |= pendingHigh != char.IsLowSurrogate(unit);
            pendingHigh = char.IsHighSurrogate(unit);
        }

        return false;
    }

    private static bool TryReadHex(string json, int index, out char unit)
    {
        unit = '\0';
        if (json.Length - index < 4)
            return false;

        // Checked one by one because the .NET number parsers ignore trailing NUL characters.
        var digits = json.AsSpan(index, 4);
        foreach (var digit in digits)
        {
            if (!char.IsAsciiHexDigit(digit))
                return false;
        }

        unit = (char)ushort.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return true;
    }
}
