using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LibreHaptics.BladeAndSorcery.Protocol;
using LibreHaptics.BladeAndSorcery.Spatial;
using LibreHaptics.BladeAndSorcery.Synthesis;
using Xunit;

namespace LibreHaptics.BladeAndSorcery.Tests
{
    public sealed class Wave6AndModernizationTests
    {
        [Fact]
        public void ControlAndPenetrationPackets_RoundTripWithStrictAbiV11ByteLayouts()
        {
            byte[] buf = new byte[LH_IpcConstants.PacketSizeBytes];

            // 1. Control.SetActiveGame
            var setGame = LH_EventPacket.CreateSetActiveGame(EffectTags.GameId);
            LhPacketSerializer.WriteLittleEndian(buf, 0, in setGame);
            Assert.Equal((byte)LH_PayloadType.Control, buf[0x0D]);
            Assert.Equal((byte)LH_ControlOp.SetActiveGame, buf[0x24]);
            LH_EventPacket decodedGame = LhPacketSerializer.ReadLittleEndian(buf, 0);
            Assert.Equal(EffectTags.GameId, LhPacketSerializer.ReadControlGameId(in decodedGame));

            // 2. Control.StopByHash
            uint stopHash = EffectTags.BowDraw;
            var stopPkt = LH_EventPacket.CreateStopByHash(stopHash);
            LhPacketSerializer.WriteLittleEndian(buf, 0, in stopPkt);
            Assert.Equal((byte)LH_PayloadType.Control, buf[0x0D]);
            Assert.Equal((byte)LH_ControlOp.StopByHash, buf[0x24]);
            Assert.Equal(stopHash, BitConverter.ToUInt32(buf, 0x3C));

            // 3. C.2 Trajectory Penetration -> 0x38..0x3F MUST be strictly zeroed
            var pen = LH_EventPacket.CreatePenetration(
                0.2f, 0.3f, 0.98f,
                -0.2f, 0.0f, -0.98f,
                penetrationDepth: 0.85f,
                exitEnergy: 0.90f,
                spreadRadius: 0.36f,
                bus: LH_BusID.CriticalImpact,
                zone: LH_ZoneHint.Torso,
                flags: LH_Flags.ActiveBraking | LH_Flags.SuppressEms);
            LhPacketSerializer.WriteLittleEndian(buf, 0, in pen);
            Assert.Equal((byte)LH_PayloadType.Parametric, buf[0x0D]);
            Assert.True((BitConverter.ToUInt16(buf, 0x10) & (ushort)LH_Flags.Penetration) != 0);
            for (int i = 0x38; i <= 0x3F; i++)
            {
                Assert.Equal(0, buf[i]);
            }
            LH_EventPacket roundTripPen = LhPacketSerializer.ReadLittleEndian(buf, 0);
            Assert.True(roundTripPen.exit_dir_z < -0.5f);
            Assert.Equal(0.85f, roundTripPen.penetration_depth, 4);
            Assert.Equal(0.90f, roundTripPen.exit_energy, 4);
        }

        [Fact]
        public void TcsProjector_ProjectDirection_MapsUnitDirectionWithoutMeterDivisorDistortion()
        {
            // A pure unit Y direction (+1.0 upward) scaled by 0.70 should stay within TorsoMaxY (0.85) cleanly,
            // unlike ProjectHit (pos.Y / 0.32f) which saturates small components as meters.
            TcsHitPoint gentleUp = TcsProjector.ProjectDirection(new Vec3(0f, 0.30f, 0.95f), Vec3.Forward, verticalScale: 0.70f);
            Assert.Equal(LH_ZoneHint.Torso, gentleUp.ZoneHint);
            Assert.InRange(gentleUp.Y, 0.18f, 0.25f);
            Assert.True(gentleUp.Z > 0.90f);

            TcsHitPoint fullUp = TcsProjector.ProjectDirection(new Vec3(0f, 1.0f, 0f), Vec3.Forward, verticalScale: 0.70f);
            Assert.InRange(fullUp.Y, 0.68f, 0.72f);
        }

        [Fact]
        public void Synthesizer_ScalesDamageProportionally_DifferentiatesWeapons_AndMaintainsWave6Sustained()
        {
            var tx = new RecordingTransport();
            var synth = new BasHapticSynthesizer(tx, new LhModConfig());
            var frontHit = new TcsHitPoint(0f, 0.2f, 1f, LH_ZoneHint.Torso, false);

            // Proportional damage: 4 HP graze -> [0.38..0.60], NO BypassLimiter; 35 HP heavy -> BypassLimiter + higher energy
            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Blunt, 4f, 100f, false, false, 1000));
            float lightEnergy = tx.LastBatch[0].energy;
            Assert.InRange(lightEnergy, 0.36f, 0.65f);
            Assert.False((tx.LastBatch[0].flags & LH_Flags.BypassLimiter) != 0);

            Assert.True(synth.EmitPlayerDamage(in frontHit, DamageKind.Blunt, 35f, 100f, false, false, 1200));
            float heavyEnergy = tx.LastBatch[0].energy;
            Assert.True((tx.LastBatch[0].flags & LH_Flags.BypassLimiter) != 0);
            Assert.True(heavyEnergy > lightEnergy + 0.30f);

            // Weapon classes: Light < Medium < Heavy in spread_radius and decay_ms, Noise for blunt vs Impulse for edged
            Assert.True(synth.EmitMeleeHit(HandMask.Right, 4.5f, false, 2000, false, MeleeWeaponClass.Light, isBlunt: false));
            var lightHit = tx.LastBatch[0];
            Assert.True(synth.EmitMeleeHit(HandMask.Left, 4.5f, false, 2000, false, MeleeWeaponClass.Medium, isBlunt: false));
            var medHit = tx.LastBatch[0];
            Assert.True(synth.EmitMeleeHit(HandMask.Right, 4.5f, false, 2300, false, MeleeWeaponClass.Heavy, isBlunt: true));
            var heavyBlunt = tx.LastBatch[0];

            Assert.True(lightHit.spread_radius < medHit.spread_radius && medHit.spread_radius < heavyBlunt.spread_radius);
            Assert.True(lightHit.decay_ms < medHit.decay_ms && medHit.decay_ms < heavyBlunt.decay_ms);
            Assert.Equal(LH_WaveShape.Impulse, medHit.wave_shape);
            Assert.Equal(LH_WaveShape.Noise, heavyBlunt.wave_shape);

            // Two-handed shield block uses dedicated ShieldBlock_TwoHand hash
            Assert.True(synth.EmitParryOrShieldBlock(HandMask.Both, isShield: true, 6.0f, 3000));
            Assert.Equal(EffectTags.ShieldBlock_TwoHand, tx.LastBatch[^1].effect_hash);
            Assert.True(tx.LastBatch[^1].decay_ms >= 85f);

            // Lifted decays & ActiveBraking on UI / Unstick / Heartbeat
            Assert.True(synth.EmitWeaponUnstick(HandMask.Left, 3500));
            Assert.True(tx.LastBatch[0].decay_ms >= 65f);
            Assert.True((tx.LastBatch[0].flags & LH_Flags.ActiveBraking) != 0);

            Assert.True(synth.EmitHolster(HolsterSlotKind.BackLeft, true, 4000));
            Assert.True((tx.LastBatch[0].flags & LH_Flags.ActiveBraking) != 0);

            Assert.True(synth.EmitGrab(false, 4200));
            Assert.True((tx.LastBatch[0].flags & LH_Flags.ActiveBraking) != 0);

            Assert.True(synth.TickHeartbeat(15f, 100f, false, 5000));
            Assert.True(tx.LastBatch[0].decay_ms >= 85f);

            // Wave 6 sustained tracking & StopByHash expiry (ReplaceByHash without Sustained watchdog on 150ms loop)
            Assert.True(synth.TickWeaponImbue(true, SpellElement.Fire, 0.8f, 6000));
            Assert.True((tx.LastBatch[0].flags & LH_Flags.ReplaceByHash) != 0);
            Assert.False((tx.LastBatch[0].flags & LH_Flags.Sustained) != 0);
            int stoppedExpired = synth.TickSustainedExpiry(6500);
            Assert.Equal(1, stoppedExpired);
            Assert.Contains(EffectTags.WeaponImbue_Left, tx.StoppedHashes);

            // Explicit StopAllSustained on active bow draw
            Assert.True(synth.TickBowDraw(0.8f, 7000));
            int stoppedAll = synth.StopAllSustained();
            Assert.True(stoppedAll >= 1);
            Assert.Contains(EffectTags.BowDraw, tx.StoppedHashes);
        }

        [Fact]
        public void UdpTransport_SendsSetActiveGameControlPacketOverLoopback()
        {
            using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            receiver.Client.ReceiveTimeout = 1000;
            int port = ((IPEndPoint)receiver.Client.LocalEndPoint).Port;

            using var tx = new LhUdpShmTransport("127.0.0.1", port, forceUdpOnly: true);
            Assert.True(tx.SendSetActiveGame(EffectTags.GameId));

            var remote = new IPEndPoint(IPAddress.Any, 0);
            byte[] rx = receiver.Receive(ref remote);
            Assert.Equal(LH_IpcConstants.PacketSizeBytes, rx.Length);
            Assert.Equal((byte)LH_PayloadType.Control, rx[0x0D]);
            Assert.Equal((byte)LH_ControlOp.SetActiveGame, rx[0x24]);
            LH_EventPacket decoded = LhPacketSerializer.ReadLittleEndian(rx, 0);
            Assert.Equal(EffectTags.GameId, LhPacketSerializer.ReadControlGameId(in decoded));
        }
    }
}
