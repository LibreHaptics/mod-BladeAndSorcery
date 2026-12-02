using System;
using LibreHaptics.BladeAndSorcery.Protocol;
using UnityEngine;

namespace LibreHaptics.BladeAndSorcery.GameBridge
{
    /// <summary>
    /// Emergency Android JNI UDP fallback using java.net.DatagramSocket via UnityEngine.AndroidJavaObject.
    /// Activated automatically on Meta Quest (Nomad IL2CPP) only if C# System.Net.Sockets.Socket fails.
    /// Uses a preallocated sbyte[] buffer (matching Java signed byte[] / JNI [B) and reuses a single DatagramPacket.
    /// </summary>
    internal sealed class AndroidJavaUdpFallback : IDatagramFallback
    {
        private readonly sbyte[] _sbyteScratch = new sbyte[LH_IpcConstants.PacketSizeBytes * LH_IpcConstants.MaxBatchPackets];
        private AndroidJavaObject _socket;
        private AndroidJavaObject _address;
        private AndroidJavaObject _packet;
        private bool _disposed;

        public AndroidJavaUdpFallback(string host, int port)
        {
            if (Application.platform != RuntimePlatform.Android)
            {
                throw new PlatformNotSupportedException("AndroidJavaUdpFallback is only supported on Android.");
            }

            string targetHost = string.IsNullOrWhiteSpace(host) ? LH_IpcConstants.DefaultUdpHost : host.Trim();
            int targetPort = (port > 0 && port <= 65535) ? port : LH_IpcConstants.DefaultUdpPort;

            _socket = new AndroidJavaObject("java.net.DatagramSocket");
            _socket.Call("setSoTimeout", 10);

            using (var inetClass = new AndroidJavaClass("java.net.InetAddress"))
            {
                _address = inetClass.CallStatic<AndroidJavaObject>("getByName", targetHost);
            }

            _packet = new AndroidJavaObject(
                "java.net.DatagramPacket",
                _sbyteScratch,
                LH_IpcConstants.PacketSizeBytes,
                _address,
                targetPort);
        }

        public bool TrySend(byte[] buffer, int length)
        {
            if (_disposed || _socket == null || _packet == null || buffer == null || length <= 0)
            {
                return false;
            }

            int count = length > _sbyteScratch.Length ? _sbyteScratch.Length : length;
            Buffer.BlockCopy(buffer, 0, _sbyteScratch, 0, count);

            _packet.Call("setData", _sbyteScratch, 0, count);
            _socket.Call("send", _packet);
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _socket?.Call("close"); } catch { }
            try { _packet?.Dispose(); } catch { }
            try { _address?.Dispose(); } catch { }
            try { _socket?.Dispose(); } catch { }

            _packet = null;
            _address = null;
            _socket = null;
        }
    }
}
