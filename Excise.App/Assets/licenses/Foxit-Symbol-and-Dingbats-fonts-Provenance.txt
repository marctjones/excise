# Foxit's Symbol and Dingbats fonts from PDFium — BSD 3-Clause

Original code copyright 2014 Foxit Software Inc. (http://www.foxitsoftware.com).
Copyright 2014 PDFium Authors. All rights reserved.

The two `.cff` files draw the standard PDF fonts Symbol and ZapfDingbats when neither the PDF nor the
computer has them. They have every character of Adobe's metrics for those fonts, at the same widths.

They are the unmodified bytes of the arrays `g_FoxitSymbolFontData` and `g_FoxitDingbatsFontData` in
PDFium's `core/fxge/fontdata/chromefontdata/FoxitSymbol.cpp` and `FoxitDingbats.cpp`. The copyright lines
above are the ones in those source files, which also say: "Use of this source code is governed by a
BSD-style license that can be found in the LICENSE file." The fonts themselves carry no notice.

They were taken from `standard_fonts/` in Mozilla's npm package pdfjs-dist 6.5.438, where they are called
`.pfb` although they are bare CFF programs, and compared with the ones inside the PDFium library of
pypdfium2 5.16.1: the bytes are the same.

| File | SHA-256 |
|---|---|
| FoxitSymbol.cff | 47967d055530e7357088a08403115425643ec2cdfd6201ba8af0fbd7116c1539 |
| FoxitDingbats.cff | 845c752392b6c914fb989c75a08b7792b88f542d2499042ef2889f8c814a16ed |

The license text in [`LICENSE-PDFium.txt`](LICENSE-PDFium.txt) is the package's `LICENSE_FOXIT`, verbatim.

Never edit these files.
