# Excise.LibJpeg

A modified copy of [LibJpeg.NET](https://github.com/BitMiracle/libjpeg.net), the C# port of the
Independent JPEG Group's libjpeg, by Bit Miracle. Excise keeps it to fix bugs and security problems.
It is not published or endorsed by Bit Miracle; report problems with it to
[Excise](https://github.com/marctjones/excise/issues), not to them.

Licence: BSD 3-Clause, with Bit Miracle's notice, in [LICENSE.md](LICENSE.md).

## What Excise uses it for

SkiaSharp decodes ordinary JPEG images. This library decodes the ones Skia cannot return as a PDF
needs them (CMYK and YCCK, a colour transform set by the PDF, and the raw samples of Indexed,
Separation and DeviceN images), and decodes and encodes for Reduce File Size.

## What was copied

The library's source (`LibJpeg/` upstream) at commit `5dae2716d02755e912fd006fc3f5e3a9ad95de42` of
28 November 2026. Its JPEG decoder is the one in the NuGet package 1.5.324, which Excise used before.
Upstream's sample programs, tests, project file and `AssemblyInfo.cs` were not copied.

Files keep their upstream names, namespaces (`BitMiracle.LibJpeg`), style and CRLF line ends, so a
plain diff shows what Excise changed:

```bash
git clone https://github.com/BitMiracle/libjpeg.net /tmp/libjpeg.net
git -C /tmp/libjpeg.net checkout 5dae2716d027
diff -ru -x bin -x obj /tmp/libjpeg.net/LibJpeg Excise.LibJpeg
```

## Changes from upstream

None yet.

## Changing it

- Only bug and security fixes. New features, speed work and tidying make the diff harder to follow.
- The C libjpeg 9 is the reference: a fix should make the output match it.
- Add each change to the list above, with its issue number.
- Excise's own limits, such as the scan limit, are in `Excise.Rendering/LibJpegGuard.cs`, not here.
