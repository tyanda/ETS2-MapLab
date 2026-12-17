using System;
using System.Collections.Generic;
using System.Globalization;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

public static class ArchiveClusterRequestParser
{
    public static bool TryParse(
        IReadOnlyList<string> arguments,
        out string gameDirectory,
        out IReadOnlyList<(int X, int Z)> coordinates,
        out string error)
    {
        gameDirectory = string.Empty;
        coordinates = Array.Empty<(int X, int Z)>();
        error = string.Empty;

        if (arguments.Count < 3 || (arguments.Count - 1) % 2 != 0)
        {
            error = "Нужно указать каталог игры и одну или несколько пар целочисленных координат X Z.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(arguments[0]))
        {
            error = "Каталог игры не может быть пустым.";
            return false;
        }

        var parsed = new List<(int X, int Z)>();
        var unique = new HashSet<(int X, int Z)>();

        for (int index = 1; index < arguments.Count; index += 2)
        {
            if (!int.TryParse(arguments[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
                || !int.TryParse(arguments[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var z))
            {
                error = $"Координаты сектора должны быть целыми числами: '{arguments[index]}', '{arguments[index + 1]}'.";
                return false;
            }

            if (!unique.Add((x, z)))
            {
                error = $"Сектор ({x}, {z}) указан более одного раза.";
                return false;
            }

            parsed.Add((x, z));
        }

        gameDirectory = arguments[0];
        coordinates = parsed;
        return true;
    }
}
