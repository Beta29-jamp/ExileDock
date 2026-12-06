# Contributing

The repository is private for now; this file describes how work is done so a contribution is predictable.

* Build: .NET 10 SDK, `dotnet build tests/ExileCore.Tests -c Release`, then `dotnet tests/ExileCore.Tests/bin/Release/net10.0-windows/ExileDock.Tests.dll`.
* The interface is written in Russian; English is a dictionary keyed by the Russian text (`src/ExileCore.App/Localization/en-US`). A new
  visible text needs an English entry; `--bilingual-ui` shows what is missing. See `docs/bilingual.md`.
* Do not change PoB2 files, formulas, trade stat ids or the Direct3D 11 renderer without a reason confirmed by tests.
* Do not add game memory access, injection, automation of play or chat typing. Public builds copy commands, they do not send them.
* No secrets in the repository: the release step runs a secret scan over the files and the Git history.
* Language packs are made with the developer tools (`tools/localization`), never at the user's computer.
* Commit messages: what changed and why; the release checklist is `docs/release-process.md`.
