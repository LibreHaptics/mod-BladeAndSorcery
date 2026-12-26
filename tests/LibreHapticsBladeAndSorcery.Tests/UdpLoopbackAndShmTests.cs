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

        [Fact]
        public void ReconfigureUdp_DetachesShmWhenCustomPortSelected_AndWarnsOnInvalidIp()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"lh_bas_reconf_shm_{Guid.NewGuid():N}.bin");
            using var rx = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            rx.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            rx.ReceiveTimeout = 1000;
            int customPort = ((IPEndPoint)rx.LocalEndPoint).Port;
            var warnings = new System.Collections.Generic.List<string>();

            try
            {
                File.WriteAllBytes(tmpPath, CreateValidShmBuffer());
                using var transport = new LhUdpShmTransport(
                    "127.0.0.1",
                    LH_IpcConstants.DefaultUdpPort,
                    isAndroid: false,
                    forceUdpOnly: false,
                    customShmFilePath: tmpPath,
                    logWarning: msg => warnings.Add(msg));

                Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);

                transport.ReconfigureUdp("127.0.0.1", customPort);
                Assert.Equal(LhTransportKind.Udp, transport.ActiveTransport);

                var pkt = LH_EventPacket.CreateParametric(
                    LH_BusID.UiFeedback, LH_ZoneHint.Torso, LH_Flags.SuppressEms,
                    0f, 0f, 1f, 0.3f, 0.5f, 0.5f, 100f, 0f, 60f, LH_WaveShape.Sine, EffectTags.Grab_Right);
                Assert.True(transport.Send(in pkt));

                byte[] buf = new byte[128];
                EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                Assert.Equal(64, rx.ReceiveFrom(buf, ref ep));

                transport.ReconfigureUdp("not-an-ip-address", customPort);
                Assert.Contains(warnings, w => w.Contains("not-an-ip-address"));
            }
            finally
            {
                try { File.Delete(tmpPath); } catch { }
            }
        }

        [Fact]
        public void SendBatch_DoesNotCorruptPacket0_OnShmFallbackOrShmReconnect()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"lh_bas_reentrant_{Guid.NewGuid():N}.bin");
            using var rx = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            rx.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            rx.ReceiveTimeout = 1000;
            int port = ((IPEndPoint)rx.LocalEndPoint).Port;

            try
            {
                // Phase 1: Start in SHM mode, invalidate magic, then SendBatch -> must emit SetActiveGame + intact 2-packet batch on UDP
                byte[] shmInit = new byte[LH_IpcConstants.TotalShmBytes];
                BitConverter.GetBytes(LH_IpcConstants.ProtocolVersion).CopyTo(shmInit, 0x00);
                BitConverter.GetBytes(LH_IpcConstants.MagicSignature).CopyTo(shmInit, 0x04);
                BitConverter.GetBytes((uint)LH_IpcConstants.DefaultRingCapacity).CopyTo(shmInit, 0x10);
                File.WriteAllBytes(tmpPath, shmInit);

                using (var transport = new LhUdpShmTransport(
                    udpHost: "127.0.0.1",
                    udpPort: port,
                    isAndroid: false,
                    forceUdpOnly: false,
                    customShmFilePath: tmpPath))
                {
                    Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);
                    Assert.True(transport.SendSetActiveGame(EffectTags.GameId));

                    // Invalidate SHM magic so next SendBatch triggers SHM -> UDP fallback + re-announce inside SendBatch
                    using (var fs = new FileStream(tmpPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                    {
                        fs.Seek(0x04, SeekOrigin.Begin);
                        fs.Write(new byte[4], 0, 4);
                        fs.Flush(flushToDisk: false);
                    }

                    var batch = new[]
                    {
                        LH_EventPacket.CreateParametric(
                            LH_BusID.CriticalImpact, LH_ZoneHint.Torso, LH_Flags.SuppressEms,
                            0f, 0.4f, 0.9f, 0.5f, 0.77f, 0.8f, 140f, -20f, 95f, LH_WaveShape.Impulse, EffectTags.PlayerDamage_Slash),
                        LH_EventPacket.CreateParametric(
                            LH_BusID.WeaponRecoil, LH_ZoneHint.ArmRight, LH_Flags.PreferEms,
                            1.4f, 0.35f, 0.25f, 0.25f, 0.55f, 0.9f, 180f, -30f, 75f, LH_WaveShape.Triangle, EffectTags.MeleeHit_Right)
                    };

                    Assert.True(transport.SendBatch(batch, 2));
                    Assert.Equal(LhTransportKind.Udp, transport.ActiveTransport);

                    byte[] rxBuf = new byte[512];
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);

                    int len1 = rx.ReceiveFrom(rxBuf, ref ep);
                    Assert.Equal(64, len1);
                    Assert.Equal((byte)LH_PayloadType.Control, rxBuf[0x0D]);
                    Assert.Equal((byte)LH_ControlOp.SetActiveGame, rxBuf[0x24]);

                    int len2 = rx.ReceiveFrom(rxBuf, ref ep);
                    Assert.Equal(128, len2);
                    var p0 = LhPacketSerializer.ReadLittleEndian(rxBuf, 0);
                    var p1 = LhPacketSerializer.ReadLittleEndian(rxBuf, 64);
                    Assert.Equal(LH_PayloadType.Parametric, p0.payload_type);
                    Assert.Equal(EffectTags.PlayerDamage_Slash, p0.effect_hash);
                    Assert.Equal(0.77f, p0.energy, 3);
                    Assert.Equal(EffectTags.MeleeHit_Right, p1.effect_hash);
                    Assert.Equal(0.55f, p1.energy, 3);
                }

                // Phase 2: Start in UDP mode, restore valid SHM after retry interval, then call Send(in pkt) -> _singlePacketSlot[0] must not be corrupted
                File.Delete(tmpPath);
                using (var transport = new LhUdpShmTransport(
                    udpHost: "127.0.0.1",
                    udpPort: port,
                    isAndroid: false,
                    forceUdpOnly: false,
                    customShmFilePath: tmpPath))
                {
                    Assert.Equal(LhTransportKind.Udp, transport.ActiveTransport);
                    Assert.True(transport.SendSetActiveGame(EffectTags.GameId));

                    System.Threading.Thread.Sleep(3050);
                    File.WriteAllBytes(tmpPath, shmInit);

                    var pkt = LH_EventPacket.CreateParametric(
                        LH_BusID.WeaponRecoil, LH_ZoneHint.ArmLeft, LH_Flags.PreferEms,
                        -1.4f, 0.35f, 0.25f, 0.25f, 0.88f, 0.9f, 160f, -25f, 80f, LH_WaveShape.Impulse, EffectTags.MeleeHit_Left);
                    Assert.True(transport.Send(in pkt));
                    Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);
                }

                byte[] afterShm = File.ReadAllBytes(tmpPath);
                uint ringHead = BitConverter.ToUInt32(afterShm, 0x08);
                Assert.Equal(2u, ringHead);
                var slot0 = LhPacketSerializer.ReadLittleEndian(afterShm, LH_IpcConstants.RingOffsetBytes);
                var slot1 = LhPacketSerializer.ReadLittleEndian(afterShm, LH_IpcConstants.RingOffsetBytes + 64);
                Assert.Equal(LH_PayloadType.Control, slot0.payload_type);
                Assert.Equal(LH_PayloadType.Parametric, slot1.payload_type);
                Assert.Equal(EffectTags.MeleeHit_Left, slot1.effect_hash);
                Assert.Equal(0.88f, slot1.energy, 3);
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void SharedMemory_EnvPathOverride_AttachesAndWrites()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"lh_bas_envshm_{Guid.NewGuid():N}.bin");
            string prevEnv = Environment.GetEnvironmentVariable("LH_SHM_PATH");
            try
            {
                byte[] init = CreateValidShmBuffer();
                File.WriteAllBytes(tmpPath, init);
                Environment.SetEnvironmentVariable("LH_SHM_PATH", tmpPath);

                using var transport = new LhUdpShmTransport(
                    udpHost: "127.0.0.1",
                    udpPort: 19898,
                    isAndroid: false,
                    forceUdpOnly: false,
                    customShmFilePath: null);

                Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);
                Assert.Contains(tmpPath, transport.ActiveTransportDescription);

                var pkt = LH_EventPacket.CreateParametric(
                    LH_BusID.CriticalImpact, LH_ZoneHint.Torso, LH_Flags.SuppressEms,
                    0f, 0.1f, 1f, 0.3f, 0.65f, 0.8f, 120f, -15f, 70f,
                    LH_WaveShape.Sine, EffectTags.PlayerDamage_Slash);
                Assert.True(transport.Send(in pkt));

                byte[] after = File.ReadAllBytes(tmpPath);
                Assert.Equal(1u, BitConverter.ToUInt32(after, 0x08));
                var stored = LhPacketSerializer.ReadLittleEndian(after, LH_IpcConstants.RingOffsetBytes);
                Assert.Equal(EffectTags.PlayerDamage_Slash, stored.effect_hash);
            }
            finally
            {
                Environment.SetEnvironmentVariable("LH_SHM_PATH", prevEnv);
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void SharedMemory_FullRingAndInsufficientSpace_FallsBackToUdpWithoutOverwriting()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"lh_bas_fullring_{Guid.NewGuid():N}.bin");
            using var rx = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            rx.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            rx.ReceiveTimeout = 1000;
            int port = ((IPEndPoint)rx.LocalEndPoint).Port;

            try
            {
                byte[] init = CreateValidShmBuffer();
                // Mark ring almost full: 1 free slot left (tail = 0, head = capacity - 1)
                uint almostFullHead = (uint)LH_IpcConstants.DefaultRingCapacity - 1u;
                BitConverter.GetBytes(almostFullHead).CopyTo(init, 0x08);
                BitConverter.GetBytes(0u).CopyTo(init, 0x0C);
                // Sentinel byte in slot 0 (unread) to verify it is never overwritten
                init[LH_IpcConstants.RingOffsetBytes] = 0xAA;
                File.WriteAllBytes(tmpPath, init);

                using var transport = new LhUdpShmTransport(
                    udpHost: "127.0.0.1",
                    udpPort: port,
                    isAndroid: false,
                    forceUdpOnly: false,
                    customShmFilePath: tmpPath);

                Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);

                var batch2 = new[]
                {
                    LH_EventPacket.CreateParametric(
                        LH_BusID.WeaponRecoil, LH_ZoneHint.ArmRight, LH_Flags.PreferEms,
                        1.4f, 0.3f, 0.2f, 0.25f, 0.72f, 0.9f, 150f, -20f, 80f,
                        LH_WaveShape.Impulse, EffectTags.MeleeHit_Right),
                    LH_EventPacket.CreateParametric(
                        LH_BusID.WeaponRecoil, LH_ZoneHint.ArmLeft, LH_Flags.PreferEms,
                        -1.4f, 0.3f, 0.2f, 0.25f, 0.44f, 0.8f, 140f, -15f, 70f,
                        LH_WaveShape.Triangle, EffectTags.MeleeHit_Left)
                };

                // 2 packets do not fit in 1 remaining slot -> must fall back to UDP, keep SHM connected, keep head unchanged
                Assert.True(transport.SendBatch(batch2, 2));
                Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);

                byte[] rxBuf = new byte[512];
                EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                int received = rx.ReceiveFrom(rxBuf, ref ep);
                Assert.Equal(128, received);
                Assert.Equal(EffectTags.MeleeHit_Right, LhPacketSerializer.ReadLittleEndian(rxBuf, 0).effect_hash);
                Assert.Equal(EffectTags.MeleeHit_Left, LhPacketSerializer.ReadLittleEndian(rxBuf, 64).effect_hash);

                byte[] mid = File.ReadAllBytes(tmpPath);
                Assert.Equal(almostFullHead, BitConverter.ToUInt32(mid, 0x08));
                Assert.Equal(0xAA, mid[LH_IpcConstants.RingOffsetBytes]);

                // Advance tail so ring has free capacity -> subsequent single packet goes through SHM again
                using (var fs = new FileStream(tmpPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Seek(0x0C, SeekOrigin.Begin);
                    byte[] newTail = BitConverter.GetBytes(almostFullHead);
                    fs.Write(newTail, 0, newTail.Length);
                    fs.Flush(flushToDisk: false);
                }

                var single = LH_EventPacket.CreateParametric(
                    LH_BusID.UiFeedback, LH_ZoneHint.Torso, LH_Flags.SuppressEms,
                    0f, 0f, 1f, 0.2f, 0.5f, 0.6f, 110f, 0f, 50f,
                    LH_WaveShape.Sine, EffectTags.Grab_Right);
                Assert.True(transport.Send(in single));

                byte[] after = File.ReadAllBytes(tmpPath);
                Assert.Equal(almostFullHead + 1u, BitConverter.ToUInt32(after, 0x08));
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        [Fact]
        public void SharedMemory_ZeroedMagic_DetachesFallsBackAndReconnects()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), $"lh_bas_reconnect_{Guid.NewGuid():N}.bin");
            using var rx = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            rx.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            rx.ReceiveTimeout = 1000;
            int port = ((IPEndPoint)rx.LocalEndPoint).Port;

            try
            {
                File.WriteAllBytes(tmpPath, CreateValidShmBuffer());

                using var transport = new LhUdpShmTransport(
                    udpHost: "127.0.0.1",
                    udpPort: port,
                    isAndroid: false,
                    forceUdpOnly: false,
                    customShmFilePath: tmpPath,
                    shmRetryIntervalMs: 25L);

                Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);

                // Simulate Player shutdown zeroing magic signature
                using (var fs = new FileStream(tmpPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Seek(0x04, SeekOrigin.Begin);
                    fs.Write(new byte[4], 0, 4);
                    fs.Flush(flushToDisk: false);
                }

                var pkt = LH_EventPacket.CreateParametric(
                    LH_BusID.CriticalImpact, LH_ZoneHint.Torso, LH_Flags.SuppressEms,
                    0f, 0.2f, 1f, 0.4f, 0.9f, 0.9f, 130f, -20f, 90f,
                    LH_WaveShape.Impulse, EffectTags.PlayerDamage_Slash);
                Assert.True(transport.Send(in pkt));
                Assert.Equal(LhTransportKind.Udp, transport.ActiveTransport);

                byte[] rxBuf = new byte[128];
                EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                Assert.Equal(64, rx.ReceiveFrom(rxBuf, ref ep));

                // Restore valid header and wait past short test retry interval -> reconnects
                System.Threading.Thread.Sleep(40);
                File.WriteAllBytes(tmpPath, CreateValidShmBuffer());
                Assert.True(transport.Send(in pkt));
                Assert.Equal(LhTransportKind.Shm, transport.ActiveTransport);
                Assert.Equal(1u, BitConverter.ToUInt32(File.ReadAllBytes(tmpPath), 0x08));
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        private static byte[] CreateValidShmBuffer()
        {
            byte[] buf = new byte[LH_IpcConstants.TotalShmBytes];
            BitConverter.GetBytes(LH_IpcConstants.ProtocolVersion).CopyTo(buf, 0x00);
            BitConverter.GetBytes(LH_IpcConstants.MagicSignature).CopyTo(buf, 0x04);
            BitConverter.GetBytes(0u).CopyTo(buf, 0x08);
            BitConverter.GetBytes(0u).CopyTo(buf, 0x0C);
            BitConverter.GetBytes((uint)LH_IpcConstants.DefaultRingCapacity).CopyTo(buf, 0x10);
            return buf;
        }
    }
}
