using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        private const int MaxRecvQueueLimit = 4096;
        private const int MaxReusableSendBufBytes = 65536;
        private const int WriteTimeoutMs = 5000;
        private static readonly long StopwatchFreq = Math.Max(1L, Stopwatch.Frequency);
        private static readonly long HeartbeatIntervalTicks = StopwatchFreq * 2L;
        private static readonly long HeartbeatTimeoutTicks = StopwatchFreq * 8L;
        private static readonly long ZombieIdleTicks = StopwatchFreq * 4L;

        private readonly object _queueLock = new object();
        private List<Action> _mainThreadQueue = new List<Action>();
        private List<Action> _mainThreadSwap = new List<Action>();

        private readonly object _recvLock = new object();
        private List<byte[]> _recvQueue = new List<byte[]>();
        private List<byte[]> _recvSwap = new List<byte[]>();
        private byte[] _latestCursorPacket;
        private byte[] _latestPreviewPacket;

        private readonly List<byte[]> _sendQueue = new List<byte[]>();
        private int _sendHead;
        private readonly object _sendLock = new object();

        private volatile TcpListener _listener;
        private volatile TcpClient _peerClient;
        private NetworkStream _peerStream;
        private Thread _acceptThread;
        private Thread _recvThread;
        private Thread _sendThread;

        private volatile bool _running;
        private int _sessionEpoch;
        private long _lastRecvTicks;
        private long _lastPingSentTicks;
        private volatile int _rttMs = -1;
        private volatile int _pendingSendCount;

        public CoopRole Role { get; private set; }
        public string StatusText { get; private set; }
        public string RemoteEndpointText { get; private set; }
        public bool LastDisconnectWasUnexpected { get; private set; }

        public int RttMs
        {
            get { return _rttMs; }
        }

        public int PendingSendCount
        {
            get { return _pendingSendCount; }
        }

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
                            HandleDisconnect("Connection timeout", true);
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
                        HandleDisconnect("Connect failed: " + ex.Message, true);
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
            LastDisconnectWasUnexpected = false;
            _rttMs = -1;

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
                _pendingSendCount = 0;
                Monitor.PulseAll(_sendLock);
            }

            lock (_queueLock)
            {
                _mainThreadQueue.Clear();
            }

            ClearRecvQueues();

            StatusText = "Offline";
        }

        public void Send(byte[] packetPayload)
        {
            if (packetPayload == null || packetPayload.Length == 0)
            {
                return;
            }
            if (packetPayload.Length > MaxPacketBytes)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogWarning("LanTransport.Send dropped oversized packet (" + packetPayload.Length + " bytes, max " + MaxPacketBytes + ").");
                }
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
                if (_peerStream == null || !ReferenceEquals(_peerClient, client)) return;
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
                    _pendingSendCount = _sendQueue.Count - _sendHead;
                    Monitor.PulseAll(_sendLock);
                }
            }

            if (overflow)
            {
                EnqueueMain(delegate()
                {
                    HandleDisconnectForClient(client, "Send buffer overflow (peer stalled)", true);
                });
            }
        }

        public void PumpMainThread()
        {
            List<Action> actionBatch = null;
            lock (_queueLock)
            {
                if (_mainThreadQueue.Count > 0)
                {
                    actionBatch = _mainThreadQueue;
                    _mainThreadQueue = _mainThreadSwap;
                    _mainThreadSwap = actionBatch;
                }
            }

            if (actionBatch != null)
            {
                try
                {
                    for (int i = 0; i < actionBatch.Count; i++)
                    {
                        try
                        {
                            if (actionBatch[i] != null) actionBatch[i]();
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
                finally
                {
                    actionBatch.Clear();
                }
            }

            List<byte[]> pktBatch = null;
            byte[] latestCursor = null;
            byte[] latestPreview = null;
            lock (_recvLock)
            {
                if (_recvQueue.Count > 0)
                {
                    pktBatch = _recvQueue;
                    _recvQueue = _recvSwap;
                    _recvSwap = pktBatch;
                }
                if (_latestCursorPacket != null)
                {
                    latestCursor = _latestCursorPacket;
                    _latestCursorPacket = null;
                }
                if (_latestPreviewPacket != null)
                {
                    latestPreview = _latestPreviewPacket;
                    _latestPreviewPacket = null;
                }
            }

            if (pktBatch != null)
            {
                try
                {
                    for (int i = 0; i < pktBatch.Count; i++)
                    {
                        if (_peerClient == null) break;
                        DispatchRawPacket(pktBatch[i]);
                    }
                }
                finally
                {
                    pktBatch.Clear();
                }
            }

            if (latestCursor != null && _peerClient != null)
            {
                DispatchRawPacket(latestCursor);
            }

            if (latestPreview != null && _peerClient != null)
            {
                DispatchRawPacket(latestPreview);
            }

            TcpClient activePeer = _peerClient;
            if (activePeer != null && _running)
            {
                long nowTicks = Stopwatch.GetTimestamp();
                long lastRecv = Interlocked.Read(ref _lastRecvTicks);
                if (lastRecv > 0 && (nowTicks - lastRecv) > HeartbeatTimeoutTicks)
                {
                    HandleDisconnectForClient(activePeer, "Connection timed out (peer unresponsive)", true);
                }
                else if (_lastPingSentTicks == 0 || (nowTicks - _lastPingSentTicks) >= HeartbeatIntervalTicks)
                {
                    _lastPingSentTicks = nowTicks;
                    Send(PacketCodec.BuildHeartbeatPing(nowTicks));
                }
            }
        }

        private void DispatchRawPacket(byte[] raw)
        {
            if (raw == null || raw.Length < 1) return;
            try
            {
                PacketType type = (PacketType)raw[0];
                using (MemoryStream ms = new MemoryStream(raw, 1, raw.Length - 1, false))
                using (BinaryReader br = new BinaryReader(ms))
                {
                    Action<PacketType, BinaryReader> cb = OnPacketReceived;
                    if (cb != null) cb(type, br);
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("LanTransport packet dispatch exception: " + ex);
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
                        if (existing != null)
                        {
                            if (IsPeerAliveForAccept(existing))
                            {
                                try { incoming.Close(); } catch { }
                                continue;
                            }
                            if (Plugin.Log != null)
                            {
                                Plugin.Log.LogInfo("LanTransport evicting stale/zombie peer for incoming reconnect.");
                            }
                            ClosePeer();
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

        private bool IsPeerAliveForAccept(TcpClient existing)
        {
            if (existing == null || !existing.Connected)
            {
                return false;
            }

            long lastRecv = Interlocked.Read(ref _lastRecvTicks);
            if (lastRecv > 0 && (Stopwatch.GetTimestamp() - lastRecv) > ZombieIdleTicks)
            {
                return false;
            }

            try
            {
                System.Net.Sockets.Socket sock = existing.Client;
                if (sock == null) return false;
                if (sock.Poll(0, SelectMode.SelectRead) && existing.Available == 0)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            return true;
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
            try
            {
                stream.WriteTimeout = WriteTimeoutMs;
            }
            catch { }

            string remote = string.Empty;
            try
            {
                if (client.Client != null && client.Client.RemoteEndPoint != null)
                {
                    remote = client.Client.RemoteEndPoint.ToString();
                }
            }
            catch { }

            long nowTicks = Stopwatch.GetTimestamp();
            lock (_sendLock)
            {
                if (!_running || Thread.VolatileRead(ref _sessionEpoch) != epoch)
                {
                    try { stream.Close(); } catch { }
                    try { client.Close(); } catch { }
                    return;
                }

                _peerClient = client;
                _peerStream = stream;
                _sendQueue.Clear();
                _sendHead = 0;
                _pendingSendCount = 0;
                _rttMs = -1;
                Interlocked.Exchange(ref _lastRecvTicks, nowTicks);
                _lastPingSentTicks = 0;
                Monitor.PulseAll(_sendLock);
            }

            ClearRecvQueues();

            EnqueueMain(delegate()
            {
                if (!IsCurrentPeer(client, epoch)) return;
                LastDisconnectWasUnexpected = false;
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
            byte[] sendBuf = new byte[4096];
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
                            _pendingSendCount = _sendQueue.Count - _sendHead;
                        }
                    }

                    if (payload == null) continue;

                    int len = payload.Length;
                    int totalLen = 4 + len;
                    if (totalLen <= MaxReusableSendBufBytes)
                    {
                        if (sendBuf.Length < totalLen)
                        {
                            int newCap = sendBuf.Length;
                            while (newCap < totalLen && newCap < MaxReusableSendBufBytes)
                            {
                                newCap = newCap <= MaxReusableSendBufBytes / 2 ? newCap * 2 : MaxReusableSendBufBytes;
                            }
                            if (newCap < totalLen) newCap = totalLen;
                            sendBuf = new byte[newCap];
                        }

                        sendBuf[0] = (byte)(len & 0xFF);
                        sendBuf[1] = (byte)((len >> 8) & 0xFF);
                        sendBuf[2] = (byte)((len >> 16) & 0xFF);
                        sendBuf[3] = (byte)((len >> 24) & 0xFF);
                        Buffer.BlockCopy(payload, 0, sendBuf, 4, len);
                        stream.Write(sendBuf, 0, totalLen);
                    }
                    else
                    {
                        byte[] bigBuf = new byte[totalLen];
                        bigBuf[0] = (byte)(len & 0xFF);
                        bigBuf[1] = (byte)((len >> 8) & 0xFF);
                        bigBuf[2] = (byte)((len >> 16) & 0xFF);
                        bigBuf[3] = (byte)((len >> 24) & 0xFF);
                        Buffer.BlockCopy(payload, 0, bigBuf, 4, len);
                        stream.Write(bigBuf, 0, totalLen);
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running && IsCurrentPeer(client, epoch))
                {
                    EnqueueMain(delegate()
                    {
                        if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                        HandleDisconnectForClient(client, "Send failed: " + ex.Message, true);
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
                            HandleDisconnectForClient(client, "Invalid packet length: " + len, true);
                        });
                        return;
                    }

                    byte[] buf = new byte[len];
                    if (!ReadExact(stream, buf, len))
                    {
                        break;
                    }

                    long recvNow = Stopwatch.GetTimestamp();
                    Interlocked.Exchange(ref _lastRecvTicks, recvNow);

                    PacketType pktType = (PacketType)buf[0];
                    if (pktType == PacketType.HeartbeatPing && buf.Length >= 9)
                    {
                        long pingTicks = ReadInt64LE(buf, 1);
                        Send(PacketCodec.BuildHeartbeatPong(pingTicks));
                        continue;
                    }
                    if (pktType == PacketType.HeartbeatPong && buf.Length >= 9)
                    {
                        long sentTicks = ReadInt64LE(buf, 1);
                        long deltaTicks = recvNow - sentTicks;
                        long elapsedMs = deltaTicks > 0 ? ((deltaTicks * 1000L) / StopwatchFreq) : 0L;
                        if (elapsedMs > 99999) elapsedMs = 99999;
                        _rttMs = (int)elapsedMs;
                        continue;
                    }

                    bool recvOverflow = false;
                    lock (_recvLock)
                    {
                        if (!IsCurrentPeer(client, epoch)) break;
                        if (pktType == PacketType.CursorPos)
                        {
                            _latestCursorPacket = buf;
                        }
                        else if (pktType == PacketType.BuildPreview)
                        {
                            _latestPreviewPacket = buf;
                        }
                        else if (_recvQueue.Count >= MaxRecvQueueLimit)
                        {
                            recvOverflow = true;
                        }
                        else
                        {
                            _recvQueue.Add(buf);
                        }
                    }

                    if (recvOverflow)
                    {
                        EnqueueMain(delegate()
                        {
                            if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                            HandleDisconnectForClient(client, "Receive queue overflow", true);
                        });
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running && IsCurrentPeer(client, epoch))
                {
                    EnqueueMain(delegate()
                    {
                        if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                        HandleDisconnectForClient(client, "Connection lost: " + ex.Message, true);
                    });
                    return;
                }
            }

            if (_running && IsCurrentPeer(client, epoch))
            {
                EnqueueMain(delegate()
                {
                    if (Thread.VolatileRead(ref _sessionEpoch) != epoch) return;
                    HandleDisconnectForClient(client, "Friend disconnected", true);
                });
            }
        }

        private static long ReadInt64LE(byte[] buf, int offset)
        {
            ulong u =
                ((ulong)buf[offset])
                | ((ulong)buf[offset + 1] << 8)
                | ((ulong)buf[offset + 2] << 16)
                | ((ulong)buf[offset + 3] << 24)
                | ((ulong)buf[offset + 4] << 32)
                | ((ulong)buf[offset + 5] << 40)
                | ((ulong)buf[offset + 6] << 48)
                | ((ulong)buf[offset + 7] << 56);
            return (long)u;
        }

        private bool IsCurrentPeer(TcpClient client, int epoch)
        {
            return Thread.VolatileRead(ref _sessionEpoch) == epoch && ReferenceEquals(_peerClient, client);
        }

        private void HandleDisconnectForClient(TcpClient client, string reason, bool unexpected)
        {
            if (client != null && !ReferenceEquals(_peerClient, client))
            {
                return;
            }
            HandleDisconnect(reason, unexpected);
        }

        private void HandleDisconnect(string reason, bool unexpected)
        {
            LastDisconnectWasUnexpected = unexpected;
            _rttMs = -1;
            ClosePeer();
            ClearRecvQueues();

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
                _pendingSendCount = 0;
                Interlocked.Exchange(ref _lastRecvTicks, 0);
                Monitor.PulseAll(_sendLock);
            }
        }

        private void ClearRecvQueues()
        {
            lock (_recvLock)
            {
                _recvQueue.Clear();
                _latestCursorPacket = null;
                _latestPreviewPacket = null;
            }
        }

        private static void TryEnableKeepAlive(TcpClient client)
        {
            try
            {
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            }
            catch { }

            try
            {
                byte[] inOptionValues = new byte[12];
                WriteUInt32LE(inOptionValues, 0, 1u);
                WriteUInt32LE(inOptionValues, 4, 5000u);
                WriteUInt32LE(inOptionValues, 8, 1000u);
                client.Client.IOControl(IOControlCode.KeepAliveValues, inOptionValues, null);
            }
            catch { }
        }

        private static void WriteUInt32LE(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
            buf[offset + 2] = (byte)((val >> 16) & 0xFF);
            buf[offset + 3] = (byte)((val >> 24) & 0xFF);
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
