# Excise.LibJpeg

A modified copy of [LibJpeg.NET](https://github.com/BitMiracle/libjpeg.net), the C# port of the
Independent JPEG Group's libjpeg, by Bit Miracle. Excise keeps it to fix bugs and security problems and to
make decoding fast.
It is not published or endorsed by Bit Miracle; report problems with it to
[Excise](https://github.com/marctjones/excise/issues), not to them.

Licence: BSD 3-Clause, with Bit Miracle's notice, in [LICENSE.md](LICENSE.md).

## What Excise uses it for

It decodes every JPEG that Excise reads: those in PDFs, picture files, stamps, TIFF and DjVu files. It also
decodes and encodes for Reduce File Size, and blanks a part of a JPEG for a redaction (`JpegArea` in
`Excise.Redaction`). `JpegPictureDecoder` in `Excise.Rendering` turns a JPEG into a
picture, and `DctImageDecoder` reads the samples of a JPEG whose colours the PDF explains. SkiaSharp gets none.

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

Decoding only, except where noted. Paths are under `Classic/`.

### Fixes (#2585, 2026-12-22)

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

### Speed and reduced sizes (2026-12-29)

| File | Change |
|---|---|
| `Internal/huff_entropy_decoder.cs`, `Internal/d_derived_tbl.cs`, `jpeg_source_mgr.cs` | Reads the data through a 64-bit buffer and tables that give a code and its value in one step. `Internal/bitread_perm_state.cs` is gone |
| `Internal/jpeg_entropy_decoder.cs`, `Internal/jpeg_d_coef_controller.cs` | The coefficients of a multi-scan JPEG are in a few large arrays instead of one object per block |
| `Internal/simd_inverse_dct.cs` (new), `Internal/jpeg_inverse_dct.cs` | The inverse DCTs to 8x8, 4x4, 2x2 and 1x1 samples, with .NET's portable vectors. The reduced ones work now |
| `Internal/simd_samples.cs` (new), `Internal/my_upsampler.cs`, `Internal/jpeg_color_deconverter.cs` | Upsampling and colour conversion with vectors |
| `jpeg_decompress_struct.cs`, `Triangle_upsampling` | New setting: enlarge chroma as libjpeg-turbo does. Always so at a reduced size |
| `J_COLOR_SPACE.cs`, `JCS_EXT_RGBA` and `JCS_EXT_BGRA` | New output with four bytes a pixel, the last 255 |

### JPEGs that only Skia read before (#3017, 2026-12-30)

| File | Change |
|---|---|
| `Internal/arith_entropy_decoder.cs` | Reads arithmetic coding. A port of `jdarith.c` and `jaricom.c` of the IJG's libjpeg 9f, by Guido Vollbeding. Before, it refused the file |
| `Internal/huff_entropy_decoder.cs`, `jpeg_compress_struct.cs` | A file that leaves out the Huffman tables is read with the standard ones, as in libjpeg-turbo |

### Blanking a part of a JPEG (2026-12-30)

| File | Change |
|---|---|
| `JQUANT_TBL.cs`, the indexer | Reads a quantisation step. A redaction edits the coefficients of the blocks at the edge of an area |

There is no unsafe code. Checked on 544 valid files from the IJG's encoder (all samplings, restarts,
progressive, sizes from 1x1 up) and 39 other files:

- By default the samples are those of libjpeg 9e, as before.
- With `Triangle_upsampling`, and at 1/2, 1/4 and 1/8, they are those of libjpeg-turbo. Pictures use this setting.
- In damaged files, values far out of range are now clamped, as in libjpeg-turbo, where libjpeg 9e wraps them round.

## Known differences from libjpeg

- An Adobe marker decides the colour space before the component numbers do, as in libjpeg-turbo.
  libjpeg 9c and later do it the other way round. PDF needs the marker to win.
- Not supported: sizes other than 1/1, 1/2, 1/4 and 1/8.
- No limit on scans or memory. Excise adds its own.

## Changing it

- Only bug and security fixes, and speed where a measurement shows the need. New features and tidying make
  the diff harder to follow.
- The C libjpeg 9e is the reference for the default output, and libjpeg-turbo for `Triangle_upsampling` and
  the reduced sizes. `LibJpegReferencePictureTests` compares with both.
- Add each change to the list above, with its issue number.
- Excise's own limits, such as the scan limit, are in `Excise.Rendering/Images/Decoding/LibJpegGuard.cs`, not here.
