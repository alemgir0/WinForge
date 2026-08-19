---
name: windows-native-development
description: Guides safe native Windows integration in WinForge using Win32, printing APIs, Registry, services, WMI/CIM, P/Invoke, privileges, and PowerShell interoperability. Use when implementing or debugging Windows-specific system functionality.
---

# Windows Native Development

## General Approach

When implementing Windows functionality, prefer this order:

1. Supported managed .NET API
2. Supported Windows management API
3. PowerShell/CIM when it provides a stable supported interface
4. Direct Win32 P/Invoke when lower-level control is required

Do not use undocumented registry manipulation when a supported API exists.

## Documentation

Windows native APIs are detail-sensitive.

Before implementing unfamiliar Win32 structures, flags, privilege behavior, printing APIs, or driver interactions:

1. Verify current official documentation.
2. Check structure layout and field semantics.
3. Check Unicode vs ANSI entry points.
4. Check ownership and memory-management requirements.
5. Check required privileges.
6. Check documented error behavior.

Do not invent constants from memory.

## P/Invoke

Keep native declarations isolated.

Prefer:

- explicit `LibraryImport`/supported interop patterns when appropriate
- Unicode APIs
- SafeHandle where ownership exists
- correct native integer widths
- explicit SetLastError behavior when required
- immediate capture of native errors

Avoid scattering DllImport declarations throughout feature code.

## Registry

Before writes:

- determine hive
- determine 32/64-bit view when relevant
- detect whether the value exists
- capture previous value/type
- distinguish missing value from empty value
- verify after writing

Do not recursively delete keys unless the behavior is explicitly required and reviewed.

## Windows Services

Differentiate:

- querying state
- start/stop
- startup type
- service configuration
- service deletion

Do not treat service restart as a harmless diagnostic operation.

The Print Spooler may affect every installed printer and active print job.

## Printing Model

Treat the Windows printing stack as layered.

Relevant layers may include:

1. Application print settings
2. PrintTicket
3. DEVMODE public fields
4. Driver-private DEVMODE
5. Per-user printer preferences
6. Queue/machine printing defaults
7. Printer queue
8. Printer driver
9. Printer port
10. Physical device configuration

When diagnosing a mismatch, identify which layer owns the conflicting state.

## Printer Inventory

Read-only printer discovery should not require administrator privileges when Windows permits it.

Inventory may include:

- queue name
- status
- default state
- driver
- port
- sharing
- job count
- supported capabilities
- effective paper size
- duplex
- color
- print processor where diagnostically useful

Unavailable information should be represented as unknown, not guessed.

## Printer Mutation

Before changing a printer:

1. Capture queue identity.
2. Capture relevant current configuration.
3. Determine whether the driver supports the requested capability.
4. Apply the change through the highest-level reliable API.
5. Read the effective configuration again.
6. Report differences between requested and effective state.

Do not assume the driver accepted a setting merely because the API call returned successfully.

## DEVMODE

Public DEVMODE fields and driver-private data are different concerns.

Do not manually fabricate or truncate driver-private DEVMODE data.

When native driver validation is required, use documented driver/printing APIs to obtain and normalize configuration.

## Test Safety

Normal unit tests must never:

- remove real printer queues
- remove printer drivers
- purge real print jobs
- restart the Print Spooler
- modify machine printer defaults
- modify physical device configuration

Native mutation integration tests must be opt-in and clearly identified.
