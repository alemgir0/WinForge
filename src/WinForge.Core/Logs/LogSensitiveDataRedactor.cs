using System.Globalization;
using System.Text.RegularExpressions;

namespace WinForge.Core.Logs;

/// <summary>
/// Redacts secrets, credentials, and optional user identifiers from log entries and exports,
/// and neutralizes spreadsheet formula injection in CSV cells.
/// Uses bounded regex match timeouts to fail closed without ReDoS risk.
/// </summary>
public static class LogSensitiveDataRedactor
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly (Regex Pattern, string Replacement)[] SecretPatterns =
    [
        (new Regex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "[REDACTED_PRIVATE_KEY]"),
        (new Regex(@"""(password|passwd|pwd|secret|(?:access|refresh|id|auth|bearer)[_-]?token|token|api[_-]?key|access[_-]?key|client[_-]?secret|private[_-]?key|authorization|cookie)""\s*:\s*""(?:\\.|[^""\\\r\n])*""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "\"$1\": \"[REDACTED]\""),
        (new Regex(@"(?<!"")\b(authorization|cookie)\s*:\s*[^\r\n]+", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1=[REDACTED]"),
        (new Regex(@"\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "Bearer [REDACTED]"),
        (new Regex(@"\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]+\b", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout), "[REDACTED_JWT]"),
        (new Regex(@"\b(Password|Pwd|AccountKey|SharedAccessKey|SasToken|SecretKey)\s*=\s*[^;\r\n]+", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1=[REDACTED]"),
        (new Regex(@"(?:""|'|\b)(password|passwd|pwd|secret|(?:access|refresh|id|auth|bearer)[_-]?token|token|api[_-]?key|access[_-]?key|client[_-]?secret|private[_-]?key|authorization|cookie)(?:""|'|\b)\s*[:=]\s*(""(?:\\.|[^""\\\r\n])*""|'[^'\r\n]*'|[^\s;,\r\n]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1=[REDACTED]")
    ];

    private static readonly (Regex Pattern, string Replacement)[] UserIdentifierPatterns =
    [
        (new Regex(@"\bS-1-(?:5-21|12-1)-[0-9]+(?:-[0-9]+)+\b", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout), "[REDACTED_SID]"),
        (new Regex(@"([A-Za-z]):([\\/])Users\2(?:[^\\/""'\r\n<>|?*]+(?=[\\/])|[^\s\\/""'\r\n<>|?*]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1:$2Users$2[REDACTED]"),
        (new Regex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout), "[REDACTED_EMAIL]"),
        (new Regex(@"""(username|user)""\s*:\s*""(?:\\.|[^""\\\r\n])*""", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "\"$1\": \"[REDACTED_USER]\""),
        (new Regex(@"(?:""|'|\b)(username|user)(?:""|'|\b)\s*[:=]\s*(""(?:\\.|[^""\\\r\n])*""|'[^'\r\n]*'|[^\s;,\r\n]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1=[REDACTED_USER]")
    ];

    public static string RedactText(string? input, bool redactUserIdentifiers, out bool wasRedacted)
    {
        if (string.IsNullOrEmpty(input))
        {
            wasRedacted = false;
            return input ?? string.Empty;
        }

        string current = ApplyPatterns(input, SecretPatterns, out bool secretChanged, out bool timedOut);
        if (timedOut)
        {
            wasRedacted = true;
            return "[REDACTED_ON_TIMEOUT]";
        }

        bool userChanged = false;
        if (redactUserIdentifiers)
        {
            current = ApplyPatterns(current, UserIdentifierPatterns, out userChanged, out timedOut);
            if (timedOut)
            {
                wasRedacted = true;
                return "[REDACTED_ON_TIMEOUT]";
            }
        }

        wasRedacted = secretChanged || userChanged;
        return current;
    }

    public static LogEntry RedactEntry(
        LogEntry entry,
        bool redactSensitiveFields,
        bool redactUserIdentifiers)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!redactSensitiveFields && !redactUserIdentifiers)
            return entry;

        bool maskSecurityMessage = redactUserIdentifiers && entry.Source == LogSourceKind.WindowsEventSecurity;
        bool msgChanged = maskSecurityMessage;
        string message = maskSecurityMessage
            ? FormatMaskedSecurityMessage(entry)
            : RedactField(entry.Message, redactSensitiveFields, redactUserIdentifiers, out msgChanged);
        string providerName = RedactField(entry.ProviderName, redactSensitiveFields, redactUserIdentifiers, out bool providerChanged);
        bool categoryChanged = false;
        string? category = entry.Category is null
            ? null
            : RedactField(entry.Category, redactSensitiveFields, redactUserIdentifiers, out categoryChanged);

        string? userIdentifier = entry.UserIdentifier;
        bool userChanged = false;
        if (redactUserIdentifiers && !string.IsNullOrWhiteSpace(userIdentifier))
        {
            userIdentifier = "[REDACTED_USER]";
            userChanged = true;
        }
        else if (redactSensitiveFields && !string.IsNullOrWhiteSpace(userIdentifier))
        {
            string scrubbedUser = RedactText(userIdentifier, redactUserIdentifiers: false, out bool uChanged);
            if (uChanged)
            {
                userIdentifier = scrubbedUser;
                userChanged = true;
            }
        }

        bool totalRedacted = entry.WasRedacted || msgChanged || providerChanged || categoryChanged || userChanged;
        if (totalRedacted == entry.WasRedacted &&
            string.Equals(message, entry.Message, StringComparison.Ordinal) &&
            string.Equals(providerName, entry.ProviderName, StringComparison.Ordinal) &&
            string.Equals(category, entry.Category, StringComparison.Ordinal) &&
            string.Equals(userIdentifier, entry.UserIdentifier, StringComparison.Ordinal))
        {
            return entry;
        }

        return entry with
        {
            ProviderName = providerName,
            Category = category,
            Message = message,
            UserIdentifier = userIdentifier,
            WasRedacted = totalRedacted
        };
    }

    private static string FormatMaskedSecurityMessage(LogEntry entry)
    {
        if (entry.EventId != 4624 || entry.SecurityLogon is not { } logon)
            return "Windows Security event. Account details: [REDACTED_USER].";

        string summary = logon.LogonType is >= 0 and <= 13
            ? $"Successful logon (logon type {logon.LogonType.Value.ToString(CultureInfo.InvariantCulture)})."
            : "Successful logon.";

        if (logon.HasSubjectIdentity)
            summary += " Subject account and domain: [REDACTED_USER].";
        if (logon.HasTargetIdentity)
            summary += " Target account and domain: [REDACTED_USER].";
        if (logon.HasOutboundIdentity)
            summary += " Outbound account and domain: [REDACTED_USER].";

        return summary;
    }

    public static string NeutralizeCsvFormula(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        string safe = value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        ReadOnlySpan<char> trimmedStart = safe.AsSpan().TrimStart();

        bool startsWithFormula = safe[0] is '=' or '+' or '-' or '@' or '\t';
        if (!startsWithFormula && trimmedStart.Length > 0)
            startsWithFormula = trimmedStart[0] is '=' or '+' or '-' or '@';

        return startsWithFormula ? "'" + safe : safe;
    }

    private static string RedactField(
        string value,
        bool redactSensitiveFields,
        bool redactUserIdentifiers,
        out bool wasRedacted)
    {
        if (redactSensitiveFields)
            return RedactText(value, redactUserIdentifiers, out wasRedacted);

        if (redactUserIdentifiers)
            return RedactUserIdentifiersOnly(value, out wasRedacted);

        wasRedacted = false;
        return value;
    }

    private static string RedactUserIdentifiersOnly(string input, out bool wasRedacted)
    {
        if (string.IsNullOrEmpty(input))
        {
            wasRedacted = false;
            return input ?? string.Empty;
        }

        string current = ApplyPatterns(input, UserIdentifierPatterns, out wasRedacted, out bool timedOut);
        if (timedOut)
        {
            wasRedacted = true;
            return "[REDACTED_ON_TIMEOUT]";
        }

        return current;
    }

    private static string ApplyPatterns(
        string input,
        IReadOnlyList<(Regex Pattern, string Replacement)> patterns,
        out bool changed,
        out bool timedOut)
    {
        string current = input;
        changed = false;
        timedOut = false;

        try
        {
            foreach ((Regex pattern, string replacement) in patterns)
            {
                string updated = pattern.Replace(current, replacement);
                if (!string.Equals(updated, current, StringComparison.Ordinal))
                {
                    current = updated;
                    changed = true;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            timedOut = true;
            changed = true;
            return "[REDACTED_ON_TIMEOUT]";
        }

        return current;
    }
}
