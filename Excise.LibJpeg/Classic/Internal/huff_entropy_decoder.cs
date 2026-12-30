/*
 * This file contains Huffman entropy decoding routines.
 * Both sequential and progressive modes are supported in this single module.
 *
 * Much of the complexity here has to do with supporting input suspension.
 * If the data source module demands suspension, we want to be able to back
 * up to the start of the current MCU.  To do this, we copy state variables
 * into local working storage, and update them back to the permanent
 * storage only upon successful completion of an MCU.
 */

using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace BitMiracle.LibJpeg.Classic.Internal
{
    /// <summary>
    /// Expanded entropy decoder object for Huffman decoding.
    /// 
    /// The savable_state subrecord contains fields that change within an MCU,
    /// but must not be updated permanently until we complete the MCU.
    /// </summary>
    class huff_entropy_decoder : jpeg_entropy_decoder
    {
        /* Fetching the next N bits from the input stream is a time-critical operation
        * for the Huffman decoders.  Note that N (the number of bits
        * demanded at one time) never exceeds 15 for JPEG use, and a Huffman code
        * never exceeds 16 bits, so MIN_GET_BITS bits hold any code and the extra
        * bits that follow it.
        *
        * Excise: the bit buffer is 64 bits wide and left-aligned: the next bit is
        * its highest one, and the places below the last real bit are zero.  When the
        * data runs out, bits_left goes below zero and the bits taken are zeroes,
        * which is what libjpeg stuffs the data with.  refill reports it.
        *
        * The decoding loops keep the buffer in local variables, because the JIT
        * keeps only those in registers.  A refill that is not four plain bytes goes
        * through refill, which takes and returns the whole state.
        */
        private const int MIN_GET_BITS = 32;

        /// <summary>
        /// The bit buffer, and the source bytes it is filled from.
        /// </summary>
        private struct bit_reader
        {
            public ulong buffer;
            public int bits_left;
            public byte[] source;
            public int position;
            public int end;     /* end of the bytes in source, or 0 after a marker */
        }

        /* These fields are loaded into local variables at start of each MCU. */
        private ulong m_bit_buffer;
        private int m_bits_left;

        private uint m_EOBRUN;			/* remaining EOBs in EOBRUN */
        private readonly int[] m_last_dc_val = new int[JpegConstants.MAX_COMPS_IN_SCAN]; /* last DC coef for each component */

        /* These fields are NOT loaded into local working state. */
        bool m_insufficient_data;	/* set TRUE after emitting warning */
        private int m_restarts_to_go;    /* MCUs left in this restart interval */

        /* Following two fields used only in progressive mode */

        /* Pointers to derived tables (these workspaces have image lifespan) */
        private readonly d_derived_tbl[] derived_tbls = new d_derived_tbl[JpegConstants.NUM_HUFF_TBLS];

        private d_derived_tbl ac_derived_tbl; /* active table during an AC scan */

        /* Following fields used only in sequential mode */

        /* Pointers to derived tables (these workspaces have image lifespan) */
        private readonly d_derived_tbl[] m_dc_derived_tbls = new d_derived_tbl[JpegConstants.NUM_HUFF_TBLS];
        private readonly d_derived_tbl[] m_ac_derived_tbls = new d_derived_tbl[JpegConstants.NUM_HUFF_TBLS];

        /* Precalculated info set up by start_pass for use in decode_mcu: */

        /* Pointers to derived tables to be used for each block within an MCU */
        private readonly d_derived_tbl[] m_dc_cur_tbls = new d_derived_tbl[JpegConstants.D_MAX_BLOCKS_IN_MCU];
        private readonly d_derived_tbl[] m_ac_cur_tbls = new d_derived_tbl[JpegConstants.D_MAX_BLOCKS_IN_MCU];

        /* How many coefficients of each block we care about: 0, 1 (only the DC) or all 64.
        * libjpeg 9 reads fewer for a reduced size, but the reduced transforms of
        * jpeg_inverse_dct (those of libjpeg 6b and libjpeg-turbo) use all of them. */
        private readonly int[] coef_limit = new int[JpegConstants.D_MAX_BLOCKS_IN_MCU];

        private readonly jpeg_decompress_struct m_cinfo;

        public huff_entropy_decoder(jpeg_decompress_struct cinfo)
        {
            m_cinfo = cinfo;

            finish_pass = finish_pass_huff;
            jpeg_compress_struct.add_missing_std_tables(cinfo.m_dc_huff_tbl_ptrs, cinfo.m_ac_huff_tbl_ptrs);

            if (m_cinfo.m_progressive_mode)
            {
                /* Create progression status table */
                cinfo.m_coef_bits = new int[cinfo.m_num_components][];
                for (int i = 0; i < cinfo.m_num_components; i++)
                    cinfo.m_coef_bits[i] = new int[JpegConstants.DCTSIZE2];

                for (int ci = 0; ci < cinfo.m_num_components; ci++)
                {
                    for (int i = 0; i < JpegConstants.DCTSIZE2; i++)
                        cinfo.m_coef_bits[ci][i] = -1;
                }

                /* Mark derived tables unallocated */
                for (int i = 0; i < JpegConstants.NUM_HUFF_TBLS; i++)
                {
                    derived_tbls[i] = null;
                }
            }
            else
            {
                /* Mark tables unallocated */
                for (int i = 0; i < JpegConstants.NUM_HUFF_TBLS; i++)
                {
                    m_dc_derived_tbls[i] = null;
                    m_ac_derived_tbls[i] = null;
                }
            }
        }

        /// <summary>
        /// Initialize for a Huffman-compressed scan.
        /// </summary>
        public override void start_pass()
        {
            if (m_cinfo.m_progressive_mode)
            {
                bool bad = false;
                /* Validate progressive scan parameters */
                if (m_cinfo.m_Ss == 0)
                {
                    if (m_cinfo.m_Se != 0)
                        bad = true;
                }
                else
                {
                    /* need not check Ss/Se < 0 since they came from unsigned bytes */
                    if (m_cinfo.m_Se < m_cinfo.m_Ss || m_cinfo.m_Se > m_cinfo.lim_Se)
                        bad = true;

                    /* AC scans may have only one component */
                    if (m_cinfo.m_comps_in_scan != 1)
                        bad = true;
                }

                /* Successive approximation refinement scan: must have Al = Ah-1. */
                if (m_cinfo.m_Ah != 0 && m_cinfo.m_Ah - 1 != m_cinfo.m_Al)
                    bad = true;

                if (m_cinfo.m_Al > 13)
                {
                    /* need not check for < 0 */
                    /* Arguably the maximum Al value should be less than 13 for 8-bit precision,
                     * but the spec doesn't say so, and we try to be liberal about what we
                     * accept.  Note: large Al values could result in out-of-range DC
                     * coefficients during early scans, leading to bizarre displays due to
                     * overflows in the IDCT math.  But we won't crash.
                     */
                    bad = true;
                }

                if (bad)
                {
                    m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_BAD_PROGRESSION,
                        m_cinfo.m_Ss, m_cinfo.m_Se, m_cinfo.m_Ah, m_cinfo.m_Al);
                }

                /* Update progression status, and verify that scan order is legal.
                 * Note that inter-scan inconsistencies are treated as warnings
                 * not fatal errors ... not clear if this is right way to behave.
                 */
                for (int ci = 0; ci < m_cinfo.m_comps_in_scan; ci++)
                {
                    int cindex = m_cinfo.Comp_info[m_cinfo.m_cur_comp_info[ci]].Component_index;
                    if (m_cinfo.m_Ss != 0 && m_cinfo.m_coef_bits[cindex][0] < 0)
                    {
                        /* AC without prior DC scan */
                        m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_BOGUS_PROGRESSION, cindex, 0);
                    }

                    for (int coefi = m_cinfo.m_Ss; coefi <= m_cinfo.m_Se; coefi++)
                    {
                        int expected = m_cinfo.m_coef_bits[cindex][coefi];
                        if (expected < 0)
                            expected = 0;

                        if (m_cinfo.m_Ah != expected)
                            m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_BOGUS_PROGRESSION, cindex, coefi);

                        m_cinfo.m_coef_bits[cindex][coefi] = m_cinfo.m_Al;
                    }
                }

                /* Select MCU decoding routine */
                if (m_cinfo.m_Ah == 0)
                {
                    if (m_cinfo.m_Ss == 0)
                        decode_mcu = decode_mcu_DC_first;
                    else
                        decode_mcu = decode_mcu_AC_first;
                }
                else
                {
                    if (m_cinfo.m_Ss == 0)
                        decode_mcu = decode_mcu_DC_refine;
                    else
                        decode_mcu = decode_mcu_AC_refine;
                }

                for (int ci = 0; ci < m_cinfo.m_comps_in_scan; ci++)
                {
                    jpeg_component_info compptr = m_cinfo.Comp_info[m_cinfo.m_cur_comp_info[ci]];

                    /* Make sure requested tables are present, and compute derived tables.
                     * We may build same derived table more than once, but it's not expensive.
                     */
                    if (m_cinfo.m_Ss == 0)
                    {
                        if (m_cinfo.m_Ah == 0)
                        {
                            /* DC refinement needs no table */
                            int tbl = compptr.Dc_tbl_no;
                            if (tbl < 0 || tbl >= JpegConstants.NUM_HUFF_TBLS)
                                m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_NO_HUFF_TABLE, tbl);
                            jpeg_make_d_derived_tbl(true, tbl, ref derived_tbls[tbl]);
                        }
                    }
                    else
                    {
                        int tbl = compptr.Ac_tbl_no;
                        if (tbl < 0 || tbl >= JpegConstants.NUM_HUFF_TBLS)
                            m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_NO_HUFF_TABLE, tbl);
                        jpeg_make_d_derived_tbl(false, tbl, ref derived_tbls[tbl]);

                        /* remember the single active table */
                        ac_derived_tbl = derived_tbls[tbl];
                    }

                    /* Initialize DC predictions to 0 */
                    m_last_dc_val[ci] = 0;
                }

                /* Initialize private state variables */
                m_EOBRUN = 0;
            }
            else
            {
                /* Check that the scan parameters Ss, Se, Ah/Al are OK for sequential JPEG.
                 * This ought to be an error condition, but we make it a warning because
                 * there are some baseline files out there with all zeroes in these bytes.
                 */
                if (m_cinfo.m_Ss != 0 || m_cinfo.m_Ah != 0 || m_cinfo.m_Al != 0 ||
                    ((m_cinfo.is_baseline || m_cinfo.m_Se < JpegConstants.DCTSIZE2) &&
                    m_cinfo.m_Se != m_cinfo.lim_Se))
                {
                    m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_NOT_SEQUENTIAL);
                }

                /* DCT block sizes other than 8 are refused by jpeg_input_controller. */
                decode_mcu = decode_mcu_full;

                for (int ci = 0; ci < m_cinfo.m_comps_in_scan; ci++)
                {
                    jpeg_component_info componentInfo = m_cinfo.Comp_info[m_cinfo.m_cur_comp_info[ci]];

                    /* Compute derived values for Huffman tables */
                    /* We may do this more than once for a table, but it's not expensive */

                    int tbl = componentInfo.Dc_tbl_no;
                    if (tbl < 0 || tbl >= JpegConstants.NUM_HUFF_TBLS)
                        m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_NO_HUFF_TABLE, tbl);
                    jpeg_make_d_derived_tbl(true, tbl, ref m_dc_derived_tbls[tbl]);

                    if (m_cinfo.lim_Se != 0)
                    {
                        /* AC needs no table when not present */
                        tbl = componentInfo.Ac_tbl_no;
                        if (tbl < 0 || tbl >= JpegConstants.NUM_HUFF_TBLS)
                            m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_NO_HUFF_TABLE, tbl);
                        jpeg_make_d_derived_tbl(false, tbl, ref m_ac_derived_tbls[tbl]);
                    }

                    /* Initialize DC predictions to 0 */
                    m_last_dc_val[ci] = 0;
                }

                /* Precalculate decoding info for each block in an MCU of this scan */
                for (int blkn = 0; blkn < m_cinfo.m_blocks_in_MCU; blkn++)
                {
                    int ci = m_cinfo.m_MCU_membership[blkn];
                    jpeg_component_info componentInfo = m_cinfo.Comp_info[m_cinfo.m_cur_comp_info[ci]];

                    /* Precalculate which table to use for each block */
                    m_dc_cur_tbls[blkn] = m_dc_derived_tbls[componentInfo.Dc_tbl_no];
                    m_ac_cur_tbls[blkn] = m_ac_derived_tbls[componentInfo.Ac_tbl_no];

                    /* Decide whether we really care about the coefficient values */
                    if (!componentInfo.component_needed)
                        coef_limit[blkn] = 0;
                    else if (componentInfo.DCT_h_scaled_size == 1 && componentInfo.DCT_v_scaled_size == 1)
                        coef_limit[blkn] = 1;
                    else
                        coef_limit[blkn] = JpegConstants.DCTSIZE2;
                }

            }
                /* Initialize bitread state variables */
                m_bits_left = 0;
                m_bit_buffer = 0;
                m_insufficient_data = false;

                /* Initialize restart counter */
                m_restarts_to_go = m_cinfo.m_restart_interval;
        }

        /// <summary>
        /// Decode one MCU's worth of Huffman-compressed coefficients.
        /// </summary>
        private bool decode_mcu_full(coef_block[] MCU_data)
        {
            /* Process restart marker if needed; may have to suspend */
            if (m_cinfo.m_restart_interval != 0 && m_restarts_to_go == 0 && !process_restart())
                return false;

            /* If we've run out of data, just leave the MCU set to zeroes.
             * This way, we return uniform gray for the remainder of the segment.
             */
            if (!m_insufficient_data)
            {
                /* Load up working state */
                bit_reader state = load_state();
                ulong buffer = state.buffer;
                int bits_left = state.bits_left;
                byte[] source = state.source;
                int position = state.position;
                int end = state.end;
                int[] natural_order = JpegUtils.jpeg_natural_order;

                /* Outer loop handles each block in the MCU */

                for (int blkn = 0; blkn < m_cinfo.m_blocks_in_MCU; blkn++)
                {
                    /* Decode a single block's worth of coefficients */

                    /* Section F.2.2.1: decode the DC coefficient difference */
                    if (bits_left < MIN_GET_BITS)
                    {
                        if (four_plain_bytes(source, position, end, out uint next))
                        {
                            buffer |= (ulong)next << (32 - bits_left);
                            bits_left += 32;
                            position += 4;
                        }
                        else
                        {
                            state = refill(buffer, bits_left, position);
                            buffer = state.buffer;
                            bits_left = state.bits_left;
                            source = state.source;
                            position = state.position;
                            end = state.end;
                        }
                    }

                    d_derived_tbl htbl = m_dc_cur_tbls[blkn];
                    int entry = htbl.look[(int)(buffer >> (64 - d_derived_tbl.LOOKAHEAD))];
                    if (entry == 0)
                        entry = long_code(buffer, htbl);

                    buffer <<= entry & 0xFF;
                    bits_left -= entry & 0xFF;

                    int s = entry >> 8;
                    if (s != 0)
                    {
                        /* Convert DC difference to actual value */
                        int difference = extend(buffer, s);
                        buffer <<= s;
                        bits_left -= s;
                        s = difference;
                    }

                    int limit = coef_limit[blkn];
                    Span<short> block = MCU_data[blkn].data.AsSpan(MCU_data[blkn].offset, JpegConstants.DCTSIZE2);
                    if (limit != 0)
                    {
                        /* Update last_dc_val and output the DC coefficient */
                        int ci = m_cinfo.m_MCU_membership[blkn];
                        s += m_last_dc_val[ci];
                        m_last_dc_val[ci] = s;
                        block[0] = (short)s;
                    }

                    /* Section F.2.2.2: decode the AC coefficients */
                    /* Since zeroes are skipped, output area must be cleared beforehand */
                    htbl = m_ac_cur_tbls[blkn];
                    int[] look = htbl.look_coef;
                    for (int k = 1; k < JpegConstants.DCTSIZE2; k++)
                    {
                        if (bits_left < MIN_GET_BITS)
                        {
                            if (four_plain_bytes(source, position, end, out uint next))
                            {
                                buffer |= (ulong)next << (32 - bits_left);
                                bits_left += 32;
                                position += 4;
                            }
                            else
                            {
                                state = refill(buffer, bits_left, position);
                                buffer = state.buffer;
                                bits_left = state.bits_left;
                                source = state.source;
                                position = state.position;
                                end = state.end;
                            }
                        }

                        entry = look[(int)(buffer >> (64 - d_derived_tbl.LOOKAHEAD))];
                        int value = entry >> 16;
                        if (value != 0)
                        {
                            /* The table had the extra bits too */
                            buffer <<= entry & 0xFF;
                            bits_left -= entry & 0xFF;
                            k += (entry >> 8) & 0xFF;
                        }
                        else
                        {
                            if (entry == 0)
                                entry = long_code(buffer, htbl);

                            buffer <<= entry & 0xFF;
                            bits_left -= entry & 0xFF;

                            int r = entry >> 12;
                            s = (entry >> 8) & 15;
                            if (s == 0)
                            {
                                if (r != 15)
                                    break;

                                k += 15;
                                continue;
                            }

                            k += r;
                            value = extend(buffer, s);
                            buffer <<= s;
                            bits_left -= s;
                        }

                        /* Output coefficient in natural (dezigzagged) order.
                         * Note: the extra entries in jpeg_natural_order[] will save us
                         * if k >= DCTSIZE2, which could happen if the data is corrupted.
                         * Where only the DC coefficient is wanted, we just discard the values.
                         */
                        if (limit > 1)
                            block[natural_order[k]] = (short)value;
                    }
                }

                /* Completed MCU, so update state */
                save_state(buffer, bits_left, position);
            }

            /* Account for restart interval (no-op if not using restarts) */
            m_restarts_to_go--;

            return true;
        }

        /*
         * Huffman MCU decoding for the progressive modes.
         */

        /// <summary>
        /// MCU decoding for DC initial scan (either spectral selection,
        /// or first pass of successive approximation).
        /// </summary>
        private bool decode_mcu_DC_first(coef_block[] MCU_data)
        {
            /* Process restart marker if needed; may have to suspend */
            if (m_cinfo.m_restart_interval != 0 && m_restarts_to_go == 0 && !process_restart())
                return false;

            /* If we've run out of data, just leave the MCU set to zeroes.
             * This way, we return uniform gray for the remainder of the segment.
             */
            if (!m_insufficient_data)
            {
                /* Load up working state */
                bit_reader state = load_state();

                /* Outer loop handles each block in the MCU */
                for (int blkn = 0; blkn < m_cinfo.m_blocks_in_MCU; blkn++)
                {
                    int ci = m_cinfo.m_MCU_membership[blkn];

                    /* Decode a single block's worth of coefficients */

                    /* Section F.2.2.1: decode the DC coefficient difference */
                    if (state.bits_left < MIN_GET_BITS)
                        state = refill(state.buffer, state.bits_left, state.position);

                    d_derived_tbl htbl = derived_tbls[m_cinfo.Comp_info[m_cinfo.m_cur_comp_info[ci]].Dc_tbl_no];
                    int entry = htbl.look[(int)(state.buffer >> (64 - d_derived_tbl.LOOKAHEAD))];
                    if (entry == 0)
                        entry = long_code(state.buffer, htbl);

                    state.buffer <<= entry & 0xFF;
                    state.bits_left -= entry & 0xFF;

                    int s = entry >> 8;
                    if (s != 0)
                    {
                        int difference = extend(state.buffer, s);
                        state.buffer <<= s;
                        state.bits_left -= s;
                        s = difference;
                    }

                    /* Convert DC difference to actual value, update last_dc_val */
                    s += m_last_dc_val[ci];
                    m_last_dc_val[ci] = s;

                    /* Scale and output the coefficient (assumes jpeg_natural_order[0]=0) */
                    MCU_data[blkn].data[MCU_data[blkn].offset] = (short)(s << m_cinfo.m_Al);
                }

                /* Completed MCU, so update state */
                save_state(state.buffer, state.bits_left, state.position);
            }

            /* Account for restart interval (no-op if not using restarts) */
            m_restarts_to_go--;

            return true;
        }

        /// <summary>
        /// MCU decoding for AC initial scan (either spectral selection,
        /// or first pass of successive approximation).
        /// </summary>
        private bool decode_mcu_AC_first(coef_block[] MCU_data)
        {
            /* Process restart marker if needed; may have to suspend */
            if (m_cinfo.m_restart_interval != 0 && m_restarts_to_go == 0 && !process_restart())
                return false;

            /* If we've run out of data, just leave the MCU set to zeroes.
             * This way, we return uniform gray for the remainder of the segment.
             */
            if (!m_insufficient_data)
            {
                /* There is always only one block per MCU */

                if (m_EOBRUN != 0)
                {
                    /* if it's a band of zeroes... */
                    /* ...process it now (we do nothing) */
                    m_EOBRUN--;
                }
                else
                {
                    bit_reader state = load_state();
                    ulong buffer = state.buffer;
                    int bits_left = state.bits_left;
                    byte[] source = state.source;
                    int position = state.position;
                    int end = state.end;
                    int[] natural_order = JpegUtils.jpeg_natural_order;
                    Span<short> block = MCU_data[0].data.AsSpan(MCU_data[0].offset, JpegConstants.DCTSIZE2);
                    int[] look = ac_derived_tbl.look_coef;
                    int Al = m_cinfo.m_Al;
                    int Se = m_cinfo.m_Se;

                    for (int k = m_cinfo.m_Ss; k <= Se; k++)
                    {
                        if (bits_left < MIN_GET_BITS)
                        {
                            if (four_plain_bytes(source, position, end, out uint next))
                            {
                                buffer |= (ulong)next << (32 - bits_left);
                                bits_left += 32;
                                position += 4;
                            }
                            else
                            {
                                state = refill(buffer, bits_left, position);
                                buffer = state.buffer;
                                bits_left = state.bits_left;
                                source = state.source;
                                position = state.position;
                                end = state.end;
                            }
                        }

                        int entry = look[(int)(buffer >> (64 - d_derived_tbl.LOOKAHEAD))];
                        int value = entry >> 16;
                        if (value != 0)
                        {
                            /* The table had the extra bits too */
                            buffer <<= entry & 0xFF;
                            bits_left -= entry & 0xFF;
                            k += (entry >> 8) & 0xFF;
                        }
                        else
                        {
                            if (entry == 0)
                                entry = long_code(buffer, ac_derived_tbl);

                            buffer <<= entry & 0xFF;
                            bits_left -= entry & 0xFF;

                            int r = entry >> 12;
                            int s = (entry >> 8) & 15;
                            if (s == 0)
                            {
                                if (r != 15)
                                {
                                    /* EOBr, run length is 2^r + appended bits */
                                    if (r != 0)
                                    {
                                        /* EOBr, r > 0 */
                                        m_EOBRUN = (1u << r) + (uint)(buffer >> (64 - r));
                                        buffer <<= r;
                                        bits_left -= r;
                                        m_EOBRUN--;		/* this band is processed at this moment */
                                    }
                                    break;      /* force end-of-band */
                                }

                                k += 15;		/* ZRL: skip 15 zeroes in band */
                                continue;
                            }

                            k += r;
                            value = extend(buffer, s);
                            buffer <<= s;
                            bits_left -= s;
                        }

                        /* Scale and output coefficient in natural (dezigzagged) order */
                        block[natural_order[k]] = (short)(value << Al);
                    }

                    save_state(buffer, bits_left, position);
                }
            }

            /* Account for restart interval (no-op if not using restarts) */
            m_restarts_to_go--;

            return true;
        }

        /// <summary>
        /// MCU decoding for DC successive approximation refinement scan.
        /// Note: we assume such scans can be multi-component,
        /// although the spec is not very clear on the point.
        /// </summary>
        private bool decode_mcu_DC_refine(coef_block[] MCU_data)
        {
            /* Process restart marker if needed; may have to suspend */
            if (m_cinfo.m_restart_interval != 0 && m_restarts_to_go == 0 && !process_restart())
                return false;

            /* Not worth the cycles to check insufficient_data here,
             * since we will not change the data anyway if we read zeroes.
             */

            /* Load up working state */
            bit_reader state = load_state();

            int p1 = 1 << m_cinfo.m_Al;

            /* Outer loop handles each block in the MCU */

            for (int blkn = 0; blkn < m_cinfo.m_blocks_in_MCU; blkn++)
            {
                /* Encoded data is simply the next bit of the two's-complement DC value */
                if (state.bits_left < 1)
                    state = refill(state.buffer, state.bits_left, state.position);

                if ((long)state.buffer < 0)
                {
                    /* 1 in the bit position being coded */
                    ref short dc = ref MCU_data[blkn].data[MCU_data[blkn].offset];
                    dc = (short)((ushort)dc | p1);
                }

                state.buffer <<= 1;
                state.bits_left--;

                /* Note: since we use |=, repeating the assignment later is safe */
            }

            /* Completed MCU, so update state */
            save_state(state.buffer, state.bits_left, state.position);

            /* Account for restart interval (no-op if not using restarts) */
            m_restarts_to_go--;

            return true;
        }

        // There is always only one block per MCU
        private bool decode_mcu_AC_refine(coef_block[] MCU_data)
        {
            /* Process restart marker if needed; may have to suspend */
            if (m_cinfo.m_restart_interval != 0 && m_restarts_to_go == 0 && !process_restart())
                return false;

            /* If we've run out of data, don't modify the MCU.
             */
            if (!m_insufficient_data)
            {
                int p1 = 1 << m_cinfo.m_Al;    /* 1 in the bit position being coded */
                int m1 = -1 << m_cinfo.m_Al; /* -1 in the bit position being coded */
                int[] natural_order = JpegUtils.jpeg_natural_order;
                int Se = m_cinfo.m_Se;

                /* Load up working state */
                bit_reader state = load_state();
                ulong buffer = state.buffer;
                int bits_left = state.bits_left;
                byte[] source = state.source;
                int position = state.position;
                int end = state.end;
                uint EOBRUN = m_EOBRUN; /* only part of saved state we need */

                /* initialize coefficient loop counter to start of band */
                int k = m_cinfo.m_Ss;

                Span<short> block = MCU_data[0].data.AsSpan(MCU_data[0].offset, JpegConstants.DCTSIZE2);
                if (EOBRUN == 0)
                {
                    int[] look = ac_derived_tbl.look;
                    do
                    {
                        if (bits_left < MIN_GET_BITS)
                        {
                            if (four_plain_bytes(source, position, end, out uint next))
                            {
                                buffer |= (ulong)next << (32 - bits_left);
                                bits_left += 32;
                                position += 4;
                            }
                            else
                            {
                                state = refill(buffer, bits_left, position);
                                buffer = state.buffer;
                                bits_left = state.bits_left;
                                source = state.source;
                                position = state.position;
                                end = state.end;
                            }
                        }

                        int entry = look[(int)(buffer >> (64 - d_derived_tbl.LOOKAHEAD))];
                        if (entry == 0)
                            entry = long_code(buffer, ac_derived_tbl);

                        buffer <<= entry & 0xFF;
                        bits_left -= entry & 0xFF;

                        int r = entry >> 12;
                        int s = (entry >> 8) & 15;
                        if (s != 0)
                        {
                            if (s != 1)
                            {
                                /* size of new coef should always be 1 */
                                m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_HUFF_BAD_CODE);
                            }

                            /* newly nonzero coef is positive or negative */
                            s = (long)buffer < 0 ? p1 : m1;
                            buffer <<= 1;
                            bits_left--;
                        }
                        else
                        {
                            if (r != 15)
                            {
                                EOBRUN = 1u << r;    /* EOBr, run length is 2^r + appended bits */
                                if (r != 0)
                                {
                                    EOBRUN += (uint)(buffer >> (64 - r));
                                    buffer <<= r;
                                    bits_left -= r;
                                }
                                break;      /* rest of block is handled by EOB logic */
                            }
                            /* note s = 0 for processing ZRL */
                        }
                        /* Advance over already-nonzero coefs and r still-zero coefs,
                         * appending correction bits to the nonzeroes.  A correction bit is 1
                         * if the absolute value of the coefficient must be increased.
                         */
                        do
                        {
                            ref short coef = ref block[natural_order[k]];
                            if (coef != 0)
                            {
                                if (bits_left < 1)
                                {
                                    if (four_plain_bytes(source, position, end, out uint next))
                                    {
                                        buffer |= (ulong)next << (32 - bits_left);
                                        bits_left += 32;
                                        position += 4;
                                    }
                                    else
                                    {
                                        state = refill(buffer, bits_left, position);
                                        buffer = state.buffer;
                                        bits_left = state.bits_left;
                                        source = state.source;
                                        position = state.position;
                                        end = state.end;
                                    }
                                }

                                /* do nothing if already set it */
                                if ((long)buffer < 0 && (coef & p1) == 0)
                                    coef += (short)(coef >= 0 ? p1 : m1);

                                buffer <<= 1;
                                bits_left--;
                            }
                            else
                            {
                                if (--r < 0)
                                    break;      /* reached target zero coefficient */
                            }

                            k++;
                        }
                        while (k <= Se);

                        if (s != 0)
                        {
                            /* Output newly nonzero coefficient */
                            block[natural_order[k]] = (short)s;
                        }

                        k++;
                    } while (k <= Se);
                }

                if (EOBRUN != 0)
                {
                    /* Scan any remaining coefficient positions after the end-of-band
                     * (the last newly nonzero coefficient, if any).  Append a correction
                     * bit to each already-nonzero coefficient.  A correction bit is 1
                     * if the absolute value of the coefficient must be increased.
                     */
                    if (block.Slice(1).IndexOfAnyExcept((short)0) < 0)
                        k = Se + 1;     /* none in this block, as in most blocks of a flat area */

                    for (; k <= Se; k++)
                    {
                        ref short coef = ref block[natural_order[k]];
                        if (coef != 0)
                        {
                            if (bits_left < 1)
                            {
                                if (four_plain_bytes(source, position, end, out uint next))
                                {
                                    buffer |= (ulong)next << (32 - bits_left);
                                    bits_left += 32;
                                    position += 4;
                                }
                                else
                                {
                                    state = refill(buffer, bits_left, position);
                                    buffer = state.buffer;
                                    bits_left = state.bits_left;
                                    source = state.source;
                                    position = state.position;
                                    end = state.end;
                                }
                            }

                            /* do nothing if already changed it */
                            if ((long)buffer < 0 && (coef & p1) == 0)
                                coef += (short)(coef >= 0 ? p1 : m1);

                            buffer <<= 1;
                            bits_left--;
                        }
                    }

                    /* Count one block completed in EOB run */
                    EOBRUN--;
                }

                /* Completed MCU, so update state */
                save_state(buffer, bits_left, position);
                m_EOBRUN = EOBRUN; /* only part of saved state we need */
            }

            /* Account for restart interval (no-op if not using restarts) */
            m_restarts_to_go--;

            return true;
        }

        /*
         * Finish up at the end of a Huffman-compressed scan.
         */
        public void finish_pass_huff()
        {
            /* Throw away any unused bits remaining in bit buffer. */
            /* include any full bytes in next_marker's count of discarded bytes */
            m_cinfo.m_marker.SkipBytes(Math.Max(0, m_bits_left) / 8);
            m_bits_left = 0;
            m_bit_buffer = 0;
        }

        /// <summary>
        /// Check for a restart marker and resynchronize decoder.
        /// Returns false if must suspend.
        /// </summary>
        private bool process_restart()
        {
            finish_pass_huff();

            /* Advance past the RSTn marker */
            if (!m_cinfo.m_marker.read_restart_marker())
                return false;

            /* Re-initialize DC predictions to 0 */
            for (int ci = 0; ci < m_cinfo.m_comps_in_scan; ci++)
                m_last_dc_val[ci] = 0;

            /* Re-init EOB run count, too */
            m_EOBRUN = 0;

            /* Reset restart counter */
            m_restarts_to_go = m_cinfo.m_restart_interval;

            /* Reset out-of-data flag, unless read_restart_marker left us smack up
             * against a marker.  In that case we will end up treating the next data
             * segment as empty, and we can avoid producing bogus output pixels by
             * leaving the flag set.
             */
            if (m_cinfo.m_unread_marker == 0)
                m_insufficient_data = false;

            return true;
        }

        /// <summary>
        /// The state the decoding loops start an MCU from.
        /// </summary>
        private bit_reader load_state()
        {
            bit_reader state;
            state.buffer = m_bit_buffer;
            state.bits_left = m_bits_left;
            m_cinfo.m_src.GetBuffer(out state.source, out state.position, out state.end);
            if (m_cinfo.m_unread_marker != 0)
                state.end = 0;      /* cannot advance past a marker */
            return state;
        }

        private void save_state(ulong buffer, int bits_left, int position)
        {
            if (bits_left < 0)
            {
                report_insufficient_data();
                bits_left = 0;
            }

            m_bit_buffer = buffer;
            m_bits_left = bits_left;
            m_cinfo.m_src.SetPosition(position);
        }

        /// <summary>
        /// Load up the bit buffer to a depth of at least MIN_GET_BITS, unless a marker stops it.
        /// This is the general case: the decoding loops do four bytes without an FF themselves.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bit_reader refill(ulong buffer, int bits_left, int position)
        {
            save_state(buffer, bits_left, position);

            while (m_bits_left <= 64 - 8 && m_cinfo.m_unread_marker == 0)
            {
                m_cinfo.m_src.GetByte(out int c);

                /* If it's 0xFF, check and discard stuffed zero byte */
                if (c == 0xFF)
                {
                    /* Loop here to discard any padding FF's on terminating marker,
                    * so that we can save a valid unread_marker value.  NOTE: we will
                    * accept multiple FF's followed by a 0 as meaning a single FF data
                    * byte.  This data pattern is not valid according to the standard.
                    */
                    do
                    {
                        m_cinfo.m_src.GetByte(out c);
                    }
                    while (c == 0xFF);

                    if (c != 0)
                    {
                        /* Oops, it's actually a marker indicating end of compressed data.
                        * Save the marker code for later use.
                        */
                        m_cinfo.m_unread_marker = c;
                        break;
                    }

                    /* Found FF/00, which represents an FF data byte */
                    c = 0xFF;
                }

                m_bit_buffer |= (ulong)c << (64 - 8 - m_bits_left);
                m_bits_left += 8;
            }

            return load_state();
        }

        /// <summary>
        /// Report corrupted data to user.  The bits taken past its end were zeroes,
        /// so that we can produce some kind of image.
        /// We use a nonvolatile flag to ensure that only one warning message
        /// appears per data segment.
        /// </summary>
        private void report_insufficient_data()
        {
            if (!m_insufficient_data)
            {
                m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_HIT_MARKER);
                m_insufficient_data = true;
            }
        }

        /// <summary>
        /// Four source bytes as one number.  False if they are not there, or if one of them is
        /// FF, which starts a marker or a stuffed zero.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool four_plain_bytes(byte[] source, int position, int end, out uint next)
        {
            if (end - position < 4)
            {
                next = 0;
                return false;
            }

            next = BinaryPrimitives.ReadUInt32BigEndian(source.AsSpan(position, 4));
            return ((~next - 0x01010101u) & next & 0x80808080u) == 0;
        }

        /// <summary>
        /// Figure F.12: the value of <paramref name="size"/> extra bits, 1 to 15, at the top of the buffer.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int extend(ulong buffer, int size)
        {
            int r = (int)(buffer >> (64 - size));
            return r + (((r - (1 << (size - 1))) >> 31) & (1 - (1 << size)));
        }

        /// <summary>
        /// Expand a Huffman table definition into the derived format
        /// This routine also performs some validation checks on the table.
        /// </summary>
        private void jpeg_make_d_derived_tbl(bool isDC, int tblno, ref d_derived_tbl dtbl)
        {
            /* Note that huffsize[] and huffcode[] are filled in code-length order,
            * paralleling the order of the symbols themselves in htbl.huffval[].
            */

            /* Find the input Huffman table */
            if (tblno < 0 || tblno >= JpegConstants.NUM_HUFF_TBLS)
                m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_NO_HUFF_TABLE, tblno);

            JHUFF_TBL htbl = isDC ? m_cinfo.m_dc_huff_tbl_ptrs[tblno] : m_cinfo.m_ac_huff_tbl_ptrs[tblno];
            if (htbl == null)
            {
                m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_NO_HUFF_TABLE, tblno);
                return;
            }

            /* Allocate a workspace if we haven't already done so. */
            if (dtbl == null)
                dtbl = new d_derived_tbl();

            dtbl.pub = htbl;       /* fill in back link */

            /* Figure C.1: make table of Huffman code length for each symbol */

            int p = 0;
            char[] huffsize = new char[257];
            for (int l = 1; l <= 16; l++)
            {
                int i = htbl.Bits[l];
                if (p + i > 256)    /* protect against table overrun */
                    m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_BAD_HUFF_TABLE);

                while ((i--) != 0)
                    huffsize[p++] = (char)l;
            }
            huffsize[p] = (char)0;
            int numsymbols = p;

            /* Figure C.2: generate the codes themselves */
            /* We also validate that the counts represent a legal Huffman code tree. */

            int code = 0;
            int si = huffsize[0];
            int[] huffcode = new int[257];
            p = 0;
            while (huffsize[p] != 0)
            {
                while (((int)huffsize[p]) == si)
                {
                    huffcode[p++] = code;
                    code++;
                }

                /* code is now 1 more than the last code used for codelength si; but
                * it must still fit in si bits, since no code is allowed to be all ones.
                */
                if (code >= (1 << si))
                    m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_BAD_HUFF_TABLE);
                code <<= 1;
                si++;
            }

            /* Figure F.15: generate decoding tables for bit-sequential decoding */

            p = 0;
            for (int l = 1; l <= 16; l++)
            {
                if (htbl.Bits[l] != 0)
                {
                    /* valoffset[l] = huffval[] index of 1st symbol of code length l,
                    * minus the minimum code of length l
                    */
                    dtbl.valoffset[l] = p - huffcode[p];
                    p += htbl.Bits[l];
                    dtbl.maxcode[l] = huffcode[p - 1]; /* maximum code of length l */
                }
                else
                {
                    /* -1 if no codes of this length */
                    dtbl.maxcode[l] = -1;
                }
            }
            dtbl.maxcode[17] = 0xFFFFF; /* ensures jpeg_huff_decode terminates */

            /* Compute lookahead tables to speed up decoding.
            * First we set all the table entries to 0, indicating "too long".
            * then we iterate through the Huffman codes that are short enough and
            * fill in all the entries that correspond to bit sequences starting
            * with that code.
            */

            Array.Clear(dtbl.look, 0, dtbl.look.Length);
            p = 0;
            for (int l = 1; l <= d_derived_tbl.LOOKAHEAD; l++)
            {
                for (int i = 1; i <= htbl.Bits[l]; i++, p++)
                {
                    /* l = current code's length, p = its index in huffcode[] & huffval[]. */
                    /* Generate left-justified code followed by all possible bit sequences */
                    int lookbits = huffcode[p] << (d_derived_tbl.LOOKAHEAD - l);
                    int entry = htbl.Huffval[p] << 8 | l;
                    for (int ctr = 1 << (d_derived_tbl.LOOKAHEAD - l); ctr > 0; ctr--)
                        dtbl.look[lookbits++] = entry;
                }
            }

            if (!isDC)
                make_coefficient_table(dtbl);

            /* Validate symbols as being reasonable.
            * For AC tables, we make no check, but accept all byte values 0..255.
            * For DC tables, we require the symbols to be in range 0..15.
            * (Tighter bounds could be applied depending on the data depth and mode,
            * but this is sufficient to ensure safe decoding.)
            */
            if (isDC)
            {
                for (int i = 0; i < numsymbols; i++)
                {
                    int sym = htbl.Huffval[i];
                    if (sym > 15)
                        m_cinfo.ERREXIT(J_MESSAGE_CODE.JERR_BAD_HUFF_TABLE);
                }
            }
        }

        /// <summary>
        /// Add the coefficient table: where a code and the extra bits after it fit in the lookahead,
        /// the entry holds the coefficient itself, so that one lookup does the work of two steps.
        /// </summary>
        private static void make_coefficient_table(d_derived_tbl dtbl)
        {
            dtbl.look_coef ??= new int[1 << d_derived_tbl.LOOKAHEAD];
            for (int lookbits = 0; lookbits < dtbl.look.Length; lookbits++)
            {
                int entry = dtbl.look[lookbits];
                int length = entry & 0xFF;
                int size = (entry >> 8) & 15;
                if (size != 0 && length + size <= d_derived_tbl.LOOKAHEAD)
                {
                    int value = extend((ulong)lookbits << (64 - d_derived_tbl.LOOKAHEAD + length), size);
                    entry = value << 16 | (entry >> 12) << 8 | (length + size);
                }

                dtbl.look_coef[lookbits] = entry;
            }
        }

        /// <summary>
        /// Out-of-line case for Huffman code fetching: a code longer than the lookahead.
        /// Returns the same as an entry of <see cref="d_derived_tbl.look"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private int long_code(ulong buffer, d_derived_tbl htbl)
        {
            /* Collect the Huffman code one bit at a time. */
            /* This is per Figure F.16 in the JPEG spec. */
            int l = d_derived_tbl.LOOKAHEAD + 1;
            int code = (int)(buffer >> (64 - l));
            while (code > htbl.maxcode[l])
            {
                l++;
                code = (int)(buffer >> (64 - l));
            }

            /* With garbage input we may reach the sentinel value l = 17. */

            if (l > 16)
            {
                m_cinfo.WARNMS(J_MESSAGE_CODE.JWRN_HUFF_BAD_CODE);
                /* fake a zero as the safest result */
                return l;
            }

            return htbl.pub.Huffval[code + htbl.valoffset[l]] << 8 | l;
        }
    }
}
