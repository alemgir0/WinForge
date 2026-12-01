# Desktop Secure Coding Rules (WinForge)

Selectively adapted for native Windows / .NET 10 desktop tooling from `BehiSecc/VibeSec-Skill` (Apache-2.0, pinned commit `1d5b2af0cbb52fe6867df3919d0597d90f1fedf6`). Official Microsoft Learn documentation and WinForge native security contracts always take precedence.

## 1. Input & Path Validation
- Reject null bytes (`\0`), control characters, UNC paths (`\\server\share`), device prefixes (`\\?\`, `\\.\`), drive-relative paths, NTFS Alternate Data Streams (`:` outside drive letter), and `..` traversal segments.
- Enforce **path-segment-aware** containment checks (`Path.GetFullPath` + trailing `Path.DirectorySeparatorChar` with `StringComparison.OrdinalIgnoreCase` on Windows) so `C:\Staging-evil` never matches `C:\Staging`.
- Open with `FILE_FLAG_OPEN_REPARSE_POINT` and reject `FileAttributes.ReparsePoint` on target objects and every inspected ancestor. Reject hardlinks (`NumberOfLinks > 1`).

## 2. Command & Process Execution Safety
- Never invoke `cmd.exe /c` or shell-concatenate untrusted arguments.
- Always use `ProcessStartInfo` with `UseShellExecute = false` and `ArgumentList` (exact discrete arguments, never raw string interpolation).
- Guard against argument injection: validate external IDs (e.g., WinGet package IDs, IPv4 addresses, port numbers) against strict character allowlists and pass `--` where supported before positional values.
- Use vetted absolute executable paths and controlled working directories; never inherit untrusted current directories into privileged child processes.

## 3. Archives (ZIP) & Deserialization Safety
- For every ZIP entry: reject absolute paths, `..` segments, `:` (ADS), drive prefixes, symlink/reparse attributes, duplicate case-insensitive normalized paths, and unmanifested files.
- Enforce bounded entry count, per-file max uncompressed bytes, total max uncompressed bytes, and maximum compression ratio (Zip Bomb protection).
- For JSON (`System.Text.Json`): enforce max file size before reading, strict `MaxDepth`, explicit schema type/version check, exact property/duplicate checks where security-sensitive, and typed DTO deserialization (never `BinaryFormatter`, never polymorphic `$type` deserialization).
- For XML: always configure `XmlReaderSettings` with `DtdProcessing = DtdProcessing.Prohibit` and `XmlResolver = null` (prevents XXE).

## 4. Credential Handling & Sensitive Logging
- Never store, prompt for, log, or pass passwords, private keys, or raw authentication tokens in environment variables, CLI arguments, TRX files, or checked-in JSON evidence.
- Redact personal profile paths (`%USERPROFILE%`) and exclude personal SIDs, usernames, serial numbers, MAC/IP addresses, and uninstall commands from portable exports and checked-in evidence.
- Keep UI error messages bounded and opaque; never dump raw unhandled stack traces or internal machine secrets into normal user views.

## 5. Dependency Trust & Supply Chain
- Pin exact package versions in `.csproj` (or future `Directory.Packages.props`).
- Keep `NuGet.Config` scoped strictly to cleared official `nuget.org` over HTTPS.
- Audit dependencies (`dotnet package list --vulnerable --include-transitive`) without disabling NuGet Audit; treat unavailable audit endpoints as **Unavailable**, never **Passed**.
