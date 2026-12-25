using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace BcpLanCoop.Net
{
    public sealed class DiscoveredHost
    {
        public string HostName;
        public string Ip;
        public int TcpPort;
        public string LevelName;
        public long LastSeenTicks;
    }

    public sealed class LanDiscovery
    {
        public const int DiscoveryPort = 27056;
        private const int BeaconIntervalMs = 1500;
        private const long HostExpiryTicks = 5L * TimeSpan.TicksPerSecond;

        private static readonly byte[] MagicBytes = new byte[] { (byte)'B', (byte)'C', (byte)'P', (byte)'1' };

        private readonly int _instanceId;
        private readonly object _socketLock = new object();
        private readonly object _hostsLock = new object();
        private readonly List<DiscoveredHost> _hosts = new List<DiscoveredHost>();

        private volatile bool _beaconRunning;
        private int _beaconEpoch;
        private int _beaconTcpPort;
        private volatile string _beaconHostName = "Host";
        private volatile string _beaconLevelName = string.Empty;
        private UdpClient _beaconClient;
        private Thread _beaconThread;

        private volatile bool _discoveryRunning;
        private int _discoveryEpoch;
        private UdpClient _listenClient;
        private Thread _listenThread;
        private bool _loggedDiscoveryBindWarning;

        public LanDiscovery()
        {
            int id = Guid.NewGuid().GetHashCode();
            _instanceId = id != 0 ? id : 1;
        }

        public bool IsBeaconRunning
        {
            get { return _beaconRunning; }
        }

        public bool IsDiscoveryRunning
        {
            get { return _discoveryRunning; }
        }

        public void StartHostBeacon(int tcpPort, string hostName, string levelName)
        {
            StopHostBeacon();
            if (tcpPort < 1 || tcpPort > 65535) return;

            _beaconTcpPort = tcpPort;
            _beaconHostName = string.IsNullOrEmpty(hostName) ? "Host" : hostName;
            _beaconLevelName = levelName ?? string.Empty;

            int epoch;
            lock (_socketLock)
            {
                epoch = Interlocked.Increment(ref _beaconEpoch);
                _beaconRunning = true;
            }

            _beaconThread = new Thread(delegate() { BeaconLoop(epoch); });
            _beaconThread.IsBackground = true;
            _beaconThread.Start();
        }

        public void UpdateHostBeaconInfo(string hostName, string levelName)
        {
            _beaconHostName = string.IsNullOrEmpty(hostName) ? "Host" : hostName;
            _beaconLevelName = levelName ?? string.Empty;
        }

        public void StopHostBeacon()
        {
            UdpClient c;
            lock (_socketLock)
            {
                Interlocked.Increment(ref _beaconEpoch);
                _beaconRunning = false;
                c = _beaconClient;
                _beaconClient = null;
            }
            if (c != null)
            {
                try { c.Close(); } catch { }
            }
        }

        public void StartDiscovery()
        {
            int epoch;
            lock (_socketLock)
            {
                if (_discoveryRunning) return;
                epoch = Interlocked.Increment(ref _discoveryEpoch);
                _discoveryRunning = true;
            }

            _listenThread = new Thread(delegate() { DiscoveryLoop(epoch); });
            _listenThread.IsBackground = true;
            _listenThread.Start();
        }

        public void StopDiscovery()
        {
            UdpClient c;
            lock (_socketLock)
            {
                Interlocked.Increment(ref _discoveryEpoch);
                _discoveryRunning = false;
                c = _listenClient;
                _listenClient = null;
            }
            if (c != null)
            {
                try { c.Close(); } catch { }
            }
            lock (_hostsLock)
            {
                _hosts.Clear();
            }
        }

        public void StopAll()
        {
            StopHostBeacon();
            StopDiscovery();
        }

        public List<DiscoveredHost> GetDiscoveredHosts()
        {
            long now = DateTime.UtcNow.Ticks;
            List<DiscoveredHost> result = new List<DiscoveredHost>();
            lock (_hostsLock)
            {
                for (int i = _hosts.Count - 1; i >= 0; i--)
                {
                    DiscoveredHost h = _hosts[i];
                    if (now - h.LastSeenTicks > HostExpiryTicks)
                    {
                        _hosts.RemoveAt(i);
                    }
                    else
                    {
                        DiscoveredHost copy = new DiscoveredHost();
                        copy.HostName = h.HostName;
                        copy.Ip = h.Ip;
                        copy.TcpPort = h.TcpPort;
                        copy.LevelName = h.LevelName;
                        copy.LastSeenTicks = h.LastSeenTicks;
                        result.Add(copy);
                    }
                }
            }
            return result;
        }

        private void BeaconLoop(int epoch)
        {
            UdpClient udp = null;
            try
            {
                udp = new UdpClient();
                udp.EnableBroadcast = true;
                try
                {
                    udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                }
                catch { }

                lock (_socketLock)
                {
                    if (!_beaconRunning || Thread.VolatileRead(ref _beaconEpoch) != epoch)
                    {
                        try { udp.Close(); } catch { }
                        udp = null;
                        return;
                    }
                    _beaconClient = udp;
                }

                List<IPEndPoint> targets = null;
                int refreshCounter = 0;

                while (_beaconRunning && Thread.VolatileRead(ref _beaconEpoch) == epoch)
                {
                    try
                    {
                        if (targets == null || refreshCounter <= 0)
                        {
                            targets = GetBroadcastEndpoints();
                            refreshCounter = 6;
                        }
                        refreshCounter--;

                        byte[] payload = BuildBeaconPayload(_beaconTcpPort, _beaconHostName, _beaconLevelName, _instanceId);
                        for (int i = 0; i < targets.Count; i++)
                        {
                            try
                            {
                                udp.Send(payload, payload.Length, targets[i]);
                            }
                            catch { }
                        }
                    }
                    catch { }

                    int slept = 0;
                    while (slept < BeaconIntervalMs && _beaconRunning && Thread.VolatileRead(ref _beaconEpoch) == epoch)
                    {
                        Thread.Sleep(100);
                        slept += 100;
                    }
                }
            }
            catch { }
            finally
            {
                lock (_socketLock)
                {
                    if (ReferenceEquals(_beaconClient, udp))
                    {
                        _beaconClient = null;
                    }
                    if (Thread.VolatileRead(ref _beaconEpoch) == epoch)
                    {
                        _beaconRunning = false;
                    }
                }
                if (udp != null)
                {
                    try { udp.Close(); } catch { }
                }
            }
        }

        private void DiscoveryLoop(int epoch)
        {
            UdpClient udp = null;
            try
            {
                udp = new UdpClient();
                udp.ExclusiveAddressUse = false;
                udp.EnableBroadcast = true;
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
                udp.Client.ReceiveTimeout = 500;

                lock (_socketLock)
                {
                    if (!_discoveryRunning || Thread.VolatileRead(ref _discoveryEpoch) != epoch)
                    {
                        try { udp.Close(); } catch { }
                        udp = null;
                        return;
                    }
                    _listenClient = udp;
                }

                while (_discoveryRunning && Thread.VolatileRead(ref _discoveryEpoch) == epoch)
                {
                    try
                    {
                        IPEndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);
                        byte[] data = udp.Receive(ref remoteEp);
                        if (data == null || data.Length < 12 || remoteEp == null) continue;

                        int protoVer;
                        int tcpPort;
                        string hostName;
                        string levelName;
                        int senderInstanceId;
                        if (!TryParseBeaconPayload(data, out protoVer, out tcpPort, out hostName, out levelName, out senderInstanceId))
                        {
                            continue;
                        }
                        if (protoVer != PacketCodec.ProtocolVersion)
                        {
                            continue;
                        }
                        if (senderInstanceId != 0 && senderInstanceId == _instanceId)
                        {
                            continue;
                        }

                        string ip = remoteEp.Address != null ? remoteEp.Address.ToString() : string.Empty;
                        if (string.IsNullOrEmpty(ip)) continue;

                        UpsertHost(ip, tcpPort, hostName, levelName, DateTime.UtcNow.Ticks);
                    }
                    catch (SocketException)
                    {
                        // Timeout or socket closed
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                if (_discoveryRunning && Thread.VolatileRead(ref _discoveryEpoch) == epoch && !_loggedDiscoveryBindWarning)
                {
                    _loggedDiscoveryBindWarning = true;
                    if (Plugin.Log != null)
                    {
                        Plugin.Log.LogWarning("LanDiscovery UDP bind/listen failed on port " + DiscoveryPort + ": " + ex.Message);
                    }
                }
            }
            finally
            {
                lock (_socketLock)
                {
                    if (ReferenceEquals(_listenClient, udp))
                    {
                        _listenClient = null;
                    }
                    if (Thread.VolatileRead(ref _discoveryEpoch) == epoch)
                    {
                        _discoveryRunning = false;
                    }
                }
                if (udp != null)
                {
                    try { udp.Close(); } catch { }
                }
            }
        }

        private static List<IPEndPoint> GetBroadcastEndpoints()
        {
            List<IPEndPoint> endpoints = new List<IPEndPoint>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    IPInterfaceProperties props = nic.GetIPProperties();
                    if (props == null) continue;
                    UnicastIPAddressInformationCollection addrs = props.UnicastAddresses;
                    for (int j = 0; j < addrs.Count; j++)
                    {
                        UnicastIPAddressInformation ua = addrs[j];
                        if (ua == null || ua.Address == null) continue;
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;

                        byte[] ipBytes = ua.Address.GetAddressBytes();
                        if (ipBytes == null || ipBytes.Length != 4) continue;
                        if (ipBytes[0] == 127 || (ipBytes[0] == 169 && ipBytes[1] == 254)) continue;

                        IPAddress mask = null;
                        try { mask = ua.IPv4Mask; } catch { }
                        if (mask == null) continue;
                        byte[] maskBytes = mask.GetAddressBytes();
                        if (maskBytes == null || maskBytes.Length != 4) continue;

                        byte[] bcastBytes = new byte[4];
                        bcastBytes[0] = (byte)(ipBytes[0] | ~maskBytes[0]);
                        bcastBytes[1] = (byte)(ipBytes[1] | ~maskBytes[1]);
                        bcastBytes[2] = (byte)(ipBytes[2] | ~maskBytes[2]);
                        bcastBytes[3] = (byte)(ipBytes[3] | ~maskBytes[3]);

                        IPAddress bcastAddr = new IPAddress(bcastBytes);
                        string key = bcastAddr.ToString();
                        if (seen.Add(key))
                        {
                            endpoints.Add(new IPEndPoint(bcastAddr, DiscoveryPort));
                        }
                    }
                }
            }
            catch { }

            string globalKey = IPAddress.Broadcast.ToString();
            if (seen.Add(globalKey))
            {
                endpoints.Add(new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
            }

            return endpoints;
        }

        private void UpsertHost(string ip, int tcpPort, string hostName, string levelName, long seenTicks)
        {
            lock (_hostsLock)
            {
                for (int i = 0; i < _hosts.Count; i++)
                {
                    DiscoveredHost h = _hosts[i];
                    if (string.Equals(h.Ip, ip, StringComparison.OrdinalIgnoreCase) && h.TcpPort == tcpPort)
                    {
                        h.HostName = hostName;
                        h.LevelName = levelName;
                        h.LastSeenTicks = seenTicks;
                        return;
                    }
                }

                if (_hosts.Count >= 32) return;

                DiscoveredHost entry = new DiscoveredHost();
                entry.Ip = ip;
                entry.TcpPort = tcpPort;
                entry.HostName = hostName;
                entry.LevelName = levelName;
                entry.LastSeenTicks = seenTicks;
                _hosts.Add(entry);
            }
        }

        private static byte[] BuildBeaconPayload(int tcpPort, string hostName, string levelName, int instanceId)
        {
            string safeHost = hostName ?? "Host";
            if (safeHost.Length > 48) safeHost = safeHost.Substring(0, 48);
            string safeLevel = levelName ?? string.Empty;
            if (safeLevel.Length > 96) safeLevel = safeLevel.Substring(0, 96);

            using (MemoryStream ms = new MemoryStream(128))
            using (BinaryWriter bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(MagicBytes);
                bw.Write(PacketCodec.ProtocolVersion);
                bw.Write(tcpPort);
                bw.Write(safeHost);
                bw.Write(safeLevel);
                bw.Write(instanceId);
                bw.Flush();
                return ms.ToArray();
            }
        }

        private static bool TryParseBeaconPayload(
            byte[] data,
            out int protoVer,
            out int tcpPort,
            out string hostName,
            out string levelName,
            out int senderInstanceId)
        {
            protoVer = 0;
            tcpPort = 0;
            hostName = string.Empty;
            levelName = string.Empty;
            senderInstanceId = 0;

            if (data.Length < 12 || data.Length > 512) return false;
            if (data[0] != MagicBytes[0] || data[1] != MagicBytes[1] || data[2] != MagicBytes[2] || data[3] != MagicBytes[3])
            {
                return false;
            }

            try
            {
                using (MemoryStream ms = new MemoryStream(data, 4, data.Length - 4, false))
                using (BinaryReader br = new BinaryReader(ms, Encoding.UTF8))
                {
                    protoVer = br.ReadInt32();
                    tcpPort = br.ReadInt32();
                    if (tcpPort < 1 || tcpPort > 65535) return false;
                    hostName = br.ReadString();
                    levelName = br.ReadString();
                    if (hostName != null && hostName.Length > 48) hostName = hostName.Substring(0, 48);
                    if (levelName != null && levelName.Length > 96) levelName = levelName.Substring(0, 96);
                    if (ms.Position + 4 <= ms.Length)
                    {
                        senderInstanceId = br.ReadInt32();
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
