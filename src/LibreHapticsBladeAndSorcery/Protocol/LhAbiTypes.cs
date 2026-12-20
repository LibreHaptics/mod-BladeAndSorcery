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
        Legacy = 2,
        Control = 3
    }

    /// <summary>
    /// Control frame operations (payload_type = Control, ABI v1.1+ Wave 6).
    /// </summary>
    public enum LH_ControlOp : byte
    {
        None = 0,
        SetActiveGame = 1,
        StopByHash = 2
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
    /// Event bitmask flags (ABI v1.1+ Wave 6, offset 0x10).
    /// Every parametric packet MUST explicitly set either PreferEms or SuppressEms (never both, never neither).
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
        SuppressEms = 1 << 5,   // 0x0020 (ABI v1.1)
        ReplaceByHash = 1 << 6, // 0x0040 (Wave 6)
        StopByHash = 1 << 7,    // 0x0080 (Wave 6)
        Sustained = 1 << 8,     // 0x0100 (Wave 6)
        SuppressVibro = 1 << 9  // 0x0200 (Wave 6)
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
        public const string ProtonShmPath = @"Z:\dev\shm\librehaptics_loom_v1";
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
        public const int MaxGameIdBytes = 24;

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

        // Union C.2: Ballistic Trajectory / Penetration (0x24 .. 0x37; 0x38..0x3F strictly zeroed)
        [FieldOffset(0x24)] public float exit_dir_x;
        [FieldOffset(0x28)] public float exit_dir_y;
        [FieldOffset(0x2C)] public float exit_dir_z;
        [FieldOffset(0x30)] public float penetration_depth;
        [FieldOffset(0x34)] public float exit_energy;

        // Union C.4: Control (payload_type = Control; 0x24..0x3F)
        [FieldOffset(0x24)] public LH_ControlOp control_op;
        [FieldOffset(0x24)] public uint control_raw_24;
        [FieldOffset(0x28)] public ulong control_raw_28;
        [FieldOffset(0x30)] public ulong control_raw_30;
        [FieldOffset(0x38)] public uint control_raw_38;
        [FieldOffset(0x3C)] public uint control_stop_hash;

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

        /// <summary>
        /// Constructs a strict ABI v1.1 C.2 ballistic Penetration trajectory packet.
        /// Normalizes <paramref name="exitDirX"/>/<paramref name="exitDirY"/>/<paramref name="exitDirZ"/>,
        /// clamps <paramref name="penetrationDepth"/> to [0.05..1.0] and <paramref name="exitEnergy"/> to [0.10..2.0],
        /// and strictly zeroes bytes 0x38..0x3F.
        /// </summary>
        public static LH_EventPacket CreatePenetration(
            float entryX,
            float entryY,
            float entryZ,
            float exitDirX,
            float exitDirY,
            float exitDirZ,
            float penetrationDepth,
            float exitEnergy,
            float spreadRadius = 0.36f,
            LH_BusID bus = LH_BusID.CriticalImpact,
            LH_ZoneHint zone = LH_ZoneHint.Torso,
            LH_Flags flags = LH_Flags.ActiveBraking | LH_Flags.SuppressEms)
        {
            bool prefer = (flags & LH_Flags.PreferEms) != 0;
            bool suppress = (flags & LH_Flags.SuppressEms) != 0;
            if (prefer && suppress)
            {
                flags &= ~LH_Flags.PreferEms;
            }
            else if (!prefer && !suppress)
            {
                flags |= LH_Flags.SuppressEms;
            }
            flags |= LH_Flags.Penetration;

            float sx = Sanitize(entryX, 0.0f);
            float sy = Sanitize(entryY, 0.0f);
            float sz = Sanitize(entryZ, 1.0f);

            float dx = Sanitize(exitDirX, 0.0f);
            float dy = Sanitize(exitDirY, 0.0f);
            float dz = Sanitize(exitDirZ, 0.0f);
            float lenSq = dx * dx + dy * dy + dz * dz;
            if (lenSq > 1e-8f)
            {
                float invLen = 1.0f / (float)Math.Sqrt(lenSq);
                dx *= invLen;
                dy *= invLen;
                dz *= invLen;
            }
            else
            {
                dx = 0.0f;
                dy = 0.0f;
                dz = sz >= 0.0f ? -1.0f : 1.0f;
            }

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
                entry_pos_x = sx,
                entry_pos_y = sy,
                entry_pos_z = sz,
                spread_radius = Clamp(Sanitize(spreadRadius, 0.36f), 0.05f, LH_IpcConstants.MaxSpreadRadius),
                exit_dir_x = dx,
                exit_dir_y = dy,
                exit_dir_z = dz,
                penetration_depth = Clamp(Sanitize(penetrationDepth, 0.85f), 0.05f, 1.0f),
                exit_energy = Clamp(Sanitize(exitEnergy, 0.70f), 0.10f, 2.0f),
                wave_shape = 0,
                reserved_0 = 0,
                reserved_1 = 0,
                reserved_2 = 0,
                effect_hash = 0u
            };
        }

        /// <summary>
        /// Constructs a Wave 6 Control packet announcing the active game ID (bytes 0x28..0x3F UTF-8).
        /// </summary>
        public static LH_EventPacket CreateSetActiveGame(string gameId)
        {
            var pkt = new LH_EventPacket
            {
                payload_type = LH_PayloadType.Control,
                control_op = LH_ControlOp.SetActiveGame
            };

            if (!string.IsNullOrEmpty(gameId))
            {
                byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(gameId);
                int len = Math.Min(utf8.Length, LH_IpcConstants.MaxGameIdBytes);
                ulong q0 = 0UL;
                ulong q1 = 0UL;
                uint d2 = 0U;
                uint d3 = 0U;
                for (int i = 0; i < len; i++)
                {
                    if (i < 8) q0 |= (ulong)utf8[i] << (i * 8);
                    else if (i < 16) q1 |= (ulong)utf8[i] << ((i - 8) * 8);
                    else if (i < 20) d2 |= (uint)utf8[i] << ((i - 16) * 8);
                    else d3 |= (uint)utf8[i] << ((i - 20) * 8);
                }
                pkt.control_raw_28 = q0;
                pkt.control_raw_30 = q1;
                pkt.control_raw_38 = d2;
                pkt.control_stop_hash = d3;
            }
            return pkt;
        }

        /// <summary>
        /// Constructs a Wave 6 Control packet stopping active sustained voices by effect hash.
        /// </summary>
        public static LH_EventPacket CreateStopByHash(uint effectHash)
        {
            return new LH_EventPacket
            {
                payload_type = LH_PayloadType.Control,
                control_op = LH_ControlOp.StopByHash,
                control_stop_hash = effectHash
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
