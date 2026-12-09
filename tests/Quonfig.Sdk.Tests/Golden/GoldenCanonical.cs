#pragma warning disable CA1305 // every number is formatted with InvariantCulture explicitly
#pragma warning disable CA1307, CA1845, CA1846 // net48 shares this file: no span or StringComparison overloads there
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Quonfig.Sdk.Tests.Golden;

/// <summary>
/// The canonical text forms of integration-test-data <c>corpus/golden-v1/README.md</c> ("Canonical
/// output"): doubles in the ECMAScript <c>Number.prototype.toString</c> layout of the shortest
/// round-trip digits, JSON values with sorted keys and no whitespace, and the hash-input string form
/// of a context value. Mirrors <c>generator/canonical.go</c>. Written without
/// <c>double.ToString("R")</c> so the net48 host formats exactly as the net8.0 host does.
/// </summary>
internal static class GoldenCanonical
{
    private const double MaxExact = 9007199254740992d; // 2^53

    /// <summary>Canonical double: shortest round-trip digits, ECMAScript layout, ".0" when it has no '.' or 'e'.</summary>
    public static string Double(double f)
    {
        if (double.IsNaN(f) || double.IsInfinity(f))
        {
            throw new ArgumentException($"non-finite double has no canonical form: {f}");
        }
        if (f == 0d)
        {
            return IsNegativeZero(f) ? "-0.0" : "0.0";
        }
        string sign = f < 0 ? "-" : "";
        var (digits, n) = ShortestDigits(Math.Abs(f));
        int k = digits.Length;
        string s;
        if (k <= n && n <= 21)
        {
            s = digits + new string('0', n - k) + ".0";
        }
        else if (0 < n && n <= 21)
        {
            s = digits.Substring(0, n) + "." + digits.Substring(n);
        }
        else if (-6 < n && n <= 0)
        {
            s = "0." + new string('0', -n) + digits;
        }
        else
        {
            s = digits.Substring(0, 1);
            if (k > 1) s += "." + digits.Substring(1);
            int e = n - 1;
            s += e >= 0 ? "e+" + e.ToString(CultureInfo.InvariantCulture) : "e-" + (-e).ToString(CultureInfo.InvariantCulture);
        }
        return sign + s;
    }

    /// <summary>
    /// The hash-input form of a double (README, "Hash input of a weighted value"): shortest
    /// round-trip digits, a whole double written as its integer digits.
    /// </summary>
    public static string HashDouble(double f)
    {
        var s = Double(f);
        return s.EndsWith(".0", StringComparison.Ordinal) ? s.Substring(0, s.Length - 2) : s;
    }

    /// <summary>
    /// Shortest decimal digits (no leading or trailing zeros) that round-trip to <paramref name="f"/>,
    /// and n such that f = 0.digits x 10^n. <paramref name="f"/> is finite and positive.
    /// </summary>
    private static (string Digits, int N) ShortestDigits(double f)
    {
        for (int p = 0; p <= 16; p++)
        {
            string e = f.ToString("E" + p.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            if (double.Parse(e, NumberStyles.Float, CultureInfo.InvariantCulture) != f) continue;
            int at = e.IndexOf('E');
            string mant = e.Substring(0, at).Replace(".", "");
            int exp = int.Parse(e.Substring(at + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            mant = mant.TrimEnd('0');
            if (mant.Length == 0) mant = "0";
            return (mant, exp + 1);
        }
        throw new InvalidOperationException("no round-trip form within 17 digits");
    }

    private static bool IsNegativeZero(double f) =>
        f == 0d && BitConverter.DoubleToInt64Bits(f) == BitConverter.DoubleToInt64Bits(-0.0d);

    /// <summary>A JSON string with the minimum escaping (no HTML escaping).</summary>
    public static string String(string s)
    {
        var b = new StringBuilder(s.Length + 2);
        b.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': b.Append("\\\""); break;
                case '\\': b.Append("\\\\"); break;
                case '\n': b.Append("\\n"); break;
                case '\r': b.Append("\\r"); break;
                case '\t': b.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        b.Append(c);
                    }
                    break;
            }
        }
        b.Append('"');
        return b.ToString();
    }

    /// <summary>An integer as JSON: exact when within +/-2^53, else as a canonical double.</summary>
    public static string Integer(long v) =>
        v > -(long)MaxExact && v < (long)MaxExact ? v.ToString(CultureInfo.InvariantCulture) : Double(v);

    /// <summary>A number inside a JSON value: an integer when whole and within +/-2^53, else a canonical double.</summary>
    public static string JsonNumber(double d) =>
        d == Math.Floor(d) && Math.Abs(d) <= MaxExact
            ? ((long)d).ToString(CultureInfo.InvariantCulture)
            : Double(d);

    /// <summary>
    /// A JSON-typed value as canonical JSON: objects with keys sorted by UTF-16 code units, no
    /// whitespace. Accepts what the SDK's <c>GetJson</c> can hand back (a <see cref="JsonElement"/>,
    /// dictionaries, lists, CLR primitives) and what <see cref="JsonDocument"/> parses.
    /// </summary>
    public static string JsonValue(object? v)
    {
        switch (v)
        {
            case null:
                return "null";
            case JsonElement el:
                return JsonElementValue(el);
            case bool b:
                return b ? "true" : "false";
            case string s:
                return String(s);
            case long l:
                return Integer(l);
            case int i:
                return Integer(i);
            case short sh:
                return Integer(sh);
            case byte by:
                return Integer(by);
            case ulong ul when ul <= long.MaxValue:
                return Integer((long)ul);
            case uint ui:
                return Integer(ui);
            case double d:
                return JsonNumber(d);
            case float fl:
                return JsonNumber(fl);
            case decimal m:
                return JsonNumber((double)m);
            case IDictionary<string, object?> map:
                return Object(map.Select(kv => new KeyValuePair<string, string>(kv.Key, JsonValue(kv.Value))));
            case IReadOnlyDictionary<string, object?> rmap:
                return Object(rmap.Select(kv => new KeyValuePair<string, string>(kv.Key, JsonValue(kv.Value))));
            case IDictionary dict:
                {
                    var parts = new List<KeyValuePair<string, string>>();
                    foreach (DictionaryEntry e in dict)
                    {
                        parts.Add(new KeyValuePair<string, string>(Convert.ToString(e.Key, CultureInfo.InvariantCulture) ?? "", JsonValue(e.Value)));
                    }
                    return Object(parts);
                }
            case IEnumerable list:
                {
                    var parts = new List<string>();
                    foreach (var x in list) parts.Add(JsonValue(x));
                    return "[" + string.Join(",", parts) + "]";
                }
            default:
                return "\"<unsupported " + v.GetType().FullName + ">\"";
        }
    }

    private static string JsonElementValue(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "null";
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            case JsonValueKind.String:
                return String(el.GetString()!);
            case JsonValueKind.Number:
                if (el.TryGetInt64(out var l)) return Integer(l);
                return JsonNumber(el.GetDouble());
            case JsonValueKind.Array:
                return "[" + string.Join(",", el.EnumerateArray().Select(JsonElementValue)) + "]";
            case JsonValueKind.Object:
                return Object(el.EnumerateObject().Select(p => new KeyValuePair<string, string>(p.Name, JsonElementValue(p.Value))));
            default:
                throw new ArgumentException("unknown JSON kind " + el.ValueKind);
        }
    }

    private static string Object(IEnumerable<KeyValuePair<string, string>> members)
    {
        var sorted = members.OrderBy(kv => kv.Key, StringComparer.Ordinal);
        return "{" + string.Join(",", sorted.Select(kv => String(kv.Key) + ":" + kv.Value)) + "}";
    }
}
