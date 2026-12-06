# ExileDock — dependencies

Generated from the SBOM of the release (`ExileDock-SBOM.json`, CycloneDX 1.5, 21 components). Licence texts:
`docs/licenses/` and `THIRD-PARTY-NOTICES.md`. The list also names build and developer tools that are not distributed (ILLink tasks, pyooz,
dat-schema) and game data that has **no redistribution licence**. Known gaps of the SBOM: no dependency graph, no vulnerability field, four
components without a file hash.

| Component | Version | Supplier | Licence |
|---|---|---|---|
| Microsoft.NET.ILLink.Tasks | 10.0.15 | nuget.org | MIT |
| SkiaSharp | 4.158.0 | nuget.org | MIT |
| SkiaSharp.NativeAssets.macOS | 4.158.0 | nuget.org | MIT |
| SkiaSharp.NativeAssets.Win32 | 4.158.0 | nuget.org | MIT |
| Path of Building Community (PoE 2) | 0.23.1 | Path of Building Community contributors | MIT |
| ExileDock PoB2 adapters (driver.lua, calcs.lua, optimizer.lua) | exilelens-pob2-v3 | Beta 29 | GPL-3.0-only |
| LuaJIT | 2.1.1793275035 | Mike Pall | MIT |
| LuaSocket | unknown | Diego Nehab | MIT |
| lua-utf8 (luautf8) | unknown | Xavier Wang (starwing) | MIT |
| dkjson | 2.5 | David Heiko Kolf | MIT |
| lua-profiler | unknown | Charles Mallah | MIT |
| sha2.lua | unknown | Egor Skriptunoff | MIT |
| sha1.lua | 0.6.0 | Peter Melnichenko (mpeterv) | MIT |
| base64.lua | 3.0 | Alex Kloss | LGPL-2.0 (the file header says 'LGPL2'; read in the stricter sense as the GNU Library GPL, version 2) |
| Lua XML handling (xml.lua) | unknown | Path of Building / based on code by Roberto Ierusalimschy | not stated in the file (the Path of Building repository is MIT) |
| Microsoft Visual C++ runtime (msvcp140, vcruntime140, vcruntime140_1, msvcr100) | unknown | Microsoft Corporation | Microsoft Visual C++ Redistributable terms (distributable code) |
| .NET runtime and Windows Desktop runtime (self-contained) | 10.0.15 | Microsoft Corporation / .NET Foundation | MIT |
| Skia (native library of SkiaSharp) | see SkiaSharp | Google / Skia authors | BSD-3-Clause |
| pyooz | 0.0.8 | third party | GPL-3.0-or-later |
| dat-schema | pinned by schema createdAt 1795950938 | poe-tool-dev | MIT |
| Path of Exile 2 game data and artwork (tree, item icons, texts) | game build used for the data | Grinding Gear Games | proprietary — no redistribution licence is held |
