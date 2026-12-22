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

Decoding only, except where noted. Paths are under `Classic/`. All from #2585, 2026-12-22.

| File | Change | Before |
|---|---|---|
| `Internal/huff_entropy_decoder.cs`, `start_pass` | Resets the bit reader and restart counter for progressive scans too | Progressive JPEGs with restart markers gave a garbled picture (#2580) |
| `Internal/my_upsampler.cs`, `int_upsample` | The output position runs on across the row | Chroma subsampled by 3, or by 4 vertically, threw or gave a wrong picture (#2580) |
| `Internal/jpeg_d_coef_controller.cs`, block smoothing | Blocks are read along the row, and the saved state no longer grows with each pass | Incomplete progressive JPEGs threw (#2581) |
| `Internal/jpeg_inverse_dct.cs` | `offset + x & MASK` is now `offset + (x & MASK)`, in 74 places | Samples past the end of the range wrapped: 255 became 0 |
| `Internal/jpeg_marker_reader.cs`, `Internal/huff_entropy_decoder.cs` | Huffman table numbers are checked before use | `IndexOutOfRangeException` instead of the library's own error |
| `Internal/jpeg_marker_reader.cs`, `get_sos` | A scan with no components is refused in sequential files, not in progressive ones | The test was the wrong way round |
| `JQUANT_TBL.cs`, `Internal/jpeg_marker_reader.cs`, `jpeg_compress_struct.cs` | Quantisation values are unsigned (also when encoding) | 16-bit values of 32768 and up turned negative |
| `Internal/jpeg_input_controller.cs` | DCT block sizes other than 8 are refused with "Not implemented yet" | Most of them gave a wrong picture. Only the IJG's own encoder writes them, as an option |

With these, decoding matched the C libjpeg 9e pixel for pixel on 367 valid test files, and a 15-minute
fuzz run found no crash or hang.

## Known differences from libjpeg

- An Adobe marker decides the colour space before the component numbers do, as in libjpeg-turbo.
  libjpeg 9c and later do it the other way round. PDF needs the marker to win.
- Not supported: arithmetic coding, decoding at 1/2, 1/4 or 1/8 size (the result is wrong, so Excise
  decodes at full size), and files that leave out the standard Huffman tables.
- No limit on scans or memory. Excise adds its own.

## Changing it

- Only bug and security fixes. New features, speed work and tidying make the diff harder to follow.
- The C libjpeg 9 is the reference: a fix should make the output match it.
- Add each change to the list above, with its issue number.
- Excise's own limits, such as the scan limit, are in `Excise.Rendering/LibJpegGuard.cs`, not here.
