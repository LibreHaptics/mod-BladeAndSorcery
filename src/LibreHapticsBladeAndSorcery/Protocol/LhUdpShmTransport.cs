using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

namespace LibreHaptics.BladeAndSorcery.Protocol
{
    /// <summary>
    /// Three-tier, zero-allocation, non-blocking LibreHaptics ABI v1.1 transport:
    /// 1. PCVR (Windows / Steam Proton): 128 KB Shared Memory (Local\LH_SharedHapticInterface_v1,
    ///    then LH_SHM_PATH / Z:\dev\shm\librehaptics_loom_v1 for Proton/Wine file-backed SHM),
    ///    validating magic_signature == 0x4D4F4F4C on attach and on every write, checking ring tail
    ///    before writing, and retrying every 3 seconds if the Player starts late.
    /// 2. Quest Nomad &amp; PCVR fallback: non-blocking System.Net.Sockets.Socket UDP to 127.0.0.1:19800 (configurable).
    /// 3. Nomad IL2CPP emergency fallback: platform-injected IDatagramFallback (java.net.DatagramSocket via AndroidJavaObject)
    ///    if System.Net.Sockets.Socket fails due to IL2CPP stripping or runtime restrictions.
    /// Zero background threads, full error isolation, strictly rate-limited diagnostics.
    /// </summary>
    public sealed class LhUdpShmTransport : ILhTransport
    {
        private const long DefaultShmRetryIntervalMs = 3000L;
        private const long LogThrottleIntervalMs = 30000L;

        private const uint FileMapReadWrite = 0x0006u;        // FILE_MAP_READ | FILE_MAP_WRITE
        private const uint GenericReadWrite = 0xC0000000u;    // GENERIC_READ | GENERIC_WRITE
        private const uint FileShareReadWriteDelete = 0x07u;  // READ | WRITE | DELETE
        private const uint OpenExisting = 3u;
        private const uint FileAttributeNormal = 0x80u;
        private const uint PageReadWrite = 0x04u;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr OpenFileMappingA(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr CreateFileA(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileSizeEx(IntPtr hFile, out long lpFileSize);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr CreateFileMappingA(
            IntPtr hFile, IntPtr lpFileMappingAttributes, uint flProtect,
            uint dwMaximumSizeHigh, uint dwMaximumSizeLow, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(
            IntPtr hFileMappingObject, uint dwDesiredAccess,
            uint dwFileOffsetHigh, uint dwFileOffsetLow, UIntPtr dwNumberOfBytesToMap);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private enum ShmWriteStatus
        {
            Ok = 0,
            RingFull = 1,
            Invalidated = 2
        }

        private readonly bool _isAndroid;
        private readonly bool _forceUdpOnly;
        private readonly string _customShmFilePath;
        private readonly long _shmRetryIntervalMs;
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
        private IntPtr _winShmMap = IntPtr.Zero;
        private IntPtr _winShmView = IntPtr.Zero;
        private string _connectedShmLabel;
        private uint _shmRingCapacity = LH_IpcConstants.DefaultRingCapacity;
        private long _lastShmRetryMs;

        private Socket _udpSocket;
        private IPEndPoint _udpEndPoint;
        private bool _csharpSocketFailedPermanently;

        private IDatagramFallback _androidFallback;
        private bool _usingAndroidFallback;

        private uint _sequenceCounter;
        private long _lastErrorLogMs = -LogThrottleIntervalMs;
        private LhTransportKind _lastLoggedTransport = LhTransportKind.None;
        private string _activeGameId;
        private bool _shmDisabledByReconfigure;
        private bool _sendingHandshake;
        private bool _disposed;

        private bool IsShmConnected => _shmAccessor != null || _winShmView != IntPtr.Zero;

        public LhTransportKind ActiveTransport
        {
            get
            {
                if (IsShmConnected) return LhTransportKind.Shm;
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
                        if (!string.IsNullOrEmpty(_connectedShmLabel))
                            return _connectedShmLabel;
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
            Action<string> logWarning = null,
            long shmRetryIntervalMs = DefaultShmRetryIntervalMs)
        {
            _isAndroid = isAndroid;
            _forceUdpOnly = forceUdpOnly;
            _customShmFilePath = customShmFilePath;
            _shmRetryIntervalMs = shmRetryIntervalMs >= 0L ? shmRetryIntervalMs : DefaultShmRetryIntervalMs;
            _lastShmRetryMs = -_shmRetryIntervalMs;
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

            bool customUdp = !IsLoopbackHost(nextHost) || nextPort != LH_IpcConstants.DefaultUdpPort;
            if (string.Equals(_udpHost, nextHost, StringComparison.OrdinalIgnoreCase)
                && _udpPort == nextPort
                && _shmDisabledByReconfigure == customUdp)
            {
                return;
            }

            _udpHost = nextHost;
            _udpPort = nextPort;
            _shmDisabledByReconfigure = customUdp;

            CleanupShm();
            CleanupUdp();
            CleanupAndroidFallback();
            _usingAndroidFallback = false;
            _csharpSocketFailedPermanently = false;

            if (!customUdp && ShouldUseShm())
            {
                TryConnectShm();
            }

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

            // Tier 1: periodic lightweight SHM probe on PCVR (or custom/env SHM file)
            if (ShouldUseShm() && !IsShmConnected)
            {
                long nowMs = GetMonotonicMs();
                if (nowMs - _lastShmRetryMs >= _shmRetryIntervalMs)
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
            if (IsShmConnected)
            {
                ShmWriteStatus writeStatus = TryWriteBatchShm(_scratchBuffer, count);
                if (writeStatus == ShmWriteStatus.Ok)
                {
                    PacketsSent += count;
                    return true;
                }

                if (writeStatus == ShmWriteStatus.Invalidated)
                {
                    CleanupShm();
                    EnsureUdpOrFallback();
                    LogTransportChangeIfNeeded();
                }
                // On RingFull, keep healthy SHM attached and fall through to UDP without overwriting unread slots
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

        private static bool IsLoopbackHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return true;
            string trimmed = host.Trim();
            return string.Equals(trimmed, "127.0.0.1", StringComparison.Ordinal)
                || string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "::1", StringComparison.Ordinal);
        }

        private bool ShouldUseShm()
        {
            if (_forceUdpOnly || _isAndroid || _shmDisabledByReconfigure) return false;
            if (!IsLoopbackHost(_udpHost)) return false;
            if (!string.IsNullOrWhiteSpace(_customShmFilePath)) return true;
            if (!string.IsNullOrWhiteSpace(SafeGetEnv("LH_SHM_PATH"))) return true;
            return IsWindowsPlatform();
        }

        private static bool IsWindowsPlatform()
        {
#if NET5_0_OR_GREATER
            return OperatingSystem.IsWindows();
#else
            return Environment.OSVersion.Platform == PlatformID.Win32NT;
#endif
        }

        private bool TryConnectShm()
        {
            if (_disposed || !ShouldUseShm()) return false;
            if (IsShmConnected) return true;

            _lastShmRetryMs = GetMonotonicMs();

            if (!string.IsNullOrWhiteSpace(_customShmFilePath))
            {
                return TryConnectFileBackedManaged(_customShmFilePath, "SHM (" + _customShmFilePath + ")");
            }

            if (IsWindowsPlatform())
            {
                return TryConnectWindowsOrProtonShm();
            }

            string envShmPath = SafeGetEnv("LH_SHM_PATH");
            if (!string.IsNullOrWhiteSpace(envShmPath))
            {
                return TryConnectFileBackedManaged(envShmPath.Trim(), "SHM (" + envShmPath.Trim() + ")");
            }

            return false;
        }

        private bool TryConnectFileBackedManaged(string filePath, string label)
        {
            FileStream fs = null;
            try
            {
                if (!File.Exists(filePath)) return false;

                fs = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.ReadWrite | FileShare.Delete);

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

                _shmAccessor = _mmf.CreateViewAccessor(0, LH_IpcConstants.TotalShmBytes, MemoryMappedFileAccess.ReadWrite);

                uint magic = _shmAccessor.ReadUInt32(0x04);
                uint capacity = _shmAccessor.ReadUInt32(0x10);
                if (!IsValidHeader(magic, capacity))
                {
                    CleanupShm();
                    return false;
                }

                _shmRingCapacity = capacity;
                _connectedShmLabel = label;
                return true;
            }
            catch
            {
                try { fs?.Dispose(); } catch { }
                CleanupShm();
                return false;
            }
        }

        private bool TryConnectWindowsOrProtonShm()
        {
            IntPtr hMap = IntPtr.Zero;
            IntPtr view = IntPtr.Zero;
            string label = null;

            try
            {
                // Tier 1a: Native Windows named shared memory
                hMap = OpenFileMappingA(FileMapReadWrite, false, LH_IpcConstants.WindowsShmName);
                if (hMap != IntPtr.Zero)
                {
                    label = "SHM (" + LH_IpcConstants.WindowsShmName + ")";
                }
                else
                {
                    // Tier 1b: Steam Proton / Wine backing file (LH_SHM_PATH or Z:\dev\shm\librehaptics_loom_v1)
                    string shmPath = SafeGetEnv("LH_SHM_PATH");
                    if (string.IsNullOrWhiteSpace(shmPath))
                    {
                        shmPath = LH_IpcConstants.ProtonShmPath;
                    }
                    else
                    {
                        shmPath = shmPath.Trim();
                    }

                    IntPtr hFile = CreateFileA(
                        shmPath,
                        GenericReadWrite,
                        FileShareReadWriteDelete,
                        IntPtr.Zero,
                        OpenExisting,
                        FileAttributeNormal,
                        IntPtr.Zero);

                    if (hFile != IntPtr.Zero && hFile != InvalidHandleValue)
                    {
                        try
                        {
                            if (GetFileSizeEx(hFile, out long fileSize) && fileSize >= LH_IpcConstants.TotalShmBytes)
                            {
                                hMap = CreateFileMappingA(
                                    hFile,
                                    IntPtr.Zero,
                                    PageReadWrite,
                                    0u,
                                    (uint)LH_IpcConstants.TotalShmBytes,
                                    null);
                                if (hMap != IntPtr.Zero)
                                {
                                    label = "SHM (Proton file-backed: " + shmPath + ")";
                                }
                            }
                        }
                        finally
                        {
                            CloseHandle(hFile);
                        }
                    }
                }

                if (hMap == IntPtr.Zero) return false;

                view = MapViewOfFile(hMap, FileMapReadWrite, 0u, 0u, new UIntPtr((uint)LH_IpcConstants.TotalShmBytes));
                if (view == IntPtr.Zero)
                {
                    CloseHandle(hMap);
                    return false;
                }

                uint magic = unchecked((uint)Marshal.ReadInt32(view, 0x04));
                uint capacity = unchecked((uint)Marshal.ReadInt32(view, 0x10));
                if (!IsValidHeader(magic, capacity))
                {
                    UnmapViewOfFile(view);
                    CloseHandle(hMap);
                    return false;
                }

                _winShmMap = hMap;
                _winShmView = view;
                _shmRingCapacity = capacity;
                _connectedShmLabel = label;
                return true;
            }
            catch
            {
                if (view != IntPtr.Zero)
                {
                    try { UnmapViewOfFile(view); } catch { }
                }
                if (hMap != IntPtr.Zero)
                {
                    try { CloseHandle(hMap); } catch { }
                }
                CleanupShm();
                return false;
            }
        }

        private static bool IsValidHeader(uint magic, uint capacity)
        {
            return magic == LH_IpcConstants.MagicSignature
                && capacity > 0u
                && (long)capacity * LH_IpcConstants.PacketSizeBytes <= LH_IpcConstants.RingRegionBytes;
        }

        private uint ReadShmUInt32(int offset)
        {
            if (_shmAccessor != null) return _shmAccessor.ReadUInt32(offset);
            return unchecked((uint)Marshal.ReadInt32(_winShmView, offset));
        }

        private void WriteShmUInt32(int offset, uint value)
        {
            if (_shmAccessor != null)
            {
                _shmAccessor.Write(offset, value);
                return;
            }
            Marshal.WriteInt32(_winShmView, offset, unchecked((int)value));
        }

        private void WriteShmBytes(int destOffset, byte[] source, int sourceIndex, int length)
        {
            if (_shmAccessor != null)
            {
                _shmAccessor.WriteArray(destOffset, source, sourceIndex, length);
                return;
            }
            Marshal.Copy(source, sourceIndex, IntPtr.Add(_winShmView, destOffset), length);
        }

        private ShmWriteStatus TryWriteBatchShm(byte[] buffer, int count)
        {
            if (!IsShmConnected) return ShmWriteStatus.Invalidated;

            try
            {
                // Verify magic on every write so Player restarts trigger immediate detach and UDP fallback
                uint magic = ReadShmUInt32(0x04);
                if (magic != LH_IpcConstants.MagicSignature)
                {
                    return ShmWriteStatus.Invalidated;
                }

                uint head = ReadShmUInt32(0x08);
                uint tail = ReadShmUInt32(0x0C);
                uint used = unchecked(head - tail);
                if (used >= _shmRingCapacity || (_shmRingCapacity - used) < (uint)count)
                {
                    return ShmWriteStatus.RingFull;
                }

                for (int i = 0; i < count; i++)
                {
                    uint slot = head % _shmRingCapacity;
                    int destOffset = LH_IpcConstants.RingOffsetBytes + (int)slot * LH_IpcConstants.PacketSizeBytes;
                    WriteShmBytes(destOffset, buffer, i * LH_IpcConstants.PacketSizeBytes, LH_IpcConstants.PacketSizeBytes);
                    unchecked { head++; }
                }

                Thread.MemoryBarrier();
                WriteShmUInt32(0x08, head);
                return ShmWriteStatus.Ok;
            }
            catch
            {
                return ShmWriteStatus.Invalidated;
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
                        LogThrottledWarning("Invalid UDP IP '" + _udpHost + "' - falling back to 127.0.0.1.");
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
                    _logWarning?.Invoke("[LibreHaptics] " + reason + " - switched to AndroidJavaObject(java.net.DatagramSocket) fallback on " + _udpHost + ":" + _udpPort + ".");
                    LogTransportChangeIfNeeded();
                }
                else
                {
                    LogThrottledWarning(reason + " - AndroidJavaUDP fallback factory returned null.");
                }
            }
            catch (Exception ex)
            {
                CleanupAndroidFallback();
                LogThrottledWarning(reason + " - AndroidJavaUDP fallback init failed: " + ex.Message);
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

            if (IsShmConnected)
            {
                ShmWriteStatus status = TryWriteBatchShm(_controlScratch, 1);
                if (status == ShmWriteStatus.Ok)
                {
                    PacketsSent++;
                    return;
                }

                if (status == ShmWriteStatus.Invalidated)
                {
                    CleanupShm();
                    EnsureUdpOrFallback();
                }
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
            if (_winShmView != IntPtr.Zero)
            {
                try { UnmapViewOfFile(_winShmView); } catch { }
                _winShmView = IntPtr.Zero;
            }
            if (_winShmMap != IntPtr.Zero)
            {
                try { CloseHandle(_winShmMap); } catch { }
                _winShmMap = IntPtr.Zero;
            }
            _connectedShmLabel = null;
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
