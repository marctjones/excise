/*
 * Excise's own file, not from LibJpeg.NET: the inverse DCT with the vector instructions of
 * System.Runtime.Intrinsics, 128 bits wide, which x64 and ARM64 both have.
 *
 * The arithmetic is that of libjpeg's accurate integer method (jidctint.c) and its reduced
 * sizes (jidctred.c of libjpeg 6b and libjpeg-turbo), arranged as in libjpeg-turbo's vector
 * code: samples are 16 bits wide, and two products are summed in 32 bits.  The output is the
 * same as that of the C code, except where a damaged file makes values too large for 16 bits.
 * All reads and writes are checked against the array bounds.
 */

using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace BitMiracle.LibJpeg.Classic.Internal
{
    static class simd_inverse_dct
    {
        private const int CONST_BITS = 13;
        private const int PASS1_BITS = 2;
        private const int CENTER = JpegConstants.CENTERJSAMPLE;

        /* Fixed-point constants, scaled up by 2**CONST_BITS */
        private const short FIX_0_211164243 = 1730;
        private const short FIX_0_298631336 = 2446;
        private const short FIX_0_390180644 = 3196;
        private const short FIX_0_509795579 = 4176;
        private const short FIX_0_541196100 = 4433;
        private const short FIX_0_601344887 = 4926;
        private const short FIX_0_720959822 = 5906;
        private const short FIX_0_765366865 = 6270;
        private const short FIX_0_850430095 = 6967;
        private const short FIX_0_899976223 = 7373;
        private const short FIX_1_061594337 = 8697;
        private const short FIX_1_175875602 = 9633;
        private const short FIX_1_272758580 = 10426;
        private const short FIX_1_451774981 = 11893;
        private const short FIX_1_501321110 = 12299;
        private const short FIX_1_847759065 = 15137;
        private const short FIX_1_961570560 = 16069;
        private const short FIX_2_053119869 = 16819;
        private const short FIX_2_172734803 = 17799;
        private const short FIX_2_562915447 = 20995;
        private const short FIX_3_072711026 = 25172;
        private const short FIX_3_624509785 = 29692;

        /// <summary>
        /// One block of 8x8 coefficients to 8x8 samples.
        /// </summary>
        public static void idct_8x8(ReadOnlySpan<short> coef, ReadOnlySpan<short> quant, byte[][] rows, int row, int col)
        {
            Vector128<short> in0 = Vector128.Create(coef.Slice(0, 8));
            Vector128<short> in1 = Vector128.Create(coef.Slice(8, 8));
            Vector128<short> in2 = Vector128.Create(coef.Slice(16, 8));
            Vector128<short> in3 = Vector128.Create(coef.Slice(24, 8));
            Vector128<short> in4 = Vector128.Create(coef.Slice(32, 8));
            Vector128<short> in5 = Vector128.Create(coef.Slice(40, 8));
            Vector128<short> in6 = Vector128.Create(coef.Slice(48, 8));
            Vector128<short> in7 = Vector128.Create(coef.Slice(56, 8));

            Vector128<short> below = in1 | in2 | in3 | in4 | in5 | in6 | in7;
            if (below == Vector128<short>.Zero)
            {
                if (in0.WithElement(0, (short)0) == Vector128<short>.Zero)
                {
                    /* Only the DC coefficient: one flat color */
                    fill(coef[0], quant[0], rows, row, col, 8);
                    return;
                }

                /* AC terms of all columns zero: the first pass gives the same row eight times */
                in0 = (in0 * Vector128.Create(quant.Slice(0, 8))) << PASS1_BITS;
                in1 = in2 = in3 = in4 = in5 = in6 = in7 = in0;
            }
            else
            {
                in0 *= Vector128.Create(quant.Slice(0, 8));
                in1 *= Vector128.Create(quant.Slice(8, 8));
                in2 *= Vector128.Create(quant.Slice(16, 8));
                in3 *= Vector128.Create(quant.Slice(24, 8));
                in4 *= Vector128.Create(quant.Slice(32, 8));
                in5 *= Vector128.Create(quant.Slice(40, 8));
                in6 *= Vector128.Create(quant.Slice(48, 8));
                in7 *= Vector128.Create(quant.Slice(56, 8));

                /* Pass 1: columns.  The results are scaled up by 2**PASS1_BITS. */
                pass_8(ref in0, ref in1, ref in2, ref in3, ref in4, ref in5, ref in6, ref in7, CONST_BITS - PASS1_BITS);
            }

            transpose(ref in0, ref in1, ref in2, ref in3, ref in4, ref in5, ref in6, ref in7);

            /* Pass 2: rows.  Undo the scaling, and a factor of 8 == 2**3. */
            pass_8(ref in0, ref in1, ref in2, ref in3, ref in4, ref in5, ref in6, ref in7, CONST_BITS + PASS1_BITS + 3);

            transpose(ref in0, ref in1, ref in2, ref in3, ref in4, ref in5, ref in6, ref in7);

            store_two_rows(in0, in1, rows, row, col);
            store_two_rows(in2, in3, rows, row + 2, col);
            store_two_rows(in4, in5, rows, row + 4, col);
            store_two_rows(in6, in7, rows, row + 6, col);
        }

        /// <summary>
        /// One block of 8x8 coefficients to 4x4 samples.
        /// </summary>
        public static void idct_4x4(ReadOnlySpan<short> coef, ReadOnlySpan<short> quant, byte[][] rows, int row, int col)
        {
            Vector128<short> in0 = Vector128.Create(coef.Slice(0, 8));
            Vector128<short> in1 = Vector128.Create(coef.Slice(8, 8));
            Vector128<short> in2 = Vector128.Create(coef.Slice(16, 8));
            Vector128<short> in3 = Vector128.Create(coef.Slice(24, 8));
            Vector128<short> in5 = Vector128.Create(coef.Slice(40, 8));
            Vector128<short> in6 = Vector128.Create(coef.Slice(48, 8));
            Vector128<short> in7 = Vector128.Create(coef.Slice(56, 8));

            if ((in0.WithElement(0, (short)0) | in1 | in2 | in3 | in5 | in6 | in7) == Vector128<short>.Zero)
            {
                fill(coef[0], quant[0], rows, row, col, 4);
                return;
            }

            in0 *= Vector128.Create(quant.Slice(0, 8));
            in1 *= Vector128.Create(quant.Slice(8, 8));
            in2 *= Vector128.Create(quant.Slice(16, 8));
            in3 *= Vector128.Create(quant.Slice(24, 8));
            in5 *= Vector128.Create(quant.Slice(40, 8));
            in6 *= Vector128.Create(quant.Slice(48, 8));
            in7 *= Vector128.Create(quant.Slice(56, 8));

            /* The input rows 4 aren't used: the four averages of two samples don't depend on them. */
            pass_4(ref in0, ref in1, ref in2, ref in3, in5, in6, in7, CONST_BITS - PASS1_BITS + 1);

            /* Four rows of eight become eight rows of four, the low halves of the vectors */
            Vector128<short> in4 = Vector128<short>.Zero;
            in5 = in6 = in7 = in4;
            transpose(ref in0, ref in1, ref in2, ref in3, ref in4, ref in5, ref in6, ref in7);

            pass_4(ref in0, ref in1, ref in2, ref in3, in5, in6, in7, CONST_BITS + PASS1_BITS + 3 + 1);

            in4 = in5 = in6 = in7 = Vector128<short>.Zero;
            transpose(ref in0, ref in1, ref in2, ref in3, ref in4, ref in5, ref in6, ref in7);

            Vector128<uint> samples = to_samples(low_halves(in0, in1), low_halves(in2, in3)).AsUInt32();
            for (int i = 0; i < 4; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(rows[row + i].AsSpan(col, 4), samples.GetElement(i));
        }

        /// <summary>
        /// One block of 8x8 coefficients to 2x2 samples.
        /// </summary>
        public static void idct_2x2(ReadOnlySpan<short> coef, ReadOnlySpan<short> quant, byte[][] rows, int row, int col)
        {
            /* Pass 1: columns 0, 1, 3, 5 and 7.  The others don't matter for the second pass. */
            Vector128<short> in0 = Vector128.Create(coef.Slice(0, 8)) * Vector128.Create(quant.Slice(0, 8));
            Vector128<short> in1 = Vector128.Create(coef.Slice(8, 8)) * Vector128.Create(quant.Slice(8, 8));
            Vector128<short> in3 = Vector128.Create(coef.Slice(24, 8)) * Vector128.Create(quant.Slice(24, 8));
            Vector128<short> in5 = Vector128.Create(coef.Slice(40, 8)) * Vector128.Create(quant.Slice(40, 8));
            Vector128<short> in7 = Vector128.Create(coef.Slice(56, 8)) * Vector128.Create(quant.Slice(56, 8));

            multiply_add(in7, in5, -FIX_0_720959822, FIX_0_850430095, out Vector128<int> odd_low, out Vector128<int> odd_high);
            multiply_add(in3, in1, -FIX_1_272758580, FIX_3_624509785, out Vector128<int> low, out Vector128<int> high);
            odd_low += low;
            odd_high += high;

            const int shift1 = CONST_BITS - PASS1_BITS + 2;
            Vector128<int> even_low = (Vector128.WidenLower(in0) << (CONST_BITS + 2)) + Vector128.Create(1 << (shift1 - 1));
            Vector128<int> even_high = (Vector128.WidenUpper(in0) << (CONST_BITS + 2)) + Vector128.Create(1 << (shift1 - 1));

            store_two_samples((even_low + odd_low) >> shift1, (even_high + odd_high) >> shift1, rows[row], col);
            store_two_samples((even_low - odd_low) >> shift1, (even_high - odd_high) >> shift1, rows[row + 1], col);
        }

        /// <summary>
        /// Pass 2 of the 2x2 size, for one row
        /// </summary>
        private static void store_two_samples(Vector128<int> low, Vector128<int> high, byte[] output, int col)
        {
            const int shift2 = CONST_BITS + PASS1_BITS + 3 + 2;
            int even = low.GetElement(0) << (CONST_BITS + 2);
            int odd = high.GetElement(3) * -FIX_0_720959822 + high.GetElement(1) * FIX_0_850430095 +
                low.GetElement(3) * -FIX_1_272758580 + low.GetElement(1) * FIX_3_624509785;
            output[col] = to_sample((even + odd + (1 << (shift2 - 1))) >> shift2);
            output[col + 1] = to_sample((even - odd + (1 << (shift2 - 1))) >> shift2);
        }

        /// <summary>
        /// One block of 8x8 coefficients to one sample, or to a square of the same samples:
        /// an eighth of the DC coefficient, which is the average of the block.
        /// </summary>
        public static void fill(short dc, short quant, byte[][] rows, int row, int col, int size)
        {
            byte sample = to_sample(((short)(dc * quant) + 4) >> 3);
            for (int i = 0; i < size; i++)
                rows[row + i].AsSpan(col, size).Fill(sample);
        }

        private static byte to_sample(int value)
        {
            return (byte)Math.Clamp(value + CENTER, 0, JpegConstants.MAXJSAMPLE);
        }

        /// <summary>
        /// The one-dimensional 8-point transform of eight columns at once
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void pass_8(ref Vector128<short> v0, ref Vector128<short> v1, ref Vector128<short> v2, ref Vector128<short> v3,
            ref Vector128<short> v4, ref Vector128<short> v5, ref Vector128<short> v6, ref Vector128<short> v7, int shift)
        {
            Vector128<int> round = Vector128.Create(1 << (shift - 1));

            /* Even part: reverse the even part of the forward DCT. */
            multiply_add(v2, v6, FIX_0_541196100 + FIX_0_765366865, FIX_0_541196100, out Vector128<int> tmp2_low, out Vector128<int> tmp2_high);
            multiply_add(v2, v6, FIX_0_541196100, FIX_0_541196100 - FIX_1_847759065, out Vector128<int> tmp3_low, out Vector128<int> tmp3_high);

            Vector128<short> sum = v0 + v4;
            Vector128<short> difference = v0 - v4;
            Vector128<int> tmp0_low = (Vector128.WidenLower(sum) << CONST_BITS) + round;
            Vector128<int> tmp0_high = (Vector128.WidenUpper(sum) << CONST_BITS) + round;
            Vector128<int> tmp1_low = (Vector128.WidenLower(difference) << CONST_BITS) + round;
            Vector128<int> tmp1_high = (Vector128.WidenUpper(difference) << CONST_BITS) + round;

            Vector128<int> tmp10_low = tmp0_low + tmp2_low, tmp10_high = tmp0_high + tmp2_high;
            Vector128<int> tmp13_low = tmp0_low - tmp2_low, tmp13_high = tmp0_high - tmp2_high;
            Vector128<int> tmp11_low = tmp1_low + tmp3_low, tmp11_high = tmp1_high + tmp3_high;
            Vector128<int> tmp12_low = tmp1_low - tmp3_low, tmp12_high = tmp1_high - tmp3_high;

            /* Odd part */
            Vector128<short> z3 = v7 + v3;
            Vector128<short> z4 = v5 + v1;
            multiply_add(z3, z4, FIX_1_175875602 - FIX_1_961570560, FIX_1_175875602, out Vector128<int> z3_low, out Vector128<int> z3_high);
            multiply_add(z3, z4, FIX_1_175875602, FIX_1_175875602 - FIX_0_390180644, out Vector128<int> z4_low, out Vector128<int> z4_high);

            multiply_add(v7, v1, FIX_0_298631336 - FIX_0_899976223, -FIX_0_899976223, out tmp0_low, out tmp0_high);
            multiply_add(v7, v1, -FIX_0_899976223, FIX_1_501321110 - FIX_0_899976223, out tmp3_low, out tmp3_high);
            multiply_add(v5, v3, FIX_2_053119869 - FIX_2_562915447, -FIX_2_562915447, out tmp1_low, out tmp1_high);
            multiply_add(v5, v3, -FIX_2_562915447, FIX_3_072711026 - FIX_2_562915447, out tmp2_low, out tmp2_high);

            tmp0_low += z3_low; tmp0_high += z3_high;
            tmp1_low += z4_low; tmp1_high += z4_high;
            tmp2_low += z3_low; tmp2_high += z3_high;
            tmp3_low += z4_low; tmp3_high += z4_high;

            /* Final output stage */
            v0 = narrow((tmp10_low + tmp3_low) >> shift, (tmp10_high + tmp3_high) >> shift);
            v7 = narrow((tmp10_low - tmp3_low) >> shift, (tmp10_high - tmp3_high) >> shift);
            v1 = narrow((tmp11_low + tmp2_low) >> shift, (tmp11_high + tmp2_high) >> shift);
            v6 = narrow((tmp11_low - tmp2_low) >> shift, (tmp11_high - tmp2_high) >> shift);
            v2 = narrow((tmp12_low + tmp1_low) >> shift, (tmp12_high + tmp1_high) >> shift);
            v5 = narrow((tmp12_low - tmp1_low) >> shift, (tmp12_high - tmp1_high) >> shift);
            v3 = narrow((tmp13_low + tmp0_low) >> shift, (tmp13_high + tmp0_high) >> shift);
            v4 = narrow((tmp13_low - tmp0_low) >> shift, (tmp13_high - tmp0_high) >> shift);
        }

        /// <summary>
        /// The one-dimensional 8-point to 4-point transform of eight columns at once
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void pass_4(ref Vector128<short> v0, ref Vector128<short> v1, ref Vector128<short> v2, ref Vector128<short> v3,
            Vector128<short> v5, Vector128<short> v6, Vector128<short> v7, int shift)
        {
            Vector128<int> round = Vector128.Create(1 << (shift - 1));

            /* Even part */
            Vector128<int> tmp0_low = (Vector128.WidenLower(v0) << (CONST_BITS + 1)) + round;
            Vector128<int> tmp0_high = (Vector128.WidenUpper(v0) << (CONST_BITS + 1)) + round;
            multiply_add(v2, v6, FIX_1_847759065, -FIX_0_765366865, out Vector128<int> tmp2_low, out Vector128<int> tmp2_high);
            Vector128<int> tmp10_low = tmp0_low + tmp2_low, tmp10_high = tmp0_high + tmp2_high;
            Vector128<int> tmp12_low = tmp0_low - tmp2_low, tmp12_high = tmp0_high - tmp2_high;

            /* Odd part */
            multiply_add(v7, v5, -FIX_0_211164243, FIX_1_451774981, out tmp0_low, out tmp0_high);
            multiply_add(v3, v1, -FIX_2_172734803, FIX_1_061594337, out Vector128<int> low, out Vector128<int> high);
            tmp0_low += low;
            tmp0_high += high;
            multiply_add(v7, v5, -FIX_0_509795579, -FIX_0_601344887, out tmp2_low, out tmp2_high);
            multiply_add(v3, v1, FIX_0_899976223, FIX_2_562915447, out low, out high);
            tmp2_low += low;
            tmp2_high += high;

            /* Final output stage */
            v0 = narrow((tmp10_low + tmp2_low) >> shift, (tmp10_high + tmp2_high) >> shift);
            v3 = narrow((tmp10_low - tmp2_low) >> shift, (tmp10_high - tmp2_high) >> shift);
            v1 = narrow((tmp12_low + tmp0_low) >> shift, (tmp12_high + tmp0_high) >> shift);
            v2 = narrow((tmp12_low - tmp0_low) >> shift, (tmp12_high - tmp0_high) >> shift);
        }

        /// <summary>
        /// a * factor_a + b * factor_b in 32 bits, for the low and the high four elements
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void multiply_add(Vector128<short> a, Vector128<short> b, short factor_a, short factor_b,
            out Vector128<int> low, out Vector128<int> high)
        {
            if (Sse2.IsSupported)
            {
                Vector128<short> factors = Vector128.Create((ushort)factor_a | (ushort)factor_b << 16).AsInt16();
                low = Sse2.MultiplyAddAdjacent(Sse2.UnpackLow(a, b), factors);
                high = Sse2.MultiplyAddAdjacent(Sse2.UnpackHigh(a, b), factors);
            }
            else if (AdvSimd.IsSupported)
            {
                Vector64<short> factors_a = Vector64.Create(factor_a);
                Vector64<short> factors_b = Vector64.Create(factor_b);
                low = AdvSimd.MultiplyWideningLowerAndAdd(AdvSimd.MultiplyWideningLower(a.GetLower(), factors_a), b.GetLower(), factors_b);
                high = AdvSimd.MultiplyWideningLowerAndAdd(AdvSimd.MultiplyWideningLower(a.GetUpper(), factors_a), b.GetUpper(), factors_b);
            }
            else
            {
                low = Vector128.WidenLower(a) * factor_a + Vector128.WidenLower(b) * factor_b;
                high = Vector128.WidenUpper(a) * factor_a + Vector128.WidenUpper(b) * factor_b;
            }
        }

        /// <summary>
        /// 32 bits to 16; values that don't fit become the nearest that does
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Vector128<short> narrow(Vector128<int> low, Vector128<int> high)
        {
            if (Sse2.IsSupported)
                return Sse2.PackSignedSaturate(low, high);

            return Vector128.NarrowWithSaturation(low, high);
        }

        /// <summary>
        /// Signed results of the second pass to samples 0..255
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<byte> to_samples(Vector128<short> low, Vector128<short> high)
        {
            Vector128<sbyte> packed = Sse2.IsSupported
                ? Sse2.PackSignedSaturate(low, high)
                : Vector128.NarrowWithSaturation(low, high);
            return packed.AsByte() ^ Vector128.Create((byte)CENTER);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void store_two_rows(Vector128<short> first, Vector128<short> second, byte[][] rows, int row, int col)
        {
            Vector128<ulong> samples = to_samples(first, second).AsUInt64();
            BinaryPrimitives.WriteUInt64LittleEndian(rows[row].AsSpan(col, 8), samples.GetElement(0));
            BinaryPrimitives.WriteUInt64LittleEndian(rows[row + 1].AsSpan(col, 8), samples.GetElement(1));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<short> low_halves(Vector128<short> a, Vector128<short> b)
        {
            return Vector128.Create(a.GetLower(), b.GetLower());
        }

        /// <summary>
        /// Rows to columns and back
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void transpose(ref Vector128<short> v0, ref Vector128<short> v1, ref Vector128<short> v2, ref Vector128<short> v3,
            ref Vector128<short> v4, ref Vector128<short> v5, ref Vector128<short> v6, ref Vector128<short> v7)
        {
            /* Three rounds of interleaving the first half with the second */
            Vector128<short> a0 = simd_samples.zip_low(v0, v4), a1 = simd_samples.zip_high(v0, v4);
            Vector128<short> a2 = simd_samples.zip_low(v1, v5), a3 = simd_samples.zip_high(v1, v5);
            Vector128<short> a4 = simd_samples.zip_low(v2, v6), a5 = simd_samples.zip_high(v2, v6);
            Vector128<short> a6 = simd_samples.zip_low(v3, v7), a7 = simd_samples.zip_high(v3, v7);

            Vector128<short> b0 = simd_samples.zip_low(a0, a4), b1 = simd_samples.zip_high(a0, a4);
            Vector128<short> b2 = simd_samples.zip_low(a1, a5), b3 = simd_samples.zip_high(a1, a5);
            Vector128<short> b4 = simd_samples.zip_low(a2, a6), b5 = simd_samples.zip_high(a2, a6);
            Vector128<short> b6 = simd_samples.zip_low(a3, a7), b7 = simd_samples.zip_high(a3, a7);

            v0 = simd_samples.zip_low(b0, b4);
            v1 = simd_samples.zip_high(b0, b4);
            v2 = simd_samples.zip_low(b1, b5);
            v3 = simd_samples.zip_high(b1, b5);
            v4 = simd_samples.zip_low(b2, b6);
            v5 = simd_samples.zip_high(b2, b6);
            v6 = simd_samples.zip_low(b3, b7);
            v7 = simd_samples.zip_high(b3, b7);
        }
    }
}
