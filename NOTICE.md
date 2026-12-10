# PZA's NarkOS: notices

By **PZA**. GPLv3 or later (LICENSE).

- **Font** (`tools/font/narko5x8.txt`, `mod/src/Core/Font.cs`): drawn by PZA for this mod, glyph by glyph; not copied from any font.
- **Sounds** (`mod/sounds/*.wav`): synthesised by `tools/sound/make_sounds.py` (sine, square and noise with filters, fixed seed); no
  recordings or samples. PZA's own, under the mod's licence.
- **CRT shader** (`mod/src/Core/CrtShader.cs`): PZA's own maths.
- **MeitouMoonscript** (pza.moonscript, by PZA) runs the Lua programs; it is a dependency, not shipped here. It bundles MoonSharp (BSD-3),
  see its own NOTICE.
- **Art from Gemini** (`art/gemini/`, the raw files; `art/*.png` and `mod/ui/bezel-narkos.png` keyed / cut by `tools/art/`): made by
  the user with Gemini for PZA's NarkOS (bezel, NarkOS logo, splash card, concept views of the machine). Art by PZA (generated
  with Gemini).
- **Managed Doom** (`ManagedDoom.Core.dll`, `mod/src/Game/DoomSession.cs`): core engine from `sinshu/managed-doom` (GPL-2.0-or-later;
  Copyright (C) 1993-1996 Id Software, Inc.; Copyright (C) 2019-2020 Nobuaki Tanaka), compiled without Silk/GLFW/OpenAL. No copyrighted
  Doom WAD data is bundled; players supply their own WAD or open-source Freedoom (BSD-3-Clause) in `wads\`.
