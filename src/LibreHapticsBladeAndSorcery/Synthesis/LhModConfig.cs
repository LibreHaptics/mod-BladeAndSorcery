namespace LibreHaptics.BladeAndSorcery.Synthesis
{
    /// <summary>
    /// Runtime configuration snapshot synchronized from in-game [ModOption] settings.
    /// </summary>
    public sealed class LhModConfig
    {
        public bool Enabled { get; set; } = true;
        public float GlobalIntensity { get; set; } = 1.0f;

        public bool EnableDamage { get; set; } = true;
        public bool EnableMelee { get; set; } = true;
        public bool EnableMagic { get; set; } = true;
        public bool EnableBow { get; set; } = true;
        public bool EnableHolsters { get; set; } = true;
        public bool EnableVitalsAndEnv { get; set; } = true;
        public bool EnableEmsHints { get; set; } = true;

        public string UdpHost { get; set; } = Protocol.LH_IpcConstants.DefaultUdpHost;
        public int UdpPort { get; set; } = Protocol.LH_IpcConstants.DefaultUdpPort;
    }
}
