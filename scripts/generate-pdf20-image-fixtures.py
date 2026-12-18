#!/usr/bin/env python3
"""Generate tiny PDF 2.0 image/filter fixtures for normative coverage.

The fixtures are deliberately minimal. They exist to give the image/filter
inventory concrete corpus evidence for features that are otherwise only covered
by unit tests or optional external corpora.
"""

from __future__ import annotations

import argparse
import hashlib
from pathlib import Path


DEFAULT_OUTPUT = Path("test-pdfs/pdf20")

# A real, minimal 1x1 DeviceRGB JPEG 2000 image (JP2 box format, single
# resolution level, pixel = RGB(200,80,40)), produced with opj_compress -n 1
# and stripped of its COM version-comment marker so the bytes are stable.
# Unlike a marker-only stub, this exercises the actual JPX DECODE path
# (CSJ2K), so jpx-image.pdf is decode coverage, not just filter plumbing.
JPX_1X1_RGB_JP2 = bytes.fromhex(
    "0000000c6a5020200d0a870a00000014667479706a703220000000006a7032200000002d6a703268000000166968647200000001000000010003070700000000000f636f6c72010000000000100000006e6a703263ff4fff51002f000000000001000000010000000000000000000000010000000100000000000000000003070101070101070101ff52000c00000001010004040001ff5c00044040ff90000a00000000001d0001ff93c3e704096fc7d404057fcfb4080069ffd9"
).decode("latin-1")


def pdf_bytes(objects: list[tuple[int, str]]) -> bytes:
    body = bytearray(b"%PDF-2.0\n%\xE2\xE3\xCF\xD3\n")
    offsets: dict[int, int] = {}
    for number, content in objects:
        offsets[number] = len(body)
        body.extend(f"{number} 0 obj\n".encode("ascii"))
        body.extend(content.encode("latin-1"))
        if not content.endswith("\n"):
            body.extend(b"\n")
        body.extend(b"endobj\n")

    xref = len(body)
    max_object = max(number for number, _ in objects)
    body.extend(f"xref\n0 {max_object + 1}\n".encode("ascii"))
    body.extend(b"0000000000 65535 f \n")
    for number in range(1, max_object + 1):
        body.extend(f"{offsets[number]:010d} 00000 n \n".encode("ascii"))
    file_id = hashlib.md5(bytes(body[:xref])).hexdigest()  # deterministic /ID (required by PDF 2.0, #1730)
    body.extend(f"trailer << /Size {max_object + 1} /Root 1 0 R /ID [<{file_id}> <{file_id}>] >>\nstartxref\n{xref}\n%%EOF\n".encode("ascii"))
    return bytes(body)


def stream_object(dictionary: str, data: str) -> str:
    encoded = data.encode("latin-1")
    return f"<< {dictionary} /Length {len(encoded)} >>\nstream\n{data}\nendstream\n"


def fixture(
    name: str,
    image_dictionary: str,
    image_data: str,
    *,
    resources_extra: str = "",
    extra_objects: list[tuple[int, str]] | None = None,
) -> tuple[str, bytes]:
    content = "q 20 0 0 20 36 36 cm /Im1 Do Q\n"
    resources = f"/XObject << /Im1 5 0 R >> {resources_extra}".strip()
    objects = [
        (1, "<< /Type /Catalog /Pages 2 0 R >>"),
        (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        (3, f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 96 96] /Resources << {resources} >> /Contents 4 0 R >>"),
        (4, stream_object("", content)),
        (5, stream_object(f"/Type /XObject /Subtype /Image {image_dictionary}", image_data)),
    ]
    if extra_objects:
        objects.extend(extra_objects)
    return name, pdf_bytes(objects)


def fixtures() -> list[tuple[str, bytes]]:
    tint_transform = "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 1 1 0] /N 1 >>"
    devicen_transform = "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [1 0 0 0] /N 1 >>"
    dct_app14 = "\xff\xee\x00\x0eAdobe\x00\x00\x00\x00\x00\x02"
    return [
        fixture(
            "asciihex-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode",
            "FF0000>",
        ),
        fixture(
            "ascii85-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCII85Decode",
            "z~>",
        ),
        fixture(
            "lzw-earlychange-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /LZWDecode /DecodeParms << /EarlyChange 0 >>",
            "\x80\x0b\x60\x50\x22\x0c\x0c\x85\x01",
        ),
        fixture(
            "flate-predictor-tiff-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode /DecodeParms << /Predictor 2 /Colors 1 /Columns 1 /BitsPerComponent 8 >>",
            "\x78\x9c\x63\x00\x00\x00\x01\x00\x01",
        ),
        fixture(
            # #1398: a PNG-predicted (Predictor 15) row needs a leading filter-type
            # byte the TIFF-predicted fixture above does not; this is Flate-compressed
            # bytes 00 40 (filter type None, sample 0x40), not the TIFF payload.
            "flate-predictor-png-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode /DecodeParms << /Predictor 15 /Colors 1 /Columns 1 /BitsPerComponent 8 >>",
            "\x78\xda\x63\x70\x00\x00\x00\x42\x00\x41",
        ),
        fixture(
            "runlength-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /RunLengthDecode",
            "\x00\x7f\x80",
        ),
        fixture(
            # BrotliDecode is the filter PDF 2.0 (ISO 32000-2) ADDED; it was the
            # only standard image filter with no fixture here. Data is the single
            # DeviceGray sample 0x40 compressed with .NET BrotliStream (the same
            # decoder excise uses), so it round-trips exactly.
            "brotli-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /BrotliDecode",
            bytes.fromhex("0b00804003").decode("latin-1"),
        ),
        fixture(
            # #1398: a single zero byte is not a valid G4 bitstream. This is the
            # minimal valid Group 4 (T.6) encoding of an all-white 8-pixel row
            # against the imaginary all-white reference line: one Vertical-mode
            # V0 codeword ("1"), zero-padded to a byte. Verified decoding clean
            # (no warnings) on mutool, poppler (pdftoppm) and Ghostscript.
            "ccitt-image.pdf",
            "/Width 8 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /CCITTFaxDecode /DecodeParms << /K -1 /Columns 8 /BlackIs1 true >>",
            "\x80",
        ),
        fixture(
            "dct-colotransform-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /DecodeParms << /ColorTransform 1 >>",
            dct_app14,
        ),
        fixture(
            "jpx-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /JPXDecode",
            JPX_1X1_RGB_JP2,
        ),
        fixture(
            "jbig2-globals-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /JBIG2Decode /DecodeParms << /JBIG2Globals 6 0 R >>",
            "\x97\x4a\x42\x32\x0d\x0a\x1a\x0a",
            extra_objects=[(6, stream_object("", ""))],
        ),
        fixture(
            "crypt-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /Crypt",
            "\x00",
        ),
        fixture(
            # #1398: "00>" is the ASCIIHex encoding of the raw byte 0x00, not of
            # Flate-compressed data -- a lone 0x00 is not valid zlib input. This is
            # the ASCIIHex encoding of the real Flate-compressed single sample 0x40.
            "filter-array-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter [/ASCIIHexDecode /FlateDecode]",
            "78DA73000000410041>",
        ),
        fixture(
            "image-mask.pdf",
            "/Width 8 /Height 1 /ImageMask true /BitsPerComponent 1 /Decode [1 0]",
            "\xff",
        ),
        fixture(
            "soft-mask-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask 6 0 R",
            "\xff\x00\x00",
            extra_objects=[
                (
                    6,
                    stream_object(
                        "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8",
                        "\xff",
                    ),
                )
            ],
        ),
        fixture(
            "explicit-mask-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Mask 6 0 R",
            "\xff\x00\x00",
            extra_objects=[
                (
                    6,
                    stream_object(
                        "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ImageMask true /BitsPerComponent 1 /Decode [1 0]",
                        "\x80",
                    ),
                )
            ],
        ),
        fixture(
            "color-key-mask-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Mask [0 0 255 255 0 0]",
            "\xff\x00\x00",
        ),
        fixture(
            "interpolate-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Interpolate true",
            "\xff\x00\x00",
        ),
        fixture(
            "devicecmyk-image.pdf",
            "/Width 1 /Height 1 /ColorSpace /DeviceCMYK /BitsPerComponent 8",
            "\x00\xff\xff\x00",
        ),
        fixture(
            "iccbased-image.pdf",
            "/Width 1 /Height 1 /ColorSpace [/ICCBased 6 0 R] /BitsPerComponent 8",
            "\x80\x80\x80",
            extra_objects=[
                (6, stream_object("/N 3 /Alternate /DeviceRGB", ""))
            ],
        ),
        fixture(
            "indexed-image.pdf",
            "/Width 1 /Height 1 /ColorSpace [/Indexed /DeviceRGB 0 <ff0000>] /BitsPerComponent 8",
            "\x00",
        ),
        fixture(
            "lab-image.pdf",
            "/Width 1 /Height 1 /ColorSpace [/Lab << /WhitePoint [0.9505 1 1.089] /Range [-128 127 -128 127] >>] /BitsPerComponent 8",
            "\x80\x80\x80",
        ),
        fixture(
            "separation-image.pdf",
            f"/Width 1 /Height 1 /ColorSpace [/Separation /Spot /DeviceCMYK {tint_transform}] /BitsPerComponent 8",
            "\xff",
        ),
        fixture(
            "devicen-image.pdf",
            f"/Width 1 /Height 1 /ColorSpace [/DeviceN [/Cyan] /DeviceCMYK {devicen_transform}] /BitsPerComponent 8",
            "\xff",
        ),
        fixture(
            "huge-image-dimensions.pdf",
            "/Width 10000 /Height 10000 /ColorSpace /DeviceGray /BitsPerComponent 8",
            "\x00",
        ),
    ]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir", default=str(DEFAULT_OUTPUT))
    args = parser.parse_args()

    output_dir = Path(args.output_dir)
    output_dir.mkdir(parents=True, exist_ok=True)
    for name, data in fixtures():
        path = output_dir / name
        path.write_bytes(data)
        print(f"wrote {path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
