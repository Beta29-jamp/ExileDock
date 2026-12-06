# Third-party notices / Уведомления о сторонних компонентах

ExileDock is an independent program. It is **not affiliated with or endorsed by Grinding Gear Games**. *Path of Exile* and
*Path of Exile 2* and their names, images and texts belong to Grinding Gear Games (see `GAME-DATA-SOURCES.md`).

ExileDock itself is distributed under the GNU General Public License, version 3 (`LICENSE`; Copyright (C) 2026 Beta 29). That licence does **not** extend to the game
materials of Grinding Gear Games and does not replace the licences below. Full licence texts are in `docs/licenses/`.

The machine-readable list with versions and checksums is `ExileDock-SBOM.json` (CycloneDX 1.5). Where a licence text or a
version is not in the files of a component, this is said in the table; it is not guessed.

## Components that ship in the package

| Component | Version | Author / holder | Licence | Where the text is |
|---|---|---|---|---|
| Path of Building Community (PoE 2) — calculation engine and data scripts | 0.23.1 (commit 7d6f530c) | Path of Building Community contributors; (c) 2016 David Gowor | MIT | `docs/licenses/PoB2-LICENSE.md` |
| LuaJIT | 2.1.1793275035 | Mike Pall, (C) 2005-2026 | MIT | `docs/licenses/LuaJIT-COPYRIGHT.txt` |
| SkiaSharp (managed + native) | 4.158.0 | Microsoft Corporation, Xamarin Inc. | MIT; Skia itself BSD-3-Clause | `docs/licenses/SkiaSharp-LICENSE.txt`, `docs/licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt` |
| .NET 10 runtime, Windows Desktop runtime (WPF) | 10.0.15 | Microsoft Corporation, .NET Foundation | MIT | https://github.com/dotnet/runtime/blob/main/LICENSE.TXT |
| dkjson | 2.5 | (C) 2010-2013 David Heiko Kolf | MIT | in the header of `vendor/pob2/runtime/lua/dkjson.lua` |
| lua-profiler | not stated | (c) 2018-2020 Charles Mallah | MIT | header of `lua-profiler.lua` |
| sha2.lua | not stated | Egor Skriptunoff | MIT | header of `sha2.lua` |
| sha1.lua | 0.6.0 | Peter Melnichenko (mpeterv), based on code by J. Friedl, E. Decker, E. Garcia Cota | MIT | `docs/licenses/sha1-lua-LICENSE.txt` (copy of the text inside the module) |
| LuaSocket (`socket.dll`, `socket.lua`) | not stated | (C) 2004-2022 Diego Nehab | MIT | `docs/licenses/LuaSocket-LICENSE.txt` |
| lua-utf8 (`lua-utf8.dll`) | not stated | (c) 2018 Xavier Wang | MIT | `docs/licenses/lua-utf8-LICENSE.txt` |
| base64.lua | 3.0 | (c) 2009 Alex Kloss | LGPL, "version 2" as written in the file header (read in the stricter sense: LGPL-2.0) | `docs/licenses/LGPL-2.0.txt`, `docs/licenses/LGPL-2.1.txt` |
| Microsoft Visual C++ runtime DLLs (`msvcp140`, `vcruntime140`, `vcruntime140_1`, `msvcr100`) | not stated | Microsoft Corporation | Microsoft Visual C++ Redistributable terms | — |

### MIT licence (the text that applies to every component marked MIT above)

```
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

Each holder's copyright line is given in the table or in the licence file named there.

### LGPL note (base64.lua)

`base64.lua` is a plain Lua source file inside `vendor/pob2/runtime/lua/`. It is not linked into `ExileDock.exe`. You can
replace it with your own version of the file. The LGPL applies to that file only.

The header of the file says only "LGPL2" and does not say "or later", so the version is not certain. We apply the stricter
reading (GNU Library General Public License 2.0) and ship both texts (2.0 and 2.1). The obligations that matter for a
separate, unmodified, replaceable source file are the same under both: this notice, the licence text, and the file itself
in readable source form.

## Developer tools (never part of a package for users)

| Tool | Licence | Use |
|---|---|---|
| pyooz 0.0.8 | GPL-3.0-or-later | reads archives of the game when a developer builds a language pack |
| dat-schema | MIT | table layouts used by the same step |

## Game materials

Grinding Gear Games owns the game data, texts and images. The package contains some of them (the passive tree, item icons, data
files of Path of Building). Whether they may be redistributed is **not confirmed**: see `GAME-DATA-SOURCES.md` and
`LOCALIZATION-SOURCES.md`.
