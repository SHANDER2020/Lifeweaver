# Third-party notices

Lifeweaver is MIT-licensed (see [LICENSE](LICENSE)). `Lifeweaver.exe` also contains the following third-party
components: for text recognition ("Розпізнати текст", Ctrl+T) the sections up to System.Numerics.Tensors, for the
photo converter ("Конвертувати фото…") the sections from Magick.NET on.

## PaddleOCR PP-OCRv5 models (ONNX export by RapidOCR)

Files in `src/Lifeweaver.OcrData/Models/`, embedded in the exe unchanged:

| File | SHA-256 |
|---|---|
| `ch_PP-OCRv5_det_mobile.onnx` (text detection) | `4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae` |
| `eslav_PP-OCRv5_rec_mobile.onnx` (Cyrillic + Latin recognition) | `08705d6721849b1347d26187f15a5e362c431963a2a62bfff4feac578c489aab` |
| `latin_PP-OCRv5_rec_mobile.onnx` (Latin-script recognition) | `b20bd37c168a570f583afbc8cd7925603890efbcdc000a59e22c269d160b5f5a` |
| `ch_PP-OCRv5_rec_mobile.onnx` (Chinese/Japanese recognition) | `5825fc7ebf84ae7a412be049820b4d86d77620f204a041697b0494669b1742c5` |

- PaddleOCR — Copyright (c) PaddlePaddle Authors. <https://github.com/PaddlePaddle/PaddleOCR>
- RapidOCR (ONNX conversion) — Copyright (c) RapidAI. <https://github.com/RapidAI/RapidOCR>

Licensed under the Apache License, Version 2.0 (the "License"); you may not use these files except in compliance
with the License. You may obtain a copy of the License at <http://www.apache.org/licenses/LICENSE-2.0>.
Unless required by applicable law or agreed to in writing, software distributed under the License is distributed
on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the License for
the specific language governing permissions and limitations under the License.

## ONNX Runtime 1.32.0

`onnxruntime.dll` (win-x64, from the `Microsoft.ML.OnnxRuntime` NuGet package, embedded unchanged and extracted
on first use) and the managed `Microsoft.ML.OnnxRuntime` assembly. <https://github.com/microsoft/onnxruntime>

MIT License

Copyright (c) Microsoft Corporation

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and
to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of
the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO
THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF
CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS
IN THE SOFTWARE.

ONNX Runtime itself includes third-party components; their notices ship with the package
(`ThirdPartyNotices.txt` in the `Microsoft.ML.OnnxRuntime` 1.32.0 NuGet package).

## System.Numerics.Tensors

Dependency of the managed ONNX Runtime assembly. Copyright (c) .NET Foundation and Contributors, MIT License
(same terms as above). <https://github.com/dotnet/runtime>

## Magick.NET 15.1.2

The managed `Magick.NET-Q8-x64` and `Magick.NET.Core` assemblies (NuGet packages of the same names) and the native
`Magick.Native-Q8-x64.dll` (win-x64, from the `Magick.NET-Q8-x64` package, embedded unchanged and extracted on first
use of the converter). Copyright Dirk Lemstra. <https://github.com/dlemstra/Magick.NET>

Licensed under the Apache License, Version 2.0 (same terms as quoted for the PaddleOCR models above).
<http://www.apache.org/licenses/LICENSE-2.0>

## ImageMagick 7.1.2-37 and the libraries built into Magick.Native-Q8-x64.dll

`Magick.Native-Q8-x64.dll` is ImageMagick (Q8, x64) statically linked with the delegate libraries below. The full
license texts of all of them, exactly as the `Magick.NET-Q8-x64` 15.1.2 package ships them, are in
[third_party/Magick.NET-Q8-x64-15.1.2-Notice.txt](third_party/Magick.NET-Q8-x64-15.1.2-Notice.txt). Sources: the
`ImageMagick/<name>` repositories on GitHub at the commits listed there.

ImageMagick — Copyright ImageMagick Studio LLC, licensed under the ImageMagick License
(<https://imagemagick.org/license/>). ImageMagick is a trademark of ImageMagick Studio LLC; Lifeweaver is not
endorsed by it.

| Library | Version | License (as in the package notice) |
|---|---|---|
| aom (AV1, used for AVIF) | 3.15.3 | BSD-2-Clause |
| brotli | 1.2.1 | MIT |
| libbzip2 | 1.0.8 | bzip2 license (BSD-style) |
| cairo | 1.18.6 | MPL-1.1 / LGPL-2.1 |
| libcroco | 0.6.13 | LGPL-2.0 |
| libde265 (HEVC decoding, used for HEIC) | 1.1.3 | LGPL-3.0 |
| OpenEXR | 3.5.5 | BSD-3-Clause |
| libffi | 3.8.3 | MIT |
| fontconfig | 2.18.4 | MIT-style (fontconfig license) |
| FreeType | 2.15.0 | FreeType License (FTL) |
| FriBidi | 1.0.18 | LGPL-2.1 |
| gdk-pixbuf | 2.44.8 | LGPL-2.1 |
| GLib | 2.64.3 | LGPL-2.1 |
| HarfBuzz | 15.2.0 | "Old MIT" |
| libheif (HEIC/AVIF container) | 1.23.7 | LGPL-3.0 |
| Highway (libhwy) | 1.4.0 | Apache-2.0 or BSD-3-Clause |
| Imath | 3.2.3 | BSD-3-Clause |
| libjpeg-turbo | 3.2.1 | IJG License and BSD-3-Clause |
| libjxl | 0.13.0 | BSD-3-Clause |
| Little CMS (lcms2) | 2.20.0 | MIT |
| liblqr | 0.4.2 | LGPL-3.0 |
| liblzma | 5.8.5 | LGPL-2.1 (as listed in the package notice) |
| OpenH264 | 2.7.0 | BSD-2-Clause |
| OpenJPEG | 2.5.4 | BSD-2-Clause |
| OpenJPH | 0.33.0 | BSD-2-Clause |
| Pango | 1.45.3 | LGPL-2.0 |
| pixman | 0.46.4 | MIT |
| libpng | 1.6.59 | PNG Reference Library License v2 |
| libraqm | 0.11.0 | MIT |
| LibRaw | 0.22.3 | LGPL-2.1 |
| librsvg | 2.40.20 | LGPL-2.0 |
| LibTIFF | 4.7.2 | LibTIFF license (BSD-style) |
| libwebp | 1.6.0 | BSD-3-Clause |
| libxml2 | 2.15.4 | MIT |
| libzip | 1.12.1 | BSD-3-Clause |
| zlib | 1.4.0 | zlib License |
| Zstandard | 1.6.0 | BSD-3-Clause |

The LGPL-licensed libraries are used unmodified as part of that DLL. Their complete corresponding sources are
available from the repositories named in the notice file.
