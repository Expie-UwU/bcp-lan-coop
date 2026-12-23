using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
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

            int epoch = Interlocked.Increment(ref _beaconEpoch);
            _beaconRunning = true;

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
            Interlocked.Increment(ref _beaconEpoch);
            _beaconRunning = false;
            UdpClient c = _beaconClient;
            _beaconClient = null;
            if (c != null)
            {
                try { c.Close(); } catch { }
            }
        }

        public void StartDiscovery()
        {
            if (_discoveryRunning) return;
            StopDiscovery();

            int epoch = Interlocked.Increment(ref _discoveryEpoch);
            _discoveryRunning = true;

            _listenThread = new Thread(delegate() { DiscoveryLoop(epoch); });
            _listenThread.IsBackground = true;
            _listenThread.Start();
        }

        public void StopDiscovery()
        {
            Interlocked.Increment(ref _discoveryEpoch);
            _discoveryRunning = false;
            UdpClient c = _listenClient;
            _listenClient = null;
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
                _beaconClient = udp;

                IPEndPoint broadcastEp = new IPEndPoint(IPAddress.Broadcast, DiscoveryPort);

                while (_beaconRunning && Thread.VolatileRead(ref _beaconEpoch) == epoch)
                {
                    try
                    {
                        byte[] payload = BuildBeaconPayload(_beaconTcpPort, _beaconHostName, _beaconLevelName);
                        udp.Send(payload, payload.Length, broadcastEp);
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
                if (ReferenceEquals(_beaconClient, udp))
                {
                    _beaconClient = null;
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
                _listenClient = udp;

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
                        if (!TryParseBeaconPayload(data, out protoVer, out tcpPort, out hostName, out levelName))
                        {
                            continue;
                        }
                        if (protoVer != PacketCodec.ProtocolVersion)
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
            catch { }
            finally
            {
                if (ReferenceEquals(_listenClient, udp))
                {
                    _listenClient = null;
                }
                if (udp != null)
                {
                    try { udp.Close(); } catch { }
                }
            }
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

        private static byte[] BuildBeaconPayload(int tcpPort, string hostName, string levelName)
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
                bw.Flush();
                return ms.ToArray();
            }
        }

        private static bool TryParseBeaconPayload(
            byte[] data,
            out int protoVer,
            out int tcpPort,
            out string hostName,
            out string levelName)
        {
            protoVer = 0;
            tcpPort = 0;
            hostName = string.Empty;
            levelName = string.Empty;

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
