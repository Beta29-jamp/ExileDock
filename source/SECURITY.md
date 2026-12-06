# Security policy

## Reporting a vulnerability

Please report security problems **privately**, not in a public issue: jamp2341@gmail.com.
Include the version of ExileDock (Settings → About), what you did and what happened. Do not send build codes, clipboard contents,
tokens or passwords.

## Supported versions

Only the latest stable release receives security fixes. The runtime is .NET 10 LTS (supported until 14 November 2028).

## What the program does to stay safe

* Runs as a normal user (`asInvoker`); it never asks for administrator rights.
* Does not read or write game memory, inject code or hook the game.
* Updates are verified: ECDSA P-256 signature of the manifest, SHA-256 of every file, staging folder, backup, and the program
  keeps the previous version for a rollback. Archives are checked for unsafe paths (Zip Slip), links, size and file count.
* Imported builds and items are parsed with limits (size, decompression ratio); XML with DTD is rejected.
* LuaJIT runs as a separate process with a timeout, a bounded output and no shell.
* Web links are opened only if they are plain http(s).
* No telemetry, no secrets in the package (checked by a scanner for every release).

See `Security-Audit-Report.md` in the release documents for the findings and what is still open.
