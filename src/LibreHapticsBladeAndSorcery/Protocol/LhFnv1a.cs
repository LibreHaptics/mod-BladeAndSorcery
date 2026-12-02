namespace LibreHaptics.BladeAndSorcery.Protocol
{
    /// <summary>
    /// Canonical LibreHaptics ABI v1.1 / LHFX v1.1 32-bit FNV-1a hash (ASCII lowercase).
    /// Parity vectors:
    ///   "Flashlight" == 0xE7060113u
    ///   "Shotgun2x"  == 0x850757E7u
    ///   null / ""    == 0u
    /// </summary>
    public static class LhFnv1a
    {
        public const uint OffsetBasis = 2166136261u;
        public const uint Prime = 16777619u;

        public static uint Compute(string effectName)
        {
            if (string.IsNullOrEmpty(effectName))
            {
                return 0u;
            }

            uint hash = OffsetBasis;
            for (int i = 0; i < effectName.Length; i++)
            {
                char c = effectName[i];
                if (c >= 'A' && c <= 'Z')
                {
                    c = (char)(c + 32);
                }
                hash ^= (byte)c;
                hash *= Prime;
            }
            return hash;
        }
    }
}
