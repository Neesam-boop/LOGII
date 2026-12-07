using System.Drawing;
using DrGero.IO;

namespace DrGero.Rendering
{
    /// <summary>
    /// A map's static tileset table (Map_VariationEntry +0x48): the list of which atlas tile
    /// each tileset SLOT shows. Layer chunk entries store a SLOT id, not an atlas tile, which is
    /// why a tile from another map can't just be pasted in -- the slot means something different
    /// there. Using another map's tile means finding (or adding) a slot in THIS map's table that
    /// points at the same atlas tile.
    ///
    /// Format (confirmed via IDA, MapRenderer_UploadStaticTileset @0x80050C8 and this project's
    /// DrawTileset): a resource holding one u16 per slot; the atlas tile index is a running sum:
    ///   atlas[0] = d0;   atlas[i] = atlas[i-1] + 1 + d[i]     (16-bit wraparound, like the game's
    ///   __int16 arithmetic) -- so any tile order is expressible, going backwards wraps.
    /// The atlas tile index splits as bank = index >> 8 (which compressed 256-tile bank) and
    /// tile = index &amp; 0xFF. The game reads at most 896 entries (its stack buffer is 1792 bytes)
    /// and VRAM slots overlap animated-sequence ranges, so a new slot must avoid those.
    /// </summary>
    public static class TilesetTable
    {
        private const int TableFieldOffset = 0x48;
        public const int MaxSlots = 896;

        /// <summary>Atlas tile index per slot, decoded from the map's table.</summary>
        public static int[] ReadAtlasIndices(ROM rom, int mapOffset)
        {
            byte[] table = ReadTable(rom, mapOffset);
            var result = new int[table.Length / 2];
            int current = 0;
            for (int i = 0; i < result.Length; i++)
            {
                int delta = table[i * 2] | (table[(i * 2) + 1] << 8);
                current = (current + delta) & 0xFFFF;
                result[i] = current;
                current = (current + 1) & 0xFFFF;
            }
            return result;
        }

        private static byte[] ReadTable(ROM rom, int mapOffset)
        {
            rom.PushPosition(mapOffset + TableFieldOffset);
            int pointer = rom.ReadPointer();
            rom.PopPosition();
            return JCALG1.Decompress(rom, pointer);
        }

        /// <summary>
        /// Returns the slot in this map's tileset that shows <paramref name="atlasIndex"/>, adding
        /// one if it isn't there yet (the table is rewritten as a stored resource in free space and
        /// the map's +0x48 pointer repointed). Returns -1 if the table is full or the new slot
        /// would land inside one of the map's animated-tile ranges.
        /// </summary>
        public static int EnsureAtlasTile(ROM rom, int mapOffset, int atlasIndex)
        {
            atlasIndex &= 0xFFFF;

            byte[] table = ReadTable(rom, mapOffset);
            int count = table.Length / 2;

            int previous = -1; // atlas index of the last slot (the running sum starts at 0)
            int current = 0;
            for (int i = 0; i < count; i++)
            {
                int delta = table[i * 2] | (table[(i * 2) + 1] << 8);
                current = (current + delta) & 0xFFFF;
                if (current == atlasIndex) return i; // already there
                previous = current;
                current = (current + 1) & 0xFFFF;
            }

            if (count >= MaxSlots) return -1;
            int newSlot = count;
            if (SlotIsInAnimatedRange(rom, mapOffset, newSlot)) return -1;

            int newDelta = (atlasIndex - previous - 1) & 0xFFFF;
            byte[] blob = new byte[8 + table.Length + 2];
            BitConverter.GetBytes(0).CopyTo(blob, 0);                  // format 0 = stored
            BitConverter.GetBytes(table.Length + 2).CopyTo(blob, 4);   // decompressed size
            table.CopyTo(blob, 8);
            blob[8 + table.Length] = (byte)(newDelta & 0xFF);
            blob[8 + table.Length + 1] = (byte)(newDelta >> 8);

            int offset = rom.AllocateFreeSpace(blob.Length);
            rom.WriteBytesAt(offset, blob);
            rom.PatchInt32(mapOffset + TableFieldOffset, 0x08000000 | offset);
            return newSlot;
        }


        /// <summary>
        /// Copies a ScrollLayer (0x08004FCD: rain, drifting clouds, water) from <paramref name="srcLayout"/>
        /// slot <paramref name="srcLayer"/> into <paramref name="dstLayout"/> slot <paramref name="dstLayer"/>.
        /// Remaps every tile in the 32x32 tilemap through <see cref="EnsureAtlasTile"/> so the target map's
        /// static tileset holds the exact same atlas tiles, and copies the BG priority byte.
        /// </summary>
        public static void CopyScrollLayer(ROM rom, int srcLayout, int srcLayer, int dstLayout, int dstLayer)
        {
            if (srcLayer is < 0 or > 3 || dstLayer is < 0 or > 3)
                throw new ArgumentOutOfRangeException(nameof(dstLayer), "Layer index must be 0..3.");

            int srcLayerPtr = BitConverter.ToInt32(rom.ReadBytesAt(srcLayout + 0x14 + srcLayer * 4, 4)) & 0x01FFFFFF;
            if (srcLayerPtr <= 0 || srcLayerPtr + 32 > rom.Length)
                throw new InvalidOperationException("Source layer does not point to a valid ScrollLayer record.");

            byte[] layerRec = rom.ReadBytesAt(srcLayerPtr, 32);
            uint tilemapPtr = BitConverter.ToUInt32(layerRec, 0x1C);
            if (tilemapPtr is < 0x08000000 or >= 0x0A000000)
                throw new InvalidOperationException("Source ScrollLayer has no valid tilemap pointer.");

            byte[] tilemap = JCALG1.Decompress(rom, (int)(tilemapPtr & 0x01FFFFFF));
            int[] srcAtlas = ReadAtlasIndices(rom, srcLayout);
            byte[] remapped = new byte[tilemap.Length];

            for (int i = 0; i + 1 < tilemap.Length; i += 2)
            {
                ushort entry = (ushort)(tilemap[i] | (tilemap[i + 1] << 8));
                int slot = entry & 0x3FF;
                int flags = entry & ~0x3FF;
                int newSlot = slot;
                if (slot != 0 && slot < srcAtlas.Length)
                {
                    newSlot = EnsureAtlasTile(rom, dstLayout, srcAtlas[slot]);
                    if (newSlot < 0 || newSlot > 0x3FF)
                        throw new InvalidOperationException("Target map's tileset is full or overlaps an animated tile range, so the weather tiles couldn't be added.");
                }
                ushort outEntry = (ushort)(flags | (newSlot & 0x3FF));
                remapped[i] = (byte)(outEntry & 0xFF);
                remapped[i + 1] = (byte)(outEntry >> 8);
            }

            byte[] mapBlob = new byte[8 + remapped.Length];
            BitConverter.GetBytes(0).CopyTo(mapBlob, 0);
            BitConverter.GetBytes(remapped.Length).CopyTo(mapBlob, 4);
            remapped.CopyTo(mapBlob, 8);
            int mapOffset = rom.AllocateFreeSpace(mapBlob.Length);
            rom.WriteBytesAt(mapOffset, mapBlob);

            BitConverter.GetBytes(0x08000000u | (uint)mapOffset).CopyTo(layerRec, 0x1C);
            int newLayerOffset = rom.AllocateFreeSpace(layerRec.Length);
            rom.WriteBytesAt(newLayerOffset, layerRec);

            rom.PatchInt32(dstLayout + 0x14 + dstLayer * 4, 0x08000000 | newLayerOffset);
            byte srcPrio = rom.ReadBytesAt(srcLayout + 4 + srcLayer, 1)[0];
            rom.PatchByte(dstLayout + 4 + dstLayer, srcPrio);

            // Copy alpha-blend config (BLDCNT + BLDALPHA at +0x00..+0x03) when the source ScrollLayer is alpha-blended
            // (e.g. Z1A5 rain uses BLDCNT target1=BG0, mode=1, target2=BG1..3|OBJ, EVA=16, EVB=12; without this, the
            // rain overlay draws 100% opaque and hides layers 1/2/3 beneath it).
            byte[] srcBlend = rom.ReadBytesAt(srcLayout, 4);
            ushort srcBldCnt = BitConverter.ToUInt16(srcBlend, 0);
            int srcMode = (srcBldCnt >> 6) & 0x3;
            if (srcMode == 1 && ((srcBldCnt >> srcLayer) & 1) != 0)
            {
                int t1 = 1 << dstLayer;
                int t2 = 0x1F & ~t1; // all other BGs (0..3) + OBJ (bit 4)
                ushort dstBldCnt = (ushort)(t1 | (1 << 6) | (t2 << 8));
                byte[] dstBlend = [
                    (byte)(dstBldCnt & 0xFF),
                    (byte)(dstBldCnt >> 8),
                    srcBlend[2], // EVA
                    srcBlend[3], // EVB
                ];
                rom.WriteBytesAt(dstLayout, dstBlend);
            }
        }


        /// <summary>
        /// Ensures BG layer <paramref name="layerIndex"/> (0..3) on <paramref name="mapOffset"/> is a TiledLayer
        /// with at least <paramref name="needCols"/> x <paramref name="needRows"/> chunks (256x256 px each),
        /// preserving any existing chunks. Returns the layer's ROM file offset.
        /// </summary>
        public static int EnsureLayerGrid(ROM rom, Config.Game game, int mapOffset, int layerIndex, int needCols, int needRows)
        {
            if (layerIndex is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(layerIndex));
            needCols = Math.Clamp(needCols, 1, 8);
            needRows = Math.Clamp(needRows, 1, 8);

            rom.PushPosition(mapOffset + 0x14 + layerIndex * 4);
            int layerAddr = rom.ReadPointer();
            rom.PopPosition();

            byte[] header = new byte[0x18];
            int oldCols = 0, oldRows = 0;
            uint[] oldChunks = Array.Empty<uint>();

            if (layerAddr > 0 && layerAddr + 0x18 <= rom.Length)
            {
                byte[] existing = rom.ReadBytesAt(layerAddr, 0x18);
                int handler = BitConverter.ToInt32(existing, 0) & 0x01FFFFFF;
                if (handler == game.TiledLayerHandler)
                {
                    oldCols = existing[20];
                    oldRows = existing[21];
                    if (oldCols >= needCols && oldRows >= needRows)
                        return layerAddr;

                    Array.Copy(existing, header, 0x18);
                    if (oldCols > 0 && oldRows > 0 && layerAddr + 0x18 + oldCols * oldRows * 4 <= rom.Length)
                    {
                        oldChunks = new uint[oldCols * oldRows];
                        for (int i = 0; i < oldChunks.Length; i++)
                            oldChunks[i] = BitConverter.ToUInt32(rom.ReadBytesAt(layerAddr + 0x18 + i * 4, 4));
                    }
                }
            }

            if (BitConverter.ToInt32(header, 0) == 0)
            {
                BitConverter.GetBytes(0x08000000 | game.TiledLayerHandler).CopyTo(header, 0);
                BitConverter.GetBytes(0x0400).CopyTo(header, 4);
                BitConverter.GetBytes(0x0400).CopyTo(header, 8);
            }
            header[20] = (byte)Math.Max(oldCols, needCols);
            header[21] = (byte)Math.Max(oldRows, needRows);
            int finalCols = header[20], finalRows = header[21];

            byte[] layerBytes = new byte[0x18 + finalCols * finalRows * 4];
            Array.Copy(header, layerBytes, 0x18);
            for (int r = 0; r < oldRows; r++)
                for (int c = 0; c < oldCols; c++)
                    BitConverter.GetBytes(oldChunks[r * oldCols + c]).CopyTo(layerBytes, 0x18 + (r * finalCols + c) * 4);

            int newLayerAddr = rom.AllocateFreeSpace(layerBytes.Length);
            rom.WriteBytesAt(newLayerAddr, layerBytes);
            rom.PatchInt32(mapOffset + 0x14 + layerIndex * 4, 0x08000000 | newLayerAddr);
            return newLayerAddr;
        }

        /// <summary>
        /// Fast matcher from 8x8 RGBA blocks to the ROM's shared Tile Atlas (including Flip X / Flip Y / Flip XY).
        /// </summary>
        public sealed class AtlasTileMatcher
        {
            private readonly record struct TileEntry(int AtlasIndex, int Flags, byte[] Pixels64, int AvgR, int AvgG, int AvgB);
            private readonly Dictionary<ulong, (int AtlasIndex, int Flags)> _exact = new();
            private readonly List<TileEntry> _all = new();

            public static AtlasTileMatcher Build(ROM rom, Config.Game game)
            {
                var matcher = new AtlasTileMatcher();
                Color[] pal = MapRenderer.ReadBGPalette(rom, game);

                for (int bank = 0; bank < 256; bank++)
                {
                    int ptrPos = game.TileAtlasOffset + bank * 4;
                    if (ptrPos + 4 > rom.Length) break;
                    uint ptr = BitConverter.ToUInt32(rom.ReadBytesAt(ptrPos, 4));
                    if (ptr is < 0x08000000 or >= 0x0A000000) break;

                    byte[] bankData;
                    try { bankData = JCALG1.Decompress(rom, (int)(ptr & 0x01FFFFFF)); }
                    catch { continue; }

                    int tileCount = Math.Min(256, bankData.Length / 64);
                    for (int t = 0; t < tileCount; t++)
                    {
                        int atlasIdx = bank * 256 + t;
                        byte[] baseIdx = new byte[64];
                        Buffer.BlockCopy(bankData, t * 64, baseIdx, 0, 64);

                        for (int flags = 0; flags <= 3; flags++)
                        {
                            bool fx = (flags & 1) != 0, fy = (flags & 2) != 0;
                            byte[] oriented = new byte[64];
                            int sr = 0, sg = 0, sb = 0, opaque = 0;
                            for (int y = 0; y < 8; y++)
                            {
                                int sy = fy ? 7 - y : y;
                                for (int x = 0; x < 8; x++)
                                {
                                    int sx = fx ? 7 - x : x;
                                    byte idx = baseIdx[sy * 8 + sx];
                                    oriented[y * 8 + x] = idx;
                                    if (idx != 0)
                                    {
                                        Color c = pal[idx];
                                        sr += c.R; sg += c.G; sb += c.B;
                                        opaque++;
                                    }
                                }
                            }
                            ulong h = Hash64(oriented);
                            int oamFlags = (fx ? (1 << 10) : 0) | (fy ? (1 << 11) : 0);
                            matcher._exact.TryAdd(h, (atlasIdx, oamFlags));
                            if (flags == 0 && opaque > 0)
                            {
                                // Store unflipped + oriented variants for nearest-color fallback
                                matcher._all.Add(new TileEntry(atlasIdx, oamFlags, oriented, sr / opaque, sg / opaque, sb / opaque));
                            }
                            else if (flags != 0 && opaque > 0)
                            {
                                matcher._all.Add(new TileEntry(atlasIdx, oamFlags, oriented, sr / opaque, sg / opaque, sb / opaque));
                            }
                        }
                    }
                }
                matcher._palette = pal;
                return matcher;
            }

            private Color[] _palette = Array.Empty<Color>();

            private static ulong Hash64(byte[] px)
            {
                ulong h = 14695981039346656037UL;
                for (int i = 0; i < 64; i++)
                {
                    h ^= px[i];
                    h *= 1099511628211UL;
                }
                return h;
            }

            public (int AtlasIndex, int Flags) Match(byte[] blockIndexed, int avgR, int avgG, int avgB)
            {
                if (_exact.TryGetValue(Hash64(blockIndexed), out var exact))
                    return exact;

                // Filter to top candidates by average RGB, then score exact 8x8 pixel distance.
                int bestAtlas = 0, bestFlags = 0;
                long bestScore = long.MaxValue;
                foreach (var entry in _all)
                {
                    int dr = entry.AvgR - avgR, dg = entry.AvgG - avgG, db = entry.AvgB - avgB;
                    if (dr * dr + dg * dg + db * db > 2500) continue; // coarse prefilter

                    long score = 0;
                    for (int i = 0; i < 64; i++)
                    {
                        byte a = blockIndexed[i], b = entry.Pixels64[i];
                        if (a == b) continue;
                        if ((a == 0) != (b == 0)) { score += 200000; continue; }
                        Color ca = _palette[a], cb = _palette[b];
                        int r = ca.R - cb.R, g = ca.G - cb.G, bl = ca.B - cb.B;
                        score += r * r + g * g + bl * bl;
                        if (score >= bestScore) break;
                    }
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestAtlas = entry.AtlasIndex;
                        bestFlags = entry.Flags;
                        if (score == 0) break;
                    }
                }

                // Fallback without coarse filter if nothing was within 50 RGB units
                if (bestScore == long.MaxValue && _all.Count > 0)
                {
                    foreach (var entry in _all)
                    {
                        long score = 0;
                        for (int i = 0; i < 64; i++)
                        {
                            byte a = blockIndexed[i], b = entry.Pixels64[i];
                            if (a == b) continue;
                            if ((a == 0) != (b == 0)) { score += 200000; continue; }
                            Color ca = _palette[a], cb = _palette[b];
                            int r = ca.R - cb.R, g = ca.G - cb.G, bl = ca.B - cb.B;
                            score += r * r + g * g + bl * bl;
                            if (score >= bestScore) break;
                        }
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestAtlas = entry.AtlasIndex;
                            bestFlags = entry.Flags;
                        }
                    }
                }

                return (bestAtlas, bestFlags);
            }
        }

        // Animated tile sequences (map +0xC count, +0x10 pointer array) are uploaded at their own
        // vramOffset..vramOffset+frames-1 tile ids -- see MapRenderer.DrawTileset.
        private static bool SlotIsInAnimatedRange(ROM rom, int mapOffset, int slot)
        {
            rom.PushPosition(mapOffset + 0xC);
            int sequenceCount = rom.ReadInt();
            int sequencePointer = rom.ReadPointer();
            rom.PopPosition();
            if (sequenceCount <= 0 || sequencePointer == 0) return false;

            for (int i = 0; i < sequenceCount; i++)
            {
                rom.PushPosition(sequencePointer + (i * 4));
                int structPointer = rom.ReadPointer();
                rom.PopPosition();

                rom.PushPosition(structPointer);
                rom.ReadByte(); // strips
                int frames = rom.ReadByte();
                int vramOffset = rom.ReadShort();
                rom.PopPosition();

                if (slot >= vramOffset && slot <= vramOffset + frames - 1) return true;
            }
            return false;
        }
    }
}
