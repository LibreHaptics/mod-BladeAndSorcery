using System;
using System.Runtime.InteropServices;

namespace LibreHaptics.BladeAndSorcery.Protocol
{
    /// <summary>
    /// Zero-allocation, completely safe (no unsafe keyword) 64-byte Little-Endian serializer
    /// for <see cref="LH_EventPacket"/> using an explicit <see cref="FloatBits"/> union.
    /// </summary>
    public static class LhPacketSerializer
    {
        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float FloatValue;
            [FieldOffset(0)] public uint UintValue;
        }

        public static void WriteLittleEndian(byte[] buffer, int offset, in LH_EventPacket packet)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || offset + LH_IpcConstants.PacketSizeBytes > buffer.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset), "Buffer must have at least 64 bytes remaining.");
            }

            WriteUInt64LE(buffer, offset + 0x00, packet.target_display_time_ns);
            WriteUInt32LE(buffer, offset + 0x08, packet.sequence_id);
            buffer[offset + 0x0C] = (byte)packet.bus_id;
            buffer[offset + 0x0D] = (byte)packet.payload_type;
            buffer[offset + 0x0E] = (byte)packet.zone_hint;
            buffer[offset + 0x0F] = 0; // reserved_byte
            WriteUInt16LE(buffer, offset + 0x10, (ushort)packet.flags);
            WriteUInt16LE(buffer, offset + 0x12, 0); // reserved_flags
            WriteSingleLE(buffer, offset + 0x14, packet.entry_pos_x);
            WriteSingleLE(buffer, offset + 0x18, packet.entry_pos_y);
            WriteSingleLE(buffer, offset + 0x1C, packet.entry_pos_z);
            WriteSingleLE(buffer, offset + 0x20, packet.spread_radius);
            WriteSingleLE(buffer, offset + 0x24, packet.energy);
            WriteSingleLE(buffer, offset + 0x28, packet.attack_sharpness);
            WriteSingleLE(buffer, offset + 0x2C, packet.base_freq_hz);
            WriteSingleLE(buffer, offset + 0x30, packet.freq_glide_hz);
            WriteSingleLE(buffer, offset + 0x34, packet.decay_ms);
            buffer[offset + 0x38] = (byte)packet.wave_shape;
            buffer[offset + 0x39] = 0;
            buffer[offset + 0x3A] = 0;
            buffer[offset + 0x3B] = 0;
            WriteUInt32LE(buffer, offset + 0x3C, packet.effect_hash);
        }

        public static LH_EventPacket ReadLittleEndian(byte[] buffer, int offset)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || offset + LH_IpcConstants.PacketSizeBytes > buffer.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset), "Buffer must have at least 64 bytes remaining.");
            }

            return new LH_EventPacket
            {
                target_display_time_ns = ReadUInt64LE(buffer, offset + 0x00),
                sequence_id = ReadUInt32LE(buffer, offset + 0x08),
                bus_id = (LH_BusID)buffer[offset + 0x0C],
                payload_type = (LH_PayloadType)buffer[offset + 0x0D],
                zone_hint = (LH_ZoneHint)buffer[offset + 0x0E],
                reserved_byte = buffer[offset + 0x0F],
                flags = (LH_Flags)ReadUInt16LE(buffer, offset + 0x10),
                reserved_flags = ReadUInt16LE(buffer, offset + 0x12),
                entry_pos_x = ReadSingleLE(buffer, offset + 0x14),
                entry_pos_y = ReadSingleLE(buffer, offset + 0x18),
                entry_pos_z = ReadSingleLE(buffer, offset + 0x1C),
                spread_radius = ReadSingleLE(buffer, offset + 0x20),
                energy = ReadSingleLE(buffer, offset + 0x24),
                attack_sharpness = ReadSingleLE(buffer, offset + 0x28),
                base_freq_hz = ReadSingleLE(buffer, offset + 0x2C),
                freq_glide_hz = ReadSingleLE(buffer, offset + 0x30),
                decay_ms = ReadSingleLE(buffer, offset + 0x34),
                wave_shape = (LH_WaveShape)buffer[offset + 0x38],
                reserved_0 = buffer[offset + 0x39],
                reserved_1 = buffer[offset + 0x3A],
                reserved_2 = buffer[offset + 0x3B],
                effect_hash = ReadUInt32LE(buffer, offset + 0x3C)
            };
        }

        private static void WriteUInt16LE(byte[] buf, int o, ushort v)
        {
            buf[o] = (byte)v;
            buf[o + 1] = (byte)(v >> 8);
        }

        private static void WriteUInt32LE(byte[] buf, int o, uint v)
        {
            buf[o] = (byte)v;
            buf[o + 1] = (byte)(v >> 8);
            buf[o + 2] = (byte)(v >> 16);
            buf[o + 3] = (byte)(v >> 24);
        }

        private static void WriteUInt64LE(byte[] buf, int o, ulong v)
        {
            buf[o] = (byte)v;
            buf[o + 1] = (byte)(v >> 8);
            buf[o + 2] = (byte)(v >> 16);
            buf[o + 3] = (byte)(v >> 24);
            buf[o + 4] = (byte)(v >> 32);
            buf[o + 5] = (byte)(v >> 40);
            buf[o + 6] = (byte)(v >> 48);
            buf[o + 7] = (byte)(v >> 56);
        }

        private static void WriteSingleLE(byte[] buf, int o, float v)
        {
            FloatBits bits = default;
            bits.FloatValue = v;
            WriteUInt32LE(buf, o, bits.UintValue);
        }

        private static ushort ReadUInt16LE(byte[] buf, int o)
        {
            return (ushort)(buf[o] | (buf[o + 1] << 8));
        }

        private static uint ReadUInt32LE(byte[] buf, int o)
        {
            return (uint)(buf[o]
                | (buf[o + 1] << 8)
                | (buf[o + 2] << 16)
                | (buf[o + 3] << 24));
        }

        private static ulong ReadUInt64LE(byte[] buf, int o)
        {
            uint lo = ReadUInt32LE(buf, o);
            uint hi = ReadUInt32LE(buf, o + 4);
            return lo | ((ulong)hi << 32);
        }

        private static float ReadSingleLE(byte[] buf, int o)
        {
            FloatBits bits = default;
            bits.UintValue = ReadUInt32LE(buf, o);
            return bits.FloatValue;
        }
    }
}
