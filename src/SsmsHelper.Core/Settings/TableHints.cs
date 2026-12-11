using System;
using System.Collections.Generic;

namespace SsmsHelper.Core.Settings;

/// <summary>Validates table-independent hint keywords before they can become editor text.</summary>
public static class TableHints
{
    private static readonly string[] Granularity = { "PAGLOCK", "NOLOCK", "READCOMMITTEDLOCK", "ROWLOCK", "TABLOCK", "TABLOCKX" };
    private static readonly string[] Isolation =
        { "HOLDLOCK", "NOLOCK", "READCOMMITTED", "READUNCOMMITTED", "REPEATABLEREAD", "SERIALIZABLE", "SNAPSHOT" };

    private static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        "HOLDLOCK", "NOLOCK", "NOWAIT", "PAGLOCK", "READCOMMITTED", "READCOMMITTEDLOCK", "READPAST",
        "READUNCOMMITTED", "REPEATABLEREAD", "ROWLOCK", "SERIALIZABLE", "SNAPSHOT", "TABLOCK", "TABLOCKX",
        "UPDLOCK", "XLOCK", "NOEXPAND", "FORCESEEK", "FORCESCAN",
    };

    public static bool TryNormalize(string? value, out string hints)
    {
        hints = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var items = value!.Split(',');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Length; i++)
        {
            var hint = items[i].Trim();
            if (!Supported.Contains(hint) || !seen.Add(hint))
            {
                return false;
            }

            items[i] = hint.ToUpperInvariant();
        }

        if (HasMultiple(Granularity) || HasMultiple(Isolation) ||
            (seen.Contains("FORCESEEK") && seen.Contains("FORCESCAN")) ||
            (seen.Contains("NOWAIT") && (seen.Contains("TABLOCK") || seen.Contains("TABLOCKX"))) ||
            ((seen.Contains("NOLOCK") || seen.Contains("READUNCOMMITTED")) &&
             (seen.Contains("UPDLOCK") || seen.Contains("XLOCK") || seen.Contains("READPAST"))) ||
            (seen.Contains("READPAST") && (seen.Contains("HOLDLOCK") || seen.Contains("SERIALIZABLE") || seen.Contains("SNAPSHOT"))))
        {
            return false;
        }

        hints = string.Join(", ", items);
        return true;

        bool HasMultiple(string[] group)
        {
            var found = false;
            foreach (var hint in group)
            {
                if (seen.Contains(hint))
                {
                    if (found)
                    {
                        return true;
                    }

                    found = true;
                }
            }

            return false;
        }
    }

    internal static bool IsLegacyHint(string name) =>
        Supported.Contains(name) || name.Equals("INDEX", StringComparison.OrdinalIgnoreCase);
}
