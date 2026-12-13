using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace LibreHaptics.BladeAndSorcery.Protocol
{
    /// <summary>
    /// Three-tier, zero-allocation, non-blocking LibreHaptics ABI v1.1 transport:
    /// 1. PCVR (Windows): 128 KB Shared Memory (Local\LH_SharedHapticInterface_v1) with safe MemoryMappedViewAccessor,
    ///    validating magic_signature == 0x4D4F4F4C and ring_capacity > 0, retrying every 3 seconds if daemon starts late.
    /// 2. Quest Nomad &amp; PCVR fallback: non-blocking System.Net.Sockets.Socket UDP to 127.0.0.1:19800 (configurable).
    /// 3. Nomad IL2CPP emergency fallback: platform-injected IDatagramFallback (java.net.DatagramSocket via AndroidJavaObject)
    ///    if System.Net.Sockets.Socket fails due to IL2CPP stripping or runtime restrictions.
    /// Zero background threads, full error isolation, strictly rate-limited diagnostics.
    /// </summary>
    public sealed class LhUdpShmTransport : ILhTransport
    {
        private const long ShmRetryIntervalMs = 3000L;
        private const long LogThrottleIntervalMs = 30000L;

        private readonly bool _isAndroid;
        private readonly bool _forceUdpOnly;
        private readonly string _customShmFilePath;
        private readonly Func<string, int, IDatagramFallback> _androidFallbackFactory;
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logWarning;

        private readonly byte[] _scratchBuffer = new byte[LH_IpcConstants.PacketSizeBytes * LH_IpcConstants.MaxBatchPackets];
        private readonly byte[] _controlScratch = new byte[LH_IpcConstants.PacketSizeBytes];
        private readonly LH_EventPacket[] _singlePacketSlot = new LH_EventPacket[1];

        private string _udpHost;
        private int _udpPort;

        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _shmAccessor;
        private uint _shmRingCapacity = LH_IpcConstants.DefaultRingCapacity;
        private long _lastShmRetryMs = -ShmRetryIntervalMs;

        private Socket _udpSocket;
        private IPEndPoint _udpEndPoint;
        private bool _csharpSocketFailedPermanently;

        private IDatagramFallback _androidFallback;
        private bool _usingAndroidFallback;

        private uint _sequenceCounter;
        private long _lastErrorLogMs = -LogThrottleIntervalMs;
        private LhTransportKind _lastLoggedTransport = LhTransportKind.None;
        private string _activeGameId;
        private bool _sendingHandshake;
        private bool _disposed;

        public LhTransportKind ActiveTransport
        {
            get
            {
                if (_shmAccessor != null) return LhTransportKind.Shm;
                if (_usingAndroidFallback && _androidFallback != null) return LhTransportKind.AndroidJavaUdp;
                if (_udpSocket != null) return LhTransportKind.Udp;
                return LhTransportKind.None;
            }
        }

        public string ActiveTransportDescription
        {
            get
            {
                switch (ActiveTransport)
                {
                    case LhTransportKind.Shm:
                        return string.IsNullOrEmpty(_customShmFilePath)
                            ? "SHM (" + LH_IpcConstants.WindowsShmName + ")"
                            : "SHM (" + _customShmFilePath + ")";
                    case LhTransportKind.AndroidJavaUdp:
                        return "AndroidJavaUDP (" + _udpHost + ":" + _udpPort + ")";
                    case LhTransportKind.Udp:
                        return "UDP (" + _udpHost + ":" + _udpPort + ")";
                    default:
                        return "Disconnected (" + _udpHost + ":" + _udpPort + ")";
                }
            }
        }

        public string UdpHost => _udpHost;
        public int UdpPort => _udpPort;
        public long PacketsSent { get; private set; }
        public long SendErrors { get; private set; }

        public LhUdpShmTransport(
            string udpHost = null,
            int? udpPort = null,
            bool isAndroid = false,
            bool forceUdpOnly = false,
            string customShmFilePath = null,
            Func<string, int, IDatagramFallback> androidFallbackFactory = null,
            Action<string> logInfo = null,
            Action<string> logWarning = null)
        {
            _isAndroid = isAndroid;
            _forceUdpOnly = forceUdpOnly;
            _customShmFilePath = customShmFilePath;
            _androidFallbackFactory = androidFallbackFactory;
            _logInfo = logInfo;
            _logWarning = logWarning;

            string envHost = SafeGetEnv("LH_UDP_HOST");
            string envPort = SafeGetEnv("LH_UDP_PORT");

            _udpHost = !string.IsNullOrWhiteSpace(udpHost)
                ? udpHost.Trim()
                : (!string.IsNullOrWhiteSpace(envHost) ? envHost.Trim() : LH_IpcConstants.DefaultUdpHost);

            int resolvedPort = LH_IpcConstants.DefaultUdpPort;
            if (udpPort.HasValue && udpPort.Value > 0 && udpPort.Value <= 65535)
            {
                resolvedPort = udpPort.Value;
            }
            else if (!string.IsNullOrWhiteSpace(envPort) && int.TryParse(envPort.Trim(), out int parsed) && parsed > 0 && parsed <= 65535)
            {
                resolvedPort = parsed;
            }
            _udpPort = resolvedPort;

            if (ShouldUseShm())
            {
                TryConnectShm();
            }

            EnsureUdpOrFallback();
            LogTransportChangeIfNeeded();
        }

        public void ReconfigureUdp(string host, int port)
        {
            if (_disposed) return;

            string nextHost = string.IsNullOrWhiteSpace(host) ? LH_IpcConstants.DefaultUdpHost : host.Trim();
            int nextPort = (port > 0 && port <= 65535) ? port : LH_IpcConstants.DefaultUdpPort;

            if (string.Equals(_udpHost, nextHost, StringComparison.OrdinalIgnoreCase) && _udpPort == nextPort)
            {
                return;
            }

            _udpHost = nextHost;
            _udpPort = nextPort;

            CleanupUdp();
            CleanupAndroidFallback();
            _usingAndroidFallback = false;
            _csharpSocketFailedPermanently = false;

            EnsureUdpOrFallback();
            LogTransportChangeIfNeeded();
        }

        public bool SendSetActiveGame(string gameId)
        {
            if (_disposed || string.IsNullOrEmpty(gameId))
            {
                return false;
            }
            _activeGameId = gameId;
            return Send(LH_EventPacket.CreateSetActiveGame(gameId));
        }

        public bool SendStopByHash(uint effectHash)
        {
            if (_disposed || effectHash == 0u)
            {
                return false;
            }
            return Send(LH_EventPacket.CreateStopByHash(effectHash));
        }

        public bool Send(in LH_EventPacket packet)
        {
            _singlePacketSlot[0] = packet;
            return SendBatch(_singlePacketSlot, 1);
        }

        public bool SendBatch(LH_EventPacket[] packets, int count)
        {
            if (_disposed || packets == null || count <= 0)
            {
                return false;
            }

            if (count > packets.Length)
            {
                count = packets.Length;
            }
            if (count > LH_IpcConstants.MaxBatchPackets)
            {
                count = LH_IpcConstants.MaxBatchPackets;
            }

            // Tier 1: periodic lightweight SHM probe on PCVR (or custom test SHM file)
            if (ShouldUseShm() && _shmAccessor == null)
            {
                long nowMs = GetMonotonicMs();
                if (nowMs - _lastShmRetryMs >= ShmRetryIntervalMs)
                {
                    if (TryConnectShm())
                    {
                        LogTransportChangeIfNeeded();
                    }
                }
            }

            // Serialize all packets into preallocated scratch buffer once (zero GC allocations)
            int totalBytes = count * LH_IpcConstants.PacketSizeBytes;
            for (int i = 0; i < count; i++)
            {
                LH_EventPacket pkt = packets[i];
                if (pkt.payload_type != LH_PayloadType.Control && pkt.sequence_id == 0u)
                {
                    pkt.sequence_id = ++_sequenceCounter;
                }
                LhPacketSerializer.WriteLittleEndian(_scratchBuffer, i * LH_IpcConstants.PacketSizeBytes, in pkt);
            }

            // Tier 1 dispatch: 128 KB SHM ring
            if (_shmAccessor != null)
            {
                if (TryWriteBatchShm(_scratchBuffer, count))
                {
                    PacketsSent += count;
                    return true;
                }

                CleanupShm();
                EnsureUdpOrFallback();
                LogTransportChangeIfNeeded();
            }

            // Tier 2 / Tier 3 dispatch: Non-blocking UDP socket or AndroidJavaObject fallback
            if (!EnsureUdpOrFallback())
            {
                SendErrors++;
                return false;
            }

            if (!_usingAndroidFallback && _udpSocket != null && _udpEndPoint != null)
            {
                try
                {
                    int sent = _udpSocket.SendTo(_scratchBuffer, 0, totalBytes, SocketFlags.None, _udpEndPoint);
                    if (sent == totalBytes)
                    {
                        PacketsSent += count;
                        return true;
                    }

                    SendErrors++;
                    return false;
                }
                catch (SocketException sex)
                {
                    // Transient non-blocking / listener-absent conditions should NOT trigger permanent fallback.
                    if (IsSocketUnsupportedError(sex.SocketErrorCode) && _isAndroid && _androidFallbackFactory != null)
                    {
                        SwitchToAndroidFallback("C# UDP Socket unsupported (" + sex.SocketErrorCode + ")");
                        return TrySendAndroidFallback(_scratchBuffer, totalBytes, count);
                    }

                    SendErrors++;
                    return false;
                }
                catch (ObjectDisposedException)
                {
                    SendErrors++;
                    return false;
                }
                catch (Exception ex)
                {
                    if (_isAndroid && _androidFallbackFactory != null)
                    {
                        SwitchToAndroidFallback("C# UDP Socket threw " + ex.GetType().Name + ": " + ex.Message);
                        return TrySendAndroidFallback(_scratchBuffer, totalBytes, count);
                    }

                    LogThrottledWarning("UDP send failed (" + ex.GetType().Name + "): " + ex.Message);
                    SendErrors++;
                    return false;
                }
            }

            if (_usingAndroidFallback)
            {
                return TrySendAndroidFallback(_scratchBuffer, totalBytes, count);
            }

            SendErrors++;
            return false;
        }

        private bool ShouldUseShm()
        {
            if (_forceUdpOnly || _isAndroid) return false;
            if (!string.IsNullOrWhiteSpace(_customShmFilePath)) return true;
            return Environment.OSVersion.Platform == PlatformID.Win32NT;
        }

        private bool TryConnectShm()
        {
            if (_disposed || !ShouldUseShm()) return false;
            if (_shmAccessor != null) return true;

            _lastShmRetryMs = GetMonotonicMs();
            FileStream fs = null;

            try
            {
                if (!string.IsNullOrWhiteSpace(_customShmFilePath))
                {
                    if (!File.Exists(_customShmFilePath)) return false;
                    fs = new FileStream(_customShmFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                    if (fs.Length < LH_IpcConstants.TotalShmBytes)
                    {
                        fs.Dispose();
                        return false;
                    }
                    _mmf = MemoryMappedFile.CreateFromFile(
                        fs,
                        mapName: null,
                        capacity: LH_IpcConstants.TotalShmBytes,
                        access: MemoryMappedFileAccess.ReadWrite,
                        inheritability: HandleInheritability.None,
                        leaveOpen: false);
                    fs = null;
                }
                else
                {
#if NET5_0_OR_GREATER
                    if (!OperatingSystem.IsWindows()) return false;
#else
                    if (Environment.OSVersion.Platform != PlatformID.Win32NT) return false;
#endif
                    _mmf = MemoryMappedFile.OpenExisting(
                        LH_IpcConstants.WindowsShmName,
                        MemoryMappedFileRights.ReadWrite);
                }

                _shmAccessor = _mmf.CreateViewAccessor(0, LH_IpcConstants.TotalShmBytes, MemoryMappedFileAccess.ReadWrite);

                uint magic = _shmAccessor.ReadUInt32(0x04);
                uint capacity = _shmAccessor.ReadUInt32(0x10);
                bool valid = magic == LH_IpcConstants.MagicSignature
                    && capacity > 0u
                    && (long)capacity * LH_IpcConstants.PacketSizeBytes <= LH_IpcConstants.RingRegionBytes;

                if (!valid)
                {
                    CleanupShm();
                    return false;
                }

                _shmRingCapacity = capacity;
                return true;
            }
            catch
            {
                try { fs?.Dispose(); } catch { }
                CleanupShm();
                return false;
            }
        }

        private bool TryWriteBatchShm(byte[] buffer, int count)
        {
            if (_shmAccessor == null) return false;

            try
            {
                uint magic = _shmAccessor.ReadUInt32(0x04);
                if (magic != LH_IpcConstants.MagicSignature)
                {
                    return false;
                }

                uint head = _shmAccessor.ReadUInt32(0x08);
                for (int i = 0; i < count; i++)
                {
                    uint slot = head % _shmRingCapacity;
                    long destOffset = LH_IpcConstants.RingOffsetBytes + (long)slot * LH_IpcConstants.PacketSizeBytes;
                    _shmAccessor.WriteArray(destOffset, buffer, i * LH_IpcConstants.PacketSizeBytes, LH_IpcConstants.PacketSizeBytes);
                    Thread.MemoryBarrier();
                    head++;
                    _shmAccessor.Write(0x08, head);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool EnsureUdpOrFallback()
        {
            if (_usingAndroidFallback)
            {
                return _androidFallback != null;
            }

            if (_udpSocket != null && _udpEndPoint != null)
            {
                return true;
            }

            if (!_csharpSocketFailedPermanently)
            {
                try
                {
                    if (!IPAddress.TryParse(_udpHost, out IPAddress ip))
                    {
                        ip = IPAddress.Loopback;
                    }
                    _udpEndPoint = new IPEndPoint(ip, _udpPort);
                    _udpSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    _udpSocket.Blocking = false;
                    _udpSocket.SendTimeout = 10;
                    return true;
                }
                catch (Exception ex)
                {
                    CleanupUdp();
                    _csharpSocketFailedPermanently = true;
                    if (_isAndroid && _androidFallbackFactory != null)
                    {
                        SwitchToAndroidFallback("C# UDP Socket init failed (" + ex.GetType().Name + ": " + ex.Message + ")");
                        return _androidFallback != null;
                    }
                    LogThrottledWarning("Failed to open UDP socket (" + ex.GetType().Name + "): " + ex.Message);
                    return false;
                }
            }

            return false;
        }

        private void SwitchToAndroidFallback(string reason)
        {
            CleanupUdp();
            _csharpSocketFailedPermanently = true;
            _usingAndroidFallback = true;

            try
            {
                _androidFallback = _androidFallbackFactory?.Invoke(_udpHost, _udpPort);
                if (_androidFallback != null)
                {
                    _logWarning?.Invoke("[LibreHaptics] " + reason + " — switched to AndroidJavaObject(java.net.DatagramSocket) fallback on " + _udpHost + ":" + _udpPort + ".");
                    LogTransportChangeIfNeeded();
                }
                else
                {
                    LogThrottledWarning(reason + " — AndroidJavaUDP fallback factory returned null.");
                }
            }
            catch (Exception ex)
            {
                CleanupAndroidFallback();
                LogThrottledWarning(reason + " — AndroidJavaUDP fallback init failed: " + ex.Message);
            }
        }

        private bool TrySendAndroidFallback(byte[] buffer, int totalBytes, int count)
        {
            if (_androidFallback == null)
            {
                SendErrors++;
                return false;
            }

            try
            {
                if (_androidFallback.TrySend(buffer, totalBytes))
                {
                    PacketsSent += count;
                    return true;
                }
                SendErrors++;
                return false;
            }
            catch (Exception ex)
            {
                LogThrottledWarning("AndroidJavaUDP send failed: " + ex.Message);
                SendErrors++;
                return false;
            }
        }

        private static bool IsSocketUnsupportedError(SocketError error)
        {
            return error == SocketError.AccessDenied
                || error == SocketError.AddressFamilyNotSupported
                || error == SocketError.ProtocolNotSupported
                || error == SocketError.SocketNotSupported
                || error == SocketError.OperationNotSupported;
        }

        private void SendControlPacketDirect(in LH_EventPacket ctrl)
        {
            if (_disposed) return;

            LhPacketSerializer.WriteLittleEndian(_controlScratch, 0, in ctrl);

            if (_shmAccessor != null)
            {
                if (TryWriteBatchShm(_controlScratch, 1))
                {
                    PacketsSent++;
                }
                return;
            }

            if (_usingAndroidFallback && _androidFallback != null)
            {
                TrySendAndroidFallback(_controlScratch, LH_IpcConstants.PacketSizeBytes, 1);
                return;
            }

            if (_udpSocket != null && _udpEndPoint != null)
            {
                try
                {
                    int sent = _udpSocket.SendTo(_controlScratch, 0, LH_IpcConstants.PacketSizeBytes, SocketFlags.None, _udpEndPoint);
                    if (sent == LH_IpcConstants.PacketSizeBytes)
                    {
                        PacketsSent++;
                    }
                }
                catch
                {
                    // Never allow handshake re-announcement to throw or corrupt batch state
                }
            }
        }

        private void LogTransportChangeIfNeeded()
        {
            LhTransportKind current = ActiveTransport;
            if (current != _lastLoggedTransport)
            {
                _lastLoggedTransport = current;
                _logInfo?.Invoke("[LibreHaptics] Active transport: " + ActiveTransportDescription);
                if (current != LhTransportKind.None && !_sendingHandshake && !string.IsNullOrEmpty(_activeGameId))
                {
                    _sendingHandshake = true;
                    try
                    {
                        var ctrl = LH_EventPacket.CreateSetActiveGame(_activeGameId);
                        SendControlPacketDirect(in ctrl);
                    }
                    finally
                    {
                        _sendingHandshake = false;
                    }
                }
            }
        }

        private void LogThrottledWarning(string msg)
        {
            long now = GetMonotonicMs();
            if (now - _lastErrorLogMs >= LogThrottleIntervalMs)
            {
                _lastErrorLogMs = now;
                _logWarning?.Invoke("[LibreHaptics] " + msg);
            }
        }

        private static long GetMonotonicMs()
        {
            return (Stopwatch.GetTimestamp() * 1000L) / Stopwatch.Frequency;
        }

        private static string SafeGetEnv(string name)
        {
            try { return Environment.GetEnvironmentVariable(name); }
            catch { return null; }
        }

        private void CleanupShm()
        {
            try { _shmAccessor?.Dispose(); } catch { }
            _shmAccessor = null;
            try { _mmf?.Dispose(); } catch { }
            _mmf = null;
        }

        private void CleanupUdp()
        {
            try { _udpSocket?.Close(); } catch { }
            try { _udpSocket?.Dispose(); } catch { }
            _udpSocket = null;
            _udpEndPoint = null;
        }

        private void CleanupAndroidFallback()
        {
            try { _androidFallback?.Dispose(); } catch { }
            _androidFallback = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CleanupShm();
            CleanupUdp();
            CleanupAndroidFallback();
        }
    }
}
