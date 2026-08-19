namespace WinForge.App.Presentation;

/// <summary>
/// Formats raw Windows printer port names into clean, human-readable presentation strings.
/// </summary>
public static class PortFormatter
{
    /// <summary>
    /// Compacts verbose port names (e.g. WSD GUIDs, PORTPROMPT:, nul:) while preserving standard port identifiers.
    /// </summary>
    /// <param name="portName">The raw port name from the Windows spooler.</param>
    /// <returns>A compacted display string suitable for UI presentation.</returns>
    public static string Format(string? portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return string.Empty;
        }

        string trimmed = portName.Trim();

        // 1. WSD GUID ports: "WSD-ee88a81b-c38f-4b8a-b6d5-6996a294e925" -> "WSD · ee88a81b…"
        if (trimmed.StartsWith("WSD-", StringComparison.OrdinalIgnoreCase))
        {
            string remainder = trimmed.Substring(4);
            if (remainder.Length > 8)
            {
                string prefix = remainder.Substring(0, 8);
                return $"WSD · {prefix}…";
            }

            return $"WSD · {remainder}";
        }

        // 2. PORTPROMPT: -> PORTPROMPT
        if (string.Equals(trimmed, "PORTPROMPT:", StringComparison.OrdinalIgnoreCase))
        {
            return "PORTPROMPT";
        }

        // 3. nul: or nul -> NUL
        if (string.Equals(trimmed, "nul:", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "nul", StringComparison.OrdinalIgnoreCase))
        {
            return "NUL";
        }

        // 4. Standard LPT: / COM: ports with trailing colon
        if (trimmed.EndsWith(':') && (trimmed.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
        {
            return trimmed.TrimEnd(':').ToUpperInvariant();
        }

        return trimmed;
    }
}
