# Third-party notices

## bcdec

`src/OpenSix.Core/Imaging/BcDecoder.cs` and `BcDecoder.Bc6.cs` contain C# ports of the block decoders from bcdec
(https://github.com/iOrange/bcdec), used under the MIT licence:

Copyright (c) 2022 Sergii Kudlai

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

## forge9

`src/OpenSix.Core/Archives/Rpf9` reads GTA VI (Xbox Series) RPF9 archives. Its table cipher (`Rpf9Cipher.cs`) is a C#
port of `src/rpf9/crypto.rs`, and its header, entry and zlib chain reading follow `header.rs`, `entry.rs` and
`reader.rs`, from forge9 by nineforge0 (https://github.com/nineforge0/forge9), used under the MIT licence. forge9 ships
no key material, and neither does OpenSix.

MIT License

Copyright (c) 2026 nineforge0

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

## GTA-6-Webshooters

The GTA VI animation importer's retargeting (`src/OpenSix.Core/Formats/Gta6/Gta6AnimationRetarget.cs`), its clip
encoder (`Gta6AnimationEncoder.cs`) and its Unreal PSA reader (in `Gta6AnimationReaders.cs`) are C# ports of
`retarget.py`, `encode.py`, `movertail.py` and `psa.py` from the GTA-6-Webshooters converter ("Spider-Man web shooters
for GTA VI"), used under the GNU General Public License v3.0. OpenSix is released under the same licence; its text is
in [LICENSE](LICENSE).

## VicePeds

The model porter's auto-rigger (`src/OpenSix.Core/Formats/Gta6/Port/Gta6AutoRig.cs`, `Gta6RigSolid.cs`) is a C# port of
`importer/src/rig.js`, its bone name matching (`Gta6BoneMap.cs`) of `importer/src/bonemap.js`, and the texture finding in
`src/OpenSix.Core/Tools/Blender/import_any.py` follows `importer/src/materials.js`, from VicePeds by FrosttysBots
(https://github.com/FrosttysBots/VicePeds), used under the MIT licence:

MIT License

Copyright (c) 2026 FrosttysBots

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

## GTA V Script Decompiler (external, not bundled)

"Decompile script" for GTA V `.ysc` files runs GTA V Script Decompiler by Nathan James (njames93,
https://github.com/njames93/GTA-V-Script-Decompiler) as a separate program that the user supplies and chooses in
Tools > Options > Tools. OpenSix contains none of its source code, data files or binaries and does not distribute
it; it only starts the user's own copy and reads the file that copy writes.

## AvalonEdit

The OpenSix desktop editor uses [AvalonEdit](https://github.com/icsharpcode/AvalonEdit) 6.3.1.120.

Copyright (c) AvalonEdit Contributors

The MIT license reproduced above also applies to AvalonEdit.

## NLayer

OpenSix decodes MPEG audio with [NLayer 3.0.1](https://www.nuget.org/packages/NLayer/3.0.1).

Copyright (c) 2018 Mark Heath, Andrew Ward & Contributors

The MIT license reproduced above also applies to [NLayer](https://github.com/naudio/NLayer/blob/cdd16ea2a389b30f99d5797ad7b09224ab29e01a/LICENSE).

## NVorbis

OpenSix decodes Ogg Vorbis audio with [NVorbis 0.10.5](https://www.nuget.org/packages/NVorbis/0.10.5).

Copyright (c) 2020 Andrew Ward

The MIT license reproduced above also applies to [NVorbis](https://github.com/NVorbis/NVorbis).

## Concentus

OpenSix decodes GTA VI's Opus audio with [Concentus 2.2.3](https://www.nuget.org/packages/Concentus/2.2.3), a C# port of
the Opus reference implementation. Its copyright holders (Skype Limited, Xiph.Org Foundation, CSIRO, Microsoft
Corporation and others) and BSD-style redistribution terms are in [the Concentus license](docs/licenses/Concentus.md).

## PCRE.NET and PCRE2

The regular expression search uses [PCRE.NET](https://github.com/ltrzesniewski/pcre-net) 1.6.1 and its bundled PCRE2 library.
The authors' copyright and redistribution terms are in [the PCRE.NET and PCRE2 license](docs/licenses/PCRE.NET.md).

## MinHook

`plugins/third_party/minhook` is MinHook 1.3.4 (https://github.com/TsudaKageyu/minhook), used by `OpenSix.asi`
under the BSD 2-clause licence. Its full licence text, including the Hacker Disassembler Engine notices
(Copyright (c) 2008-2009, Vyacheslav Patkov), is in `plugins/third_party/minhook/LICENSE.txt`.

MinHook - The Minimalistic API Hooking Library for x64/x86
Copyright (C) 2009-2017 Tsuda Kageyu.
All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the
following conditions are met:

 1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following
    disclaimer.
 2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the
    following disclaimer in the documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES,
INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY,
WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

## ScriptHookVI

`plugins/third_party/scripthookvi` holds the SDK headers of ScriptHookVI 1.0 (`scripthook_vi.h`, `native_caller.h`,
`natives.h`, `nod_renderer.h`), which the GTA VI plugin implements so plugins written for ScriptHookVI run under larp,
under the MIT licence. The ways `plugins/larp/larp_shv_world.cpp` finds the game's entity pools, control lock, render
camera and entity mask colours, and the menu icons `plugins/larp/larp_shv_ui.cpp` draws, are taken from ScriptHookVI
1.0's source. Its licence text is in `plugins/third_party/scripthookvi/LICENSE`.

MIT License

Copyright (c) 2026 Travers (ScriptHookVI & Nod Menu)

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

## Game pictures

`src/OpenSix.App/Assets/Games/*.png` are 128-pixel crops of Rockstar Games artwork, shown in the game picker to
identify each game:

- `rdr2.png`: from the Steam library artwork for Red Dead Redemption 2 (app 1174180).
- `five.png`, `gta6.png` and `mp3.png`: game icons shared on SteamGridDB (steamgriddb.com) for Grand Theft Auto V,
  Grand Theft Auto VI and Max Payne 3.
- `iv.png`: from the Grand Theft Auto IV logo on Wikimedia Commons (`File:GTA_IV_logo.svg`).

Grand Theft Auto, Max Payne, Red Dead Redemption and their logos are trademarks of Take-Two Interactive Software and
Rockstar Games. The pictures only name the games; this project is not affiliated with or endorsed by either company.
