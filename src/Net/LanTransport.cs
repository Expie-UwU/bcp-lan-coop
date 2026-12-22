using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace BcpLanCoop.Net
{
    public enum CoopRole
    {
        None = 0,
        Host = 1,
        Client = 2
    }

    public sealed class LanTransport
    {
        public const int MaxPacketBytes = 8 * 1024 * 1024;
        private const int SoftEphemeralQueueLimit = 64;
        private const int HardSendQueueLimit = 2048;

        private readonly object _queueLock = new object();
        private readonly List<Action> _mainThreadQueue = new List<Action>();
        private int _mainThreadHead;

        private readonly List<byte[]> _sendQueue = new List<byte[]>();
        private int _sendHead;
        private readonly object _sendLock = new object();

        private TcpListener _listener;
        private volatile TcpClient _peerClient;
        private NetworkStream _peerStream;
        private Thread _acceptThread;
        private Thread _recvThread;
        private Thread _sendThread;

        private volatile bool _running;
        private int _sessionEpoch;

        public CoopRole Role { get; private set; }
        public string StatusText { get; private set; }
        public string RemoteEndpointText { get; private set; }

        public bool IsPeerConnected
        {
            get
            {
                TcpClient client = _peerClient;
                return client != null && client.Connected;
            }
        }

        public event Action OnPeerConnected;
        public event Action<string> OnPeerDisconnected;
        public event Action<PacketType, BinaryReader> OnPacketReceived;

        public LanTransport()
        {
            Role = CoopRole.None;
            StatusText = "Offline";
            RemoteEndpointText = string.Empty;
        }

        public void StartHost(int port)
        {
            Stop();
            if (port < 1 || port > 65535)
            {
                StatusText = "Invalid port";
                return;
            }
            int epoch = Interlocked.Increment(ref _sessionEpoch);
            try
            {
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                Role = CoopRole.Host;
                _running = true;
                StatusText = "Hosting on port " + port + " (waiting for friend...)";
                RemoteEndpointText = string.Empty;

                _acceptThread = new Thread(delegate() { AcceptLoop(epoch); });
                _acceptThread.IsBackground = true;
                _acceptThread.Start();
            }
            catch (Exception ex)
            {
                Stop();
                StatusText = "Host error: " + ex.Message;
            }
        }

        public void ConnectToHost(string hostIp, int port)
        {
            Stop();
            if (port < 1 || port > 65535)
            {
                StatusText = "Invalid port";
                return;
            }
            string targetIp = hostIp != null ? hostIp.Trim() : string.Empty;
            if (string.IsNullOrEmpty(targetIp))
            {
                StatusText = "Invalid IP";
                return;
            }

            int epoch = Interlocked.Increment(ref _sessionEpoch);
            Role = CoopRole.Client;
            _running = true;
            StatusText = "Connecting to " + targetIp + ":" + port + "...";
            RemoteEndpointText = targetIp + ":" + port;

            Thread connectThread = new Thread(delegate()
            {
                TcpClient client = null;
                IAsyncResult iar = null;
                try
                {
                    client = new TcpClient();
                    client.NoDelay = true;
                    TryEnableKeepAlive(client);
                    iar = client.BeginConnect(targetIp, port, null, null);
                    bool signaled = iar.AsyncWaitHandle.WaitOne(5000);

                    if (!_running || Thread.VolatileRead(ref _sessionEpoch) != epoch)
                    {
                        CloseWaitHandleSafe(iar);
                        try { client.Close(); } catch { }
                        return;
                    }

                    if (!signaled)
                    {
                        CloseWaitHandleSafe(iar);
                        try { client.Close(); } catch { }
                        EnqueueMain(delegate()
                        {
                            if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                            HandleDisconnect("Connection timeout");
                        });
                        return;
                    }

                    client.EndConnect(iar);
                    CloseWaitHandleSafe(iar);
                    AttachPeer(client, epoch);
                }
                catch (Exception ex)
                {
                    CloseWaitHandleSafe(iar);
                    if (client != null)
                    {
                        try { client.Close(); } catch { }
                    }
                    EnqueueMain(delegate()
                    {
                        if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                        HandleDisconnect("Connect failed: " + ex.Message);
                    });
                }
            });
            connectThread.IsBackground = true;
            connectThread.Start();
        }

        public void Stop()
        {
            Interlocked.Increment(ref _sessionEpoch);
            _running = false;
            Role = CoopRole.None;
            RemoteEndpointText = string.Empty;

            if (_listener != null)
            {
                try { _listener.Stop(); } catch { }
                _listener = null;
            }

            ClosePeer();

            lock (_sendLock)
            {
                _sendQueue.Clear();
                _sendHead = 0;
                Monitor.PulseAll(_sendLock);
            }

            lock (_queueLock)
            {
                _mainThreadQueue.Clear();
                _mainThreadHead = 0;
            }

            StatusText = "Offline";
        }

        public void Send(byte[] packetPayload)
        {
            if (packetPayload == null || packetPayload.Length == 0 || packetPayload.Length > MaxPacketBytes)
            {
                return;
            }

            TcpClient client = _peerClient;
            if (client == null || !client.Connected)
            {
                return;
            }

            PacketType pktType = (PacketType)packetPayload[0];
            bool isEphemeral = pktType == PacketType.CursorPos || pktType == PacketType.BuildPreview;

            bool overflow = false;
            lock (_sendLock)
            {
                if (_peerStream == null) return;
                int pending = _sendQueue.Count - _sendHead;
                if (isEphemeral && pending >= SoftEphemeralQueueLimit)
                {
                    return;
                }
                if (pending >= HardSendQueueLimit)
                {
                    overflow = true;
                }
                else
                {
                    _sendQueue.Add(packetPayload);
                    Monitor.PulseAll(_sendLock);
                }
            }

            if (overflow)
            {
                HandleDisconnectForClient(client, "Send buffer overflow (peer stalled)");
            }
        }

        public void PumpMainThread()
        {
            List<Action> batch = null;
            lock (_queueLock)
            {
                int remaining = _mainThreadQueue.Count - _mainThreadHead;
                if (remaining > 0)
                {
                    batch = new List<Action>(remaining);
                    for (int i = _mainThreadHead; i < _mainThreadQueue.Count; i++)
                    {
                        batch.Add(_mainThreadQueue[i]);
                    }
                    _mainThreadQueue.Clear();
                    _mainThreadHead = 0;
                }
            }

            if (batch == null) return;

            for (int i = 0; i < batch.Count; i++)
            {
                try
                {
                    if (batch[i] != null) batch[i]();
                }
                catch (Exception ex)
                {
                    if (Plugin.Log != null)
                    {
                        Plugin.Log.LogError("LanTransport main-thread callback exception: " + ex);
                    }
                }
            }
        }

        private void AcceptLoop(int epoch)
        {
            while (_running && Thread.VolatileRead(ref _sessionEpoch) == epoch)
            {
                try
                {
                    TcpListener listener = _listener;
                    if (listener == null) break;

                    TcpClient incoming = listener.AcceptTcpClient();
                    if (!_running || Thread.VolatileRead(ref _sessionEpoch) != epoch)
                    {
                        try { incoming.Close(); } catch { }
                        break;
                    }

                    try
                    {
                        incoming.NoDelay = true;
                        TryEnableKeepAlive(incoming);

                        TcpClient existing = _peerClient;
                        if (existing != null && existing.Connected)
                        {
                            try { incoming.Close(); } catch { }
                            continue;
                        }

                        AttachPeer(incoming, epoch);
                    }
                    catch (Exception ex)
                    {
                        try { incoming.Close(); } catch { }
                        if (_running && Plugin.Log != null)
                        {
                            Plugin.Log.LogWarning("AcceptLoop client setup failed: " + ex.Message);
                        }
                    }
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_running && Plugin.Log != null)
                    {
                        Plugin.Log.LogWarning("AcceptLoop error: " + ex.Message);
                    }
                    Thread.Sleep(50);
                }
            }
        }

        private void AttachPeer(TcpClient client, int epoch)
        {
            if (!_running || Thread.VolatileRead(ref _sessionEpoch) != epoch)
            {
                try { client.Close(); } catch { }
                return;
            }

            ClosePeer();

            NetworkStream stream = client.GetStream();
            string remote = string.Empty;
            try
            {
                if (client.Client != null && client.Client.RemoteEndPoint != null)
                {
                    remote = client.Client.RemoteEndPoint.ToString();
                }
            }
            catch { }

            lock (_sendLock)
            {
                _peerClient = client;
                _peerStream = stream;
                _sendQueue.Clear();
                _sendHead = 0;
                Monitor.PulseAll(_sendLock);
            }

            EnqueueMain(delegate()
            {
                if (!IsCurrentPeer(client, epoch)) return;
                RemoteEndpointText = remote;
                StatusText = "Connected (" + (string.IsNullOrEmpty(remote) ? "peer" : remote) + ")";
                Action cb = OnPeerConnected;
                if (cb != null) cb();
            });

            _sendThread = new Thread(delegate() { SendLoop(client, stream, epoch); });
            _sendThread.IsBackground = true;
            _sendThread.Start();

            _recvThread = new Thread(delegate() { ReceiveLoop(client, stream, epoch); });
            _recvThread.IsBackground = true;
            _recvThread.Start();
        }

        private void SendLoop(TcpClient client, NetworkStream stream, int epoch)
        {
            byte[] lenPrefix = new byte[4];
            try
            {
                while (_running && Thread.VolatileRead(ref _sessionEpoch) == epoch && IsCurrentPeer(client, epoch))
                {
                    byte[] payload = null;
                    lock (_sendLock)
                    {
                        while (_sendHead >= _sendQueue.Count && _running && IsCurrentPeer(client, epoch))
                        {
                            Monitor.Wait(_sendLock, 250);
                        }
                        if (!_running || !IsCurrentPeer(client, epoch)) break;

                        if (_sendHead < _sendQueue.Count)
                        {
                            payload = _sendQueue[_sendHead++];
                            if (_sendHead >= _sendQueue.Count)
                            {
                                _sendQueue.Clear();
                                _sendHead = 0;
                            }
                            else if (_sendHead > 256)
                            {
                                _sendQueue.RemoveRange(0, _sendHead);
                                _sendHead = 0;
                            }
                        }
                    }

                    if (payload == null) continue;

                    int len = payload.Length;
                    lenPrefix[0] = (byte)(len & 0xFF);
                    lenPrefix[1] = (byte)((len >> 8) & 0xFF);
                    lenPrefix[2] = (byte)((len >> 16) & 0xFF);
                    lenPrefix[3] = (byte)((len >> 24) & 0xFF);
                    stream.Write(lenPrefix, 0, 4);
                    stream.Write(payload, 0, len);
                }
            }
            catch (Exception ex)
            {
                if (_running && IsCurrentPeer(client, epoch))
                {
                    EnqueueMain(delegate()
                    {
                        if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                        HandleDisconnectForClient(client, "Send failed: " + ex.Message);
                    });
                }
            }
        }

        private void ReceiveLoop(TcpClient client, NetworkStream stream, int epoch)
        {
            byte[] lenBuf = new byte[4];
            try
            {
                while (_running && Thread.VolatileRead(ref _sessionEpoch) == epoch && IsCurrentPeer(client, epoch))
                {
                    if (!ReadExact(stream, lenBuf, 4))
                    {
                        break;
                    }

                    int len = lenBuf[0] | (lenBuf[1] << 8) | (lenBuf[2] << 16) | (lenBuf[3] << 24);
                    if (len <= 0 || len > MaxPacketBytes)
                    {
                        EnqueueMain(delegate()
                        {
                            if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                            HandleDisconnectForClient(client, "Invalid packet length: " + len);
                        });
                        return;
                    }

                    byte[] buf = new byte[len];
                    if (!ReadExact(stream, buf, len))
                    {
                        break;
                    }

                    byte[] captured = buf;
                    EnqueueMain(delegate()
                    {
                        if (!IsCurrentPeer(client, epoch)) return;
                        if (captured.Length < 1) return;
                        PacketType type = (PacketType)captured[0];
                        using (MemoryStream ms = new MemoryStream(captured, 1, captured.Length - 1, false))
                        using (BinaryReader br = new BinaryReader(ms))
                        {
                            Action<PacketType, BinaryReader> cb = OnPacketReceived;
                            if (cb != null) cb(type, br);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                if (_running && IsCurrentPeer(client, epoch))
                {
                    EnqueueMain(delegate()
                    {
                        if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                        HandleDisconnectForClient(client, "Connection lost: " + ex.Message);
                    });
                    return;
                }
            }

            if (_running && IsCurrentPeer(client, epoch))
            {
                EnqueueMain(delegate()
                {
                    if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                    HandleDisconnectForClient(client, "Friend disconnected");
                });
            }
        }

        private bool IsCurrentPeer(TcpClient client, int epoch)
        {
            return Thread.VolatileRead(ref _sessionEpoch) == epoch && ReferenceEquals(_peerClient, client);
        }

        private void HandleDisconnectForClient(TcpClient client, string reason)
        {
            if (client != null && !ReferenceEquals(_peerClient, client))
            {
                return;
            }
            HandleDisconnect(reason);
        }

        private void HandleDisconnect(string reason)
        {
            ClosePeer();

            if (Role == CoopRole.Host && _running)
            {
                RemoteEndpointText = string.Empty;
                StatusText = reason + " (waiting for reconnect...)";
            }
            else if (Role == CoopRole.Client)
            {
                Role = CoopRole.None;
                _running = false;
                RemoteEndpointText = string.Empty;
                StatusText = reason;
            }
            else
            {
                RemoteEndpointText = string.Empty;
                StatusText = reason;
            }

            Action<string> cb = OnPeerDisconnected;
            if (cb != null) cb(reason);
        }

        private void ClosePeer()
        {
            lock (_sendLock)
            {
                if (_peerStream != null)
                {
                    try { _peerStream.Close(); } catch { }
                    _peerStream = null;
                }
                if (_peerClient != null)
                {
                    try { _peerClient.Close(); } catch { }
                    _peerClient = null;
                }
                _sendQueue.Clear();
                _sendHead = 0;
                Monitor.PulseAll(_sendLock);
            }
        }

        private static void TryEnableKeepAlive(TcpClient client)
        {
            try
            {
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            }
            catch { }
        }

        private static void CloseWaitHandleSafe(IAsyncResult iar)
        {
            if (iar == null) return;
            try
            {
                WaitHandle wh = iar.AsyncWaitHandle;
                if (wh != null) wh.Close();
            }
            catch { }
        }

        private static bool ReadExact(NetworkStream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        private void EnqueueMain(Action action)
        {
            if (action == null) return;
            lock (_queueLock)
            {
                _mainThreadQueue.Add(action);
            }
        }

        public static List<string> GetLocalLanIPv4s()
        {
            List<string> ips = new List<string>();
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
                        IPAddress addr = addrs[j].Address;
                        if (addr.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = addr.ToString();
                        if (!ip.StartsWith("127.") && !ip.StartsWith("169.254.") && !ips.Contains(ip))
                        {
                            ips.Add(ip);
                        }
                    }
                }
            }
            catch { }

            if (ips.Count == 0)
            {
                try
                {
                    IPHostEntry host = Dns.GetHostEntry(Dns.GetHostName());
                    for (int i = 0; i < host.AddressList.Length; i++)
                    {
                        IPAddress addr = host.AddressList[i];
                        if (addr.AddressFamily == AddressFamily.InterNetwork)
                        {
                            string ip = addr.ToString();
                            if (!ip.StartsWith("127.") && !ips.Contains(ip))
                            {
                                ips.Add(ip);
                            }
                        }
                    }
                }
                catch { }
            }

            return ips;
        }
    }
}
