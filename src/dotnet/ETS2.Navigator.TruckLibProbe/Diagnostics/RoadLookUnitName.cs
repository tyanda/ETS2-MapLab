using System;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

public static class RoadLookUnitName
{
    private const string Prefix = "road.";

    public static string ToUnitName(string lookName)
    {
        ArgumentNullException.ThrowIfNull(lookName);
        var normalized = lookName.Trim().Trim('"');
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        return normalized.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            ? normalized
            : Prefix + normalized;
    }
}
