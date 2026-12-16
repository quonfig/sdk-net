using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Quonfig.Sdk.Tests.Crypto;

/// <summary>
/// Loads <c>integration-test-data/tests/secrets/qf2-vectors.json</c> (TEST KEYS ONLY; qf2 spec
/// section 14) from the sibling checkout CI uses, the same way as <see cref="Qf1Vectors"/>.
/// </summary>
internal static class Qf2Vectors
{
    private static readonly Lazy<JsonDocument> Doc = new(() => Qf1Vectors.LoadSecretsFile("qf2-vectors.json"));

    internal static JsonElement Root => Doc.Value.RootElement;

    internal static IEnumerable<JsonElement> Section(string name)
    {
        foreach (var e in Root.GetProperty(name).EnumerateArray()) yield return e;
    }

    internal static JsonElement Case(string section, string name)
    {
        foreach (var e in Section(section))
        {
            if (e.GetProperty("name").GetString() == name) return e;
        }
        throw new InvalidOperationException($"no qf2 {section} vector named {name}");
    }

    internal static IEnumerable<string> Names(string section, Func<JsonElement, bool>? filter = null)
    {
        foreach (var e in Section(section))
        {
            if (filter is null || filter(e)) yield return e.GetProperty("name").GetString()!;
        }
    }
}
