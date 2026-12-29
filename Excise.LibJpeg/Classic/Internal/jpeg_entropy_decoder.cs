namespace BitMiracle.LibJpeg.Classic.Internal
{
    /// <summary>
    /// Where the coefficients of one DCT block are: 64 of them, in an array of many blocks.
    /// </summary>
    struct coef_block
    {
        public short[] data;
        public int offset;
    }

    /// <summary>
    /// Entropy decoding
    /// </summary>
    abstract class jpeg_entropy_decoder
    {
        public delegate bool decode_mcu_delegate(coef_block[] MCU_data);
        public delegate void finish_pass_delegate();

        public decode_mcu_delegate decode_mcu;
        public finish_pass_delegate finish_pass;

        public abstract void start_pass();
    }
}
