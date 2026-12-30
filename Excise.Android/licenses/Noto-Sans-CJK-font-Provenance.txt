# Noto Sans CJK Regular 2.004 — SIL Open Font License 1.1

© 2014-2021 Adobe (http://www.adobe.com/). Noto is a trademark of Google Inc.

The packages for Windows, Linux, macOS and Android hold `NotoSansCJK-Regular.ttc` as a file of its own, in
`fonts/`. The NuGet libraries do not. Excise draws Chinese, Japanese and Korean text with it when neither the document nor the computer
has a font for it. It is an unmodified copy of:

https://github.com/notofonts/noto-cjk/blob/f8d157532fbfaeda587e826d4cd5b21a49186f7c/Sans/OTC/NotoSansCJK-Regular.ttc

| File | SHA-256 |
|---|---|
| NotoSansCJK-Regular.ttc | b76b0433203017ca80401b2ee0dd69350349871c4b19d504c34dbdd80541690a |

The copyright line is the one in the font file. The license text in [`LICENSE-OFL.txt`](LICENSE-OFL.txt)
is the verbatim `Sans/LICENSE` of the same commit.

Never edit the font. To update it, replace it with an unmodified copy, update the commit and the checksum
above, and check that `BundledCjkFont` still has the order of the languages in the file right.
