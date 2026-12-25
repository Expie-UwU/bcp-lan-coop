using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BcpLanCoop.Net
{
    public enum PacketType : byte
    {
        Hello = 1,
        EnterLevel = 2,
        ExitToMenu = 3,
        RequestSync = 4,
        BridgeSnapshot = 5,
        EditorObjectsSnapshot = 6,
        StateCommand = 7,
        CursorPos = 8,
        BridgeDelta = 9,
        CursorIcon = 10,
        BuildPreview = 11,
        SimSpeed = 12,
        HeartbeatPing = 13,
        HeartbeatPong = 14,
        PlayerName = 15,
        WorldPing = 16,
        PauseCommand = 17
    }

    public struct LinkRecord
    {
        public BridgeLinkType Type;
        public float FromX;
        public float FromY;
        public float ToX;
        public float ToY;
        public BuildTrackMode TrackMode;
    }

    public struct GhostLinkRecord
    {
        public BridgeLinkType Type;
        public bool IsTrack;
        public bool IsValid;
        public float FromX;
        public float FromY;
        public float ToX;
        public float ToY;
    }

    public static class PacketCodec
    {
        public const int ProtocolVersion = 6;
        public const int MaxBytesPayload = 8 * 1024 * 1024;
        public const int MaxLinksPerPacket = 16384;
        public const int MaxStringsPerPacket = 16384;
        public const int MaxCursorTotalBytes = 1024 * 1024;
        public const int MaxCursorFrames = 60;
        public const int MaxCursorSteps = 256;
        public const int MaxGhostLinks = 64;

        public static byte[] Build(PacketType type, Action<BinaryWriter> writeBody)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (BinaryWriter bw = new BinaryWriter(ms, Encoding.UTF8))
                {
                    bw.Write((byte)type);
                    if (writeBody != null)
                    {
                        writeBody(bw);
                    }
                    bw.Flush();
                    return ms.ToArray();
                }
            }
        }

        public static byte[] BuildHello(
            string playerName,
            bool isHost,
            IList<string> unlockedTargets,
            IList<string> unlockedPackages,
            string currentLevelName,
            int levelState,
            int driveDifficulty)
        {
            return Build(PacketType.Hello, delegate(BinaryWriter bw)
            {
                bw.Write(ProtocolVersion);
                bw.Write(playerName ?? string.Empty);
                bw.Write(isHost);
                WriteStringList(bw, unlockedTargets);
                WriteStringList(bw, unlockedPackages);
                bw.Write(currentLevelName ?? string.Empty);
                bw.Write(levelState);
                bw.Write(driveDifficulty);
            });
        }

        public static void ReadHello(
            BinaryReader br,
            out int protocolVersion,
            out string playerName,
            out bool isHost,
            out List<string> unlockedTargets,
            out List<string> unlockedPackages,
            out string currentLevelName,
            out int levelState,
            out int driveDifficulty)
        {
            protocolVersion = br.ReadInt32();
            playerName = br.ReadString();
            isHost = br.ReadBoolean();
            unlockedTargets = ReadStringList(br);
            unlockedPackages = ReadStringList(br);
            currentLevelName = br.ReadString();
            levelState = br.ReadInt32();
            driveDifficulty = br.ReadInt32();
        }

        public static byte[] BuildEnterLevel(string levelName)
        {
            return Build(PacketType.EnterLevel, delegate(BinaryWriter bw)
            {
                bw.Write(levelName ?? string.Empty);
            });
        }

        public static byte[] BuildEmpty(PacketType type)
        {
            return Build(type, null);
        }

        public static byte[] BuildBytesPacket(PacketType type, int seq, byte[] payload)
        {
            byte[] safePayload = payload ?? new byte[0];
            return Build(type, delegate(BinaryWriter bw)
            {
                bw.Write(seq);
                bw.Write(safePayload.Length);
                if (safePayload.Length > 0)
                {
                    bw.Write(safePayload);
                }
            });
        }

        public static void ReadBytesPacket(BinaryReader br, out int seq, out byte[] payload)
        {
            seq = br.ReadInt32();
            int len = br.ReadInt32();
            if (len < 0 || len > MaxBytesPayload)
            {
                throw new InvalidDataException("Invalid byte payload length: " + len);
            }
            payload = len == 0 ? new byte[0] : br.ReadBytes(len);
            if (payload.Length != len)
            {
                throw new EndOfStreamException("Truncated byte payload");
            }
        }

        public static byte[] BuildStateCommand(int levelState, int difficulty, bool reset)
        {
            return Build(PacketType.StateCommand, delegate(BinaryWriter bw)
            {
                bw.Write(levelState);
                bw.Write(difficulty);
                bw.Write(reset);
            });
        }

        public static void ReadStateCommand(BinaryReader br, out int levelState, out int difficulty, out bool reset)
        {
            levelState = br.ReadInt32();
            difficulty = br.ReadInt32();
            reset = br.ReadBoolean();
        }

        public static byte[] BuildCursorPos(float worldX, float worldY, bool visible)
        {
            byte[] buf = new byte[10];
            buf[0] = (byte)PacketType.CursorPos;
            WriteSingleLE(buf, 1, worldX);
            WriteSingleLE(buf, 5, worldY);
            buf[9] = visible ? (byte)1 : (byte)0;
            return buf;
        }

        public static void ReadCursorPos(BinaryReader br, out float worldX, out float worldY, out bool visible)
        {
            worldX = br.ReadSingle();
            worldY = br.ReadSingle();
            visible = br.ReadBoolean();
        }

        public static byte[] BuildBridgeDelta(IList<LinkRecord> added, IList<LinkRecord> removed, int expectedLinkCount, uint stateHash)
        {
            return Build(PacketType.BridgeDelta, delegate(BinaryWriter bw)
            {
                WriteLinkList(bw, added);
                WriteLinkList(bw, removed);
                bw.Write(expectedLinkCount);
                bw.Write(stateHash);
            });
        }

        public static void ReadBridgeDelta(
            BinaryReader br,
            out List<LinkRecord> added,
            out List<LinkRecord> removed,
            out int expectedLinkCount,
            out uint stateHash)
        {
            added = ReadLinkList(br);
            removed = ReadLinkList(br);
            expectedLinkCount = br.ReadInt32();
            stateHash = br.ReadUInt32();
        }

        public static byte[] BuildCursorIcon(
            IList<byte[]> pngFrames,
            IList<int> sequence,
            IList<float> stepDurations,
            int size,
            float hotspotX,
            float hotspotY)
        {
            return Build(PacketType.CursorIcon, delegate(BinaryWriter bw)
            {
                int frameCount = pngFrames != null ? pngFrames.Count : 0;
                bw.Write(frameCount);
                for (int i = 0; i < frameCount; i++)
                {
                    byte[] frame = pngFrames[i] ?? new byte[0];
                    bw.Write(frame.Length);
                    if (frame.Length > 0)
                    {
                        bw.Write(frame);
                    }
                }

                int seqCount = sequence != null ? sequence.Count : 0;
                bw.Write(seqCount);
                for (int i = 0; i < seqCount; i++)
                {
                    bw.Write(sequence[i]);
                }

                int durCount = stepDurations != null ? stepDurations.Count : 0;
                bw.Write(durCount);
                for (int i = 0; i < durCount; i++)
                {
                    bw.Write(stepDurations[i]);
                }

                bw.Write(size);
                bw.Write(hotspotX);
                bw.Write(hotspotY);
            });
        }

        public static void ReadCursorIcon(
            BinaryReader br,
            out List<byte[]> pngFrames,
            out List<int> sequence,
            out List<float> stepDurations,
            out int size,
            out float hotspotX,
            out float hotspotY)
        {
            int frameCount = br.ReadInt32();
            if (frameCount < 0 || frameCount > MaxCursorFrames)
            {
                throw new InvalidDataException("Invalid cursor frame count: " + frameCount);
            }

            pngFrames = new List<byte[]>(frameCount);
            int totalBytes = 0;
            for (int i = 0; i < frameCount; i++)
            {
                int len = br.ReadInt32();
                if (len < 0 || len > MaxCursorTotalBytes)
                {
                    throw new InvalidDataException("Invalid cursor frame size: " + len);
                }
                totalBytes += len;
                if (totalBytes > MaxCursorTotalBytes)
                {
                    throw new InvalidDataException("Cursor total bytes exceeded limit");
                }
                byte[] frameBytes = len == 0 ? new byte[0] : br.ReadBytes(len);
                if (frameBytes.Length != len)
                {
                    throw new EndOfStreamException("Truncated cursor frame");
                }
                pngFrames.Add(frameBytes);
            }

            int seqCount = br.ReadInt32();
            if (seqCount < 0 || seqCount > MaxCursorSteps)
            {
                throw new InvalidDataException("Invalid cursor sequence count: " + seqCount);
            }
            sequence = new List<int>(seqCount);
            for (int i = 0; i < seqCount; i++)
            {
                sequence.Add(br.ReadInt32());
            }

            int durCount = br.ReadInt32();
            if (durCount < 0 || durCount > MaxCursorSteps)
            {
                throw new InvalidDataException("Invalid cursor duration count: " + durCount);
            }
            stepDurations = new List<float>(durCount);
            for (int i = 0; i < durCount; i++)
            {
                stepDurations.Add(br.ReadSingle());
            }

            size = br.ReadInt32();
            hotspotX = br.ReadSingle();
            hotspotY = br.ReadSingle();
        }

        public static byte[] BuildBuildPreview(IList<GhostLinkRecord> links)
        {
            int count = links != null ? Math.Min(links.Count, MaxGhostLinks) : 0;
            byte[] buf = new byte[5 + count * 19];
            buf[0] = (byte)PacketType.BuildPreview;
            WriteInt32LE(buf, 1, count);
            int offset = 5;
            for (int i = 0; i < count; i++)
            {
                GhostLinkRecord r = links[i];
                buf[offset] = (byte)r.Type;
                buf[offset + 1] = r.IsTrack ? (byte)1 : (byte)0;
                buf[offset + 2] = r.IsValid ? (byte)1 : (byte)0;
                WriteSingleLE(buf, offset + 3, r.FromX);
                WriteSingleLE(buf, offset + 7, r.FromY);
                WriteSingleLE(buf, offset + 11, r.ToX);
                WriteSingleLE(buf, offset + 15, r.ToY);
                offset += 19;
            }
            return buf;
        }

        public static void ReadBuildPreview(BinaryReader br, out List<GhostLinkRecord> links)
        {
            int count = br.ReadInt32();
            if (count < 0 || count > MaxGhostLinks)
            {
                throw new InvalidDataException("Invalid ghost link count: " + count);
            }
            links = new List<GhostLinkRecord>(count);
            for (int i = 0; i < count; i++)
            {
                GhostLinkRecord r = new GhostLinkRecord();
                r.Type = (BridgeLinkType)br.ReadByte();
                r.IsTrack = br.ReadBoolean();
                r.IsValid = br.ReadBoolean();
                r.FromX = br.ReadSingle();
                r.FromY = br.ReadSingle();
                r.ToX = br.ReadSingle();
                r.ToY = br.ReadSingle();
                links.Add(r);
            }
        }

        public static byte[] BuildSimSpeed(int speed)
        {
            return Build(PacketType.SimSpeed, delegate(BinaryWriter bw)
            {
                bw.Write(speed);
            });
        }

        public static int ReadSimSpeed(BinaryReader br)
        {
            return br.ReadInt32();
        }

        public static byte[] BuildHeartbeatPing(long ticks)
        {
            return BuildInt64Fast(PacketType.HeartbeatPing, ticks);
        }

        public static long ReadHeartbeatPing(BinaryReader br)
        {
            return br.ReadInt64();
        }

        public static byte[] BuildHeartbeatPong(long ticks)
        {
            return BuildInt64Fast(PacketType.HeartbeatPong, ticks);
        }

        public static long ReadHeartbeatPong(BinaryReader br)
        {
            return br.ReadInt64();
        }

        public static byte[] BuildPlayerName(string name)
        {
            return Build(PacketType.PlayerName, delegate(BinaryWriter bw)
            {
                bw.Write(name ?? string.Empty);
            });
        }

        public static string ReadPlayerName(BinaryReader br)
        {
            return br.ReadString();
        }

        public static byte[] BuildWorldPing(float wx, float wy)
        {
            byte[] buf = new byte[9];
            buf[0] = (byte)PacketType.WorldPing;
            WriteSingleLE(buf, 1, wx);
            WriteSingleLE(buf, 5, wy);
            return buf;
        }

        public static void ReadWorldPing(BinaryReader br, out float wx, out float wy)
        {
            wx = br.ReadSingle();
            wy = br.ReadSingle();
        }

        public static byte[] BuildPauseCommand(bool paused, bool reset)
        {
            byte[] buf = new byte[3];
            buf[0] = (byte)PacketType.PauseCommand;
            buf[1] = paused ? (byte)1 : (byte)0;
            buf[2] = reset ? (byte)1 : (byte)0;
            return buf;
        }

        public static void ReadPauseCommand(BinaryReader br, out bool paused, out bool reset)
        {
            paused = br.ReadBoolean();
            reset = br.ReadBoolean();
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatIntUnion
        {
            [FieldOffset(0)]
            public float FloatValue;
            [FieldOffset(0)]
            public int IntValue;
        }

        private static void WriteInt32LE(byte[] buf, int offset, int value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteSingleLE(byte[] buf, int offset, float value)
        {
            FloatIntUnion u = new FloatIntUnion();
            u.FloatValue = value;
            WriteInt32LE(buf, offset, u.IntValue);
        }

        private static byte[] BuildInt64Fast(PacketType type, long value)
        {
            byte[] buf = new byte[9];
            buf[0] = (byte)type;
            ulong u = (ulong)value;
            buf[1] = (byte)(u & 0xFF);
            buf[2] = (byte)((u >> 8) & 0xFF);
            buf[3] = (byte)((u >> 16) & 0xFF);
            buf[4] = (byte)((u >> 24) & 0xFF);
            buf[5] = (byte)((u >> 32) & 0xFF);
            buf[6] = (byte)((u >> 40) & 0xFF);
            buf[7] = (byte)((u >> 48) & 0xFF);
            buf[8] = (byte)((u >> 56) & 0xFF);
            return buf;
        }

        private static void WriteLinkList(BinaryWriter bw, IList<LinkRecord> list)
        {
            int count = list != null ? list.Count : 0;
            bw.Write(count);
            for (int i = 0; i < count; i++)
            {
                LinkRecord r = list[i];
                bw.Write((byte)r.Type);
                bw.Write(r.FromX);
                bw.Write(r.FromY);
                bw.Write(r.ToX);
                bw.Write(r.ToY);
                bw.Write((byte)r.TrackMode);
            }
        }

        private static List<LinkRecord> ReadLinkList(BinaryReader br)
        {
            int count = br.ReadInt32();
            if (count < 0 || count > MaxLinksPerPacket)
            {
                throw new InvalidDataException("Invalid link list count: " + count);
            }
            List<LinkRecord> list = new List<LinkRecord>(count);
            for (int i = 0; i < count; i++)
            {
                LinkRecord r = new LinkRecord();
                r.Type = (BridgeLinkType)br.ReadByte();
                r.FromX = br.ReadSingle();
                r.FromY = br.ReadSingle();
                r.ToX = br.ReadSingle();
                r.ToY = br.ReadSingle();
                r.TrackMode = (BuildTrackMode)br.ReadByte();
                list.Add(r);
            }
            return list;
        }

        private static void WriteStringList(BinaryWriter bw, IList<string> list)
        {
            int count = list != null ? list.Count : 0;
            bw.Write(count);
            for (int i = 0; i < count; i++)
            {
                bw.Write(list[i] ?? string.Empty);
            }
        }

        private static List<string> ReadStringList(BinaryReader br)
        {
            int count = br.ReadInt32();
            if (count < 0 || count > MaxStringsPerPacket)
            {
                throw new InvalidDataException("Invalid string list count: " + count);
            }
            List<string> list = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(br.ReadString());
            }
            return list;
        }
    }
}
