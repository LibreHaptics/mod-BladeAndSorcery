using System;
using System.Runtime.InteropServices;

namespace LibreHaptics.BladeAndSorcery.Protocol
{
    /// <summary>
    /// Haptic mixer bus identifier (LibreHaptics ABI v1.1, offset 0x0C).
    /// </summary>
    public enum LH_BusID : byte
    {
        CriticalImpact = 0,
        WeaponRecoil = 1,
        Environment = 2,
        PlayerVitals = 3,
        UiFeedback = 4
    }

    /// <summary>
    /// Payload discriminator inside the 64-byte LH_EventPacket (ABI v1.1, offset 0x0D).
    /// </summary>
    public enum LH_PayloadType : byte
    {
        Parametric = 0,
        PcmStream = 1,
        Legacy = 2
    }

    /// <summary>
    /// Anatomical zone hint in Torso Coordinate Space (ABI v1.1, offset 0x0E).
    /// </summary>
    public enum LH_ZoneHint : byte
    {
        Torso = 0,
        Head = 1,
        ArmLeft = 2,
        ArmRight = 3,
        HandLeft = 4,
        HandRight = 5,
        Feet = 6
    }

    /// <summary>
    /// Event bitmask flags (ABI v1.1, offset 0x10).
    /// Every packet MUST explicitly set either PreferEms or SuppressEms (never both, never neither).
    /// </summary>
    [Flags]
    public enum LH_Flags : ushort
    {
        None = 0,
        ActiveBraking = 1 << 0, // 0x0001
        BypassLimiter = 1 << 1, // 0x0002
        Penetration = 1 << 2,   // 0x0004
        Headshot = 1 << 3,      // 0x0008
        PreferEms = 1 << 4,     // 0x0010 (ABI v1.1)
        SuppressEms = 1 << 5    // 0x0020 (ABI v1.1)
    }

    /// <summary>
    /// Parametric waveform discriminator (ABI v1.1, offset 0x38).
    /// </summary>
    public enum LH_WaveShape : byte
    {
        Sine = 0,
        Triangle = 1,
        Square = 2,
        Noise = 3,
        Impulse = 4
    }

    /// <summary>
    /// Canonical LibreHaptics ABI v1.1 IPC constants (128 KB SHM + UDP 19800).
    /// </summary>
    public static class LH_IpcConstants
    {
        public const string WindowsShmName = @"Local\LH_SharedHapticInterface_v1";
        public const string PosixShmName = "/librehaptics_loom_v1";
        public const string PosixShmFileName = "librehaptics_loom_v1";

        public const int TotalShmBytes = 131072; // 128 KB
        public const int HeaderBytes = 256;
        public const int RingOffsetBytes = 256;
        public const int RingRegionBytes = 65280; // 1020 * 64
        public const int DefaultRingCapacity = 1020;
        public const int PcmBufferOffsetBytes = 0x10000;
        public const int TelemetryOffsetBytes = 0x1FF00;

        public const uint ProtocolVersion = 0x00010000u;
        public const uint MagicSignature = 0x4D4F4F4Cu; // 'LOOM'

        public const int PacketSizeBytes = 64;
        public const int MaxBatchPackets = 16;

        public const string DefaultUdpHost = "127.0.0.1";
        public const int DefaultUdpPort = 19800;

        public const float MinSpreadRadius = 0.01f;
        public const float MaxSpreadRadius = 2.50f;
        public const float MinEnergy = 0.0f;
        public const float MaxEnergy = 2.0f;
        public const float MinFreqHz = 5.0f;
        public const float MaxFreqHz = 500.0f;
        public const float MinGlideHz = -450.0f;
        public const float MaxGlideHz = 450.0f;
        public const float MinDecayMs = 1.0f;
        public const float MaxDecayMs = 2000.0f;
    }

    /// <summary>
    /// Strict 64-byte LibreHaptics ABI v1.1 Parametric Event Packet (Little-Endian, Pack = 8).
    /// Always serialized via <see cref="LhPacketSerializer"/> without unsafe code or GC allocations.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 64, Pack = 8)]
    public struct LH_EventPacket
    {
        [FieldOffset(0x00)] public ulong target_display_time_ns;
        [FieldOffset(0x08)] public uint sequence_id;
        [FieldOffset(0x0C)] public LH_BusID bus_id;
        [FieldOffset(0x0D)] public LH_PayloadType payload_type;
        [FieldOffset(0x0E)] public LH_ZoneHint zone_hint;
        [FieldOffset(0x0F)] public byte reserved_byte;
        [FieldOffset(0x10)] public LH_Flags flags;
        [FieldOffset(0x12)] public ushort reserved_flags;
        [FieldOffset(0x14)] public float entry_pos_x;
        [FieldOffset(0x18)] public float entry_pos_y;
        [FieldOffset(0x1C)] public float entry_pos_z;
        [FieldOffset(0x20)] public float spread_radius;

        // Union C.1: Parametric (0x24 .. 0x3F)
        [FieldOffset(0x24)] public float energy;
        [FieldOffset(0x28)] public float attack_sharpness;
        [FieldOffset(0x2C)] public float base_freq_hz;
        [FieldOffset(0x30)] public float freq_glide_hz;
        [FieldOffset(0x34)] public float decay_ms;
        [FieldOffset(0x38)] public LH_WaveShape wave_shape;
        [FieldOffset(0x39)] public byte reserved_0;
        [FieldOffset(0x3A)] public byte reserved_1;
        [FieldOffset(0x3B)] public byte reserved_2;
        [FieldOffset(0x3C)] public uint effect_hash;

        /// <summary>
        /// Constructs a sanitized, ABI v1.1 compliant parametric packet with explicit EMS modality flags.
        /// </summary>
        public static LH_EventPacket CreateParametric(
            LH_BusID bus,
            LH_ZoneHint zone,
            LH_Flags flags,
            float x,
            float y,
            float z,
            float spreadRadius,
            float energy,
            float attackSharpness,
            float baseFreqHz,
            float freqGlideHz,
            float decayMs,
            LH_WaveShape waveShape,
            uint effectHash)
        {
            // Enforce ABI v1.1 strict exclusive EMS modality (PreferEms XOR SuppressEms).
            bool prefer = (flags & LH_Flags.PreferEms) != 0;
            bool suppress = (flags & LH_Flags.SuppressEms) != 0;
            if (prefer && suppress)
            {
                // Safety-first: SuppressEms always wins if both bits were ever passed.
                flags &= ~LH_Flags.PreferEms;
            }
            else if (!prefer && !suppress)
            {
                flags |= LH_Flags.SuppressEms;
            }

            // Never emit Penetration flag on C.1 Parametric payloads.
            flags &= ~LH_Flags.Penetration;

            return new LH_EventPacket
            {
                target_display_time_ns = 0UL,
                sequence_id = 0U,
                bus_id = bus,
                payload_type = LH_PayloadType.Parametric,
                zone_hint = zone,
                reserved_byte = 0,
                flags = flags,
                reserved_flags = 0,
                entry_pos_x = Sanitize(x, 0.0f),
                entry_pos_y = Sanitize(y, 0.0f),
                entry_pos_z = Sanitize(z, 1.0f),
                spread_radius = Clamp(Sanitize(spreadRadius, 0.40f), LH_IpcConstants.MinSpreadRadius, LH_IpcConstants.MaxSpreadRadius),
                energy = Clamp(Sanitize(energy, 0.0f), LH_IpcConstants.MinEnergy, LH_IpcConstants.MaxEnergy),
                attack_sharpness = Clamp(Sanitize(attackSharpness, 0.5f), 0.0f, 1.0f),
                base_freq_hz = Clamp(Sanitize(baseFreqHz, 120.0f), LH_IpcConstants.MinFreqHz, LH_IpcConstants.MaxFreqHz),
                freq_glide_hz = Clamp(Sanitize(freqGlideHz, 0.0f), LH_IpcConstants.MinGlideHz, LH_IpcConstants.MaxGlideHz),
                decay_ms = Clamp(Sanitize(decayMs, 60.0f), LH_IpcConstants.MinDecayMs, LH_IpcConstants.MaxDecayMs),
                wave_shape = waveShape,
                reserved_0 = 0,
                reserved_1 = 0,
                reserved_2 = 0,
                effect_hash = effectHash
            };
        }

        private static float Sanitize(float v, float fallback)
        {
            return (float.IsNaN(v) || float.IsInfinity(v)) ? fallback : v;
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
