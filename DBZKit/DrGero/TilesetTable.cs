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
