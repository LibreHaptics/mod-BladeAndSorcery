using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LibreHaptics.BladeAndSorcery.Protocol;
using LibreHaptics.BladeAndSorcery.Synthesis;
using Xunit;

namespace LibreHaptics.BladeAndSorcery.Tests
{
    public sealed class AbiAndFnv1aTests
    {
        [Fact]
        public void EventPacket_StructSize_IsExactly64Bytes()
        {
            Assert.Equal(64, Marshal.SizeOf<LH_EventPacket>());
            Assert.Equal(64, LH_IpcConstants.PacketSizeBytes);
        }

        [Fact]
        public void EventPacket_BinaryLayout_MatchesAbiV11OffsetsExactly()
        {
            var pkt = LH_EventPacket.CreateParametric(
                bus: LH_BusID.CriticalImpact,
                zone: LH_ZoneHint.Head,
                flags: LH_Flags.ActiveBraking | LH_Flags.Headshot | LH_Flags.PreferEms,
                x: -0.30f,
                y: 1.35f,
                z: 0.95f,
                spreadRadius: 0.42f,
                energy: 1.25f,
                attackSharpness: 0.90f,
                baseFreqHz: 180.0f,
                freqGlideHz: -45.5f,
                decayMs: 120.0f,
                waveShape: LH_WaveShape.Impulse,
                effectHash: LhFnv1a.Compute("Flashlight"));

            pkt.target_display_time_ns = 0x1122334455667788UL;
            pkt.sequence_id = 0xAABBCCDDu;

            byte[] buf = new byte[64];
            LhPacketSerializer.WriteLittleEndian(buf, 0, in pkt);

            // 0x00: target_display_time_ns (8 B LE)
            Assert.Equal(0x1122334455667788UL, BitConverter.ToUInt64(buf, 0x00));
            // 0x08: sequence_id (4 B LE)
            Assert.Equal(0xAABBCCDDu, BitConverter.ToUInt32(buf, 0x08));
            // 0x0C..0x0F: bus_id, payload_type, zone_hint, reserved_byte
            Assert.Equal((byte)LH_BusID.CriticalImpact, buf[0x0C]);
            Assert.Equal((byte)LH_PayloadType.Parametric, buf[0x0D]);
            Assert.Equal((byte)LH_ZoneHint.Head, buf[0x0E]);
            Assert.Equal(0, buf[0x0F]);
            // 0x10..0x13: flags, reserved_flags
            ushort expectedFlags = (ushort)(LH_Flags.ActiveBraking | LH_Flags.Headshot | LH_Flags.PreferEms);
            Assert.Equal(expectedFlags, BitConverter.ToUInt16(buf, 0x10));
            Assert.Equal((ushort)0, BitConverter.ToUInt16(buf, 0x12));
            // 0x14..0x20: entry_pos[3], spread_radius
            Assert.Equal(-0.30f, BitConverter.ToSingle(buf, 0x14), 5);
            Assert.Equal(1.35f, BitConverter.ToSingle(buf, 0x18), 5);
            Assert.Equal(0.95f, BitConverter.ToSingle(buf, 0x1C), 5);
            Assert.Equal(0.42f, BitConverter.ToSingle(buf, 0x20), 5);
            // 0x24..0x38: parametric union C.1
            Assert.Equal(1.25f, BitConverter.ToSingle(buf, 0x24), 5);
            Assert.Equal(0.90f, BitConverter.ToSingle(buf, 0x28), 5);
            Assert.Equal(180.0f, BitConverter.ToSingle(buf, 0x2C), 5);
            Assert.Equal(-45.5f, BitConverter.ToSingle(buf, 0x30), 5);
            Assert.Equal(120.0f, BitConverter.ToSingle(buf, 0x34), 5);
            Assert.Equal((byte)LH_WaveShape.Impulse, buf[0x38]);
            Assert.Equal(0, buf[0x39]);
            Assert.Equal(0, buf[0x3A]);
            Assert.Equal(0, buf[0x3B]);
            // 0x3C: effect_hash (4 B LE)
            Assert.Equal(0xE7060113u, BitConverter.ToUInt32(buf, 0x3C));

            // Round-trip deserialize
            LH_EventPacket decoded = LhPacketSerializer.ReadLittleEndian(buf, 0);
            Assert.Equal(pkt.target_display_time_ns, decoded.target_display_time_ns);
            Assert.Equal(pkt.sequence_id, decoded.sequence_id);
            Assert.Equal(pkt.bus_id, decoded.bus_id);
            Assert.Equal(pkt.payload_type, decoded.payload_type);
            Assert.Equal(pkt.zone_hint, decoded.zone_hint);
            Assert.Equal(pkt.flags, decoded.flags);
            Assert.Equal(pkt.entry_pos_x, decoded.entry_pos_x, 5);
            Assert.Equal(pkt.entry_pos_y, decoded.entry_pos_y, 5);
            Assert.Equal(pkt.entry_pos_z, decoded.entry_pos_z, 5);
            Assert.Equal(pkt.spread_radius, decoded.spread_radius, 5);
            Assert.Equal(pkt.energy, decoded.energy, 5);
            Assert.Equal(pkt.attack_sharpness, decoded.attack_sharpness, 5);
            Assert.Equal(pkt.base_freq_hz, decoded.base_freq_hz, 5);
            Assert.Equal(pkt.freq_glide_hz, decoded.freq_glide_hz, 5);
            Assert.Equal(pkt.decay_ms, decoded.decay_ms, 5);
            Assert.Equal(pkt.wave_shape, decoded.wave_shape);
            Assert.Equal(pkt.effect_hash, decoded.effect_hash);
        }

        [Fact]
        public void FlagsBitValues_MatchAbiV11Spec()
        {
            Assert.Equal(0x0001, (ushort)LH_Flags.ActiveBraking);
            Assert.Equal(0x0002, (ushort)LH_Flags.BypassLimiter);
            Assert.Equal(0x0004, (ushort)LH_Flags.Penetration);
            Assert.Equal(0x0008, (ushort)LH_Flags.Headshot);
            Assert.Equal(0x0010, (ushort)LH_Flags.PreferEms);
            Assert.Equal(0x0020, (ushort)LH_Flags.SuppressEms);
        }

        [Fact]
        public void CreateParametric_SanitizesNaN_ClampsRanges_AndEnforcesExclusiveEms()
        {
            // Both EMS flags set -> SuppressEms wins; Penetration stripped on Parametric
            var p1 = LH_EventPacket.CreateParametric(
                LH_BusID.CriticalImpact, LH_ZoneHint.Torso,
                LH_Flags.PreferEms | LH_Flags.SuppressEms | LH_Flags.Penetration,
                float.NaN, float.PositiveInfinity, float.NegativeInfinity,
                spreadRadius: 99.0f, energy: 9.0f, attackSharpness: -2.0f,
                baseFreqHz: 9999.0f, freqGlideHz: -999.0f, decayMs: 0.1f,
                LH_WaveShape.Sine, 12345u);

            Assert.Equal(LH_Flags.SuppressEms, p1.flags);
            Assert.False((p1.flags & LH_Flags.PreferEms) != 0);
            Assert.False((p1.flags & LH_Flags.Penetration) != 0);
            Assert.Equal(0.0f, p1.entry_pos_x);
            Assert.Equal(0.0f, p1.entry_pos_y);
            Assert.Equal(1.0f, p1.entry_pos_z);
            Assert.Equal(2.50f, p1.spread_radius);
            Assert.Equal(2.0f, p1.energy);
            Assert.Equal(0.0f, p1.attack_sharpness);
            Assert.Equal(500.0f, p1.base_freq_hz);
            Assert.Equal(-450.0f, p1.freq_glide_hz);
            Assert.Equal(1.0f, p1.decay_ms);

            // Neither EMS flag set -> defaults safely to SuppressEms
            var p2 = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback, LH_ZoneHint.Torso, LH_Flags.None,
                0f, 0f, 1f, 0.001f, -1f, 2f, 1f, 999f, 99999f, LH_WaveShape.Triangle, 0u);
            Assert.Equal(LH_Flags.SuppressEms, p2.flags);
            Assert.Equal(0.01f, p2.spread_radius);
            Assert.Equal(0.0f, p2.energy);
            Assert.Equal(1.0f, p2.attack_sharpness);
            Assert.Equal(5.0f, p2.base_freq_hz);
            Assert.Equal(450.0f, p2.freq_glide_hz);
            Assert.Equal(2000.0f, p2.decay_ms);
        }

        [Fact]
        public void Fnv1a_MatchesCanonicalAbiV11ParityVectors()
        {
            Assert.Equal(0xE7060113u, LhFnv1a.Compute("Flashlight"));
            Assert.Equal(0xE7060113u, LhFnv1a.Compute("flashlight"));
            Assert.Equal(0xE7060113u, LhFnv1a.Compute("FLASHLIGHT"));

            Assert.Equal(0x850757E7u, LhFnv1a.Compute("Shotgun2x"));
            Assert.Equal(0x850757E7u, LhFnv1a.Compute("shotgun2x"));
            Assert.Equal(0x850757E7u, LhFnv1a.Compute("SHOTGUN2X"));

            Assert.Equal(0u, LhFnv1a.Compute(null));
            Assert.Equal(0u, LhFnv1a.Compute(""));
        }

        [Fact]
        public void EffectTags_AllCanonicalHashesAreNonZeroAndCollisionFree()
        {
            var seen = new Dictionary<uint, string>();
            foreach (string name in EffectTags.AllNames)
            {
                uint h = LhFnv1a.Compute(name);
                Assert.NotEqual(0u, h);
                Assert.False(seen.TryGetValue(h, out string existing),
                    $"FNV-1a collision between '{name}' and '{existing}' (0x{h:X8})");
                seen[h] = name;
            }
            Assert.True(seen.Count >= 55);
        }
    }
}
