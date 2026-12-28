# PDFium DeviceCMYK conversion

`PdfColorConverter.DeviceCmykToRgb` uses PDFium's DeviceCMYK to sRGB conversion
(#2193): the `kCMYK` table, copied with its values unchanged into
`PdfColorConverter.CmykTable.cs`, and the lookup in `AdobeCmykToStandardRgb` /
`AdobeCmykToStandardRgbF`, translated to C#. Source: `core/fxge/dib/cfx_cmyk_to_srgb.cpp`
in [PDFium](https://pdfium.googlesource.com/pdfium/) at commit
`f9f6f9502c49545b9dc5b08d4a7f2a954d2f9ad2`. The file states: "Copyright 2019 The
PDFium Authors. Use of this source code is governed by a BSD-style license that can
be found in the LICENSE file. Original code copyright 2014 Foxit Software Inc."

The BSD-style license from PDFium's LICENSE file, verbatim:

```
Copyright 2014 The PDFium Authors

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * Neither the name of Google Inc. nor the names of its
contributors may be used to endorse or promote products derived from
this software without specific prior written permission.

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
