using System;
using System.Collections.Generic;
using UnityEngine;

namespace BcpLanCoop
{
    public sealed class DecodedCursor
    {
        public Texture2D[] Frames;
        public int[] Sequence;
        public float[] StepDurations;
        public bool HasHotspot;
        public float HotspotX;
        public float HotspotY;

        public void DestroyFrames()
        {
            if (Frames == null) return;
            for (int i = 0; i < Frames.Length; i++)
            {
                if (Frames[i] != null)
                {
                    UnityEngine.Object.Destroy(Frames[i]);
                    Frames[i] = null;
                }
            }
            Frames = null;
        }
    }

    public static class CursorDecoder
    {
        public const int MaxAniFrames = 60;
        public const int MaxAniSteps = 256;
        public const float MinStepDuration = 0.03f;

        private static readonly byte[] PngSignature = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };

        public static bool TryDecode(byte[] data, out DecodedCursor decoded, out string error)
        {
            decoded = null;
            error = null;

            if (data == null || data.Length < 4)
            {
                error = "Empty or truncated cursor data";
                return false;
            }

            if (IsRiffAcon(data))
            {
                return TryDecodeAni(data, out decoded, out error);
            }

            if (LooksLikeIcoCur(data))
            {
                Texture2D tex;
                bool hasHotspot;
                float hx;
                float hy;
                if (!TryDecodeIcoCur(data, 0, data.Length, out tex, out hasHotspot, out hx, out hy, out error))
                {
                    return false;
                }
                decoded = new DecodedCursor();
                decoded.Frames = new Texture2D[] { tex };
                decoded.Sequence = new int[] { 0 };
                decoded.StepDurations = new float[] { 1f };
                decoded.HasHotspot = hasHotspot;
                decoded.HotspotX = hx;
                decoded.HotspotY = hy;
                return true;
            }

            Texture2D img = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!ImageConversion.LoadImage(img, data, false))
            {
                UnityEngine.Object.Destroy(img);
                error = "Unsupported cursor image format (expected PNG/JPG/CUR/ICO/ANI)";
                return false;
            }

            decoded = new DecodedCursor();
            decoded.Frames = new Texture2D[] { img };
            decoded.Sequence = new int[] { 0 };
            decoded.StepDurations = new float[] { 1f };
            decoded.HasHotspot = false;
            return true;
        }

        private static bool IsRiffAcon(byte[] data)
        {
            return data.Length >= 12
                && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
                && data[8] == 'A' && data[9] == 'C' && data[10] == 'O' && data[11] == 'N';
        }

        private static bool LooksLikeIcoCur(byte[] data)
        {
            return LooksLikeIcoCurSlice(data, 0, data.Length);
        }

        private static bool LooksLikeIcoCurSlice(byte[] data, int offset, int length)
        {
            if (length < 22 || offset < 0 || offset + length > data.Length) return false;
            ushort reserved = BitConverter.ToUInt16(data, offset);
            ushort type = BitConverter.ToUInt16(data, offset + 2);
            ushort count = BitConverter.ToUInt16(data, offset + 4);
            return reserved == 0 && (type == 1 || type == 2) && count > 0 && count <= 64 && 6 + count * 16 <= length;
        }

        private static bool TryDecodeAni(byte[] data, out DecodedCursor decoded, out string error)
        {
            decoded = null;
            error = null;

            long riffDeclaredEnd = 8L + (uint)BitConverter.ToInt32(data, 4);
            int declaredEnd = (int)Math.Min((long)data.Length, riffDeclaredEnd);
            if (declaredEnd < 12)
            {
                error = "Truncated ANI container";
                return false;
            }

            uint numSteps = 0;
            uint defaultJiffies = 6;
            List<uint> rates = null;
            List<uint> seq = null;
            List<Texture2D> frames = new List<Texture2D>();
            bool hasHotspot = false;
            float hotspotX = 0f;
            float hotspotY = 0f;

            int pos = 12;
            while (pos + 8 <= declaredEnd)
            {
                string id = System.Text.Encoding.ASCII.GetString(data, pos, 4);
                int chunkSize = BitConverter.ToInt32(data, pos + 4);
                int dataStart = pos + 8;
                if (chunkSize < 0 || (long)dataStart + chunkSize > declaredEnd)
                {
                    break;
                }

                if (id == "anih" && chunkSize >= 36)
                {
                    numSteps = BitConverter.ToUInt32(data, dataStart + 8);
                    defaultJiffies = BitConverter.ToUInt32(data, dataStart + 28);
                    if (defaultJiffies == 0) defaultJiffies = 6;
                }
                else if (id == "rate" && chunkSize >= 4)
                {
                    int n = Math.Min(MaxAniSteps, chunkSize / 4);
                    rates = new List<uint>(n);
                    for (int i = 0; i < n; i++)
                    {
                        rates.Add(BitConverter.ToUInt32(data, dataStart + i * 4));
                    }
                }
                else if (id == "seq " && chunkSize >= 4)
                {
                    int n = Math.Min(MaxAniSteps, chunkSize / 4);
                    seq = new List<uint>(n);
                    for (int i = 0; i < n; i++)
                    {
                        seq.Add(BitConverter.ToUInt32(data, dataStart + i * 4));
                    }
                }
                else if (id == "LIST" && chunkSize >= 4)
                {
                    string listType = System.Text.Encoding.ASCII.GetString(data, dataStart, 4);
                    if (listType == "fram")
                    {
                        int subPos = dataStart + 4;
                        int listEnd = dataStart + chunkSize;
                        while (subPos + 8 <= listEnd && frames.Count < MaxAniFrames)
                        {
                            string subId = System.Text.Encoding.ASCII.GetString(data, subPos, 4);
                            int subSize = BitConverter.ToInt32(data, subPos + 4);
                            int subData = subPos + 8;
                            if (subSize < 0 || (long)subData + subSize > listEnd) break;

                            if (subId == "icon")
                            {
                                Texture2D frameTex = null;
                                bool fHasHs = false;
                                float fhx = 0f;
                                float fhy = 0f;
                                string frameErr;

                                if (LooksLikeIcoCurSlice(data, subData, subSize))
                                {
                                    TryDecodeIcoCur(data, subData, subSize, out frameTex, out fHasHs, out fhx, out fhy, out frameErr);
                                }
                                else if (StartsWithPng(data, subData, subSize))
                                {
                                    byte[] pngCopy = new byte[subSize];
                                    Buffer.BlockCopy(data, subData, pngCopy, 0, subSize);
                                    frameTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                                    if (!ImageConversion.LoadImage(frameTex, pngCopy, false))
                                    {
                                        UnityEngine.Object.Destroy(frameTex);
                                        frameTex = null;
                                    }
                                }

                                if (frameTex != null)
                                {
                                    if (!hasHotspot && fHasHs)
                                    {
                                        hasHotspot = true;
                                        hotspotX = fhx;
                                        hotspotY = fhy;
                                    }
                                    frames.Add(frameTex);
                                }
                            }

                            subPos = subData + subSize + (subSize & 1);
                        }
                    }
                }

                pos = dataStart + chunkSize + (chunkSize & 1);
            }

            if (frames.Count == 0)
            {
                error = "No valid frames found in ANI cursor";
                return false;
            }

            int stepCount = seq != null && seq.Count > 0 ? seq.Count : (numSteps > 0 ? (int)Math.Min((uint)MaxAniSteps, numSteps) : frames.Count);
            if (stepCount <= 0) stepCount = frames.Count;

            int[] finalSeq = new int[stepCount];
            float[] finalDur = new float[stepCount];
            for (int i = 0; i < stepCount; i++)
            {
                int idx = seq != null && i < seq.Count ? (int)seq[i] : (i % frames.Count);
                if (idx < 0 || idx >= frames.Count) idx = i % frames.Count;
                finalSeq[i] = idx;

                uint jiffies = rates != null && i < rates.Count ? rates[i] : defaultJiffies;
                if (jiffies == 0) jiffies = defaultJiffies;
                finalDur[i] = Math.Max(MinStepDuration, jiffies / 60f);
            }

            decoded = new DecodedCursor();
            decoded.Frames = frames.ToArray();
            decoded.Sequence = finalSeq;
            decoded.StepDurations = finalDur;
            decoded.HasHotspot = hasHotspot;
            decoded.HotspotX = hotspotX;
            decoded.HotspotY = hotspotY;
            return true;
        }

        private static bool TryDecodeIcoCur(
            byte[] data,
            int baseOffset,
            int totalLength,
            out Texture2D tex,
            out bool hasHotspot,
            out float hx,
            out float hy,
            out string error)
        {
            tex = null;
            hasHotspot = false;
            hx = 0f;
            hy = 0f;
            error = null;

            if (!LooksLikeIcoCurSlice(data, baseOffset, totalLength))
            {
                error = "Invalid ICO/CUR header";
                return false;
            }

            ushort icoType = BitConverter.ToUInt16(data, baseOffset + 2);
            ushort count = BitConverter.ToUInt16(data, baseOffset + 4);

            int bestIndex = -1;
            int bestScore = -1;
            int bestW = 0;
            int bestH = 0;
            int bestImgOffset = 0;
            int bestImgLen = 0;
            ushort bestPlaneOrHx = 0;
            ushort bestBppOrHy = 0;

            for (int i = 0; i < count; i++)
            {
                int dir = baseOffset + 6 + i * 16;
                int w = data[dir] == 0 ? 256 : data[dir];
                int h = data[dir + 1] == 0 ? 256 : data[dir + 1];
                ushort planesOrHx = BitConverter.ToUInt16(data, dir + 4);
                ushort bppOrHy = BitConverter.ToUInt16(data, dir + 6);
                int imgSize = BitConverter.ToInt32(data, dir + 8);
                int relOffset = BitConverter.ToInt32(data, dir + 12);

                if (imgSize <= 0 || relOffset < 0 || (long)relOffset + imgSize > totalLength)
                {
                    continue;
                }

                int absOffset = baseOffset + relOffset;
                int bitDepth = GetIcoEntryBitDepth(data, absOffset, imgSize, icoType, bppOrHy);
                int sizePref = (w >= 32 && w <= 64) ? 100000 + w * h : w * h;
                int score = bitDepth * 1000000 + sizePref;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = i;
                    bestW = w;
                    bestH = h;
                    bestImgOffset = absOffset;
                    bestImgLen = imgSize;
                    bestPlaneOrHx = planesOrHx;
                    bestBppOrHy = bppOrHy;
                }
            }

            if (bestIndex < 0)
            {
                error = "No valid entry found in ICO/CUR";
                return false;
            }

            if (StartsWithPng(data, bestImgOffset, bestImgLen))
            {
                byte[] pngBytes = new byte[bestImgLen];
                Buffer.BlockCopy(data, bestImgOffset, pngBytes, 0, bestImgLen);
                Texture2D pngTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(pngTex, pngBytes, false))
                {
                    UnityEngine.Object.Destroy(pngTex);
                    error = "Failed to decode PNG frame inside ICO/CUR";
                    return false;
                }
                tex = pngTex;
            }
            else if (!TryDecodeRawDib(data, bestImgOffset, bestImgLen, bestW, bestH, out tex, out error))
            {
                return false;
            }

            if (icoType == 2 && tex != null)
            {
                hasHotspot = true;
                hx = Mathf.Clamp(bestPlaneOrHx, 0f, Math.Max(0, tex.width - 1));
                hy = Mathf.Clamp(bestBppOrHy, 0f, Math.Max(0, tex.height - 1));
            }

            return true;
        }

        private static int GetIcoEntryBitDepth(byte[] data, int offset, int len, ushort icoType, ushort dirBpp)
        {
            if (StartsWithPng(data, offset, len))
            {
                return 32;
            }
            if (len >= 16 && BitConverter.ToInt32(data, offset) >= 40)
            {
                return BitConverter.ToUInt16(data, offset + 14);
            }
            return icoType == 1 ? dirBpp : 0;
        }

        private static bool StartsWithPng(byte[] data, int offset, int len)
        {
            if (len < PngSignature.Length || offset < 0 || offset + PngSignature.Length > data.Length)
            {
                return false;
            }
            for (int i = 0; i < PngSignature.Length; i++)
            {
                if (data[offset + i] != PngSignature[i]) return false;
            }
            return true;
        }

        private static bool TryDecodeRawDib(byte[] data, int offset, int len, int fallbackW, int fallbackH, out Texture2D tex, out string error)
        {
            tex = null;
            error = null;

            if (len < 40)
            {
                error = "Truncated DIB header";
                return false;
            }

            int headerSize = BitConverter.ToInt32(data, offset);
            if (headerSize < 40 || headerSize > len)
            {
                error = "Invalid DIB header size";
                return false;
            }

            int width = BitConverter.ToInt32(data, offset + 4);
            int rawHeight = BitConverter.ToInt32(data, offset + 8);
            ushort bpp = BitConverter.ToUInt16(data, offset + 14);
            int compression = BitConverter.ToInt32(data, offset + 16);
            int colorsUsed = BitConverter.ToInt32(data, offset + 32);

            if (width <= 0) width = fallbackW;
            bool bottomUp = rawHeight >= 0;
            long absRawHeight = rawHeight < 0 ? -(long)rawHeight : (long)rawHeight;
            int height = (int)Math.Min(513L, absRawHeight / 2L);
            if (height <= 0) height = fallbackH;

            if (width <= 0 || height <= 0 || width > 512 || height > 512)
            {
                error = "Unsupported DIB dimensions";
                return false;
            }

            if (bpp != 1 && bpp != 4 && bpp != 8 && bpp != 24 && bpp != 32)
            {
                error = "Unsupported DIB bpp: " + bpp;
                return false;
            }

            if (compression != 0 && compression != 3)
            {
                error = "Unsupported compressed DIB cursor (" + compression + ")";
                return false;
            }

            int paletteCount = 0;
            if (bpp <= 8)
            {
                int maxPalette = 1 << bpp;
                paletteCount = (colorsUsed > 0 && colorsUsed <= maxPalette) ? colorsUsed : maxPalette;
            }

            int maskBytes = (compression == 3 && headerSize == 40) ? 12 : 0;
            int paletteOffset = offset + headerSize + maskBytes;
            int pixelOffset = paletteOffset + paletteCount * 4;
            int xorStride = ((width * bpp + 31) / 32) * 4;
            int xorSize = xorStride * height;
            int andStride = ((width + 31) / 32) * 4;
            int andOffset = pixelOffset + xorSize;

            long dibEnd = (long)offset + len;
            if ((long)pixelOffset + xorSize > dibEnd)
            {
                error = "Truncated DIB pixel buffer";
                return false;
            }

            bool hasAndMask = (long)andOffset + (long)andStride * height <= dibEnd;
            Color32[] pixels = new Color32[width * height];
            bool anyNonZeroAlpha = false;

            for (int row = 0; row < height; row++)
            {
                int dstY = bottomUp ? row : (height - 1 - row);
                int rowStart = pixelOffset + row * xorStride;

                for (int x = 0; x < width; x++)
                {
                    byte r = 0;
                    byte g = 0;
                    byte b = 0;
                    byte a = 255;

                    if (bpp == 32)
                    {
                        int p = rowStart + x * 4;
                        b = data[p];
                        g = data[p + 1];
                        r = data[p + 2];
                        a = data[p + 3];
                        if (a != 0) anyNonZeroAlpha = true;
                    }
                    else if (bpp == 24)
                    {
                        int p = rowStart + x * 3;
                        b = data[p];
                        g = data[p + 1];
                        r = data[p + 2];
                    }
                    else if (bpp == 8)
                    {
                        int idx = data[rowStart + x];
                        ReadPalette(data, paletteOffset, paletteCount, idx, out r, out g, out b);
                    }
                    else if (bpp == 4)
                    {
                        byte packed = data[rowStart + (x >> 1)];
                        int idx = (x & 1) == 0 ? ((packed >> 4) & 0x0F) : (packed & 0x0F);
                        ReadPalette(data, paletteOffset, paletteCount, idx, out r, out g, out b);
                    }
                    else if (bpp == 1)
                    {
                        byte packed = data[rowStart + (x >> 3)];
                        int idx = (packed >> (7 - (x & 7))) & 1;
                        ReadPalette(data, paletteOffset, paletteCount, idx, out r, out g, out b);
                    }
                    else
                    {
                        error = "Unsupported DIB bpp: " + bpp;
                        return false;
                    }

                    pixels[dstY * width + x] = new Color32(r, g, b, a);
                }
            }

            if ((bpp != 32 || !anyNonZeroAlpha) && hasAndMask)
            {
                for (int row = 0; row < height; row++)
                {
                    int dstY = bottomUp ? row : (height - 1 - row);
                    int maskRow = andOffset + row * andStride;
                    for (int x = 0; x < width; x++)
                    {
                        byte maskByte = data[maskRow + (x >> 3)];
                        bool transparent = ((maskByte >> (7 - (x & 7))) & 1) != 0;
                        Color32 c = pixels[dstY * width + x];
                        c.a = transparent ? (byte)0 : (byte)255;
                        pixels[dstY * width + x] = c;
                    }
                }
            }

            tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            return true;
        }

        private static void ReadPalette(byte[] data, int paletteOffset, int paletteCount, int index, out byte r, out byte g, out byte b)
        {
            if (index < 0 || index >= paletteCount || paletteOffset + index * 4 + 3 >= data.Length)
            {
                r = 0;
                g = 0;
                b = 0;
                return;
            }
            int p = paletteOffset + index * 4;
            b = data[p];
            g = data[p + 1];
            r = data[p + 2];
        }
    }
}
