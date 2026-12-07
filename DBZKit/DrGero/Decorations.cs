using DrGero.IO;

namespace DrGero.Rendering
{
    /// <summary>
    /// Copying a decoration's look between layouts.
    ///
    /// A decoration record (graphicObjects, 24 bytes) is a box plus OAM attributes: +0x10 shape/size, +0x14 a tile
    /// index into its LAYOUT's sprite sheet (Map_VariationEntry +0x2C, 8bpp, in 32-byte OAM units: 2 per 64-byte
    /// tile), +0x16 depth, +0x17 a flag. GraphicObjectController_Create uploads that whole sheet to OBJ VRAM
    /// (ObjVram_Alloc(sheet size)) and every decoration on the layout draws from it. The OBJ palette is one for
    /// the whole game (ItemIconReader.ReadOBJPalette), so a frame from another map only needs its tiles.
    ///
    /// Importing appends the frame's tiles to this layout's sheet (or reuses them if the sheet already has them),
    /// writes the sheet back as a stored resource (format 0, which Resource_LoadOrDecompress copies as-is) and
    /// repoints +0x2C for this layout only: other layouts that shared the old sheet keep it.
    /// ObjVram_Alloc returns -1 when sprite VRAM is full, so a sheet is capped at <see cref="MaxSheetBytes"/>, the
    /// largest a regular field map ships with (Z8A48, which also has enemies on screen).
    /// </summary>
    public static class Decorations
    {
        public const int MaxSheetBytes = 10240;

        /// <summary>
        /// Record +0x17: shown when the map loads (1) or hidden (0). GraphicObject_Create keeps it as a bool the draw
        /// check (0x80071FA) tests first; message 4 (0x8007298) sets it from a script: arg = index*2 + visible.
        /// Opcode 30 sends index*2, i.e. hides decoration n (how a broken gate rock goes away). Some shipped
        /// decorations start hidden and are shown by their map's scripts (event objects).
        /// </summary>
        public const int VisibleFlagOffset = 0x17;

        public static bool IsVisible(ROM rom, int record) => rom.ReadBytesAt(record + VisibleFlagOffset, 1)[0] != 0;
        public static void SetVisible(ROM rom, int record, bool visible) => rom.PatchByte(record + VisibleFlagOffset, (byte)(visible ? 1 : 0));
        private const int SheetFieldOffset = 0x2C;
        private const int TileBytes = 64;

        private static int SheetPointer(ROM rom, int layout) => BitConverter.ToInt32(rom.ReadBytesAt(layout + SheetFieldOffset, 4)) & 0x01FFFFFF;

        private static byte[] ReadSheet(ROM rom, int layout)
        {
            int p = SheetPointer(rom, layout);
            return p == 0 ? Array.Empty<byte>() : JCALG1.Decompress(rom, p);
        }

        /// <summary>
        /// The 24 bytes a new decoration on <paramref name="targetLayout"/> should start from to look like
        /// <paramref name="templateRecord"/> (a graphicObjects record on <paramref name="templateLayout"/>; 0 = the
        /// target itself). Imports the frame's tiles into the target's sheet when the two layouts use different
        /// sheets. The box is the template's; callers move it.
        /// </summary>
        public static byte[] TemplateFor(ROM rom, int targetLayout, int templateRecord, int templateLayout)
        {
            byte[] record = rom.ReadBytesAt(templateRecord, EntityReader.GraphicObjectRecordSize);
            if (templateLayout == 0 || templateLayout == targetLayout || SheetPointer(rom, templateLayout) == SheetPointer(rom, targetLayout))
                return record;

            int w = BitConverter.ToInt32(record, 8) - BitConverter.ToInt32(record, 0);
            int h = BitConverter.ToInt32(record, 12) - BitConverter.ToInt32(record, 4);
            int tiles = Math.Max(1, w / 8) * Math.Max(1, h / 8);
            int firstTile = BitConverter.ToUInt16(record, 0x14) / 2;

            byte[] source = ReadSheet(rom, templateLayout);
            if ((firstTile + tiles) * TileBytes > source.Length)
                throw new InvalidOperationException("That decoration's frame runs past its own map's sprite sheet, so it can't be copied.");
            byte[] frame = source.AsSpan(firstTile * TileBytes, tiles * TileBytes).ToArray();

            byte[] sheet = ReadSheet(rom, targetLayout);
            int at = FindFrame(sheet, frame);
            if (at < 0)
            {
                if (sheet.Length + frame.Length > MaxSheetBytes)
                    throw new InvalidOperationException(
                        $"This layout's decoration sheet would grow to {sheet.Length + frame.Length} bytes. Decorations share sprite memory with " +
                        $"characters and enemies, and no regular map in the game goes past {MaxSheetBytes}, so it was refused. " +
                        "Use decorations already on this map, or fewer kinds from other maps.");
                int alignedLen = ((sheet.Length + TileBytes - 1) / TileBytes) * TileBytes;
                at = alignedLen / TileBytes;
                var grown = new byte[alignedLen + frame.Length];
                sheet.CopyTo(grown, 0);
                frame.CopyTo(grown, alignedLen);

                byte[] stream = Engine.FrameImport.CompressLiteral(grown);
                var blob = new byte[8 + stream.Length];
                BitConverter.GetBytes(1).CopyTo(blob, 0);            // format 1 = JCALG1 (matches all stock sheets)
                BitConverter.GetBytes(grown.Length).CopyTo(blob, 4); // size (ObjVram_Alloc reads this too)
                stream.CopyTo(blob, 8);
                int sheetAt = rom.AllocateFreeSpace(blob.Length);
                rom.WriteBytesAt(sheetAt, blob);
                rom.PatchInt32(targetLayout + SheetFieldOffset, 0x08000000 | sheetAt);
            }

            BitConverter.GetBytes((ushort)(at * 2)).CopyTo(record, 0x14);
            return record;
        }

        private static readonly (int W, int H, int Shape, int Size)[] Shapes =
        [
            (8, 8, 0, 0), (16, 16, 0, 1), (32, 32, 0, 2), (64, 64, 0, 3),
            (16, 8, 1, 0), (32, 8, 1, 1), (32, 16, 1, 2), (64, 32, 1, 3),
            (8, 16, 2, 0), (8, 32, 2, 1), (16, 32, 2, 2), (32, 64, 2, 3),
        ];

        private static int ImportTilesIntoSheet(ROM rom, int layoutOffset, int width, int height, byte[] objIndexedPixels)
        {
            if (!Shapes.Any(s => s.W == width && s.H == height))
                throw new InvalidOperationException($"Decoration size {width}x{height} is not a GBA OAM size (use e.g. 16x16, 32x32, 32x16, 16x32, 64x64).");
            if (objIndexedPixels.Length != width * height)
                throw new ArgumentException("Pixel data length must match width * height.", nameof(objIndexedPixels));

            byte[] frame = ImageImport.ToTiles(objIndexedPixels, width, height);
            byte[] sheet = ReadSheet(rom, layoutOffset);
            int at = FindFrame(sheet, frame);
            if (at < 0)
            {
                int alignedLen = ((sheet.Length + TileBytes - 1) / TileBytes) * TileBytes;
                if (alignedLen + frame.Length > MaxSheetBytes)
                    throw new InvalidOperationException($"This layout's decoration sheet would grow to {alignedLen + frame.Length} bytes (max {MaxSheetBytes}).");
                at = alignedLen / TileBytes;
                var grown = new byte[alignedLen + frame.Length];
                sheet.CopyTo(grown, 0);
                frame.CopyTo(grown, alignedLen);

                byte[] stream = Engine.FrameImport.CompressLiteral(grown);
                var blob = new byte[8 + stream.Length];
                BitConverter.GetBytes(1).CopyTo(blob, 0);
                BitConverter.GetBytes(grown.Length).CopyTo(blob, 4);
                stream.CopyTo(blob, 8);
                int sheetAt = rom.AllocateFreeSpace(blob.Length);
                rom.WriteBytesAt(sheetAt, blob);
                rom.PatchInt32(layoutOffset + SheetFieldOffset, 0x08000000 | sheetAt);
            }
            return at;
        }

        private static uint BuildOamAttr(int width, int height, uint existingAttr = 0x00002000u)
        {
            var s = Shapes.First(t => t.W == width && t.H == height);
            uint attr = existingAttr & ~0xC000C000u; // clear shape (bits 14-15) and size (bits 30-31)
            attr |= 0x2000u; // 256-colour (8bpp)
            attr |= (uint)(s.Shape << 14);
            attr |= (uint)(s.Size << 30);
            return attr;
        }

        /// <summary>Pads a <=64x64 image to the smallest GBA OAM sprite shape that fits.</summary>
        public static (int Width, int Height, byte[] Pixels) FitToOamShape(int width, int height, byte[] objIndexedPixels)
        {
            if (width <= 0 || height <= 0 || width > 64 || height > 64)
                throw new InvalidOperationException($"Decoration PNG must be at most 64x64 (got {width}x{height}).");
            if (Shapes.Any(s => s.W == width && s.H == height))
                return (width, height, objIndexedPixels);

            var shape = Shapes.Where(s => s.W >= width && s.H >= height).OrderBy(s => s.W * s.H).First();
            var padded = new byte[shape.W * shape.H];
            int ox = (shape.W - width) / 2, oy = shape.H - height;
            for (int y = 0; y < height; y++)
                Array.Copy(objIndexedPixels, y * width, padded, (oy + y) * shape.W + ox, width);
            return (shape.W, shape.H, padded);
        }

        /// <summary>Replaces a decoration's sprite graphic (and size if changed) in its layout's sprite sheet.</summary>
        public static void ReplaceGraphic(ROM rom, int layoutOffset, int recordAddress, int width, int height, byte[] objIndexedPixels)
        {
            var (w, h, pixels) = FitToOamShape(width, height, objIndexedPixels);
            int x0 = BitConverter.ToInt32(rom.ReadBytesAt(recordAddress, 4));
            int y0 = BitConverter.ToInt32(rom.ReadBytesAt(recordAddress + 4, 4));
            int oldW = Math.Max(8, BitConverter.ToInt32(rom.ReadBytesAt(recordAddress + 8, 4)) - x0);
            int oldH = Math.Max(8, BitConverter.ToInt32(rom.ReadBytesAt(recordAddress + 12, 4)) - y0);
            int oldTile = BitConverter.ToUInt16(rom.ReadBytesAt(recordAddress + 0x14, 2)) / 2;
            uint oldAttr = BitConverter.ToUInt32(rom.ReadBytesAt(recordAddress + 0x10, 4));

            int oldTiles = Math.Max(1, oldW / 8) * Math.Max(1, oldH / 8);
            int newTiles = Math.Max(1, w / 8) * Math.Max(1, h / 8);
            byte[] sheet = ReadSheet(rom, layoutOffset);

            int tileIndex;
            if (newTiles == oldTiles && oldTile >= 0 && (oldTile + oldTiles) * TileBytes <= sheet.Length)
            {
                // Overwrite existing tiles in place so replacing never exceeds MaxSheetBytes.
                byte[] frame = ImageImport.ToTiles(pixels, w, h);
                frame.CopyTo(sheet, oldTile * TileBytes);
                byte[] stream = Engine.FrameImport.CompressLiteral(sheet);
                var blob = new byte[8 + stream.Length];
                BitConverter.GetBytes(1).CopyTo(blob, 0);
                BitConverter.GetBytes(sheet.Length).CopyTo(blob, 4);
                stream.CopyTo(blob, 8);
                int sheetAt = rom.AllocateFreeSpace(blob.Length);
                rom.WriteBytesAt(sheetAt, blob);
                rom.PatchInt32(layoutOffset + SheetFieldOffset, 0x08000000 | sheetAt);
                tileIndex = oldTile;
            }
            else
            {
                tileIndex = ImportTilesIntoSheet(rom, layoutOffset, w, h, pixels);
            }

            rom.PatchInt32(recordAddress + 8, x0 + w);
            rom.PatchInt32(recordAddress + 12, y0 + h);
            rom.PatchInt32(recordAddress + 0x10, (int)BuildOamAttr(w, h, oldAttr));
            rom.WriteBytesAt(recordAddress + 0x14, BitConverter.GetBytes((ushort)(tileIndex * 2)));
        }

        /// <summary>Imports a new decoration graphic into <paramref name="layoutOffset"/> and appends a graphicObjects record. Returns the new index.</summary>
        public static int AddNew(ROM rom, int layoutOffset, int width, int height, byte[] objIndexedPixels, int x = 128, int y = 128, bool visible = true)
        {
            var (w, h, pixels) = FitToOamShape(width, height, objIndexedPixels);
            width = w; height = h; objIndexedPixels = pixels;
            int count = BitConverter.ToInt32(rom.ReadBytesAt(layoutOffset + 0x24, 4));
            if (count >= 255) throw new InvalidOperationException("This layout already has 255 decorations.");
            int baseAt = BitConverter.ToInt32(rom.ReadBytesAt(layoutOffset + 0x28, 4)) & 0x01FFFFFF;

            int tileIndex = ImportTilesIntoSheet(rom, layoutOffset, width, height, objIndexedPixels);
            var rec = new byte[EntityReader.GraphicObjectRecordSize];
            BitConverter.GetBytes(x).CopyTo(rec, 0);
            BitConverter.GetBytes(y).CopyTo(rec, 4);
            BitConverter.GetBytes(x + width).CopyTo(rec, 8);
            BitConverter.GetBytes(y + height).CopyTo(rec, 12);
            BitConverter.GetBytes(BuildOamAttr(width, height)).CopyTo(rec, 0x10);
            BitConverter.GetBytes((ushort)(tileIndex * 2)).CopyTo(rec, 0x14);
            rec[VisibleFlagOffset] = (byte)(visible ? 1 : 0);

            var list = new List<byte>(baseAt <= 0 || count <= 0 ? Array.Empty<byte>() : rom.ReadBytesAt(baseAt, count * EntityReader.GraphicObjectRecordSize));
            list.AddRange(rec);
            int listAt = rom.AllocateFreeSpace(list.Count);
            rom.WriteBytesAt(listAt, list.ToArray());
            rom.PatchInt32(layoutOffset + 0x24, count + 1);
            rom.PatchInt32(layoutOffset + 0x28, 0x08000000 | listAt);
            return count;
        }

        // Tile index where the sheet already holds exactly these tiles, or -1.
        private static int FindFrame(byte[] sheet, byte[] frame)
        {
            for (int t = 0; (t * TileBytes) + frame.Length <= sheet.Length; t++)
                if (sheet.AsSpan(t * TileBytes, frame.Length).SequenceEqual(frame)) return t;
            return -1;
        }
    }
}
