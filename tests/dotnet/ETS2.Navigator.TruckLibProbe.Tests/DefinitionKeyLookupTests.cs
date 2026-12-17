using TruckLib;
using ETS2.Navigator.TruckLibProbe.Diagnostics;
using Xunit;

namespace ETS2.Navigator.TruckLibProbe.Tests;

public sealed class DefinitionKeyLookupTests
{
    [Fact]
    public void ExactKeyTakesPrecedenceOverQualifiedCandidate()
    {
        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ger1"] = "exact",
            ["road.ger1"] = "qualified"
        };

        var found = DefinitionKeyLookup.TryGet(
            definitions, "ger1", "road.", out var value, out var matchedKey);

        Assert.True(found);
        Assert.Equal("exact", value);
        Assert.Equal("ger1", matchedKey);
    }

    [Fact]
    public void ResolvesAnExistingRoadNamespaceQualifiedKey()
    {
        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["road.ger1"] = "road-definition"
        };

        var found = DefinitionKeyLookup.TryGet(
            definitions, "ger1", "road.", out var value, out var matchedKey);

        Assert.True(found);
        Assert.Equal("road-definition", value);
        Assert.Equal("road.ger1", matchedKey);
    }

    [Fact]
    public void DoesNotAliasUnderscoreNames()
    {
        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["road.ger1"] = "road-definition"
        };

        var found = DefinitionKeyLookup.TryGet(
            definitions, "ger_1", "road.", out _, out var matchedKey);

        Assert.False(found);
        Assert.Equal(string.Empty, matchedKey);
    }

    [Fact]
    public void DoesNotDoublePrefixAlreadyQualifiedNames()
    {
        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["road.road.ger1"] = "incorrect-double-prefix"
        };

        var found = DefinitionKeyLookup.TryGet(
            definitions, "road.ger1", "road.", out _, out var matchedKey);

        Assert.False(found);
        Assert.Equal(string.Empty, matchedKey);
    }

    [Fact]
    public void ResolvesPrefabUnitNameUsingPrefabNamespace()
    {
        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["prefab.d_port_sf"] = "descriptor-path"
        };

        var found = DefinitionKeyLookup.TryGet(
            definitions, "d_port_sf", "prefab.", out var value, out var matchedKey);

        Assert.True(found);
        Assert.Equal("descriptor-path", value);
        Assert.Equal("prefab.d_port_sf", matchedKey);
    }

    [Theory]
    [InlineData("ger1", 0x0000000000024CEBul)]
    [InlineData("euro2", 0x0000000000750461ul)]
    public void TruckLibTokenEncodingMatchesPythonParserVectors(string tokenText, ulong expectedValue)
    {
        Assert.Equal(expectedValue, Token.StringToToken(tokenText));
        Assert.Equal(tokenText, Token.TokenToString(expectedValue));
    }
}
