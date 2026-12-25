using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using BcpLanCoop;
using BcpLanCoop.Net;
using UnityEngine;

namespace BcpLanCoop.Tests
{
    internal static class Program
    {
        private static string[] _probeDirs;

        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0)
            {
                _probeDirs = args;
            }
            else
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                _probeDirs = new string[]
                {
                    exeDir,
                    @"D:\SteamLibrary\steamapps\common\Bridge Constructor Portal\Bridge_Constructor_Portal_Data\Managed",
                    @"D:\SteamLibrary\steamapps\common\Bridge Constructor Portal\BepInEx\core"
                };
            }

            AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;

            try
            {
                return TestRunner.RunAll();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FATAL TEST ERROR: " + ex);
                return 1;
            }
        }

        private static Assembly ResolveAssembly(object sender, ResolveEventArgs args)
        {
            try
            {
                AssemblyName requested = new AssemblyName(args.Name);
                string fileName = requested.Name + ".dll";
                if (_probeDirs != null)
                {
                    for (int i = 0; i < _probeDirs.Length; i++)
                    {
                        string dir = _probeDirs[i];
                        if (string.IsNullOrEmpty(dir)) continue;
                        string candidate = Path.Combine(dir, fileName);
                        if (File.Exists(candidate))
                        {
                            return Assembly.LoadFrom(candidate);
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }

    internal static class TestRunner
    {
        private static int _passed;
        private static int _failed;

        public static int RunAll()
        {
            Run("PacketCodec_AllRoundTrips", TestPacketCodecRoundTrips);
            Run("PacketCodec_BoundsValidation", TestPacketCodecBounds);
            Run("LanTransport_LoopbackAndCoalescing", TestLanTransportLoopback);
            Run("LanDiscovery_BeaconSelfFilterAndStress", TestLanDiscovery);
            Run("CoopSession_HashAndGeometryHelpers", TestCoopSessionMathHelpers);

            Console.WriteLine("Summary: " + _passed + " passed, " + _failed + " failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                test();
                sw.Stop();
                _passed++;
                Console.WriteLine("[PASS] " + name + " (" + sw.ElapsedMilliseconds + " ms)");
            }
            catch (Exception ex)
            {
                sw.Stop();
                _failed++;
                Console.Error.WriteLine("[FAIL] " + name + " (" + sw.ElapsedMilliseconds + " ms): " + ex);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception("Assertion failed: " + message);
            }
        }

        private static void AssertFloatNear(float actual, float expected, float eps, string message)
        {
            if (Math.Abs(actual - expected) > eps)
            {
                throw new Exception("Assertion failed (" + message + "): expected " + expected + ", got " + actual);
            }
        }

        private static void AssertThrows<TEx>(Action action, string message) where TEx : Exception
        {
            try
            {
                action();
            }
            catch (TEx)
            {
                return;
            }
            throw new Exception("Expected exception " + typeof(TEx).Name + " was not thrown: " + message);
        }

        private static BinaryReader OpenBody(byte[] packet, PacketType expectedType)
        {
            Assert(packet != null && packet.Length >= 1, "Packet non-empty");
            Assert((PacketType)packet[0] == expectedType, "PacketType mismatch: expected " + expectedType + ", got " + (PacketType)packet[0]);
            MemoryStream ms = new MemoryStream(packet, 1, packet.Length - 1, false);
            return new BinaryReader(ms);
        }

        private static void TestPacketCodecRoundTrips()
        {
            // Hello
            byte[] helloPkt = PacketCodec.BuildHello(
                "Chell",
                true,
                new string[] { "Chamber01", "Chamber02" },
                new string[] { "PkgA" },
                "Chamber02",
                3,
                1);
            using (BinaryReader br = OpenBody(helloPkt, PacketType.Hello))
            {
                int proto;
                string name;
                bool isHost;
                List<string> targets;
                List<string> pkgs;
                string lvl;
                int st;
                int diff;
                PacketCodec.ReadHello(br, out proto, out name, out isHost, out targets, out pkgs, out lvl, out st, out diff);
                Assert(proto == PacketCodec.ProtocolVersion, "Hello protocolVersion");
                Assert(name == "Chell", "Hello name");
                Assert(isHost, "Hello isHost");
                Assert(targets.Count == 2 && targets[1] == "Chamber02", "Hello targets");
                Assert(pkgs.Count == 1 && pkgs[0] == "PkgA", "Hello packages");
                Assert(lvl == "Chamber02" && st == 3 && diff == 1, "Hello state");
            }

            // EnterLevel
            byte[] enterPkt = PacketCodec.BuildEnterLevel("Chamber_19");
            using (BinaryReader br = OpenBody(enterPkt, PacketType.EnterLevel))
            {
                Assert(br.ReadString() == "Chamber_19", "EnterLevel name");
            }

            // BytesPacket
            byte[] rawPayload = new byte[] { 1, 2, 3, 250, 255 };
            byte[] bytesPkt = PacketCodec.BuildBytesPacket(PacketType.BridgeSnapshot, 77, rawPayload);
            using (BinaryReader br = OpenBody(bytesPkt, PacketType.BridgeSnapshot))
            {
                int seq;
                byte[] outPayload;
                PacketCodec.ReadBytesPacket(br, out seq, out outPayload);
                Assert(seq == 77, "BytesPacket seq");
                Assert(outPayload.Length == rawPayload.Length && outPayload[4] == 255, "BytesPacket payload");
            }

            // StateCommand
            byte[] statePkt = PacketCodec.BuildStateCommand(4, 2, true);
            using (BinaryReader br = OpenBody(statePkt, PacketType.StateCommand))
            {
                int st;
                int diff;
                bool reset;
                PacketCodec.ReadStateCommand(br, out st, out diff, out reset);
                Assert(st == 4 && diff == 2 && reset, "StateCommand values");
            }

            // CursorPos
            byte[] curPkt = PacketCodec.BuildCursorPos(-12.5f, 34.25f, true);
            using (BinaryReader br = OpenBody(curPkt, PacketType.CursorPos))
            {
                float wx;
                float wy;
                bool vis;
                PacketCodec.ReadCursorPos(br, out wx, out wy, out vis);
                AssertFloatNear(wx, -12.5f, 1e-5f, "CursorPos wx");
                AssertFloatNear(wy, 34.25f, 1e-5f, "CursorPos wy");
                Assert(vis, "CursorPos visible");
            }

            // BridgeDelta
            LinkRecord l1 = new LinkRecord { Type = BridgeLinkType.Steel, FromX = 1f, FromY = 2f, ToX = 3f, ToY = 4f, TrackMode = BuildTrackMode.Track };
            LinkRecord l2 = new LinkRecord { Type = BridgeLinkType.Cable, FromX = -1f, FromY = 5f, ToX = 0f, ToY = 8f, TrackMode = BuildTrackMode.NoTrack };
            byte[] deltaPkt = PacketCodec.BuildBridgeDelta(new LinkRecord[] { l1 }, new LinkRecord[] { l2 }, 15, 0xDEADBEEFu);
            using (BinaryReader br = OpenBody(deltaPkt, PacketType.BridgeDelta))
            {
                List<LinkRecord> added;
                List<LinkRecord> removed;
                int expectedCount;
                uint stateHash;
                PacketCodec.ReadBridgeDelta(br, out added, out removed, out expectedCount, out stateHash);
                Assert(added.Count == 1 && added[0].Type == BridgeLinkType.Steel && added[0].TrackMode == BuildTrackMode.Track, "BridgeDelta added");
                Assert(removed.Count == 1 && removed[0].Type == BridgeLinkType.Cable, "BridgeDelta removed");
                Assert(expectedCount == 15 && stateHash == 0xDEADBEEFu, "BridgeDelta hash/count");
            }

            // CursorIcon
            byte[] iconPkt = PacketCodec.BuildCursorIcon(
                new byte[][] { new byte[] { 10, 20, 30 }, new byte[] { 40, 50 } },
                new int[] { 0, 1, 0 },
                new float[] { 0.1f, 0.2f, 0.15f },
                32,
                16f,
                12f);
            using (BinaryReader br = OpenBody(iconPkt, PacketType.CursorIcon))
            {
                List<byte[]> frames;
                List<int> seq;
                List<float> durs;
                int sz;
                float hx;
                float hy;
                PacketCodec.ReadCursorIcon(br, out frames, out seq, out durs, out sz, out hx, out hy);
                Assert(frames.Count == 2 && frames[0].Length == 3 && frames[1][1] == 50, "CursorIcon frames");
                Assert(seq.Count == 3 && seq[1] == 1, "CursorIcon seq");
                Assert(durs.Count == 3 && Math.Abs(durs[2] - 0.15f) < 1e-5f, "CursorIcon durs");
                Assert(sz == 32 && Math.Abs(hx - 16f) < 1e-5f && Math.Abs(hy - 12f) < 1e-5f, "CursorIcon meta");
            }

            // BuildPreview
            GhostLinkRecord g1 = new GhostLinkRecord { Type = BridgeLinkType.Steel, IsTrack = true, IsValid = true, FromX = 0.5f, FromY = 1.5f, ToX = 2.5f, ToY = 3.5f };
            GhostLinkRecord g2 = new GhostLinkRecord { Type = BridgeLinkType.Cable, IsTrack = false, IsValid = false, FromX = -2f, FromY = 4f, ToX = 6f, ToY = -1f };
            byte[] previewPkt = PacketCodec.BuildBuildPreview(new GhostLinkRecord[] { g1, g2 });
            using (BinaryReader br = OpenBody(previewPkt, PacketType.BuildPreview))
            {
                List<GhostLinkRecord> links;
                PacketCodec.ReadBuildPreview(br, out links);
                Assert(links.Count == 2, "BuildPreview count");
                Assert(links[0].IsTrack && links[0].IsValid && Math.Abs(links[0].ToY - 3.5f) < 1e-5f, "BuildPreview[0]");
                Assert(!links[1].IsTrack && !links[1].IsValid && links[1].Type == BridgeLinkType.Cable, "BuildPreview[1]");
            }

            // SimSpeed
            byte[] speedPkt = PacketCodec.BuildSimSpeed(5);
            using (BinaryReader br = OpenBody(speedPkt, PacketType.SimSpeed))
            {
                Assert(PacketCodec.ReadSimSpeed(br) == 5, "SimSpeed");
            }

            // HeartbeatPing & HeartbeatPong
            long ticks = 638700000001234567L;
            using (BinaryReader br = OpenBody(PacketCodec.BuildHeartbeatPing(ticks), PacketType.HeartbeatPing))
            {
                Assert(PacketCodec.ReadHeartbeatPing(br) == ticks, "HeartbeatPing");
            }
            using (BinaryReader br = OpenBody(PacketCodec.BuildHeartbeatPong(ticks), PacketType.HeartbeatPong))
            {
                Assert(PacketCodec.ReadHeartbeatPong(br) == ticks, "HeartbeatPong");
            }

            // PlayerName
            using (BinaryReader br = OpenBody(PacketCodec.BuildPlayerName("Atlas"), PacketType.PlayerName))
            {
                Assert(PacketCodec.ReadPlayerName(br) == "Atlas", "PlayerName");
            }

            // WorldPing
            using (BinaryReader br = OpenBody(PacketCodec.BuildWorldPing(9.25f, -4.75f), PacketType.WorldPing))
            {
                float wx;
                float wy;
                PacketCodec.ReadWorldPing(br, out wx, out wy);
                AssertFloatNear(wx, 9.25f, 1e-5f, "WorldPing wx");
                AssertFloatNear(wy, -4.75f, 1e-5f, "WorldPing wy");
            }

            // PauseCommand
            using (BinaryReader br = OpenBody(PacketCodec.BuildPauseCommand(true, false), PacketType.PauseCommand))
            {
                bool paused;
                bool reset;
                PacketCodec.ReadPauseCommand(br, out paused, out reset);
                Assert(paused && !reset, "PauseCommand(true, false)");
            }
            using (BinaryReader br = OpenBody(PacketCodec.BuildPauseCommand(false, true), PacketType.PauseCommand))
            {
                bool paused;
                bool reset;
                PacketCodec.ReadPauseCommand(br, out paused, out reset);
                Assert(!paused && reset, "PauseCommand(false, true)");
            }
        }

        private static void TestPacketCodecBounds()
        {
            // Negative / oversized ReadBytesPacket
            AssertThrows<InvalidDataException>(delegate()
            {
                byte[] bad = WriteRaw(delegate(BinaryWriter bw) { bw.Write(1); bw.Write(-1); });
                using (BinaryReader br = new BinaryReader(new MemoryStream(bad)))
                {
                    int s; byte[] p;
                    PacketCodec.ReadBytesPacket(br, out s, out p);
                }
            }, "ReadBytesPacket negative len");

            AssertThrows<InvalidDataException>(delegate()
            {
                byte[] bad = WriteRaw(delegate(BinaryWriter bw) { bw.Write(1); bw.Write(PacketCodec.MaxBytesPayload + 1); });
                using (BinaryReader br = new BinaryReader(new MemoryStream(bad)))
                {
                    int s; byte[] p;
                    PacketCodec.ReadBytesPacket(br, out s, out p);
                }
            }, "ReadBytesPacket oversized len");

            // Oversized BridgeDelta link count
            AssertThrows<InvalidDataException>(delegate()
            {
                byte[] bad = WriteRaw(delegate(BinaryWriter bw) { bw.Write(PacketCodec.MaxLinksPerPacket + 1); });
                using (BinaryReader br = new BinaryReader(new MemoryStream(bad)))
                {
                    List<LinkRecord> a; List<LinkRecord> r; int c; uint h;
                    PacketCodec.ReadBridgeDelta(br, out a, out r, out c, out h);
                }
            }, "ReadBridgeDelta oversized links");

            // Oversized BuildPreview count
            AssertThrows<InvalidDataException>(delegate()
            {
                byte[] bad = WriteRaw(delegate(BinaryWriter bw) { bw.Write(PacketCodec.MaxGhostLinks + 1); });
                using (BinaryReader br = new BinaryReader(new MemoryStream(bad)))
                {
                    List<GhostLinkRecord> links;
                    PacketCodec.ReadBuildPreview(br, out links);
                }
            }, "ReadBuildPreview oversized ghosts");

            // Negative BuildPreview count
            AssertThrows<InvalidDataException>(delegate()
            {
                byte[] bad = WriteRaw(delegate(BinaryWriter bw) { bw.Write(-5); });
                using (BinaryReader br = new BinaryReader(new MemoryStream(bad)))
                {
                    List<GhostLinkRecord> links;
                    PacketCodec.ReadBuildPreview(br, out links);
                }
            }, "ReadBuildPreview negative ghosts");

            // Oversized CursorIcon frame count
            AssertThrows<InvalidDataException>(delegate()
            {
                byte[] bad = WriteRaw(delegate(BinaryWriter bw) { bw.Write(PacketCodec.MaxCursorFrames + 1); });
                using (BinaryReader br = new BinaryReader(new MemoryStream(bad)))
                {
                    List<byte[]> f; List<int> s; List<float> d; int sz; float hx; float hy;
                    PacketCodec.ReadCursorIcon(br, out f, out s, out d, out sz, out hx, out hy);
                }
            }, "ReadCursorIcon oversized frames");
        }

        private static byte[] WriteRaw(Action<BinaryWriter> write)
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                write(bw);
                bw.Flush();
                return ms.ToArray();
            }
        }

        private static int GetFreeTcpPort()
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static bool WaitUntil(Func<bool> cond, Action pump, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (pump != null) pump();
                if (cond()) return true;
                Thread.Sleep(10);
            }
            if (pump != null) pump();
            return cond();
        }

        private static void TestLanTransportLoopback()
        {
            int port = GetFreeTcpPort();
            LanTransport host = new LanTransport();
            LanTransport client = new LanTransport();
            LanTransport client2 = new LanTransport();

            try
            {
                Assert(host.RttMs == -1 && client.RttMs == -1, "Initial RttMs should be -1");

                int hostCursorCount = 0;
                float lastCursorX = -1f;
                int hostPreviewCount = 0;
                int lastPreviewLen = -1;
                string lastPlayerName = null;
                float pingX = 0f;
                float pingY = 0f;
                bool gotWorldPing = false;
                bool gotPause = false;
                bool pauseVal = false;
                bool pauseReset = false;
                byte[] bigReceived = null;

                host.OnPacketReceived += delegate(PacketType type, BinaryReader br)
                {
                    if (type == PacketType.CursorPos)
                    {
                        float wx; float wy; bool vis;
                        PacketCodec.ReadCursorPos(br, out wx, out wy, out vis);
                        hostCursorCount++;
                        lastCursorX = wx;
                    }
                    else if (type == PacketType.BuildPreview)
                    {
                        List<GhostLinkRecord> links;
                        PacketCodec.ReadBuildPreview(br, out links);
                        hostPreviewCount++;
                        lastPreviewLen = links.Count;
                    }
                    else if (type == PacketType.PlayerName)
                    {
                        lastPlayerName = PacketCodec.ReadPlayerName(br);
                    }
                    else if (type == PacketType.WorldPing)
                    {
                        PacketCodec.ReadWorldPing(br, out pingX, out pingY);
                        gotWorldPing = true;
                    }
                    else if (type == PacketType.PauseCommand)
                    {
                        PacketCodec.ReadPauseCommand(br, out pauseVal, out pauseReset);
                        gotPause = true;
                    }
                    else if (type == PacketType.BridgeSnapshot)
                    {
                        int seq;
                        PacketCodec.ReadBytesPacket(br, out seq, out bigReceived);
                    }
                };

                host.StartHost(port);
                client.ConnectToHost("127.0.0.1", port);

                Action pumpBoth = delegate()
                {
                    host.PumpMainThread();
                    client.PumpMainThread();
                };

                Assert(WaitUntil(delegate() { return host.IsPeerConnected && client.IsPeerConnected; }, pumpBoth, 5000), "Loopback connect");

                // Verify immediate initial heartbeat produces RttMs >= 0 rapidly (well under 2s interval)
                Assert(WaitUntil(delegate() { return host.RttMs >= 0 && client.RttMs >= 0; }, pumpBoth, 1500), "Immediate heartbeat RTT >= 0");

                // 50-packet CursorPos coalescing + BuildPreview coalescing + control packets
                for (int i = 0; i < 50; i++)
                {
                    client.Send(PacketCodec.BuildCursorPos((float)i, (float)i, true));
                }
                for (int i = 1; i <= 20; i++)
                {
                    GhostLinkRecord[] arr = new GhostLinkRecord[i % 5 + 1];
                    arr[0] = new GhostLinkRecord { Type = BridgeLinkType.Steel, IsTrack = true, IsValid = true, FromX = i, FromY = 0f, ToX = i + 1f, ToY = 1f };
                    client.Send(PacketCodec.BuildBuildPreview(arr));
                }
                client.Send(PacketCodec.BuildWorldPing(11.5f, -22.5f));
                client.Send(PacketCodec.BuildPauseCommand(true, false));

                // Oversized (>64 KB) single-frame round-trip
                byte[] bigPayload = new byte[100 * 1024];
                for (int i = 0; i < bigPayload.Length; i++) bigPayload[i] = (byte)(i * 31 + 7);
                client.Send(PacketCodec.BuildBytesPacket(PacketType.BridgeSnapshot, 99, bigPayload));

                // Sentinel packet after all sends so we know ReceiveLoop processed the entire burst before pumping
                client.Send(PacketCodec.BuildPlayerName("P-Body"));

                Thread.Sleep(120);
                Assert(WaitUntil(delegate() { return lastPlayerName == "P-Body"; }, pumpBoth, 5000), "Sentinel PlayerName received");

                Assert(hostCursorCount >= 1 && hostCursorCount < 50, "CursorPos coalesced (got " + hostCursorCount + ")");
                AssertFloatNear(lastCursorX, 49f, 1e-4f, "Latest CursorPos preserved");
                Assert(hostPreviewCount >= 1 && hostPreviewCount < 20, "BuildPreview coalesced (got " + hostPreviewCount + ")");
                Assert(lastPreviewLen == (20 % 5 + 1), "Latest BuildPreview preserved");
                Assert(gotWorldPing && Math.Abs(pingX - 11.5f) < 1e-4f && Math.Abs(pingY + 22.5f) < 1e-4f, "WorldPing received");
                Assert(gotPause && pauseVal && !pauseReset, "PauseCommand received");
                Assert(bigReceived != null && bigReceived.Length == bigPayload.Length, "Large payload length");
                for (int i = 0; i < bigPayload.Length; i++)
                {
                    if (bigReceived[i] != bigPayload[i])
                    {
                        throw new Exception("Large payload byte mismatch at " + i);
                    }
                }

                // Unexpected disconnect flag + manual Stop() reset + host reconnect
                client.Stop();
                Assert(!client.LastDisconnectWasUnexpected, "Manual Stop resets LastDisconnectWasUnexpected");
                Assert(client.RttMs == -1, "Manual Stop resets RttMs to -1");

                Assert(WaitUntil(delegate() { return !host.IsPeerConnected; }, delegate() { host.PumpMainThread(); }, 5000), "Host detects client disconnect");
                Assert(host.LastDisconnectWasUnexpected, "Host marks remote drop as unexpected");

                // Reconnect second client to still-running host
                lastPlayerName = null;
                client2.ConnectToHost("127.0.0.1", port);
                Action pumpReconnect = delegate()
                {
                    host.PumpMainThread();
                    client2.PumpMainThread();
                };
                Assert(WaitUntil(delegate() { return host.IsPeerConnected && client2.IsPeerConnected; }, pumpReconnect, 5000), "Host accepts reconnect");
                client2.Send(PacketCodec.BuildPlayerName("Reconnected"));
                Assert(WaitUntil(delegate() { return lastPlayerName == "Reconnected"; }, pumpReconnect, 5000), "Reconnected packet received");

                // Drop host and check client2 sees unexpected disconnect
                host.Stop();
                Assert(WaitUntil(delegate() { return !client2.IsPeerConnected; }, delegate() { client2.PumpMainThread(); }, 5000), "Client2 detects host stop");
                Assert(client2.LastDisconnectWasUnexpected, "Client2 marks host drop as unexpected");
                client2.Stop();
                Assert(!client2.LastDisconnectWasUnexpected, "Client2 manual Stop clears unexpected flag");
            }
            finally
            {
                host.Stop();
                client.Stop();
                client2.Stop();
            }
        }

        private static void TestLanDiscovery()
        {
            LanDiscovery hostDisc = new LanDiscovery();
            LanDiscovery clientDisc = new LanDiscovery();
            int testPort = 27891;

            try
            {
                hostDisc.StartHostBeacon(testPort, "ApertureHost", "Chamber_07");
                hostDisc.StartDiscovery();
                clientDisc.StartDiscovery();

                DiscoveredHost found = null;
                bool discovered = WaitUntil(delegate()
                {
                    List<DiscoveredHost> hosts = clientDisc.GetDiscoveredHosts();
                    for (int i = 0; i < hosts.Count; i++)
                    {
                        if (hosts[i].TcpPort == testPort && hosts[i].HostName == "ApertureHost")
                        {
                            found = hosts[i];
                            return true;
                        }
                    }
                    return false;
                }, null, 4000);

                Assert(discovered && found != null, "Second LanDiscovery instance discovers host beacon");
                Assert(found.LevelName == "Chamber_07", "Discovered level name matches");

                // Self-beacon filtering on hostDisc
                List<DiscoveredHost> selfHosts = hostDisc.GetDiscoveredHosts();
                for (int i = 0; i < selfHosts.Count; i++)
                {
                    Assert(!(selfHosts[i].TcpPort == testPort && selfHosts[i].HostName == "ApertureHost"),
                        "Host LanDiscovery must filter out its own beacon");
                }

                // Rapid start/stop stress
                for (int i = 0; i < 12; i++)
                {
                    hostDisc.StopHostBeacon();
                    hostDisc.StartHostBeacon(testPort, "StressHost", "Lvl" + i);
                    clientDisc.StopDiscovery();
                    clientDisc.StartDiscovery();
                }

                hostDisc.StopAll();
                clientDisc.StopAll();
                Assert(!hostDisc.IsBeaconRunning && !hostDisc.IsDiscoveryRunning, "hostDisc stopped cleanly");
                Assert(!clientDisc.IsBeaconRunning && !clientDisc.IsDiscoveryRunning, "clientDisc stopped cleanly");
            }
            finally
            {
                hostDisc.StopAll();
                clientDisc.StopAll();
            }
        }

        private static void TestCoopSessionMathHelpers()
        {
            Type sessionType = typeof(CoopSession);

            // ComputeBridgeStateHash
            MethodInfo hashMethod = sessionType.GetMethod("ComputeBridgeStateHash", BindingFlags.NonPublic | BindingFlags.Static);
            Assert(hashMethod != null, "ComputeBridgeStateHash method found");

            LinkRecord a = new LinkRecord { Type = BridgeLinkType.Steel, FromX = 1.0f, FromY = 2.0f, ToX = 4.0f, ToY = 5.0f, TrackMode = BuildTrackMode.Track };
            LinkRecord b = new LinkRecord { Type = BridgeLinkType.Cable, FromX = -3.0f, FromY = 0.5f, ToX = 1.0f, ToY = 2.0f, TrackMode = BuildTrackMode.NoTrack };
            LinkRecord aSwapped = new LinkRecord { Type = BridgeLinkType.Steel, FromX = 4.0f, FromY = 5.0f, ToX = 1.0f, ToY = 2.0f, TrackMode = BuildTrackMode.Track };
            LinkRecord aDifferentMode = new LinkRecord { Type = BridgeLinkType.Steel, FromX = 1.0f, FromY = 2.0f, ToX = 4.0f, ToY = 5.0f, TrackMode = BuildTrackMode.NoTrack };

            uint hEmpty = (uint)hashMethod.Invoke(null, new object[] { new List<LinkRecord>() });
            uint hAB = (uint)hashMethod.Invoke(null, new object[] { new List<LinkRecord> { a, b } });
            uint hBA = (uint)hashMethod.Invoke(null, new object[] { new List<LinkRecord> { b, a } });
            uint hSwapped = (uint)hashMethod.Invoke(null, new object[] { new List<LinkRecord> { b, aSwapped } });
            uint hDiff = (uint)hashMethod.Invoke(null, new object[] { new List<LinkRecord> { aDifferentMode, b } });

            Assert(hEmpty == 0u, "Empty bridge hash is 0");
            Assert(hAB != 0u, "Non-empty bridge hash non-zero");
            Assert(hAB == hBA, "Bridge hash is order-independent");
            Assert(hAB == hSwapped, "Bridge hash is endpoint-swap invariant");
            Assert(hAB != hDiff, "Bridge hash distinguishes TrackMode");

            // SegmentsCrossOrOverlap
            MethodInfo crossMethod = sessionType.GetMethod("SegmentsCrossOrOverlap", BindingFlags.NonPublic | BindingFlags.Static);
            Assert(crossMethod != null, "SegmentsCrossOrOverlap method found");

            bool crossing = (bool)crossMethod.Invoke(null, new object[] { new Vector2(0f, 0f), new Vector2(2f, 2f), new Vector2(0f, 2f), new Vector2(2f, 0f) });
            bool parallel = (bool)crossMethod.Invoke(null, new object[] { new Vector2(0f, 0f), new Vector2(2f, 0f), new Vector2(0f, 1f), new Vector2(2f, 1f) });
            bool sharedCorner = (bool)crossMethod.Invoke(null, new object[] { new Vector2(0f, 0f), new Vector2(2f, 0f), new Vector2(0f, 0f), new Vector2(0f, 2f) });
            bool collinearOverlap = (bool)crossMethod.Invoke(null, new object[] { new Vector2(0f, 0f), new Vector2(2f, 0f), new Vector2(0f, 0f), new Vector2(1f, 0f) });

            Assert(crossing, "Crossing X segments detected");
            Assert(!parallel, "Parallel disjoint segments do not cross");
            Assert(!sharedCorner, "Shared-endpoint perpendicular segments do not cross");
            Assert(collinearOverlap, "Shared-endpoint collinear overlapping segments detected");
        }
    }
}
