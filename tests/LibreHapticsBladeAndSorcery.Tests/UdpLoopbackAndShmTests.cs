using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using LibreHaptics.BladeAndSorcery.Protocol;
using LibreHaptics.BladeAndSorcery.Spatial;
using LibreHaptics.BladeAndSorcery.Synthesis;
using Xunit;

namespace LibreHaptics.BladeAndSorcery.Tests
{
    public sealed class UdpLoopbackAndShmTests
    {
        [Fact]
        public void RealUdpLoopback_DeliversExactMultiPacket64ByteDatagrams()
        {
            using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            receiver.ReceiveTimeout = 1000;
            int ephemeralPort = ((IPEndPoint)receiver.LocalEndPoint).Port;

            using var transport = new LhUdpShmTransport(
                udpHost: "127.0.0.1",
                udpPort: ephemeralPort,
                isAndroid: false,
                forceUdpOnly: true);

            Assert.Equal(LhTransportKind.Udp, transport.ActiveTransport);

            var cfg = new LhModConfig();
            var synth = new BasHapticSynthesizer(transport, cfg);

            // Trigger a 3-packet diagnostic batch over real loopback UDP
            Assert.True(synth.EmitTestPulse());

            byte[] rxBuf = new byte[1024];
            EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
            int receivedBytes = receiver.ReceiveFrom(rxBuf, ref remote);

            Assert.Equal(3 * 64, receivedBytes);

            var p0 = LhPacketSerializer.ReadLittleEndian(rxBuf, 0);
            var p1 = LhPacketSerializer.ReadLittleEndian(rxBuf, 64);
            var p2 = LhPacketSerializer.ReadLittleEndian(rxBuf, 128);

            Assert.Equal(1u, p0.sequence_id);
            Assert.Equal(2u, p1.sequence_id);
            Assert.Equal(3u, p2.sequence_id);

            Assert.Equal(EffectTags.TestPulse, p0.effect_hash);
            Assert.Equal(EffectTags.TestPulse, p1.effect_hash);
            Assert.Equal(EffectTags.TestPulse, p2.effect_hash);

            Assert.Equal(LH_ZoneHint.Torso, p0.zone_hint);
            Assert.Equal(LH_ZoneHint.ArmLeft, p1.zone_hint);
            Assert.Equal(LH_ZoneHint.ArmRight, p2.zone_hint);

            // Also verify single-packet 64-byte directional damage over UDP (pure left flank arrow pierce)
            var hit = new TcsHitPoint(-1f, 0.2f, 0f, LH_ZoneHint.Torso, false);
            Assert.True(synth.EmitPlayerDamage(in hit, DamageKind.Pierce, 14f, 100f, false, false, 1000, isArrowOrBolt: true));

            int dmgBytes = receiver.ReceiveFrom(rxBuf, ref remote);
            Assert.Equal(64, dmgBytes);
            var dmgPkt = LhPacketSerializer.ReadLittleEndian(rxBuf, 0);
            Assert.Equal(4u, dmgPkt.sequence_id);
            Assert.Equal(EffectTags.PlayerDamage_Pierce, dmgPkt.effect_hash);
            Assert.Equal(-1f, dmgPkt.entry_pos_x, 4);
            Assert.Equal(0f, dmgPkt.entry_pos_z, 4);
            Assert.True((dmgPkt.flags & LH_Flags.SuppressEms) != 0);
            Assert.Equal(4, transport.PacketsSent);
            Assert.Equal(0, transport.SendErrors);
        }

        [Fact]
        public void SharedMemory128KB_ValidatesMagicAndWritesRingSlotsSafely()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"lh_bas_shm_test_{Guid.NewGuid():N}.bin");
            try
            {
                // Initialize valid 128 KB SHM segment header ('LOOM' magic, ring_capacity = 1020)
                byte[] init = new byte[LH_IpcConstants.TotalShmBytes];
                BitConverter.GetBytes(LH_IpcConstants.ProtocolVersion).CopyTo(init, 0x00);
                BitConverter.GetBytes(LH_IpcConstants.MagicSignature).CopyTo(init, 0x04);
                BitConverter.GetBytes(0u).CopyTo(init, 0x08); // ring_head
                BitConverter.GetBytes(0u).CopyTo(init, 0x0C); // ring_tail
                BitConverter.GetBytes((uint)LH_IpcConstants.DefaultRingCapacity).CopyTo(init, 0x10);
                File.WriteAllBytes(tmpPath, init);

                using (var transport = new LhUdpShmTransport(
                    udpHost: "127.0.0.1",
                    udpPort: 19800,
                    isAndroid: false,
                    forceUdpOnly: false,
                    customShmFilePath: tmpPath))
                {
                    Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);

                    var pkt = LH_EventPacket.CreateParametric(
                        LH_BusID.WeaponRecoil, LH_ZoneHint.ArmRight,
                        LH_Flags.ActiveBraking | LH_Flags.PreferEms,
                        1.40f, 0.35f, 0.25f, 0.26f, 0.90f, 0.85f, 150f, -30f, 80f,
                        LH_WaveShape.Impulse, EffectTags.MeleeHit_Right);

                    Assert.True(transport.Send(in pkt));
                    Assert.Equal(1, transport.PacketsSent);
                }

                // Read back directly from 128 KB SHM file and verify header ring_head & slot 0 at offset 256
                byte[] after = File.ReadAllBytes(tmpPath);
                uint ringHead = BitConverter.ToUInt32(after, 0x08);
                Assert.Equal(1u, ringHead);

                var stored = LhPacketSerializer.ReadLittleEndian(after, LH_IpcConstants.RingOffsetBytes);
                Assert.Equal(1u, stored.sequence_id);
                Assert.Equal(EffectTags.MeleeHit_Right, stored.effect_hash);
                Assert.Equal(LH_ZoneHint.ArmRight, stored.zone_hint);
                Assert.Equal(1.40f, stored.entry_pos_x, 4);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void SharedMemory_RejectsInvalidMagic_AndFallsBackToUdp()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"lh_bas_badshm_{Guid.NewGuid():N}.bin");
            try
            {
                byte[] bad = new byte[LH_IpcConstants.TotalShmBytes];
                BitConverter.GetBytes(0xDEADBEEFu).CopyTo(bad, 0x04);
                BitConverter.GetBytes(1020u).CopyTo(bad, 0x10);
                File.WriteAllBytes(tmpPath, bad);

                using var transport = new LhUdpShmTransport(
                    udpHost: "127.0.0.1",
                    udpPort: 19899,
                    isAndroid: false,
                    forceUdpOnly: false,
                    customShmFilePath: tmpPath);

                Assert.Equal(LhTransportKind.Udp, transport.ActiveTransport);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void ReconfigureUdp_SwitchesActiveTargetPortLive()
        {
            using var rxA = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            rxA.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            rxA.ReceiveTimeout = 1000;
            int portA = ((IPEndPoint)rxA.LocalEndPoint).Port;

            using var rxB = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            rxB.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            rxB.ReceiveTimeout = 1000;
            int portB = ((IPEndPoint)rxB.LocalEndPoint).Port;

            using var transport = new LhUdpShmTransport("127.0.0.1", portA, isAndroid: false, forceUdpOnly: true);
            var pkt = LH_EventPacket.CreateParametric(
                LH_BusID.UiFeedback, LH_ZoneHint.Torso, LH_Flags.SuppressEms,
                0f, 0f, 1f, 0.3f, 0.5f, 0.5f, 100f, 0f, 60f, LH_WaveShape.Sine, EffectTags.Grab_Right);

            Assert.True(transport.Send(in pkt));
            byte[] buf = new byte[128];
            EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
            Assert.Equal(64, rxA.ReceiveFrom(buf, ref ep));

            transport.ReconfigureUdp("127.0.0.1", portB);
            Assert.Equal(portB, transport.UdpPort);
            Assert.True(transport.Send(in pkt));
            Assert.Equal(64, rxB.ReceiveFrom(buf, ref ep));
            Assert.Equal(2u, LhPacketSerializer.ReadLittleEndian(buf, 0).sequence_id);
        }
    }
}
