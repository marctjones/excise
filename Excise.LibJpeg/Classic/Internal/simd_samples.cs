/*
 * Excise's own file, not from LibJpeg.NET: upsampling and color conversion of rows of samples,
 * with the vector instructions of System.Runtime.Intrinsics (see simd_inverse_dct.cs).
 *
 * The upsampling is libjpeg-turbo's "fancy upsampling" (jdsample.c): a triangle filter, in which
 * each output sample is 3/4 the nearer input sample and 1/4 the further one, in each direction.
 * The color conversion gives the results of the tables of jpeg_color_deconverter.
 */

using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace BitMiracle.LibJpeg.Classic.Internal
{
    static class simd_samples
    {
        /// <summary>
        /// Twice as wide: <paramref name="width"/> samples, at least 3, to twice as many
        /// </summary>
        public static void h2v1_fancy(byte[] input, byte[] output, int width)
        {
            /* Special case for first column */
            output[0] = input[0];
            output[1] = (byte)((input[0] * 3 + input[1] + 2) >> 2);

            int col = 1;
            for (; col + 16 < width; col += 16)
            {
                Vector128<byte> here = Vector128.Create(input.AsSpan(col, 16));
                Vector128<byte> before = Vector128.Create(input.AsSpan(col - 1, 16));
                Vector128<byte> after = Vector128.Create(input.AsSpan(col + 1, 16));

                Vector128<ushort> here_low = Vector128.WidenLower(here) * 3;
                Vector128<ushort> here_high = Vector128.WidenUpper(here) * 3;
                Vector128<ushort> one = Vector128<ushort>.One;
                Vector128<ushort> two = Vector128.Create((ushort)2);
                Vector128<byte> even = Vector128.Narrow(
                    (here_low + Vector128.WidenLower(before) + one) >> 2,
                    (here_high + Vector128.WidenUpper(before) + one) >> 2);
                Vector128<byte> odd = Vector128.Narrow(
                    (here_low + Vector128.WidenLower(after) + two) >> 2,
                    (here_high + Vector128.WidenUpper(after) + two) >> 2);

                Span<byte> pixels = output.AsSpan(col * 2, 32);
                zip_low(even, odd).CopyTo(pixels);
                zip_high(even, odd).CopyTo(pixels.Slice(16));
            }

            for (; col < width - 1; col++)
            {
                int here = input[col] * 3;
                output[col * 2] = (byte)((here + input[col - 1] + 1) >> 2);
                output[col * 2 + 1] = (byte)((here + input[col + 1] + 2) >> 2);
            }

            /* Special case for last column */
            output[col * 2] = (byte)((input[col] * 3 + input[col - 1] + 1) >> 2);
            output[col * 2 + 1] = input[col];
        }

        /// <summary>
        /// Twice as high: one output row between two input rows, nearer to the first
        /// </summary>
        public static void h1v2_fancy(byte[] near, byte[] far, byte[] output, int width, int bias)
        {
            int col = 0;
            Vector128<ushort> round = Vector128.Create((ushort)bias);
            for (; col + 16 <= width; col += 16)
            {
                Vector128<byte> a = Vector128.Create(near.AsSpan(col, 16));
                Vector128<byte> b = Vector128.Create(far.AsSpan(col, 16));
                Vector128.Narrow(
                    (Vector128.WidenLower(a) * 3 + Vector128.WidenLower(b) + round) >> 2,
                    (Vector128.WidenUpper(a) * 3 + Vector128.WidenUpper(b) + round) >> 2).CopyTo(output.AsSpan(col, 16));
            }

            for (; col < width; col++)
                output[col] = (byte)((near[col] * 3 + far[col] + bias) >> 2);
        }

        /// <summary>
        /// Twice as wide and as high: one output row, from the input row nearer to it and the one further
        /// away.  <paramref name="sums"/> is room for <paramref name="width"/> values.
        /// </summary>
        public static void h2v2_fancy(byte[] near, byte[] far, byte[] output, int width, ushort[] sums)
        {
            int col = 0;
            for (; col + 16 <= width; col += 16)
            {
                Vector128<byte> a = Vector128.Create(near.AsSpan(col, 16));
                Vector128<byte> b = Vector128.Create(far.AsSpan(col, 16));
                (Vector128.WidenLower(a) * 3 + Vector128.WidenLower(b)).CopyTo(sums.AsSpan(col, 8));
                (Vector128.WidenUpper(a) * 3 + Vector128.WidenUpper(b)).CopyTo(sums.AsSpan(col + 8, 8));
            }

            for (; col < width; col++)
                sums[col] = (ushort)(near[col] * 3 + far[col]);

            /* Special case for first column */
            output[0] = (byte)((sums[0] * 4 + 8) >> 4);
            output[1] = (byte)((sums[0] * 3 + sums[1] + 7) >> 4);

            Vector128<ushort> seven = Vector128.Create((ushort)7);
            Vector128<ushort> eight = Vector128.Create((ushort)8);
            for (col = 1; col + 8 < width; col += 8)
            {
                Vector128<ushort> here = Vector128.Create<ushort>(sums.AsSpan(col, 8)) * 3;
                Vector128<ushort> even = (here + Vector128.Create<ushort>(sums.AsSpan(col - 1, 8)) + eight) >> 4;
                Vector128<ushort> odd = (here + Vector128.Create<ushort>(sums.AsSpan(col + 1, 8)) + seven) >> 4;
                (even | odd << 8).AsByte().CopyTo(output.AsSpan(col * 2, 16));
            }

            for (; col < width - 1; col++)
            {
                int here = sums[col] * 3;
                output[col * 2] = (byte)((here + sums[col - 1] + 8) >> 4);
                output[col * 2 + 1] = (byte)((here + sums[col + 1] + 7) >> 4);
            }

            /* Special case for last column */
            output[col * 2] = (byte)((sums[col] * 3 + sums[col - 1] + 8) >> 4);
            output[col * 2 + 1] = (byte)((sums[col] * 4 + 7) >> 4);
        }

        /// <summary>
        /// YCbCr to red, green and blue, 16 pixels at a time.  Returns how many pixels it did; the
        /// caller does the rest.  <paramref name="cb_to_green"/> is the factor of Cb in green, scaled
        /// by 2**16.  <paramref name="layout"/> says how a pixel is written.
        /// </summary>
        public static int ycc_to_pixels(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr,
            Span<byte> output, int width, short cb_to_green, pixel_layout layout)
        {
            int size = layout == pixel_layout.rgb ? 3 : 4;
            int col = 0;
            for (; col + 16 <= width; col += 16)
            {
                Vector128<byte> luma = Vector128.Create(y.Slice(col, 16));
                Vector128<byte> blue_chroma = Vector128.Create(cb.Slice(col, 16));
                Vector128<byte> red_chroma = Vector128.Create(cr.Slice(col, 16));

                ycc_to_rgb(Vector128.WidenLower(luma).AsInt16(), Vector128.WidenLower(blue_chroma).AsInt16(),
                    Vector128.WidenLower(red_chroma).AsInt16(), cb_to_green,
                    out Vector128<short> red_low, out Vector128<short> green_low, out Vector128<short> blue_low);
                ycc_to_rgb(Vector128.WidenUpper(luma).AsInt16(), Vector128.WidenUpper(blue_chroma).AsInt16(),
                    Vector128.WidenUpper(red_chroma).AsInt16(), cb_to_green,
                    out Vector128<short> red_high, out Vector128<short> green_high, out Vector128<short> blue_high);

                store_pixels(limit(red_low, red_high), limit(green_low, green_high), limit(blue_low, blue_high),
                    output.Slice(col * size, 16 * size), layout);
            }

            return col;
        }

        /// <summary>
        /// Red, green and blue planes to pixels
        /// </summary>
        public static void planes_to_pixels(ReadOnlySpan<byte> red, ReadOnlySpan<byte> green, ReadOnlySpan<byte> blue,
            Span<byte> output, int width, pixel_layout layout)
        {
            int size = layout == pixel_layout.rgb ? 3 : 4;
            int col = 0;
            for (; col + 16 <= width; col += 16)
            {
                store_pixels(Vector128.Create(red.Slice(col, 16)), Vector128.Create(green.Slice(col, 16)),
                    Vector128.Create(blue.Slice(col, 16)), output.Slice(col * size, 16 * size), layout);
            }

            for (; col < width; col++)
            {
                Span<byte> pixel = output.Slice(col * size, size);
                pixel[0] = layout == pixel_layout.bgra ? blue[col] : red[col];
                pixel[1] = green[col];
                pixel[2] = layout == pixel_layout.bgra ? red[col] : blue[col];
                if (size == 4)
                    pixel[3] = JpegConstants.MAXJSAMPLE;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ycc_to_rgb(Vector128<short> y, Vector128<short> cb, Vector128<short> cr, short cb_to_green,
            out Vector128<short> red, out Vector128<short> green, out Vector128<short> blue)
        {
            Vector128<short> center = Vector128.Create((short)JpegConstants.CENTERJSAMPLE);
            cb -= center;
            cr -= center;

            /* 1.402 = 1 + 26345 / 65536 and 1.772 = 2 - 14942 / 65536: the factors have to fit in 16 bits */
            red = y + cr + scale(cr, 26345);
            blue = y + cb + cb + scale(cb, -14942);

            /* -0.714 = 18734 / 65536 - 1 */
            simd_inverse_dct.multiply_add(cb, cr, cb_to_green, 18734, out Vector128<int> low, out Vector128<int> high);
            Vector128<int> half = Vector128.Create(1 << 15);
            green = y - cr + simd_inverse_dct.narrow((low + half) >> 16, (high + half) >> 16);
        }

        /// <summary>
        /// value * factor / 65536, rounded to the nearest number.  value is -128..127.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<short> scale(Vector128<short> value, short factor)
        {
            /* The upper half of twice the product, then a rounded halving */
            Vector128<short> factors = Vector128.Create(factor);
            Vector128<short> twice;
            if (Sse2.IsSupported)
                twice = Sse2.MultiplyHigh(value + value, factors);
            else if (AdvSimd.IsSupported)
                twice = AdvSimd.MultiplyDoublingSaturateHigh(value, factors);
            else
                twice = Vector128.Narrow((Vector128.WidenLower(value) * factor) >> 15, (Vector128.WidenUpper(value) * factor) >> 15);

            return (twice + Vector128<short>.One) >> 1;
        }

        /// <summary>
        /// Limit to 0..255
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<byte> limit(Vector128<short> low, Vector128<short> high)
        {
            if (Sse2.IsSupported)
                return Sse2.PackUnsignedSaturate(low, high);

            if (AdvSimd.IsSupported)
                return AdvSimd.ExtractNarrowingSaturateUnsignedUpper(AdvSimd.ExtractNarrowingSaturateUnsignedLower(low), high);

            Vector128<short> most = Vector128.Create((short)JpegConstants.MAXJSAMPLE);
            return Vector128.Narrow(
                Vector128.Clamp(low, Vector128<short>.Zero, most).AsUInt16(),
                Vector128.Clamp(high, Vector128<short>.Zero, most).AsUInt16());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void store_pixels(Vector128<byte> red, Vector128<byte> green, Vector128<byte> blue, Span<byte> output, pixel_layout layout)
        {
            if (layout == pixel_layout.rgb)
            {
                /* Each vector of output has 5 or 6 bytes of each color */
                (Vector128.Shuffle(red, Vector128.Create((byte)0, 255, 255, 1, 255, 255, 2, 255, 255, 3, 255, 255, 4, 255, 255, 5)) |
                 Vector128.Shuffle(green, Vector128.Create((byte)255, 0, 255, 255, 1, 255, 255, 2, 255, 255, 3, 255, 255, 4, 255, 255)) |
                 Vector128.Shuffle(blue, Vector128.Create((byte)255, 255, 0, 255, 255, 1, 255, 255, 2, 255, 255, 3, 255, 255, 4, 255))).CopyTo(output);
                (Vector128.Shuffle(red, Vector128.Create((byte)255, 255, 6, 255, 255, 7, 255, 255, 8, 255, 255, 9, 255, 255, 10, 255)) |
                 Vector128.Shuffle(green, Vector128.Create((byte)5, 255, 255, 6, 255, 255, 7, 255, 255, 8, 255, 255, 9, 255, 255, 10)) |
                 Vector128.Shuffle(blue, Vector128.Create((byte)255, 5, 255, 255, 6, 255, 255, 7, 255, 255, 8, 255, 255, 9, 255, 255))).CopyTo(output.Slice(16));
                (Vector128.Shuffle(red, Vector128.Create((byte)255, 11, 255, 255, 12, 255, 255, 13, 255, 255, 14, 255, 255, 15, 255, 255)) |
                 Vector128.Shuffle(green, Vector128.Create((byte)255, 255, 11, 255, 255, 12, 255, 255, 13, 255, 255, 14, 255, 255, 15, 255)) |
                 Vector128.Shuffle(blue, Vector128.Create((byte)10, 255, 255, 11, 255, 255, 12, 255, 255, 13, 255, 255, 14, 255, 255, 15))).CopyTo(output.Slice(32));
                return;
            }

            Vector128<byte> first = layout == pixel_layout.bgra ? blue : red;
            Vector128<byte> third = layout == pixel_layout.bgra ? red : blue;
            Vector128<byte> opaque = Vector128<byte>.AllBitsSet;
            Vector128<short> first_two_low = zip_low(first, green).AsInt16(), first_two_high = zip_high(first, green).AsInt16();
            Vector128<short> last_two_low = zip_low(third, opaque).AsInt16(), last_two_high = zip_high(third, opaque).AsInt16();
            zip_low(first_two_low, last_two_low).AsByte().CopyTo(output);
            zip_high(first_two_low, last_two_low).AsByte().CopyTo(output.Slice(16));
            zip_low(first_two_high, last_two_high).AsByte().CopyTo(output.Slice(32));
            zip_high(first_two_high, last_two_high).AsByte().CopyTo(output.Slice(48));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Vector128<short> zip_low(Vector128<short> a, Vector128<short> b)
        {
            if (Sse2.IsSupported)
                return Sse2.UnpackLow(a, b);
            if (AdvSimd.Arm64.IsSupported)
                return AdvSimd.Arm64.ZipLow(a, b);
            return Vector128.Shuffle(a, Vector128.Create(0, 8, 1, 8, 2, 8, 3, 8)) |
                Vector128.Shuffle(b, Vector128.Create(8, 0, 8, 1, 8, 2, 8, 3));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Vector128<short> zip_high(Vector128<short> a, Vector128<short> b)
        {
            if (Sse2.IsSupported)
                return Sse2.UnpackHigh(a, b);
            if (AdvSimd.Arm64.IsSupported)
                return AdvSimd.Arm64.ZipHigh(a, b);
            return Vector128.Shuffle(a, Vector128.Create(4, 8, 5, 8, 6, 8, 7, 8)) |
                Vector128.Shuffle(b, Vector128.Create(8, 4, 8, 5, 8, 6, 8, 7));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<byte> zip_low(Vector128<byte> a, Vector128<byte> b)
        {
            return (Vector128.WidenLower(a) | Vector128.WidenLower(b) << 8).AsByte();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<byte> zip_high(Vector128<byte> a, Vector128<byte> b)
        {
            return (Vector128.WidenUpper(a) | Vector128.WidenUpper(b) << 8).AsByte();
        }
    }

    /// <summary>
    /// How the colors of a pixel are written
    /// </summary>
    enum pixel_layout
    {
        rgb,
        rgba,
        bgra
    }
}
