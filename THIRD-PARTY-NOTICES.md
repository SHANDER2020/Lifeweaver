# Third-party notices

Lifeweaver is MIT-licensed (see [LICENSE](LICENSE)). `Lifeweaver.exe` also contains the following third-party
components, used for text recognition ("Розпізнати текст", Ctrl+T).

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
