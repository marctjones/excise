using System;

namespace BitMiracle.LibJpeg.Classic.Internal
{
    /*
     * A port of jdarith.c and jaricom.c of the Independent JPEG Group's libjpeg 9f, developed
     * 1997-2020 by Guido Vollbeding. It implements ISO/IEC IS 10918-1, sequential and progressive.
     * The section and figure numbers are of that standard. Suspension is not supported.
     */
    class arith_entropy_decoder : jpeg_entropy_decoder
    {
        /* One byte per statistics bin: the more probable symbol in the highest bit, and the index
         * into the probability estimation state machine in the lower bits. */
        private const int DC_STAT_BINS = 64;
        private const int AC_STAT_BINS = 256;

        private readonly jpeg_decompress_struct m_cinfo;

        private int c;  /* base of coding interval + input bit buffer */
        private int a;  /* normalized size of coding interval */
        private int ct; /* bits left in the bit buffer part of c; -16: at the start, -1: after an error */

        private readonly int[] last_dc_val = new int[JpegConstants.MAX_COMPS_IN_SCAN];
        private readonly int[] dc_context = new int[JpegConstants.MAX_COMPS_IN_SCAN];
        private int restarts_to_go;

        private readonly byte[][] dc_stats = new byte[JpegConstants.NUM_ARITH_TBLS][];
        private readonly byte[][] ac_stats = new byte[JpegConstants.NUM_ARITH_TBLS][];

        /* Statistics bin for coding with fixed probability 0.5 */
        private readonly byte[] fixed_bin = { 113 };

        public arith_entropy_decoder(jpeg_decompress_struct cinfo)
        {
            m_cinfo = cinfo;
            finish_pass = () => { };

            if (cinfo.m_progressive_mode)
            {
                /* Create progression status table */
                cinfo.m_coef_bits = new int[cinfo.m_num_components][];
                for (int ci = 0; ci < cinfo.m_num_components; ci++)
                {
                    cinfo.m_coef_bits[ci] = new int[JpegConstants.DCTSIZE2];
                    Array.Fill(cinfo.m_coef_bits[ci], -1);
                }
            }
        }

        /// <summary>
        /// Initialize for an arithmetic-compressed scan.
        /// </summary>
        public override void start_pass()
        {
            if (m_cinfo.m_progressive_mode)
            {
                start_progressive_scan();
            }
            else
            {
                /* This ought to be an error condition, but we make it a warning. */
                if (m_cinfo.m_Ss != 0 || m_cinfo.m_Ah != 0 || m_cinfo.m_Al != 0 ||
                    (m_cinfo.m_Se < JpegConstants.DCTSIZE2 && m_cinfo.m_Se != m_cinfo.lim_Se))
                {
                    m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_NOT_SEQUENTIAL);
                }

                decode_mcu = decode_mcu_sequential;
            }

            /* Allocate the statistics areas */
            for (int ci = 0; ci < m_cinfo.m_comps_in_scan; ci++)
            {
                jpeg_component_info compptr = component(ci);
                if (has_dc())
                {
                    int tbl = compptr.Dc_tbl_no;
                    if (tbl < 0 || tbl >= JpegConstants.NUM_ARITH_TBLS)
                        m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_NO_ARITH_TABLE, tbl);
                    dc_stats[tbl] ??= new byte[DC_STAT_BINS];
                }

                if (has_ac())
                {
                    int tbl = compptr.Ac_tbl_no;
                    if (tbl < 0 || tbl >= JpegConstants.NUM_ARITH_TBLS)
                        m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_NO_ARITH_TABLE, tbl);
                    ac_stats[tbl] ??= new byte[AC_STAT_BINS];
                }
            }

            reset();
        }

        private void start_progressive_scan()
        {
            /* Validate progressive scan parameters. AC scans may have only one component, and
             * a refinement scan must have Al = Ah-1. */
            bool bad = m_cinfo.m_Ss == 0
                ? m_cinfo.m_Se != 0
                : m_cinfo.m_Se < m_cinfo.m_Ss || m_cinfo.m_Se > m_cinfo.lim_Se || m_cinfo.m_comps_in_scan != 1;
            if (bad || (m_cinfo.m_Ah != 0 && m_cinfo.m_Ah - 1 != m_cinfo.m_Al) || m_cinfo.m_Al > 13)
            {
                m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_BAD_PROGRESSION,
                    m_cinfo.m_Ss, m_cinfo.m_Se, m_cinfo.m_Ah, m_cinfo.m_Al);
            }

            /* Update progression status, and verify that scan order is legal.
             * Inter-scan inconsistencies are treated as warnings, not fatal errors. */
            for (int ci = 0; ci < m_cinfo.m_comps_in_scan; ci++)
            {
                int cindex = component(ci).Component_index;
                int[] coef_bits = m_cinfo.m_coef_bits[cindex];
                if (m_cinfo.m_Ss != 0 && coef_bits[0] < 0) /* AC without prior DC scan */
                    m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_BOGUS_PROGRESSION, cindex, 0);

                for (int coefi = m_cinfo.m_Ss; coefi <= m_cinfo.m_Se; coefi++)
                {
                    if (m_cinfo.m_Ah != Math.Max(coef_bits[coefi], 0))
                        m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_BOGUS_PROGRESSION, cindex, coefi);

                    coef_bits[coefi] = m_cinfo.m_Al;
                }
            }

            if (m_cinfo.m_Ah == 0)
                decode_mcu = m_cinfo.m_Ss == 0 ? decode_mcu_DC_first : decode_mcu_AC_first;
            else
                decode_mcu = m_cinfo.m_Ss == 0 ? decode_mcu_DC_refine : decode_mcu_AC_refine;
        }

        private jpeg_component_info component(int ci)
        {
            return m_cinfo.Comp_info[m_cinfo.m_cur_comp_info[ci]];
        }

        /* Whether this scan needs statistics for DC and for AC coefficients */
        private bool has_dc()
        {
            return !m_cinfo.m_progressive_mode || (m_cinfo.m_Ss == 0 && m_cinfo.m_Ah == 0);
        }

        private bool has_ac()
        {
            return m_cinfo.m_progressive_mode ? m_cinfo.m_Ss != 0 : m_cinfo.lim_Se != 0;
        }

        /// <summary>
        /// The state at the start of a scan and after a restart marker.
        /// </summary>
        private void reset()
        {
            for (int ci = 0; ci < m_cinfo.m_comps_in_scan; ci++)
            {
                jpeg_component_info compptr = component(ci);
                if (has_dc())
                {
                    Array.Clear(dc_stats[compptr.Dc_tbl_no]);
                    last_dc_val[ci] = 0;
                    dc_context[ci] = 0;
                }

                if (has_ac())
                    Array.Clear(ac_stats[compptr.Ac_tbl_no]);
            }

            c = 0;
            a = 0;
            ct = -16; /* force reading 2 initial bytes to fill c */
            restarts_to_go = m_cinfo.m_restart_interval;
        }

        private void process_restart_if_needed()
        {
            if (m_cinfo.m_restart_interval == 0)
                return;

            if (restarts_to_go == 0)
            {
                /* Advance past the RSTn marker */
                if (!m_cinfo.m_marker.read_restart_marker())
                    m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_CANT_SUSPEND);

                reset();
            }

            restarts_to_go--;
        }

        private int get_byte()
        {
            if (!m_cinfo.m_src.GetByte(out int value))
                m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_CANT_SUSPEND);

            return value;
        }

        /// <summary>
        /// The core arithmetic decoding routine: one binary decision, with the statistics bin at st[at].
        /// The cut-point between the coding interval and the next bits in c floats with ct.
        /// </summary>
        private int arith_decode(byte[] st, int at)
        {
            /* Renormalization & data input per section D.2.6 */
            while (a < 0x8000)
            {
                if (--ct < 0)
                {
                    /* Need to fetch next data byte. Hitting a marker is legal in arithmetic
                     * coding: zero data is supplied then until decoding is complete. */
                    int data = 0;
                    if (m_cinfo.m_unread_marker == 0)
                    {
                        data = get_byte();
                        if (data == 0xFF)
                        {
                            do
                                data = get_byte();
                            while (data == 0xFF); /* swallow extra 0xFF bytes */

                            if (data == 0)
                            {
                                data = 0xFF; /* discard stuffed zero byte */
                            }
                            else
                            {
                                m_cinfo.m_unread_marker = data;
                                data = 0;
                            }
                        }
                    }

                    c = (c << 8) | data;
                    if ((ct += 8) < 0 && ++ct == 0)
                        a = 0x8000; /* Got 2 initial bytes: a = 0x10000 after loop exit */
                }

                a <<= 1;
            }

            /* Qe values and probability estimation state machine, Table D.3 */
            int sv = st[at];
            int qe = jpeg_aritab[sv & 0x7F];
            int nl = qe & 0xFF; /* Next_Index_LPS + Switch_MPS */
            int nm = (qe >> 8) & 0xFF; /* Next_Index_MPS */
            qe >>= 16;

            /* Decode & estimation procedures per sections D.2.4 & D.2.5 */
            a -= qe;
            int temp = a << ct;
            if (c >= temp)
            {
                c -= temp;
                /* Conditional LPS (less probable symbol) exchange */
                if (a < qe)
                {
                    st[at] = (byte)((sv & 0x80) ^ nm);
                }
                else
                {
                    st[at] = (byte)((sv & 0x80) ^ nl);
                    sv ^= 0x80;
                }

                a = qe;
            }
            else if (a < 0x8000)
            {
                /* Conditional MPS (more probable symbol) exchange */
                if (a < qe)
                {
                    st[at] = (byte)((sv & 0x80) ^ nl);
                    sv ^= 0x80;
                }
                else
                {
                    st[at] = (byte)((sv & 0x80) ^ nm);
                }
            }

            return sv >> 7;
        }

        /// <summary>
        /// After bad data, the rest of the segment stays as it is.
        /// </summary>
        private void bad_code()
        {
            m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_ARITH_BAD_CODE);
            ct = -1;
        }

        /// <summary>
        /// Figure F.19: the DC difference, added to the component's last DC value. False after bad data.
        /// </summary>
        private bool decode_dc(int ci)
        {
            int tbl = component(ci).Dc_tbl_no;
            byte[] stats = dc_stats[tbl];
            int st = dc_context[ci]; /* Table F.4: S0 */

            if (arith_decode(stats, st) == 0)
            {
                dc_context[ci] = 0;
                return true;
            }

            int sign = arith_decode(stats, st + 1);
            st += 2 + sign;

            /* Figure F.23: the magnitude category */
            int m = arith_decode(stats, st);
            if (m != 0)
            {
                st = 20; /* Table F.4: X1 = 20 */
                while (arith_decode(stats, st) != 0)
                {
                    if ((m <<= 1) == 0x8000)
                    {
                        bad_code(); /* magnitude overflow */
                        return false;
                    }

                    st++;
                }
            }

            /* Section F.1.4.4.1.2: Establish dc_context conditioning category */
            if (m < (1 << m_cinfo.arith_dc_L[tbl]) >> 1)
                dc_context[ci] = 0; /* zero diff category */
            else if (m > (1 << m_cinfo.arith_dc_U[tbl]) >> 1)
                dc_context[ci] = 12 + (sign * 4); /* large diff category */
            else
                dc_context[ci] = 4 + (sign * 4); /* small diff category */

            last_dc_val[ci] += magnitude_bits(stats, st + 14, m, sign);
            return true;
        }

        /// <summary>
        /// Figure F.24: the bits below the leading one of a value, and its sign.
        /// </summary>
        private int magnitude_bits(byte[] stats, int st, int m, int sign)
        {
            int v = m;
            while ((m >>= 1) != 0)
            {
                if (arith_decode(stats, st) != 0)
                    v |= m;
            }

            v++;
            return sign != 0 ? -v : v;
        }

        /// <summary>
        /// Figure F.20: the AC coefficients first to last of a block. False after bad data.
        /// </summary>
        private bool decode_ac(Span<short> block, int tbl, int first, int last, int shift)
        {
            byte[] stats = ac_stats[tbl];
            int[] natural_order = JpegUtils.jpeg_natural_order;

            int k = first - 1;
            do
            {
                int st = 3 * k;
                if (arith_decode(stats, st) != 0)
                    break; /* EOB flag */

                for (; ; )
                {
                    k++;
                    if (arith_decode(stats, st + 1) != 0)
                        break;

                    st += 3;
                    if (k >= last)
                    {
                        bad_code(); /* spectral overflow */
                        return false;
                    }
                }

                int sign = arith_decode(fixed_bin, 0);
                st += 2;

                /* Figure F.23: the magnitude category */
                int m = arith_decode(stats, st);
                if (m != 0 && arith_decode(stats, st) != 0)
                {
                    m <<= 1;
                    st = k <= m_cinfo.arith_ac_K[tbl] ? 189 : 217;
                    while (arith_decode(stats, st) != 0)
                    {
                        if ((m <<= 1) == 0x8000)
                        {
                            bad_code(); /* magnitude overflow */
                            return false;
                        }

                        st++;
                    }
                }

                block[natural_order[k]] = (short)(magnitude_bits(stats, st + 14, m, sign) << shift);
            }
            while (k < last);

            return true;
        }

        private static Span<short> span(coef_block block)
        {
            return block.data.AsSpan(block.offset, JpegConstants.DCTSIZE2);
        }

        /// <summary>
        /// Decode one MCU's worth of arithmetic-compressed coefficients.
        /// </summary>
        private bool decode_mcu_sequential(coef_block[] MCU_data)
        {
            process_restart_if_needed();
            if (ct == -1)
                return true; /* if error do nothing */

            for (int blkn = 0; blkn < m_cinfo.m_blocks_in_MCU; blkn++)
            {
                Span<short> block = span(MCU_data[blkn]);
                int ci = m_cinfo.m_MCU_membership[blkn];
                if (!decode_dc(ci))
                    return true;

                block[0] = (short)last_dc_val[ci];
                if (m_cinfo.lim_Se != 0 && !decode_ac(block, component(ci).Ac_tbl_no, 1, m_cinfo.lim_Se, 0))
                    return true;
            }

            return true;
        }

        /// <summary>
        /// MCU decoding for DC initial scan.
        /// </summary>
        private bool decode_mcu_DC_first(coef_block[] MCU_data)
        {
            process_restart_if_needed();
            if (ct == -1)
                return true;

            for (int blkn = 0; blkn < m_cinfo.m_blocks_in_MCU; blkn++)
            {
                int ci = m_cinfo.m_MCU_membership[blkn];
                if (!decode_dc(ci))
                    return true;

                span(MCU_data[blkn])[0] = (short)(last_dc_val[ci] << m_cinfo.m_Al);
            }

            return true;
        }

        /// <summary>
        /// MCU decoding for AC initial scan. There is always only one block per MCU.
        /// </summary>
        private bool decode_mcu_AC_first(coef_block[] MCU_data)
        {
            process_restart_if_needed();
            if (ct != -1)
                decode_ac(span(MCU_data[0]), component(0).Ac_tbl_no, m_cinfo.m_Ss, m_cinfo.m_Se, m_cinfo.m_Al);

            return true;
        }

        /// <summary>
        /// MCU decoding for DC successive approximation refinement scan: the data is simply the
        /// next bit of the two's-complement DC value.
        /// </summary>
        private bool decode_mcu_DC_refine(coef_block[] MCU_data)
        {
            process_restart_if_needed();

            for (int blkn = 0; blkn < m_cinfo.m_blocks_in_MCU; blkn++)
            {
                if (arith_decode(fixed_bin, 0) != 0)
                    span(MCU_data[blkn])[0] |= (short)(1 << m_cinfo.m_Al);
            }

            return true;
        }

        /// <summary>
        /// MCU decoding for AC successive approximation refinement scan.
        /// </summary>
        private bool decode_mcu_AC_refine(coef_block[] MCU_data)
        {
            process_restart_if_needed();
            if (ct == -1)
                return true;

            Span<short> block = span(MCU_data[0]);
            byte[] stats = ac_stats[component(0).Ac_tbl_no];
            int[] natural_order = JpegUtils.jpeg_natural_order;
            short p1 = (short)(1 << m_cinfo.m_Al); /* 1 in the bit position being coded */
            short m1 = (short)-p1; /* -1 in the bit position being coded */

            /* Establish EOBx (previous stage end-of-block) index */
            int kex = m_cinfo.m_Se;
            while (kex > 0 && block[natural_order[kex]] == 0)
                kex--;

            int k = m_cinfo.m_Ss - 1;
            do
            {
                int st = 3 * k;
                if (k >= kex && arith_decode(stats, st) != 0)
                    break; /* EOB flag */

                for (; ; )
                {
                    ref short coef = ref block[natural_order[++k]];
                    if (coef != 0)
                    {
                        /* previously nonzero coef */
                        if (arith_decode(stats, st + 2) != 0)
                            coef += coef < 0 ? m1 : p1;

                        break;
                    }

                    if (arith_decode(stats, st + 1) != 0)
                    {
                        /* newly nonzero coef */
                        coef = arith_decode(fixed_bin, 0) != 0 ? m1 : p1;
                        break;
                    }

                    st += 3;
                    if (k >= m_cinfo.m_Se)
                    {
                        bad_code(); /* spectral overflow */
                        return true;
                    }
                }
            }
            while (k < m_cinfo.m_Se);

            return true;
        }

        /* Table D.3: Qe_Value << 16 | Next_Index_MPS << 8 | Switch_MPS << 7 | Next_Index_LPS. The last
         * entry is for a fixed probability of 0.5, as section 10.3 of ITU-T Rec. T.851 suggests. */
        private static readonly int[] jpeg_aritab =
        {
            0x5a1d0181, 0x2586020e, 0x11140310, 0x080b0412, 0x03d80514, 0x01da0617,
            0x00e50719, 0x006f081c, 0x0036091e, 0x001a0a21, 0x000d0b23, 0x00060c09,
            0x00030d0a, 0x00010d0c, 0x5a7f0f8f, 0x3f251024, 0x2cf21126, 0x207c1227,
            0x17b91328, 0x1182142a, 0x0cef152b, 0x09a1162d, 0x072f172e, 0x055c1830,
            0x04061931, 0x03031a33, 0x02401b34, 0x01b11c36, 0x01441d38, 0x00f51e39,
            0x00b71f3b, 0x008a203c, 0x0068213e, 0x004e223f, 0x003b2320, 0x002c0921,
            0x5ae125a5, 0x484c2640, 0x3a0d2741, 0x2ef12843, 0x261f2944, 0x1f332a45,
            0x19a82b46, 0x15182c48, 0x11772d49, 0x0e742e4a, 0x0bfb2f4b, 0x09f8304d,
            0x0861314e, 0x0706324f, 0x05cd3330, 0x04de3432, 0x040f3532, 0x03633633,
            0x02d43734, 0x025c3835, 0x01f83936, 0x01a43a37, 0x01603b38, 0x01253c39,
            0x00f63d3a, 0x00cb3e3b, 0x00ab3f3d, 0x008f203d, 0x5b1241c1, 0x4d044250,
            0x412c4351, 0x37d84452, 0x2fe84553, 0x293c4654, 0x23794756, 0x1edf4857,
            0x1aa94957, 0x174e4a48, 0x14244b48, 0x119c4c4a, 0x0f6b4d4a, 0x0d514e4b,
            0x0bb64f4d, 0x0a40304d, 0x583251d0, 0x4d1c5258, 0x438e5359, 0x3bdd545a,
            0x34ee555b, 0x2eae565c, 0x299a575d, 0x25164756, 0x557059d8, 0x4ca95a5f,
            0x44d95b60, 0x3e225c61, 0x38245d63, 0x32b45e63, 0x2e17565d, 0x56a860df,
            0x4f466165, 0x47e56266, 0x41cf6367, 0x3c3d6468, 0x375e5d63, 0x52316669,
            0x4c0f676a, 0x4639686b, 0x415e6367, 0x56276ae9, 0x50e76b6c, 0x4b85676d,
            0x55976d6e, 0x504f6b6f, 0x5a106fee, 0x55226d70, 0x59eb6ff0, 0x5a1d7171,
        };
    }
}
