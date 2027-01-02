# Third-party notices

This document lists third-party adapted source code, bundled resources, NuGet dependencies (direct and transitive), and native binaries redistributed with Nullscent. It is packaged alongside both installer and portable distributions (`ThirdPartyNotices.md`).

**This document is not the general license for Nullscent itself.**

---

## 1. Adapted source code

### osu!lazer mania difficulty

The star rating implementation in `Nullscent/Rulesets/Mania/Difficulty` adapts
the mania calculator, strain processing and legacy chord ordering from
[ppy/osu at 1f2c791f4e](https://github.com/ppy/osu/tree/1f2c791f4e54f91da75ffd712d28b7c07128e973/osu.Game.Rulesets.Mania).
The upstream calculation version is 20241007. There is no dependency on
osu!lazer or osu!framework at runtime.

Copyright (c) 2025 ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT License (full text in Section 5).

### Microsoft .NET Framework Reference Source

The legacy sorting behavior in `Nullscent/Rulesets/Mania/Difficulty/ManiaChordOrder.cs` is based on the Microsoft .NET
Framework [Reference Source](https://github.com/microsoft/referencesource/blob/main/mscorlib/system/collections/generic/arraysorthelper.cs).

Copyright (c) Microsoft Corporation. Licensed under the MIT License (full text in Section 5).

### LZMA1 specification (`LzmaDecoder.cs`)

`Nullscent/Rulesets/Mania/Replays/LzmaDecoder.cs` is an independent bounded pure-C# decoder implementing the public LZMA1 stream specification originally published in the LZMA SDK by Igor Pavlov (Public Domain), used solely to read legacy `.osr` replay streams without adding external NuGet dependencies.

---

## 2. Bundled font resource (`Nullscent/fuente.otf`)

`Nullscent/fuente.otf` is **Corporate Logo Rounded ver2** (`コーポレート・ロゴ（ラウンド） ver2`, Bold, Version `10.110;FEAKit 1.0`), distributed under the **SIL Open Font License 1.1** (full text in Section 5):

- `[KANA_main] LOGOTYPE.JP`
- `[Genshin] Copyright 2014 Jikasei Font Kobo by MM.`
- `[Source Han Sans] © 2014-2020 Adobe (http://www.adobe.com/), with Reserved Font Name 'Source'.`
- `[M+] Copyright 2015 M+ FONTS PROJECT`

---

## 3. NuGet dependencies (direct and transitive)

| Package | Version | Kind | License | Copyright / Author (from package metadata) |
| --- | --- | --- | --- | --- |
| `MonoGame.Framework.WindowsDX` | `3.8.4.1` | Direct | Microsoft Public License (Ms-PL) | MonoGame Team ([MonoGame](https://github.com/MonoGame/MonoGame)) |
| `MonoGame.Content.Builder.Task` | `3.8.6.1` | Direct (build) | Microsoft Public License (Ms-PL) | MonoGame Team ([MonoGame](https://github.com/MonoGame/MonoGame)) |
| `FontStashSharp.MonoGame` | `1.5.5` | Direct | Zlib | FontStashSharpTeam ([FontStashSharp](https://github.com/FontStashSharp/FontStashSharp)) |
| `FontStashSharp.Base` | `1.2.3` | Transitive | Zlib | FontStashSharpTeam |
| `FontStashSharp.Rasterizers.StbTrueTypeSharp` | `1.2.3` | Transitive | Zlib | FontStashSharpTeam |
| `Cyotek.Drawing.BitmapFont` | `2.0.4` | Transitive | MIT | Copyright © 2012-2022 Cyotek Ltd. All Rights Reserved. |
| `StbImageSharp` | `2.30.15` | Transitive | Public Domain / MIT | StbImageSharpTeam ([StbSharp/StbImageSharp](https://github.com/StbSharp/StbImageSharp)) |
| `StbTrueTypeSharp` | `1.26.12` | Transitive | Public Domain | StbTrueTypeSharpTeam ([rds1983/StbSharp](https://github.com/rds1983/StbSharp)) |
| `SharpDX`, `SharpDX.Direct3D11`, `SharpDX.DXGI` | `4.2.0` | Direct / Transitive | MIT | Copyright (c) 2010-2016 Alexandre Mutel ([SharpDX](https://github.com/sharpdx/SharpDX)) |
| `SharpDX.Direct2D1`, `Direct3D9`, `Mathematics`, `MediaFoundation`, `XAudio2`, `XInput` | `4.0.1` | Transitive (MonoGame) | MIT | Copyright (c) 2010-2016 Alexandre Mutel |
| `Velopack` | `1.2.0` | Direct | MIT | Copyright © Velopack Ltd. All rights reserved. ([Velopack](https://github.com/velopack/velopack)) |
| `ManagedBass`, `ManagedBass.Mix` | `4.0.2` | Direct | MIT | Copyright (c) 2016 Mathew Sachin ([ManagedBass](https://github.com/ManagedBass/ManagedBass)) |
| `.NET` runtime & `System.*` / `Microsoft.NETCore.*` packages | Various (`.NET 8` self-contained / NuGet) | Runtime / Transitive | MIT | © Microsoft Corporation / .NET Foundation and Contributors |

---

## 4. Proprietary native audio binaries (`bass.dll`, `bassmix.dll`)

- **BASS** (`bass.dll`) and **BASSmix** (`bassmix.dll`) — Copyright (c) Un4seen Developments Ltd. ([https://www.un4seen.com/](https://www.un4seen.com/)).
- **License terms:** Proprietary freeware for **non-commercial use only**. Redistribution of these compiled binaries is permitted as part of a non-commercial product without sublicensing, reselling, or claiming ownership of the BASS libraries. Commercial use requires a separate commercial license from Un4seen Developments Ltd.

---

## 5. Full license texts

### MIT License

```text
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

### Microsoft Public License (Ms-PL)

Applies to `MonoGame.Framework.WindowsDX` and `MonoGame.Content.Builder.Task`:

```text
Microsoft Public License (Ms-PL)

This license governs use of the accompanying software. If you use the software,
you accept this license. If you do not accept the license, do not use the
software.

1. Definitions
The terms "reproduce," "reproduction," "derivative works," and "distribution"
have the same meaning here as under U.S. copyright law.
A "contribution" is the original software, or any additions or changes to the
software.
A "contributor" is any person that distributes its contribution under this
license.
"Licensed patents" are a contributor's patent claims that read directly on its
contribution.

2. Grant of Rights
(A) Copyright Grant- Subject to the terms of this license, including the
license conditions and limitations in section 3, each contributor grants you a
non-exclusive, worldwide, royalty-free copyright license to reproduce its
contribution, prepare derivative works of its contribution, and distribute its
contribution or any derivative works that you create.
(B) Patent Grant- Subject to the terms of this license, including the license
conditions and limitations in section 3, each contributor grants you a
non-exclusive, worldwide, royalty-free license under its licensed patents to
make, have made, use, sell, offer for sale, import, and/or otherwise dispose of
its contribution in the software or derivative works of the contribution in the
software.

3. Conditions and Limitations
(A) No Trademark License- This license does not grant you rights to use any
contributors' name, logo, or trademarks.
(B) If you bring a patent claim against any contributor over patents that you
claim are infringed by the software, your patent license from such contributor
to the software ends automatically.
(C) If you distribute any portion of the software, you must retain all
copyright, patent, trademark, and attribution notices that are present in the
software.
(D) If you distribute any portion of the software in source code form, you may
do so only under this license by including a complete copy of this license with
your distribution. If you distribute any portion of the software in compiled
or object code form, you may only do so under a license that complies with this
license.
(E) The software is licensed "as-is." You bear the risk of using it. The
contributors give no express warranties, guarantees or conditions. You may have
additional consumer rights under your local laws which this license cannot
change. To the extent permitted under your local laws, the contributors exclude
the implied warranties of merchantability, fitness for a particular purpose and
non-infringement.
```

### zlib License

Applies to `FontStashSharp.MonoGame`, `FontStashSharp.Base`, and `FontStashSharp.Rasterizers.StbTrueTypeSharp`:

```text
This software is provided 'as-is', without any express or implied warranty.
In no event will the authors be held liable for any damages arising from the
use of this software.

Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it freely,
subject to the following restrictions:

1. The origin of this software must not be misrepresented; you must not claim
   that you wrote the original software. If you use this software in a product,
   an acknowledgment in the product documentation would be appreciated but is
   not required.
2. Altered source versions must be plainly marked as such, and must not be
   misrepresented as being the original software.
3. This notice may not be removed or altered from any source distribution.
```

### SIL Open Font License Version 1.1

Applies to `Nullscent/fuente.otf` (`Corporate Logo Rounded ver2`):

```text
SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007

PREAMBLE
The goals of the Open Font License (OFL) are to stimulate worldwide
development of collaborative font projects, to support the font creation
efforts of academic and linguistic communities, and to provide a free and
open framework in which fonts may be shared and improved in partnership
with others.

The OFL allows the licensed fonts to be used, studied, modified and
redistributed freely as long as they are not sold by themselves. The
fonts, including any derivative works, can be bundled, embedded,
redistributed and/or sold with any software provided that any reserved
names are not used by derivative works. The fonts and derivatives,
however, cannot be released under any other type of license. The
requirement for fonts to remain under this license does not apply
to any document created using the fonts or their derivatives.

DEFINITIONS
"Font Software" refers to the set of files released by the Copyright
Holder(s) under this license and clearly marked as such. This may
include source files, build scripts and documentation.

"Reserved Font Name" refers to any names specified as such after the
copyright statement(s).

"Original Version" refers to the collection of Font Software components as
distributed by the Copyright Holder(s).

"Modified Version" refers to any derivative made by adding to, deleting,
or substituting -- in part or in whole -- any of the components of the
Original Version, by changing formats or by porting the Font Software to a
new environment.

"Author" refers to any designer, engineer, programmer, technical
writer or other person who contributed to the Font Software.

PERMISSION & CONDITIONS
Permission is hereby granted, free of charge, to any person obtaining a copy
of the Font Software, to use, study, copy, merge, embed, modify,
redistribute, and sell modified and unmodified copies of the Font
Software, subject to the following conditions:

1) Neither the Font Software nor any of its individual components,
in Original or Modified Versions, may be sold by itself.

2) Original or Modified Versions of the Font Software may be bundled,
redistributed and/or sold with any software, provided that each copy
contains the above copyright notice and this license. These can be
included either as stand-alone text files, human-readable headers or
in the appropriate machine-readable metadata fields within text or
binary files as long as those fields can be easily viewed by the user.

3) No Modified Version of the Font Software may use the Reserved Font
Name(s) unless explicit written permission is granted by the corresponding
Copyright Holder. This restriction only applies to the primary font name as
presented to the users.

4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font
Software shall not be used to promote, endorse or advertise any
Modified Version, except to acknowledge the contribution(s) or to
give the explicit acknowledgement of their permission.

5) The Font Software, modified or unmodified, in part or in whole,
must be distributed entirely under this license, and must not be
distributed under any other license. The requirement for fonts to
remain under this license does not apply to any document created
using the fonts or their derivatives.

TERMINATION
This license becomes null and void if any of the above conditions are
not met.

DISCLAIMER
THE FONT SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
IN NO EVENT SHALL THE COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES
OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR
OTHER DEALINGS IN THE SOFTWARE.
```
