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
        // GBA MapRenderer (0x0800501E) allocates a 0x1000-byte (4096 = 64 * 64) stack buffer per strip,
        // and MapRenderer_InitSeqs (0x08005096) stores sequence states in a 16-slot IWRAM table (0x03000FF8..0x0300107C).
        private const int MaxSeqFrames = 64;
        private const int MaxSequences = 16;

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
        /// Imports a 256x256 (or smaller, tiled/padded to 256x256) 8bpp indexed image as custom tiles
        /// in a static 1-strip tile sequence (+0x0C/+0x10) and attaches it to <paramref name="dstLayer"/>
        /// as either a parallax TiledLayer (0x56A1) or a drifting ScrollLayer (0x4FCD).
        /// </summary>
        public static int ImportParallaxLayer(
            ROM rom, Config.Game game, int dstLayout, int dstLayer,
            byte[] indexed256x256, bool asScrollLayer, int paramX, int paramY, byte priority, bool alphaBlend, byte eva, byte evb)
        {
            if (dstLayer is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(dstLayer));
            if (indexed256x256.Length != 256 * 256)
                throw new ArgumentException("Expected 256x256 indexed pixel array.", nameof(indexed256x256));

            int staticCount = ReadAtlasIndices(rom, dstLayout).Length;
            int availableSlots = MaxSlots - staticCount;
            if (availableSlots < 16)
                throw new InvalidOperationException($"Not enough free VRAM tile slots on this map (map already uses {staticCount} of {MaxSlots} slots).");

            // Deduplicate non-blank 8x8 tiles (checking Flip X / Flip Y / Flip XY)
            var tileList = new List<byte[]>();
            var tileToIdx = new Dictionary<string, (int Idx, int Flags)>();
            var cellTiles = new (int Idx, int Flags)[32 * 32]; // Idx == -1 for blank

            static byte[] Orient(byte[] src, bool fx, bool fy)
            {
                if (!fx && !fy) return src;
                byte[] dst = new byte[64];
                for (int y = 0; y < 8; y++)
                {
                    int sy = fy ? 7 - y : y;
                    for (int x = 0; x < 8; x++)
                        dst[y * 8 + x] = src[sy * 8 + (fx ? 7 - x : x)];
                }
                return dst;
            }

            for (int ty = 0; ty < 32; ty++)
            {
                for (int tx = 0; tx < 32; tx++)
                {
                    byte[] block = new byte[64];
                    bool anyOpaque = false;
                    for (int py = 0; py < 8; py++)
                    {
                        for (int px = 0; px < 8; px++)
                        {
                            byte idx = indexed256x256[(ty * 8 + py) * 256 + (tx * 8 + px)];
                            block[py * 8 + px] = idx;
                            if (idx != 0) anyOpaque = true;
                        }
                    }
                    if (!anyOpaque)
                    {
                        cellTiles[ty * 32 + tx] = (-1, 0);
                        continue;
                    }

                    string key = Convert.ToHexString(block);
                    if (!tileToIdx.TryGetValue(key, out var match))
                    {
                        int localIdx = tileList.Count;
                        tileList.Add(block);
                        for (int f = 0; f <= 3; f++)
                        {
                            bool fx = (f & 1) != 0, fy = (f & 2) != 0;
                            int oamFlags = (fx ? (1 << 10) : 0) | (fy ? (1 << 11) : 0);
                            tileToIdx.TryAdd(Convert.ToHexString(Orient(block, fx, fy)), (localIdx, oamFlags));
                        }
                        match = (localIdx, 0);
                    }
                    cellTiles[ty * 32 + tx] = match;
                }
            }

            if (tileList.Count == 0)
                throw new InvalidOperationException("The PNG has no non-transparent pixels.");

            // If unique tiles exceed availableSlots, merge the most visually similar tiles until it fits.
            if (tileList.Count > availableSlots)
            {
                Color[] pal = MapRenderer.ReadBGPalette(rom, game);
                int[] counts = new int[tileList.Count];
                for (int i = 0; i < cellTiles.Length; i++)
                    if (cellTiles[i].Idx >= 0) counts[cellTiles[i].Idx]++;

                // Keep the most frequently used tiles as the palette, remap the rest to nearest kept tile.
                var keepOrder = Enumerable.Range(0, tileList.Count)
                    .OrderByDescending(i => counts[i])
                    .Take(availableSlots)
                    .ToList();
                var remap = new int[tileList.Count];
                var keptTiles = new List<byte[]>(availableSlots);
                for (int k = 0; k < keepOrder.Count; k++)
                {
                    remap[keepOrder[k]] = k;
                    keptTiles.Add(tileList[keepOrder[k]]);
                }
                var keptSet = new HashSet<int>(keepOrder);
                for (int i = 0; i < tileList.Count; i++)
                {
                    if (keptSet.Contains(i)) continue;
                    byte[] a = tileList[i];
                    int bestK = 0;
                    long bestErr = long.MaxValue;
                    for (int k = 0; k < keptTiles.Count; k++)
                    {
                        byte[] b = keptTiles[k];
                        long err = 0;
                        for (int p = 0; p < 64; p++)
                        {
                            if (a[p] == b[p]) continue;
                            Color ca = pal[a[p]], cb = pal[b[p]];
                            int dr = ca.R - cb.R, dg = ca.G - cb.G, db = ca.B - cb.B;
                            err += dr * dr + dg * dg + db * db;
                            if (err >= bestErr) break;
                        }
                        if (err < bestErr) { bestErr = err; bestK = k; }
                    }
                    remap[i] = bestK;
                }
                for (int i = 0; i < cellTiles.Length; i++)
                    if (cellTiles[i].Idx >= 0) cellTiles[i] = (remap[cellTiles[i].Idx], cellTiles[i].Flags);
                tileList = keptTiles;
            }

            int needed = tileList.Count;
            int vramOffset = MaxSlots - needed;

            // Split into 1-strip sequences of up to 64 tiles each (0x0800501E 4KB stack buffer limit)
            rom.PushPosition(dstLayout + 0x0C);
            int oldSeqCount = rom.ReadInt();
            int oldSeqList = rom.ReadPointer();
            rom.PopPosition();
            var seqPtrs = new List<byte>(oldSeqCount > 0 && oldSeqList > 0 ? rom.ReadBytesAt(oldSeqList, oldSeqCount * 4) : Array.Empty<byte>());

            int addedSeqs = 0;
            for (int start = 0; start < needed; start += MaxSeqFrames)
            {
                int chunkCount = Math.Min(MaxSeqFrames, needed - start);
                byte[] rawTiles = new byte[chunkCount * 64];
                for (int i = 0; i < chunkCount; i++)
                    Buffer.BlockCopy(tileList[start + i], 0, rawTiles, i * 64, 64);

                byte[] stream = Engine.FrameImport.CompressLiteral(rawTiles);
                byte[] stripBlob = new byte[4 + stream.Length];
                BitConverter.GetBytes(rawTiles.Length).CopyTo(stripBlob, 0);
                stream.CopyTo(stripBlob, 4);
                int stripAddr = rom.AllocateFreeSpace(stripBlob.Length);
                rom.WriteBytesAt(stripAddr, stripBlob);

                byte[] seqStruct = new byte[8];
                seqStruct[0] = 1;
                seqStruct[1] = (byte)chunkCount;
                BitConverter.GetBytes((ushort)(vramOffset + start)).CopyTo(seqStruct, 2);
                BitConverter.GetBytes(0x08000000 | stripAddr).CopyTo(seqStruct, 4);
                int seqAddr = rom.AllocateFreeSpace(seqStruct.Length);
                rom.WriteBytesAt(seqAddr, seqStruct);

                seqPtrs.AddRange(BitConverter.GetBytes(0x08000000 | seqAddr));
                addedSeqs++;
            }

            int newSeqList = rom.AllocateFreeSpace(seqPtrs.Count);
            rom.WriteBytesAt(newSeqList, seqPtrs.ToArray());
            rom.PatchInt32(dstLayout + 0x0C, oldSeqCount + addedSeqs);
            rom.PatchInt32(dstLayout + 0x10, 0x08000000 | newSeqList);

            // Build 32x32 tilemap resource (format 0 stored)
            byte[] tilemap = new byte[2048];
            for (int i = 0; i < cellTiles.Length; i++)
            {
                ushort entry = cellTiles[i].Idx < 0
                    ? (ushort)0
                    : (ushort)(((vramOffset + cellTiles[i].Idx) & 0x3FF) | cellTiles[i].Flags);
                tilemap[i * 2] = (byte)(entry & 0xFF);
                tilemap[i * 2 + 1] = (byte)(entry >> 8);
            }
            byte[] mapBlob = new byte[8 + tilemap.Length];
            BitConverter.GetBytes(0).CopyTo(mapBlob, 0);
            BitConverter.GetBytes(tilemap.Length).CopyTo(mapBlob, 4);
            tilemap.CopyTo(mapBlob, 8);
            int tilemapAddr = rom.AllocateFreeSpace(mapBlob.Length);
            rom.WriteBytesAt(tilemapAddr, mapBlob);

            int layerAddr;
            if (asScrollLayer)
            {
                if (game.ScrollLayerHandler == 0)
                    throw new InvalidOperationException("ScrollLayerHandler is not configured for this ROM.");
                byte[] rec = new byte[32];
                BitConverter.GetBytes(0x08000000 | game.ScrollLayerHandler).CopyTo(rec, 0);
                BitConverter.GetBytes(paramX).CopyTo(rec, 0x14);
                BitConverter.GetBytes(paramY).CopyTo(rec, 0x18);
                BitConverter.GetBytes(0x08000000 | tilemapAddr).CopyTo(rec, 0x1C);
                layerAddr = rom.AllocateFreeSpace(rec.Length);
                rom.WriteBytesAt(layerAddr, rec);
            }
            else
            {
                byte[] rec = new byte[0x1C];
                BitConverter.GetBytes(0x08000000 | game.TiledLayerHandler).CopyTo(rec, 0);
                BitConverter.GetBytes(paramX).CopyTo(rec, 4);
                BitConverter.GetBytes(paramY).CopyTo(rec, 8);
                rec[20] = 1; // numCols
                rec[21] = 1; // numRows
                BitConverter.GetBytes(0x08000000 | tilemapAddr).CopyTo(rec, 0x18);
                layerAddr = rom.AllocateFreeSpace(rec.Length);
                rom.WriteBytesAt(layerAddr, rec);
            }

            rom.PatchInt32(dstLayout + 0x14 + dstLayer * 4, 0x08000000 | layerAddr);
            rom.PatchByte(dstLayout + 4 + dstLayer, priority);

            if (alphaBlend)
            {
                int t1 = 1 << dstLayer;
                int t2 = 0x1F & ~t1;
                ushort bldCnt = (ushort)(t1 | (1 << 6) | (t2 << 8));
                rom.WriteBytesAt(dstLayout, new byte[] { (byte)(bldCnt & 0xFF), (byte)(bldCnt >> 8), eva, evb });
            }

            return needed;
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
        /// Quantizes an external PNG (sliced into 8x8 tiles row-major) to the game's 256-color BG palette,
        /// allocates free VRAM slots (0..1023) not used by static or animated tiles, and appends them as
        /// 1-strip sequences on <paramref name="mapOffset"/>. If <paramref name="onlyIndices"/> is non-null,
        /// only those 0-based PNG tile indices are imported (saving VRAM when importing from Tiled).
        /// </summary>
        public static (int AddedCount, Dictionary<int, int> TileMap) AppendCustomTiles(
            ROM rom,
            Config.Game game,
            int mapOffset,
            Bitmap pngBitmap,
            IEnumerable<int>? onlyIndices = null)
        {
            if (mapOffset <= 0) throw new ArgumentOutOfRangeException(nameof(mapOffset));
            int cols = pngBitmap.Width / 8;
            int rows = pngBitmap.Height / 8;
            if (cols <= 0 || rows <= 0)
                throw new InvalidOperationException("Custom tileset PNG must be at least 8x8 pixels.");

            Color[] pal = MapRenderer.ReadBGPalette(rom, game);
            var argbCache = new Dictionary<int, byte>();
            byte Quantize(Color c)
            {
                if (c.A < 128) return 0;
                int key = c.ToArgb();
                if (argbCache.TryGetValue(key, out byte cached)) return cached;
                int bestIdx = 1;
                int bestDist = int.MaxValue;
                for (int i = 1; i < pal.Length; i++)
                {
                    int dr = c.R - pal[i].R;
                    int dg = c.G - pal[i].G;
                    int db = c.B - pal[i].B;
                    int dist = dr * dr + dg * dg + db * db;
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestIdx = i;
                        if (dist == 0) break;
                    }
                }
                argbCache[key] = (byte)bestIdx;
                return (byte)bestIdx;
            }

            HashSet<int>? filter = onlyIndices != null ? new HashSet<int>(onlyIndices) : null;
            var tilesToImport = new List<(int PngIdx, byte[] Pixels)>();

            for (int ty = 0; ty < rows; ty++)
            {
                for (int tx = 0; tx < cols; tx++)
                {
                    int pngIdx = ty * cols + tx;
                    if (filter != null && !filter.Contains(pngIdx)) continue;

                    byte[] block = new byte[64];
                    bool anyOpaque = false;
                    for (int py = 0; py < 8; py++)
                    {
                        for (int px = 0; px < 8; px++)
                        {
                            byte idx = Quantize(pngBitmap.GetPixel(tx * 8 + px, ty * 8 + py));
                            block[py * 8 + px] = idx;
                            if (idx != 0) anyOpaque = true;
                        }
                    }
                    if (!anyOpaque && filter == null) continue;
                    tilesToImport.Add((pngIdx, block));
                }
            }

            if (tilesToImport.Count == 0)
                throw new InvalidOperationException("No non-transparent 8x8 tiles found in the PNG.");

            // Determine free VRAM slots in 0..1023
            bool[] used = new bool[MaxSlots];
            used[0] = true;
            int staticCount = ReadAtlasIndices(rom, mapOffset).Length;
            for (int i = 0; i < Math.Min(staticCount, MaxSlots); i++)
                used[i] = true;
            foreach (var seq in ReadAnimatedSequences(rom, mapOffset))
            {
                for (int s = seq.VramOffset; s < seq.VramOffset + seq.Frames; s++)
                {
                    if (s >= 0 && s < MaxSlots) used[s] = true;
                }
            }

            // Collect contiguous free runs from top (1023) downward, or allocate highest contiguous run first
            var freeSlots = new List<int>();
            for (int s = MaxSlots - 1; s >= 1; s--)
            {
                if (!used[s]) freeSlots.Add(s);
            }

            if (tilesToImport.Count > freeSlots.Count)
                throw new InvalidOperationException($"Not enough free VRAM tile slots on this map (need {tilesToImport.Count}, only {freeSlots.Count} free out of {MaxSlots}).");

            // Take the highest freeSlots and sort ascending so contiguous runs stay in order
            var chosen = freeSlots.Take(tilesToImport.Count).OrderBy(s => s).ToList();
            var runs = new List<(int Start, int Count)>();
            int runStart = chosen[0], runCount = 1;
            for (int i = 1; i < chosen.Count; i++)
            {
                if (chosen[i] == runStart + runCount && runCount < MaxSeqFrames)
                {
                    runCount++;
                }
                else
                {
                    runs.Add((runStart, runCount));
                    runStart = chosen[i];
                    runCount = 1;
                }
            }
            runs.Add((runStart, runCount));

            rom.PushPosition(mapOffset + 0x0C);
            int oldSeqCount = rom.ReadInt();
            int oldSeqList = rom.ReadPointer();
            rom.PopPosition();
            if (oldSeqCount + runs.Count > MaxSequences)
                throw new InvalidOperationException($"This map would need {oldSeqCount + runs.Count} tile sequences, exceeding the GBA limit of {MaxSequences} (max {MaxSeqFrames} tiles per sequence). Use 'Smart PNG to BG Layers' with 'Replace old tileset' enabled, or fewer unique tiles.");
            var seqPtrs = new List<byte>(oldSeqCount > 0 && oldSeqList > 0 ? rom.ReadBytesAt(oldSeqList, oldSeqCount * 4) : Array.Empty<byte>());

            var tileMap = new Dictionary<int, int>();
            int tileCursor = 0;
            int addedSeqs = 0;

            foreach (var (start, count) in runs)
            {
                byte[] rawTiles = new byte[count * 64];
                for (int i = 0; i < count; i++)
                {
                    var (pngIdx, pixels) = tilesToImport[tileCursor++];
                    Buffer.BlockCopy(pixels, 0, rawTiles, i * 64, 64);
                    tileMap[pngIdx] = start + i;
                }

                byte[] stream = Engine.FrameImport.CompressLiteral(rawTiles);
                byte[] stripBlob = new byte[4 + stream.Length];
                BitConverter.GetBytes(rawTiles.Length).CopyTo(stripBlob, 0);
                stream.CopyTo(stripBlob, 4);
                int stripAddr = rom.AllocateFreeSpace(stripBlob.Length);
                rom.WriteBytesAt(stripAddr, stripBlob);

                byte[] seqStruct = new byte[8];
                seqStruct[0] = 1;
                seqStruct[1] = (byte)count;
                BitConverter.GetBytes((ushort)start).CopyTo(seqStruct, 2);
                BitConverter.GetBytes(0x08000000 | stripAddr).CopyTo(seqStruct, 4);
                int seqAddr = rom.AllocateFreeSpace(seqStruct.Length);
                rom.WriteBytesAt(seqAddr, seqStruct);

                seqPtrs.AddRange(BitConverter.GetBytes(0x08000000 | seqAddr));
                addedSeqs++;
            }

            int newSeqList = rom.AllocateFreeSpace(seqPtrs.Count);
            rom.WriteBytesAt(newSeqList, seqPtrs.ToArray());
            rom.PatchInt32(mapOffset + 0x0C, oldSeqCount + addedSeqs);
            rom.PatchInt32(mapOffset + 0x10, 0x08000000 | newSeqList);

            return (tileMap.Count, tileMap);
        }


        public sealed record SmartPngImportResult(int TilesAdded, int MergedTiles, int UpdatedLayers, int UpdatedCells, List<string> Notes);

        public static int CountFreeVramSlots(ROM rom, int mapOffset)
        {
            if (mapOffset <= 0) return 0;
            bool[] used = new bool[MaxSlots];
            used[0] = true;
            int staticCount = ReadAtlasIndices(rom, mapOffset).Length;
            for (int i = 0; i < Math.Min(staticCount, MaxSlots); i++)
                used[i] = true;
            foreach (var seq in ReadAnimatedSequences(rom, mapOffset))
            {
                for (int s = seq.VramOffset; s < seq.VramOffset + seq.Frames; s++)
                {
                    if (s >= 0 && s < MaxSlots) used[s] = true;
                }
            }
            int free = 0;
            for (int s = 1; s < MaxSlots; s++)
                if (!used[s]) free++;
            return free;
        }

        /// <summary>
        /// Imports assigned 8x8 regions of a PNG into BG0..BG3 on <paramref name="mapOffset"/>:
        /// deduplicates 8x8 tiles (including X/Y flips), quantizes to the game's 256-color BG palette,
        /// merges closest-matching tiles if needed to fit free VRAM slots, expands target layer grids
        /// if necessary, and writes each cell's tile ID + flip flags to its assigned BG layer.
        /// </summary>
        public static SmartPngImportResult ImportSmartPngLayers(
            ROM rom,
            Config.Game game,
            int mapOffset,
            Bitmap pngBitmap,
            int[,] layerAssignment,
            bool clearUnassignedOnTouchedLayers = false,
            bool replaceOldTileset = false,
            bool clearOtherEditableLayers = false)
        {
            if (mapOffset <= 0) throw new ArgumentOutOfRangeException(nameof(mapOffset));
            int tilesW = layerAssignment.GetLength(0);
            int tilesH = layerAssignment.GetLength(1);
            if (tilesW <= 0 || tilesH <= 0)
                throw new InvalidOperationException("No tile grid to import.");

            Color[] pal = MapRenderer.ReadBGPalette(rom, game);
            var argbCache = new Dictionary<int, byte>();
            byte Quantize(Color c)
            {
                if (c.A < 128) return 0;
                int key = c.ToArgb();
                if (argbCache.TryGetValue(key, out byte cached)) return cached;
                int bestIdx = 1;
                int bestDist = int.MaxValue;
                for (int i = 1; i < pal.Length; i++)
                {
                    int dr = c.R - pal[i].R;
                    int dg = c.G - pal[i].G;
                    int db = c.B - pal[i].B;
                    int dist = dr * dr + dg * dg + db * db;
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestIdx = i;
                        if (dist == 0) break;
                    }
                }
                argbCache[key] = (byte)bestIdx;
                return (byte)bestIdx;
            }

            static byte[] Orient(byte[] src, bool fx, bool fy)
            {
                if (!fx && !fy) return src;
                byte[] dst = new byte[64];
                for (int y = 0; y < 8; y++)
                {
                    int sy = fy ? 7 - y : y;
                    for (int x = 0; x < 8; x++)
                        dst[y * 8 + x] = src[sy * 8 + (fx ? 7 - x : x)];
                }
                return dst;
            }

            bool[] layerTouched = new bool[4];
            var tileList = new List<byte[]>();
            var tileToIdx = new Dictionary<string, (int Idx, int Flags)>();
            var cellTiles = new (int Idx, int Flags)[tilesW, tilesH];

            for (int ty = 0; ty < tilesH; ty++)
            {
                for (int tx = 0; tx < tilesW; tx++)
                {
                    cellTiles[tx, ty] = (-1, 0);
                    int layer = layerAssignment[tx, ty];
                    if (layer is < 0 or > 3) continue;
                    layerTouched[layer] = true;

                    byte[] block = new byte[64];
                    bool anyOpaque = false;
                    for (int py = 0; py < 8; py++)
                    {
                        int sy = ty * 8 + py;
                        for (int px = 0; px < 8; px++)
                        {
                            int sx = tx * 8 + px;
                            byte idx = (sx < pngBitmap.Width && sy < pngBitmap.Height)
                                ? Quantize(pngBitmap.GetPixel(sx, sy))
                                : (byte)0;
                            block[py * 8 + px] = idx;
                            if (idx != 0) anyOpaque = true;
                        }
                    }

                    if (!anyOpaque) continue;

                    string key = Convert.ToHexString(block);
                    if (!tileToIdx.TryGetValue(key, out var match))
                    {
                        int localIdx = tileList.Count;
                        tileList.Add(block);
                        for (int f = 0; f <= 3; f++)
                        {
                            bool fx = (f & 1) != 0, fy = (f & 2) != 0;
                            int oamFlags = (fx ? (1 << 10) : 0) | (fy ? (1 << 11) : 0);
                            tileToIdx.TryAdd(Convert.ToHexString(Orient(block, fx, fy)), (localIdx, oamFlags));
                        }
                        match = (localIdx, 0);
                    }
                    cellTiles[tx, ty] = match;
                }
            }

            if (!layerTouched.Any(x => x))
                throw new InvalidOperationException("No regions were assigned to BG0–BG3.");

            if (replaceOldTileset)
            {
                // Keep only static slots still referenced by untouched editable layers; if none, free all 1..1023.
                int maxKeepStatic = 0;
                bool anyUntouchedAnim = false;
                var animSeqs = ReadAnimatedSequences(rom, mapOffset);
                int curStaticCount = ReadAtlasIndices(rom, mapOffset).Length;

                for (int l = 0; l < 4; l++)
                {
                    if (layerTouched[l] || clearOtherEditableLayers) continue;
                    rom.PushPosition(mapOffset + 0x14 + l * 4);
                    int lAddr = rom.ReadPointer();
                    rom.PopPosition();
                    var ed = TileLayerEditor.Open(rom, lAddr, game);
                    if (ed == null) continue;

                    byte[] flat = ed.ExportTilemap();
                    for (int bi = 0; bi + 1 < flat.Length; bi += 2)
                    {
                        ushort entry = (ushort)(flat[bi] | (flat[bi + 1] << 8));
                        int slot = entry & 0x3FF;
                        if (slot == 0) continue;
                        if (slot < curStaticCount)
                            maxKeepStatic = Math.Max(maxKeepStatic, slot);
                        else
                            anyUntouchedAnim = true;
                    }
                }

                // Shrink static tileset table to (maxKeepStatic + 1) entries (minimum 1 entry = blank slot 0)
                byte[] oldTable = ReadTable(rom, mapOffset);
                int keepEntries = Math.Max(1, Math.Min(oldTable.Length / 2, maxKeepStatic + 1));
                byte[] newTable = new byte[keepEntries * 2];
                if (maxKeepStatic > 0 && oldTable.Length >= newTable.Length)
                    Array.Copy(oldTable, 0, newTable, 0, newTable.Length);

                byte[] tableBlob = new byte[8 + newTable.Length];
                BitConverter.GetBytes(0).CopyTo(tableBlob, 0);
                BitConverter.GetBytes(newTable.Length).CopyTo(tableBlob, 4);
                newTable.CopyTo(tableBlob, 8);
                int newTableAddr = rom.AllocateFreeSpace(tableBlob.Length);
                rom.WriteBytesAt(newTableAddr, tableBlob);
                rom.PatchInt32(mapOffset + TableFieldOffset, 0x08000000 | newTableAddr);

                if (!anyUntouchedAnim && animSeqs.Count > 0)
                {
                    rom.PatchInt32(mapOffset + 0x0C, 0);
                    rom.PatchInt32(mapOffset + 0x10, 0);
                }
            }

            // Check free VRAM slots
            bool[] used = new bool[MaxSlots];
            used[0] = true;
            int staticCount = ReadAtlasIndices(rom, mapOffset).Length;
            for (int i = 0; i < Math.Min(staticCount, MaxSlots); i++)
                used[i] = true;
            foreach (var seq in ReadAnimatedSequences(rom, mapOffset))
            {
                for (int s = seq.VramOffset; s < seq.VramOffset + seq.Frames; s++)
                {
                    if (s >= 0 && s < MaxSlots) used[s] = true;
                }
            }

            rom.PushPosition(mapOffset + 0x0C);
            int curSeqCount = rom.ReadInt();
            rom.PopPosition();
            int maxNewSeqs = Math.Max(0, MaxSequences - curSeqCount);

            var allRuns = new List<List<int>>();
            var curRun = new List<int>();
            for (int s = 1; s < MaxSlots; s++)
            {
                if (!used[s])
                {
                    curRun.Add(s);
                    if (curRun.Count == MaxSeqFrames)
                    {
                        allRuns.Add(curRun);
                        curRun = new List<int>();
                    }
                }
                else if (curRun.Count > 0)
                {
                    allRuns.Add(curRun);
                    curRun = new List<int>();
                }
            }
            if (curRun.Count > 0) allRuns.Add(curRun);

            var freeSlots = allRuns
                .OrderByDescending(r => r.Count)
                .ThenByDescending(r => r[0])
                .Take(maxNewSeqs)
                .SelectMany(r => r)
                .ToList();

            if (tileList.Count > 0 && freeSlots.Count == 0)
                throw new InvalidOperationException("This map has no free VRAM tile slots or sequence slots left (max 16 sequences / 896 tiles).");

            var notes = new List<string>();
            int mergedTiles = 0;

            if (tileList.Count > freeSlots.Count)
            {
                int originalCount = tileList.Count;
                int[] counts = new int[tileList.Count];
                for (int ty = 0; ty < tilesH; ty++)
                    for (int tx = 0; tx < tilesW; tx++)
                        if (cellTiles[tx, ty].Idx >= 0) counts[cellTiles[tx, ty].Idx]++;

                var keepOrder = Enumerable.Range(0, tileList.Count)
                    .OrderByDescending(i => counts[i])
                    .Take(freeSlots.Count)
                    .ToList();
                var remap = new int[tileList.Count];
                var keptTiles = new List<byte[]>(freeSlots.Count);
                for (int k = 0; k < keepOrder.Count; k++)
                {
                    remap[keepOrder[k]] = k;
                    keptTiles.Add(tileList[keepOrder[k]]);
                }
                var keptSet = new HashSet<int>(keepOrder);
                for (int i = 0; i < tileList.Count; i++)
                {
                    if (keptSet.Contains(i)) continue;
                    byte[] a = tileList[i];
                    int bestK = 0;
                    long bestErr = long.MaxValue;
                    for (int k = 0; k < keptTiles.Count; k++)
                    {
                        byte[] b = keptTiles[k];
                        long err = 0;
                        for (int p = 0; p < 64; p++)
                        {
                            if (a[p] == b[p]) continue;
                            Color ca = pal[a[p]], cb = pal[b[p]];
                            int dr = ca.R - cb.R, dg = ca.G - cb.G, db = ca.B - cb.B;
                            err += dr * dr + dg * dg + db * db;
                            if (err >= bestErr) break;
                        }
                        if (err < bestErr) { bestErr = err; bestK = k; }
                    }
                    remap[i] = bestK;
                }
                for (int ty = 0; ty < tilesH; ty++)
                    for (int tx = 0; tx < tilesW; tx++)
                        if (cellTiles[tx, ty].Idx >= 0)
                            cellTiles[tx, ty] = (remap[cellTiles[tx, ty].Idx], cellTiles[tx, ty].Flags);
                tileList = keptTiles;
                mergedTiles = originalCount - keptTiles.Count;
                notes.Add($"Merged {mergedTiles} similar 8x8 tile(s) so all {originalCount} unique tiles fit into the {freeSlots.Count} free VRAM slots.");
            }

            int[] idxToVramSlot = Array.Empty<int>();
            if (tileList.Count > 0)
            {
                var chosen = freeSlots.Take(tileList.Count).OrderBy(s => s).ToList();
                var runs = new List<(int Start, int Count)>();
                int runStart = chosen[0], runCount = 1;
                for (int i = 1; i < chosen.Count; i++)
                {
                    if (chosen[i] == runStart + runCount && runCount < MaxSeqFrames)
                    {
                        runCount++;
                    }
                    else
                    {
                        runs.Add((runStart, runCount));
                        runStart = chosen[i];
                        runCount = 1;
                    }
                }
                runs.Add((runStart, runCount));

                rom.PushPosition(mapOffset + 0x0C);
                int oldSeqCount = rom.ReadInt();
                int oldSeqList = rom.ReadPointer();
                rom.PopPosition();
                var seqPtrs = new List<byte>(oldSeqCount > 0 && oldSeqList > 0 ? rom.ReadBytesAt(oldSeqList, oldSeqCount * 4) : Array.Empty<byte>());

                idxToVramSlot = new int[tileList.Count];
                int tileCursor = 0;
                int addedSeqs = 0;

                foreach (var (start, count) in runs)
                {
                    byte[] rawTiles = new byte[count * 64];
                    for (int i = 0; i < count; i++)
                    {
                        Buffer.BlockCopy(tileList[tileCursor], 0, rawTiles, i * 64, 64);
                        idxToVramSlot[tileCursor] = start + i;
                        tileCursor++;
                    }

                    byte[] stream = Engine.FrameImport.CompressLiteral(rawTiles);
                    byte[] stripBlob = new byte[4 + stream.Length];
                    BitConverter.GetBytes(rawTiles.Length).CopyTo(stripBlob, 0);
                    stream.CopyTo(stripBlob, 4);
                    int stripAddr = rom.AllocateFreeSpace(stripBlob.Length);
                    rom.WriteBytesAt(stripAddr, stripBlob);

                    byte[] seqStruct = new byte[8];
                    seqStruct[0] = 1;
                    seqStruct[1] = (byte)count;
                    BitConverter.GetBytes((ushort)start).CopyTo(seqStruct, 2);
                    BitConverter.GetBytes(0x08000000 | stripAddr).CopyTo(seqStruct, 4);
                    int seqAddr = rom.AllocateFreeSpace(seqStruct.Length);
                    rom.WriteBytesAt(seqAddr, seqStruct);

                    seqPtrs.AddRange(BitConverter.GetBytes(0x08000000 | seqAddr));
                    addedSeqs++;
                }

                int newSeqList = rom.AllocateFreeSpace(seqPtrs.Count);
                rom.WriteBytesAt(newSeqList, seqPtrs.ToArray());
                rom.PatchInt32(mapOffset + 0x0C, oldSeqCount + addedSeqs);
                rom.PatchInt32(mapOffset + 0x10, 0x08000000 | newSeqList);
            }

            int baseNeedCols = Math.Max(1, (tilesW + 31) / 32);
            int baseNeedRows = Math.Max(1, (tilesH + 31) / 32);
            int updatedLayers = 0;
            int updatedCells = 0;

            for (int l = 0; l < 4; l++)
            {
                if (!layerTouched[l] && !clearOtherEditableLayers) continue;

                rom.PushPosition(mapOffset + 0x14 + l * 4);
                int layerAddr = rom.ReadPointer();
                rom.PopPosition();

                var testEditor = TileLayerEditor.Open(rom, layerAddr, game);
                if (testEditor == null)
                {
                    notes.Add($"Skipped BG{l}: this layer is empty or uses a special non-tiled format in the ROM.");
                    continue;
                }

                int needCols = Math.Max(baseNeedCols, (tilesW * 8 + Math.Max(0, testEditor.OffX) + 255) / 256);
                int needRows = Math.Max(baseNeedRows, (tilesH * 8 + Math.Max(0, testEditor.OffY) + 255) / 256);
                EnsureLayerGrid(rom, game, mapOffset, l, needCols, needRows);
                rom.PushPosition(mapOffset + 0x14 + l * 4);
                int newLayerAddr = rom.ReadPointer();
                rom.PopPosition();
                var editor = TileLayerEditor.Open(rom, newLayerAddr, game);
                if (editor == null) continue;

                int layerCells = 0;
                if (!layerTouched[l] && clearOtherEditableLayers)
                {
                    int wTiles = editor.NumCols * 32;
                    int hTiles = editor.NumRows * 32;
                    for (int ty = 0; ty < hTiles; ty++)
                    {
                        for (int tx = 0; tx < wTiles; tx++)
                        {
                            int wx = tx * 8 - editor.OffX;
                            int wy = ty * 8 - editor.OffY;
                            if (editor.GetTile(wx, wy) is ushort prev && prev != 0 && editor.SetTile(wx, wy, 0))
                                layerCells++;
                        }
                    }
                    if (layerCells > 0)
                    {
                        updatedLayers++;
                        updatedCells += layerCells;
                    }
                    continue;
                }

                for (int ty = 0; ty < tilesH; ty++)
                {
                    for (int tx = 0; tx < tilesW; tx++)
                    {
                        bool isAssignedHere = layerAssignment[tx, ty] == l;
                        if (!isAssignedHere && !clearUnassignedOnTouchedLayers) continue;

                        ushort entry = 0;
                        if (isAssignedHere && cellTiles[tx, ty].Idx >= 0)
                        {
                            int slot = idxToVramSlot[cellTiles[tx, ty].Idx];
                            entry = (ushort)((slot & 0x3FF) | cellTiles[tx, ty].Flags);
                        }

                        if (editor.SetTile(tx * 8, ty * 8, entry))
                            layerCells++;
                    }
                }

                if (layerCells > 0)
                {
                    updatedLayers++;
                    updatedCells += layerCells;
                }
            }

            return new SmartPngImportResult(tileList.Count, mergedTiles, updatedLayers, updatedCells, notes);
        }

        // Animated tile sequences (map +0xC count, +0x10 pointer array) are uploaded at their own
        // vramOffset..vramOffset+frames-1 tile ids -- see MapRenderer.DrawTileset.
        public static List<(int VramOffset, int Frames, int FirstStripPtr)> ReadAnimatedSequences(ROM rom, int mapOffset)
        {
            var result = new List<(int, int, int)>();
            if (mapOffset <= 0) return result;

            rom.PushPosition(mapOffset + 0xC);
            int sequenceCount = rom.ReadInt();
            int sequencePointer = rom.ReadPointer();
            rom.PopPosition();
            if (sequenceCount <= 0 || sequencePointer == 0) return result;

            for (int i = 0; i < sequenceCount; i++)
            {
                rom.PushPosition(sequencePointer + (i * 4));
                int structPointer = rom.ReadPointer();
                rom.PopPosition();
                if (structPointer <= 0) continue;

                rom.PushPosition(structPointer);
                int strips = rom.ReadByte();
                int frames = rom.ReadByte();
                int vramOffset = rom.ReadShort();
                int firstStripPtr = strips > 0 ? rom.ReadPointer() : 0;
                rom.PopPosition();

                if (frames > 0)
                    result.Add((vramOffset, frames, firstStripPtr));
            }
            return result;
        }

        private static bool SlotIsInAnimatedRange(ROM rom, int mapOffset, int slot)
        {
            foreach (var (vramOffset, frames, _) in ReadAnimatedSequences(rom, mapOffset))
            {
                if (slot >= vramOffset && slot <= vramOffset + frames - 1) return true;
            }
            return false;
        }
    }
}
