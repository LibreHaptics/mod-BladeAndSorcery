using System;

namespace LibreHaptics.BladeAndSorcery.Protocol
{
    /// <summary>
    /// Active transport tier currently delivering ABI v1.1 packets.
    /// </summary>
    public enum LhTransportKind
    {
        None = 0,
        Shm = 1,
        Udp = 2,
        AndroidJavaUdp = 3
    }

    /// <summary>
    /// Optional platform-specific fallback datagram sender (implemented via UnityEngine.AndroidJavaObject on Quest IL2CPP).
    /// </summary>
    public interface IDatagramFallback : IDisposable
    {
        bool TrySend(byte[] buffer, int length);
    }

    /// <summary>
    /// Zero-allocation transport abstraction for sending 1..N 64-byte LH_EventPacket batches.
    /// </summary>
    public interface ILhTransport : IDisposable
    {
        LhTransportKind ActiveTransport { get; }
        string ActiveTransportDescription { get; }
        long PacketsSent { get; }
        long SendErrors { get; }

        bool Send(in LH_EventPacket packet);
        bool SendBatch(LH_EventPacket[] packets, int count);
        bool SendSetActiveGame(string gameId);
        bool SendStopByHash(uint effectHash);
        void ReconfigureUdp(string host, int port);
    }
}
