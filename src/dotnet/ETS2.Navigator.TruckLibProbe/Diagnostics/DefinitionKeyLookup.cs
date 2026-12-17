using System;
using System.Collections.Generic;

namespace ETS2.Navigator.TruckLibProbe.Diagnostics;

/// <summary>
/// Resolves an SII unit reference without lossy name normalization.
/// Exact names win; a namespace prefix is tried only for an unqualified key
/// and only when the fully qualified key exists in the supplied dictionary.
/// </summary>
public static class DefinitionKeyLookup
{
    public static bool TryGet<T>(
        IReadOnlyDictionary<string, T> definitions,
        string rawName,
        string namespacePrefix,
        out T value,
        out string matchedKey)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(rawName);
        ArgumentException.ThrowIfNullOrWhiteSpace(namespacePrefix);

        if (!namespacePrefix.EndsWith(".", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The namespace prefix must end with a period.",
                nameof(namespacePrefix));
        }

        if (definitions.TryGetValue(rawName, out value!))
        {
            matchedKey = rawName;
            return true;
        }

        // Do not double-prefix qualified names or rewrite any part of a key.
        if (rawName.Length > 0 && !rawName.Contains('.'))
        {
            var qualifiedName = namespacePrefix + rawName;
            if (definitions.TryGetValue(qualifiedName, out value!))
            {
                matchedKey = qualifiedName;
                return true;
            }
        }

        value = default!;
        matchedKey = string.Empty;
        return false;
    }
}
