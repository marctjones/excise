namespace BitMiracle.LibJpeg.Classic.Internal
{
    /// <summary>
    /// Derived data constructed for each Huffman table
    /// </summary>
    class d_derived_tbl
    {
        /* Codes of up to this many bits are found with one table lookup. */
        public const int LOOKAHEAD = 10;

        /* Basic tables: (element [0] of each array is unused) */
        public int[] maxcode = new int[18];      /* largest code of length k (-1 if none) */
        /* (maxcode[17] is a sentinel to ensure long_code terminates) */
        public int[] valoffset = new int[17];        /* huffval[] offset for codes of length k */
        /* valoffset[k] = huffval[] index of 1st symbol of code length k, less
        * the smallest code of length k; so given a code of length k, the
        * corresponding symbol is huffval[code + valoffset[k]]
        */

        /* Link to public Huffman table (needed only in long_code) */
        public JHUFF_TBL pub;

        /* Lookahead table: indexed by the next LOOKAHEAD bits of the input data stream.
        * symbol << 8 | code length, or 0 if the next Huffman code is longer than that.
        */
        public int[] look = new int[1 << LOOKAHEAD];

        /* The same for reading AC coefficients (AC tables only).  Where the extra bits fit in the
        * lookahead too: coefficient << 16 | zeroes before it << 8 | length of code and extra bits.
        * Such an entry is never zero above bit 16; the others are as in look.
        */
        public int[] look_coef;
    }
}
