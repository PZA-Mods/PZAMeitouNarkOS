# PZA's NarkOS for Meitou

[![ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/V1V52D7I3O)

> **Version 0.1.1 (prototype; multiplayer pass: a joined player's breach rewards and test placement are server-checked)** · Meitou `>=0.20.1` (the CRT needs 0.24.1's post passes; older games get a flat screen) ·
> needs MeitouMoonscript `>=0.12.0` · mod id `pza.narkos` · not released

| How | What |
|---|---|
| **NARKOS** button | switch the terminal on / off (drag it anywhere) |
| F10 > Mods > NarkOS | on / off, and the boot demo (types `ledger`, then `war`) |
| Type on the screen | while it is on, the terminal has the keyboard: letters show on its prompt, Enter runs the line; click elsewhere to give the keyboard back |
| Bezel LED / first knob | POWER (switch off) / SKIP (jump past the boot) |

No hotkey: every safe Shift letter is already taken by PZA's other mods (design doc section 8).

An outpost computer for Kenshi on Meitou. Switch it on and an old CRT warms up: a dot, a white line, the picture opening with a flash and a
degauss wobble, the BIOS POST typing out (memory count, `/dev/okranite`, your installed mods found as drivers), the logo, then a shell.
Programs are small Lua files run by MeitouMoonscript, read-only: `ledger` (PZA's Supply Lines), `war` (Dustlife), `news` (The Wasteland
Remembers). Pick **NarkOS**, the heretic Tech Hunter build, or **OkranOS**, licensed by the Phoenix.

By PZA. GPLv3 or later. Build: `mod\build.ps1 -Check` (offline check + fuzz; installs nothing).
