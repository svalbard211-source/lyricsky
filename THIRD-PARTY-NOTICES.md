# Third-party notices

LyricSky's own code is under the MIT license (see `LICENSE`). It ships with, or can download, the following third-party work. Each keeps its own license.

## Shipped with LyricSky

### Dragon model (`src/web/dragon.bin`)

"[Dragon Flying Test](https://sketchfab.com/3d-models/dragon-flying-test-bc982b8da22a4a2ba8097b1e424ae38b)" by [joshpurple](https://sketchfab.com/joshpurple), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
Changes: converted to a compact format (mesh and skeletal animation packed into `dragon.bin`); colors and lighting are redone by the full-screen page.

### Block textures (`src/web/textures/`)

Adapted from "[Pixel Perfection](https://github.com/minetest-texture-packs/pixel-perfection)" by XSSheep (Hugh Rutland), with contributions by Toby109tt, tacotexmex and devurandom, licensed under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/).
Changes: assembled into two strips; side faces of the grass and snowy blocks recomposed. The adapted images are shared under CC BY-SA 4.0 too (see `src/web/textures/LICENSE.txt`).

### Voice model (`src/vocals.onnx`)

The vocals part of the pretrained "2stems" model of [Spleeter](https://github.com/deezer/spleeter) by Deezer Research, converted to ONNX (`tools/` has the conversion scripts). LyricSky only uses it to measure, on your PC, when someone is singing; it never outputs or saves separated audio.

```
MIT License

Copyright (c) 2019-present, Deezer SA.
```
(full MIT text below)

### Libraries

| Component | License | Copyright |
|---|---|---|
| [.NET runtime and WPF](https://github.com/dotnet/runtime) (bundled in the self-contained build) | MIT | .NET Foundation and Contributors |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) | MIT | Microsoft Corporation |
| [Whisper.net](https://github.com/sandrohanea/whisper.net) | MIT | sandrohanea |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) (inside Whisper.net.Runtime) | MIT | The ggml authors |
| [NAudio](https://github.com/naudio/NAudio) (NAudio.Core, NAudio.Wasapi) | MIT | Mark Heath and contributors |
| [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) (SDK) | BSD-style, see below | Microsoft Corporation |

The .NET runtime, ONNX Runtime and WebView2 have their own license and third-party notices; the release package includes them in the `licenses` folder (`dotnet-LICENSE.txt`, `dotnet-THIRD-PARTY-NOTICES.txt`, `onnxruntime-ThirdPartyNotices.txt`, `webview2-NOTICE.txt`).

The Microsoft Edge WebView2 Runtime and the Microsoft Visual C++ Redistributable are installed by the LyricSky installer from Microsoft's own installers when they are missing; they are covered by Microsoft's license terms, shown by those installers.

## Voice models downloaded at installation (or later by the app)

These are not part of this repository, of the installer file or of the portable zip. The installer downloads them from their original location while installing (Whisper only on processors with AVX2), and LyricSky downloads any that are still missing in the background; both check each file's size and SHA-256 checksum, and keep them in `%LOCALAPPDATA%\LyricSky\models`.

- **Whisper** speech recognition models by OpenAI ([openai/whisper](https://github.com/openai/whisper), MIT, Copyright (c) 2022 OpenAI), in the ggml format published by the whisper.cpp project on Hugging Face ([ggerganov/whisper.cpp](https://huggingface.co/ggerganov/whisper.cpp)): `ggml-small-q5_1.bin` and `ggml-large-v3-turbo-q5_0.bin`.
- **Kim Vocal 2**, an MDX-Net vocal separation model by Kimberley Jensen, distributed with [Ultimate Vocal Remover](https://github.com/Anjok07/ultimatevocalremovergui) in its public model repository ([TRvlvr/model_repo](https://github.com/TRvlvr/model_repo/releases/tag/all_public_uvr_models)). We did not find an explicit license for the model itself, which is why LyricSky never redistributes it and always fetches it from that public release.

## Online services

- **[LRCLIB](https://lrclib.net)**: free, open lyrics database. Lyrics belong to their rights holders; LyricSky only displays them and never publishes them.
- **iTunes Search API** (Apple): used to find a larger version of the cover art in full screen.

## MIT license text

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Microsoft.Web.WebView2 SDK license

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

LyricSky is not affiliated with, or endorsed by, any music service or any of the projects above.
