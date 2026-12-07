using WinForge.Core.Logs;

namespace WinForge.Core.Tests;

public sealed class LogSensitiveDataRedactorTests
{
    [Theory]
    [InlineData("Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjMifQ.sig123")]
    [InlineData("Authorization: Basic dXNlcjpwYXNz")]
    [InlineData("Authorization: Negotiate YIIGYAYGKwYBBQUCoIIGVDCCBlCg")]
    [InlineData("Cookie: session=abc123; csrf=xyz789")]
    [InlineData("Header token=super-secret-value-99")]
    [InlineData("api_key: abcd-1234-efgh-5678")]
    [InlineData("{\"secret\":\"json-secret-1\",\"access_token\":\"tok-777\"}")]
    [InlineData("{\"secret\":\"abc\\\"escaped-secret-end\"}")]
    [InlineData("Server=localhost;Database=db;Password=MyPass!23;Trusted_Connection=False")]
    public void RedactText_ScrubsSecretsAndSetsFlag(string raw)
    {
        string redacted = LogSensitiveDataRedactor.RedactText(raw, redactUserIdentifiers: false, out bool wasRedacted);

        Assert.True(wasRedacted);
        Assert.DoesNotContain("sig123", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("dXNlcjpwYXNz", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("YIIGYAYGKwYBBQUCoIIGVDCCBlCg", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("xyz789", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value-99", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("abcd-1234-efgh-5678", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("json-secret-1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("escaped-secret-end", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-777", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("MyPass!23", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactText_ScrubsPrivateKeyBlockAndSetsFlag()
    {
        string beginMarker = string.Concat("-----", "BEGIN ", "RSA PRIVATE", " KEY-----");
        string endMarker = string.Concat("-----", "END ", "RSA PRIVATE", " KEY-----");
        string raw = string.Join("\n", beginMarker, "MIIEowIBAAKCAQEA", endMarker);

        string redacted = LogSensitiveDataRedactor.RedactText(raw, redactUserIdentifiers: false, out bool wasRedacted);

        Assert.True(wasRedacted);
        Assert.Equal("[REDACTED_PRIVATE_KEY]", redacted);
        Assert.DoesNotContain("MIIEowIBAAKCAQEA", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactText_OptionallyScrubsUserIdentifiers()
    {
        string raw = @"User SID S-1-5-21-100-200-300-1001 profile C:\Users\alice\AppData email alice@example.com username=alice_admin";

        string withoutUserScrub = LogSensitiveDataRedactor.RedactText(raw, redactUserIdentifiers: false, out bool changed1);
        Assert.False(changed1);
        Assert.Contains("alice@example.com", withoutUserScrub, StringComparison.Ordinal);
        Assert.Contains("alice_admin", withoutUserScrub, StringComparison.Ordinal);

        string withUserScrub = LogSensitiveDataRedactor.RedactText(raw, redactUserIdentifiers: true, out bool changed2);
        Assert.True(changed2);
        Assert.DoesNotContain("100-200-300", withUserScrub, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Users\alice", withUserScrub, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice@example.com", withUserScrub, StringComparison.Ordinal);
        Assert.DoesNotContain("alice_admin", withUserScrub, StringComparison.Ordinal);

        string multiWord = @"Opened C:\Users\Alice Smith\Documents\report.txt";
        string scrubbedMultiWord = LogSensitiveDataRedactor.RedactText(multiWord, redactUserIdentifiers: true, out bool changed3);
        Assert.True(changed3);
        Assert.Equal(@"Opened C:\Users\[REDACTED]\Documents\report.txt", scrubbedMultiWord);

        string jsonAndEntra = "{\"username\":\"alice_json\"} Entra S-1-12-1-111-222-333-444 path C:/Users/Alice/doc.txt";
        string scrubbedEntra = LogSensitiveDataRedactor.RedactText(jsonAndEntra, redactUserIdentifiers: true, out bool changed4);
        Assert.True(changed4);
        Assert.DoesNotContain("alice_json", scrubbedEntra, StringComparison.Ordinal);
        Assert.DoesNotContain("111-222-333-444", scrubbedEntra, StringComparison.Ordinal);
        Assert.DoesNotContain("C:/Users/Alice", scrubbedEntra, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RedactEntry_RedactsUserIdentifierFieldWhenRequested()
    {
        var entry = new LogEntry(
            EntryId: "1",
            TimestampUtc: DateTimeOffset.UtcNow,
            Source: LogSourceKind.WinForgeAudit,
            ProviderName: "Test",
            Severity: LogSeverity.Information,
            EventId: 10,
            Message: "Completed with password=topsecret",
            UserIdentifier: "S-1-5-21-1-2-3-1000");

        LogEntry exported = LogSensitiveDataRedactor.RedactEntry(entry, redactSensitiveFields: true, redactUserIdentifiers: true);

        Assert.True(exported.WasRedacted);
        Assert.DoesNotContain("topsecret", exported.Message, StringComparison.Ordinal);
        Assert.Equal("[REDACTED_USER]", exported.UserIdentifier);

        var piiOnlyEntry = new LogEntry(
            EntryId: "2",
            TimestampUtc: DateTimeOffset.UtcNow,
            Source: LogSourceKind.WinForgeAudit,
            ProviderName: "Test",
            Severity: LogSeverity.Information,
            EventId: 11,
            Message: "user=bob token=keep-secret-when-false",
            UserIdentifier: "bob");

        LogEntry piiScrubbed = LogSensitiveDataRedactor.RedactEntry(piiOnlyEntry, redactSensitiveFields: false, redactUserIdentifiers: true);
        Assert.True(piiScrubbed.WasRedacted);
        Assert.Contains("keep-secret-when-false", piiScrubbed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bob", piiScrubbed.Message, StringComparison.Ordinal);
        Assert.Equal("[REDACTED_USER]", piiScrubbed.UserIdentifier);

        var providerCatEntry = new LogEntry(
            EntryId: "3",
            TimestampUtc: DateTimeOffset.UtcNow,
            Source: LogSourceKind.WinForgeAudit,
            ProviderName: "Auth password=leaked-provider-secret",
            Severity: LogSeverity.Warning,
            EventId: 12,
            Message: "Clean message",
            Category: @"C:\Users\alice\cat");
        LogEntry scrubbedMeta = LogSensitiveDataRedactor.RedactEntry(providerCatEntry, redactSensitiveFields: true, redactUserIdentifiers: true);
        Assert.True(scrubbedMeta.WasRedacted);
        Assert.DoesNotContain("leaked-provider-secret", scrubbedMeta.ProviderName, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", scrubbedMeta.Category!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("=CMD('calc')", "'=CMD('calc')")]
    [InlineData("\r\n=CMD()", "' =CMD()")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(A1:A2)", "'@SUM(A1:A2)")]
    [InlineData("\t=cmd", "'\t=cmd")]
    [InlineData(" =hyperlink", "' =hyperlink")]
    [InlineData("Normal text", "Normal text")]
    public void NeutralizeCsvFormula_PrefixesRiskyLeadingCharacters(string raw, string expected)
    {
        Assert.Equal(expected, LogSensitiveDataRedactor.NeutralizeCsvFormula(raw));
    }
}
