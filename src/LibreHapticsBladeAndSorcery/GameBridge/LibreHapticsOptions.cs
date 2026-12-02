using System.Globalization;
using LibreHaptics.BladeAndSorcery.Protocol;
using ThunderRoad;

namespace LibreHaptics.BladeAndSorcery.GameBridge
{
    /// <summary>
    /// Official in-game VR Mod Options book integration using ThunderRoad.ModOption attributes.
    /// Every setting immediately synchronizes with LibreHapticsMod.Config without requiring reload.
    /// </summary>
    public static class LibreHapticsOptions
    {
        private const string CategoryGeneral = "General";
        private const string CategoryEffects = "Haptic Categories";
        private const string CategoryNetwork = "Network & Diagnostics";

        [ModOption(name = "Enabled", tooltip = "Master switch for LibreHaptics full-body haptics.", defaultValueIndex = 1)]
        [ModOptionCategory(CategoryGeneral, 0)]
        [ModOptionOrder(0)]
        public static bool Enabled
        {
            get => LibreHapticsMod.Config.Enabled;
            set => LibreHapticsMod.Config.Enabled = value;
        }

        [ModOption(name = "Global Intensity", tooltip = "Global haptic intensity multiplier (0.25x to 2.00x).", valueSourceName = nameof(IntensityValues), defaultValueIndex = 15)]
        [ModOptionSlider]
        [ModOptionCategory(CategoryGeneral, 0)]
        [ModOptionOrder(1)]
        public static float GlobalIntensity
        {
            get => LibreHapticsMod.Config.GlobalIntensity;
            set => LibreHapticsMod.Config.GlobalIntensity = value;
        }

        [ModOption(name = "EMS Hints", tooltip = "Allow ABI v1.1 PreferEms flags for sharp strikes, parries, and lightning on EMS-capable hardware.", defaultValueIndex = 1)]
        [ModOptionCategory(CategoryGeneral, 0)]
        [ModOptionOrder(2)]
        public static bool EnableEmsHints
        {
            get => LibreHapticsMod.Config.EnableEmsHints;
            set => LibreHapticsMod.Config.EnableEmsHints = value;
        }

        [ModOption(name = "Player Damage & Death", tooltip = "3D anatomical damage impacts (slash, pierce, blunt, lightning, fire, gravity) and death.", defaultValueIndex = 1)]
        [ModOptionCategory(CategoryEffects, 1)]
        [ModOptionOrder(0)]
        public static bool EnableDamage
        {
            get => LibreHapticsMod.Config.EnableDamage;
            set => LibreHapticsMod.Config.EnableDamage = value;
        }

        [ModOption(name = "Melee, Parry & Shield", tooltip = "Weapon hits, metal clangs, punches, kicks, dismemberment, blade unstick, parries, and shield blocks.", defaultValueIndex = 1)]
        [ModOptionCategory(CategoryEffects, 1)]
        [ModOptionOrder(1)]
        public static bool EnableMelee
        {
            get => LibreHapticsMod.Config.EnableMelee;
            set => LibreHapticsMod.Config.EnableMelee = value;
        }

        [ModOption(name = "Magic, Merge & Telekinesis", tooltip = "Spell charging, casting, two-handed merges, telekinesis hold/push/pull, and weapon imbues.", defaultValueIndex = 1)]
        [ModOptionCategory(CategoryEffects, 1)]
        [ModOptionOrder(2)]
        public static bool EnableMagic
        {
            get => LibreHapticsMod.Config.EnableMagic;
            set => LibreHapticsMod.Config.EnableMagic = value;
        }

        [ModOption(name = "Archery (Bow)", tooltip = "Bow string draw tension and arrow release recoil.", defaultValueIndex = 1)]
        [ModOptionCategory(CategoryEffects, 1)]
        [ModOptionOrder(3)]
        public static bool EnableBow
        {
            get => LibreHapticsMod.Config.EnableBow;
            set => LibreHapticsMod.Config.EnableBow = value;
        }

        [ModOption(name = "Holsters & Grab", tooltip = "Shoulder/hip holster snap/unsnap and subtle grip confirmation.", defaultValueIndex = 1)]
        [ModOptionCategory(CategoryEffects, 1)]
        [ModOptionOrder(4)]
        public static bool EnableHolsters
        {
            get => LibreHapticsMod.Config.EnableHolsters;
            set => LibreHapticsMod.Config.EnableHolsters = value;
        }

        [ModOption(name = "Vitals & Environment", tooltip = "Low-HP heartbeat, healing, slow-motion Focus, landings, water splash, and underwater pulses.", defaultValueIndex = 1)]
        [ModOptionCategory(CategoryEffects, 1)]
        [ModOptionOrder(5)]
        public static bool EnableVitalsAndEnv
        {
            get => LibreHapticsMod.Config.EnableVitalsAndEnv;
            set => LibreHapticsMod.Config.EnableVitalsAndEnv = value;
        }

        [ModOption(name = "UDP Port", tooltip = "Local UDP port for LibreHaptics Player Lite / Core (default 19800).", valueSourceName = nameof(UdpPortValues), defaultValueIndex = 0)]
        [ModOptionCategory(CategoryNetwork, 2)]
        [ModOptionOrder(0)]
        public static int UdpPort
        {
            get => LibreHapticsMod.Config.UdpPort;
            set
            {
                LibreHapticsMod.Config.UdpPort = value;
                LibreHapticsMod.OnUdpPortChanged(value);
            }
        }

        [ModOption(name = "Send Test Pulse", tooltip = "Sends a diagnostic pulse to chest + both arms and logs active transport (SHM / UDP / AndroidJavaUDP).", valueSourceName = nameof(TestPulseButtonValues), saveValue = false, applyOnLoad = false)]
        [ModOptionButton]
        [ModOptionDontSave]
        [ModOptionCategory(CategoryNetwork, 2)]
        [ModOptionOrder(1)]
        public static void SendTestPulse(bool _)
        {
            LibreHapticsMod.TriggerDiagnosticTestPulse();
        }

        public static ModOptionFloat[] IntensityValues()
        {
            // 0.25 .. 2.00 step 0.05 => 36 values; index 15 == 1.00f
            const int count = 36;
            var values = new ModOptionFloat[count];
            for (int i = 0; i < count; i++)
            {
                float v = 0.25f + i * 0.05f;
                // Snap exact 2-decimal precision
                v = (float)System.Math.Round(v, 2);
                values[i] = new ModOptionFloat(v.ToString("0.00", CultureInfo.InvariantCulture) + "x", v);
            }
            return values;
        }

        public static ModOptionInt[] UdpPortValues()
        {
            int[] ports =
            {
                LH_IpcConstants.DefaultUdpPort, // 19800 (index 0 = default)
                19801, 19802, 19803, 19804, 19805,
                19810, 19850, 19900, 20000
            };

            var values = new ModOptionInt[ports.Length];
            for (int i = 0; i < ports.Length; i++)
            {
                string label = i == 0 ? ports[i] + " (Default)" : ports[i].ToString(CultureInfo.InvariantCulture);
                values[i] = new ModOptionInt(label, ports[i]);
            }
            return values;
        }

        public static ModOptionBool[] TestPulseButtonValues()
        {
            return new[]
            {
                new ModOptionBool("Send Pulse", true),
                new ModOptionBool("Send Pulse", false)
            };
        }
    }
}
