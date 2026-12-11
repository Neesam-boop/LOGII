using DrGero;
using DrGero.Config;
using DrGero.IO;
using DrGero.Rendering;
using DrGero.Types;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Dragon_Radar
{
    internal static class TiledMapIO
    {
        private const int TileSize = 8;
        private const int TilesetColumns = 16;
        private const uint TiledFlipH = 0x80000000u;
        private const uint TiledFlipV = 0x40000000u;
        private const uint TiledGidMask = 0x1FFFFFFFu;

        public sealed record ExportResult(string TmxPath, string MapPngPath, string TilesetPngPath, int LayerCount, int TileWidth, int TileHeight);
        public sealed record ImportResult(int UpdatedLayers, int UpdatedTiles, int CollisionCellsUpdated, List<string> Notes);
        public sealed record BatchExportResult(int ExportedMaps, int TotalPngs, List<string> Errors);

        public static ExportResult ExportToTiled(
            string tmxPath,
            ROM rom,
            Game game,
            int mapOffset,
            MapEntry entry,
            Bitmap compositeBitmap,
            bool[,]? collisionGrid,
            Func<int, TileLayerEditor?> getTileEditor)
        {
            string dir = Path.GetDirectoryName(tmxPath) ?? ".";
            string baseName = Path.GetFileNameWithoutExtension(tmxPath);
            Directory.CreateDirectory(dir);

            string mapPngPath = Path.Combine(dir, baseName + ".png");
            string tilesetFileName = baseName + "_tileset.png";
            string tilesetPngPath = Path.Combine(dir, tilesetFileName);
            string collisionFileName = baseName + "_collision.png";
            string collisionPngPath = Path.Combine(dir, collisionFileName);

            compositeBitmap.Save(mapPngPath, ImageFormat.Png);

            var tilesets = MapRenderer.DrawTileset(rom, game, mapOffset);
            int maxTileSlot = 255;
            foreach (var r in tilesets.Keys)
                maxTileSlot = Math.Max(maxTileSlot, Math.Min(1023, r.End.Value));

            int tileCount = maxTileSlot + 1;
            int rows = Math.Max(1, (tileCount + TilesetColumns - 1) / TilesetColumns);
            tileCount = rows * TilesetColumns;

            using (var tsBmp = new Bitmap(TilesetColumns * TileSize, rows * TileSize, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(tsBmp))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;

                    foreach (var kv in tilesets)
                    {
                        Range r = kv.Key;
                        Bitmap src = kv.Value;
                        int srcCols = Math.Max(1, src.Width / TileSize);
                        for (int tid = Math.Max(0, r.Start.Value); tid <= Math.Min(tileCount - 1, r.End.Value); tid++)
                        {
                            int local = tid - r.Start.Value;
                            int sx = (local % srcCols) * TileSize;
                            int sy = (local / srcCols) * TileSize;
                            if (sx + TileSize > src.Width || sy + TileSize > src.Height) continue;

                            int dx = (tid % TilesetColumns) * TileSize;
                            int dy = (tid / TilesetColumns) * TileSize;
                            g.DrawImage(src, dx, dy, new Rectangle(sx, sy, TileSize, TileSize), GraphicsUnit.Pixel);
                        }
                    }
                }
                tsBmp.Save(tilesetPngPath, ImageFormat.Png);
            }

            // 2-tile collision sheet: slot 0 = walkable (green), slot 1 = blocked (red)
            using (var colBmp = new Bitmap(16, 8, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(colBmp))
                {
                    using var walkBrush = new SolidBrush(Color.FromArgb(140, 40, 210, 90));
                    using var blockBrush = new SolidBrush(Color.FromArgb(170, 235, 50, 50));
                    g.FillRectangle(walkBrush, 0, 0, 8, 8);
                    g.FillRectangle(blockBrush, 8, 0, 8, 8);
                }
                colBmp.Save(collisionPngPath, ImageFormat.Png);
            }

            int mapTilesW = Math.Max(1, (compositeBitmap.Width + TileSize - 1) / TileSize);
            int mapTilesH = Math.Max(1, (compositeBitmap.Height + TileSize - 1) / TileSize);
            int collisionFirstGid = tileCount + 1;

            var mapEl = new XElement("map",
                new XAttribute("version", "1.10"),
                new XAttribute("tiledversion", "1.10.2"),
                new XAttribute("orientation", "orthogonal"),
                new XAttribute("renderorder", "right-down"),
                new XAttribute("width", mapTilesW),
                new XAttribute("height", mapTilesH),
                new XAttribute("tilewidth", TileSize),
                new XAttribute("tileheight", TileSize),
                new XAttribute("infinite", 0),
                new XAttribute("nextlayerid", 6),
                new XAttribute("nextobjectid", 1));

            mapEl.Add(new XElement("properties",
                new XElement("property", new XAttribute("name", "zone"), new XAttribute("type", "int"), new XAttribute("value", entry.Zone)),
                new XElement("property", new XAttribute("name", "area"), new XAttribute("type", "int"), new XAttribute("value", entry.Area)),
                new XElement("property", new XAttribute("name", "variation"), new XAttribute("type", "int"), new XAttribute("value", entry.Variation)),
                new XElement("property", new XAttribute("name", "map_offset"), new XAttribute("value", $"0x{mapOffset:X}"))));

            mapEl.Add(new XElement("tileset",
                new XAttribute("firstgid", 1),
                new XAttribute("name", baseName + "_tileset"),
                new XAttribute("tilewidth", TileSize),
                new XAttribute("tileheight", TileSize),
                new XAttribute("tilecount", tileCount),
                new XAttribute("columns", TilesetColumns),
                new XElement("image",
                    new XAttribute("source", tilesetFileName),
                    new XAttribute("width", TilesetColumns * TileSize),
                    new XAttribute("height", rows * TileSize))));

            mapEl.Add(new XElement("tileset",
                new XAttribute("firstgid", collisionFirstGid),
                new XAttribute("name", "Collision"),
                new XAttribute("tilewidth", TileSize),
                new XAttribute("tileheight", TileSize),
                new XAttribute("tilecount", 2),
                new XAttribute("columns", 2),
                new XElement("image",
                    new XAttribute("source", collisionFileName),
                    new XAttribute("width", 16),
                    new XAttribute("height", 8))));

            int nextLayerId = 1;
            int exportedLayers = 0;

            for (int layer = 0; layer < 4; layer++)
            {
                rom.PushPosition(mapOffset + 0x04 + layer);
                int priority = rom.ReadByte();
                rom.PopPosition();

                rom.PushPosition(mapOffset + 0x14 + (layer * 4));
                int layerPtr = rom.ReadPointer();
                rom.PopPosition();

                var editor = getTileEditor(layer);
                if (editor != null)
                {
                    var csv = new StringBuilder(mapTilesW * mapTilesH * 4);
                    for (int ty = 0; ty < mapTilesH; ty++)
                    {
                        if (ty > 0) csv.Append(",\n");
                        for (int tx = 0; tx < mapTilesW; tx++)
                        {
                            if (tx > 0) csv.Append(',');
                            ushort? raw = editor.GetTile(tx * TileSize, ty * TileSize);
                            uint gid = 0;
                            if (raw is ushort val)
                            {
                                int tid = val & 0x3FF;
                                if (tid > 0 && tid < tileCount)
                                {
                                    gid = (uint)(tid + 1);
                                    if ((val & (1 << 10)) != 0) gid |= TiledFlipH;
                                    if ((val & (1 << 11)) != 0) gid |= TiledFlipV;
                                }
                            }
                            csv.Append(gid.ToString(CultureInfo.InvariantCulture));
                        }
                    }

                    mapEl.Add(new XElement("layer",
                        new XAttribute("id", nextLayerId++),
                        new XAttribute("name", $"BG{layer}"),
                        new XAttribute("width", mapTilesW),
                        new XAttribute("height", mapTilesH),
                        new XElement("properties",
                            new XElement("property", new XAttribute("name", "rom_layer_index"), new XAttribute("type", "int"), new XAttribute("value", layer)),
                            new XElement("property", new XAttribute("name", "bg_priority"), new XAttribute("type", "int"), new XAttribute("value", priority)),
                            new XElement("property", new XAttribute("name", "off_x"), new XAttribute("type", "int"), new XAttribute("value", editor.OffX)),
                            new XElement("property", new XAttribute("name", "off_y"), new XAttribute("type", "int"), new XAttribute("value", editor.OffY))),
                        new XElement("data",
                            new XAttribute("encoding", "csv"),
                            "\n" + csv + "\n")));
                    exportedLayers++;
                }
                else
                {
                    var used = new HashSet<Range>();
                    var (layerBmp, _, unsupported) = MapRenderer.DrawLayer(rom, game, layerPtr, tilesets, used);
                    string layerPngName = $"{baseName}_bg{layer}.png";
                    string layerPngPath = Path.Combine(dir, layerPngName);
                    layerBmp.Save(layerPngPath, ImageFormat.Png);

                    mapEl.Add(new XElement("imagelayer",
                        new XAttribute("id", nextLayerId++),
                        new XAttribute("name", $"BG{layer} (Special)"),
                        new XElement("properties",
                            new XElement("property", new XAttribute("name", "rom_layer_index"), new XAttribute("type", "int"), new XAttribute("value", layer)),
                            new XElement("property", new XAttribute("name", "bg_priority"), new XAttribute("type", "int"), new XAttribute("value", priority)),
                            new XElement("property", new XAttribute("name", "unsupported"), new XAttribute("type", "bool"), new XAttribute("value", unsupported ? "true" : "false"))),
                        new XElement("image",
                            new XAttribute("source", layerPngName),
                            new XAttribute("width", layerBmp.Width),
                            new XAttribute("height", layerBmp.Height))));
                    exportedLayers++;
                }
            }

            if (collisionGrid != null)
            {
                int cw = collisionGrid.GetLength(0);
                int ch = collisionGrid.GetLength(1);
                var colCsv = new StringBuilder(mapTilesW * mapTilesH * 4);
                for (int ty = 0; ty < mapTilesH; ty++)
                {
                    if (ty > 0) colCsv.Append(",\n");
                    for (int tx = 0; tx < mapTilesW; tx++)
                    {
                        if (tx > 0) colCsv.Append(',');
                        bool allowed = tx < cw && ty < ch && collisionGrid[tx, ty];
                        int gid = allowed ? collisionFirstGid : (collisionFirstGid + 1);
                        colCsv.Append(gid.ToString(CultureInfo.InvariantCulture));
                    }
                }

                mapEl.Add(new XElement("layer",
                    new XAttribute("id", nextLayerId++),
                    new XAttribute("name", "Collision"),
                    new XAttribute("width", mapTilesW),
                    new XAttribute("height", mapTilesH),
                    new XAttribute("opacity", "0.45"),
                    new XAttribute("visible", 0),
                    new XElement("data",
                        new XAttribute("encoding", "csv"),
                        "\n" + colCsv + "\n")));
            }

            mapEl.SetAttributeValue("nextlayerid", nextLayerId);
            var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null), mapEl);
            doc.Save(tmxPath);

            return new ExportResult(tmxPath, mapPngPath, tilesetPngPath, exportedLayers, mapTilesW, mapTilesH);
        }

        public static ImportResult ImportFromTiled(
            string tmxPath,
            Func<int, TileLayerEditor?> getTileEditor,
            Func<int, int, bool, bool>? setCollisionAtWorld)
        {
            var doc = XDocument.Load(tmxPath);
            var mapEl = doc.Root ?? throw new InvalidDataException("Invalid TMX file: missing <map> root.");

            int mainFirstGid = 1;
            int collisionFirstGid = 0;
            foreach (var ts in mapEl.Elements("tileset"))
            {
                int fgid = (int?)ts.Attribute("firstgid") ?? 1;
                string tsName = (string?)ts.Attribute("name") ?? "";
                if (string.Equals(tsName, "Collision", StringComparison.OrdinalIgnoreCase))
                    collisionFirstGid = fgid;
                else if (mainFirstGid == 1 || fgid < mainFirstGid)
                    mainFirstGid = fgid;
            }

            int updatedLayers = 0;
            int updatedTiles = 0;
            int collisionUpdated = 0;
            var notes = new List<string>();

            foreach (var layerEl in mapEl.Elements("layer"))
            {
                string name = ((string?)layerEl.Attribute("name") ?? "").Trim();
                int width = (int?)layerEl.Attribute("width") ?? 0;
                int height = (int?)layerEl.Attribute("height") ?? 0;
                if (width <= 0 || height <= 0) continue;

                var gids = ParseLayerGids(layerEl, width * height);
                if (gids == null)
                {
                    notes.Add($"Skipped '{name}': unsupported tile data encoding (use CSV or XML in Tiled).");
                    continue;
                }

                if (string.Equals(name, "Collision", StringComparison.OrdinalIgnoreCase) && collisionFirstGid > 0 && setCollisionAtWorld != null)
                {
                    for (int ty = 0; ty < height; ty++)
                    {
                        for (int tx = 0; tx < width; tx++)
                        {
                            uint raw = gids[(ty * width) + tx] & TiledGidMask;
                            if (raw == collisionFirstGid)
                            {
                                if (setCollisionAtWorld(tx * TileSize, ty * TileSize, true)) collisionUpdated++;
                            }
                            else if (raw == collisionFirstGid + 1)
                            {
                                if (setCollisionAtWorld(tx * TileSize, ty * TileSize, false)) collisionUpdated++;
                            }
                        }
                    }
                    continue;
                }

                int? layerIdx = ResolveBgLayerIndex(layerEl, name);
                if (layerIdx is not int bgIdx || bgIdx < 0 || bgIdx > 3)
                {
                    notes.Add($"Skipped layer '{name}' (not BG0-BG3 or Collision).");
                    continue;
                }

                var editor = getTileEditor(bgIdx);
                if (editor == null)
                {
                    notes.Add($"Skipped BG{bgIdx}: this layer uses a special non-tiled format in the ROM.");
                    continue;
                }

                int layerTilesChanged = 0;
                for (int ty = 0; ty < height; ty++)
                {
                    for (int tx = 0; tx < width; tx++)
                    {
                        uint gid = gids[(ty * width) + tx];
                        uint raw = gid & TiledGidMask;
                        int tid = raw >= (uint)mainFirstGid ? (int)(raw - (uint)mainFirstGid) : 0;
                        if (tid < 0 || tid > 1023) tid = 0;

                        ushort entry = 0;
                        if (tid > 0)
                        {
                            entry = (ushort)tid;
                            if ((gid & TiledFlipH) != 0) entry |= 1 << 10;
                            if ((gid & TiledFlipV) != 0) entry |= 1 << 11;
                        }

                        if (editor.SetTile(tx * TileSize, ty * TileSize, entry))
                            layerTilesChanged++;
                    }
                }

                if (layerTilesChanged > 0)
                {
                    updatedLayers++;
                    updatedTiles += layerTilesChanged;
                }
            }

            return new ImportResult(updatedLayers, updatedTiles, collisionUpdated, notes);
        }

        public static int ExportBgLayersAsPngs(
            string folderPath,
            string filePrefix,
            ROM rom,
            Game game,
            int mapOffset,
            Bitmap compositeBitmap)
        {
            Directory.CreateDirectory(folderPath);
            int saved = 0;

            string mapPath = Path.Combine(folderPath, filePrefix + "Map.png");
            compositeBitmap.Save(mapPath, ImageFormat.Png);
            saved++;

            var tilesets = MapRenderer.DrawTileset(rom, game, mapOffset);
            try
            {
                int w = Math.Max(1, compositeBitmap.Width);
                int h = Math.Max(1, compositeBitmap.Height);
                var used = new HashSet<Range>();

                for (int layer = 0; layer < 4; layer++)
                {
                    rom.PushPosition(mapOffset + 0x14 + (layer * 4));
                    int layerPtr = rom.ReadPointer();
                    rom.PopPosition();

                    var (layerBmp, _, _) = MapRenderer.DrawLayer(rom, game, layerPtr, tilesets, used);
                    try
                    {
                        using var aligned = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                        using (var g = Graphics.FromImage(aligned))
                        {
                            g.Clear(Color.Transparent);
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImage(layerBmp, 0, 0, layerBmp.Width, layerBmp.Height);
                        }
                        string layerPath = Path.Combine(folderPath, $"{filePrefix}BG{layer}.png");
                        aligned.Save(layerPath, ImageFormat.Png);
                        saved++;
                    }
                    finally
                    {
                        layerBmp.Dispose();
                    }
                }
            }
            finally
            {
                foreach (var bmp in tilesets.Values)
                    bmp.Dispose();
            }

            return saved;
        }

        public static BatchExportResult ExportAllAreasBgLayers(
            string outputRootDir,
            ROM rom,
            Game game,
            IReadOnlyList<MapEntry> mapEntries,
            Func<MapEntry, List<int>> getMapLayouts,
            Action<int, int, string>? onProgress = null)
        {
            Directory.CreateDirectory(outputRootDir);
            var targets = new List<(MapEntry Entry, int VarNum, int MapOffset)>();
            var seenOffsets = new HashSet<int>();

            foreach (var entry in mapEntries)
            {
                if (entry.Zone == 0xFF && entry.Area == 0xFF) continue;
                var layouts = getMapLayouts(entry);
                if (layouts.Count == 0 && entry.VariationOffset > 0)
                    layouts.Add(entry.VariationOffset);

                for (int v = 0; v < layouts.Count; v++)
                {
                    int off = layouts[v];
                    if (off > 0 && seenOffsets.Add(off))
                        targets.Add((entry, v + 1, off));
                }
            }

            int exportedMaps = 0;
            int totalPngs = 0;
            var errors = new List<string>();
            var options = new MapRenderOptions();

            for (int i = 0; i < targets.Count; i++)
            {
                var (entry, varNum, mapOffset) = targets[i];
                string rawName = string.IsNullOrWhiteSpace(entry.Name) ? "Map" : entry.Name;
                foreach (char c in Path.GetInvalidFileNameChars())
                    rawName = rawName.Replace(c, '_');
                rawName = rawName.Replace(' ', '_');

                string folderName = $"Z{entry.Zone}_A{entry.Area}_v{varNum}_{rawName}";
                onProgress?.Invoke(i + 1, targets.Count, folderName);

                try
                {
                    var (composite, tilesets, _, _, _) = MapRenderer.RenderMap(rom, game, mapOffset, options);
                    try
                    {
                        string subDir = Path.Combine(outputRootDir, folderName);
                        totalPngs += ExportBgLayersAsPngs(subDir, "", rom, game, mapOffset, composite);
                        exportedMaps++;
                    }
                    finally
                    {
                        composite.Dispose();
                        foreach (var b in tilesets.Values) b.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{folderName}: {ex.Message}");
                }
                finally
                {
                    MapRenderer.ResetCache(game);
                }
            }

            return new BatchExportResult(exportedMaps, totalPngs, errors);
        }

        private static int? ResolveBgLayerIndex(XElement layerEl, string name)
        {
            var props = layerEl.Element("properties");
            if (props != null)
            {
                foreach (var p in props.Elements("property"))
                {
                    if (string.Equals((string?)p.Attribute("name"), "rom_layer_index", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse((string?)p.Attribute("value"), out int idx))
                        return idx;
                }
            }

            if (name.StartsWith("BG", StringComparison.OrdinalIgnoreCase) && name.Length >= 3 && char.IsDigit(name[2]))
                return name[2] - '0';

            return null;
        }

        private static uint[]? ParseLayerGids(XElement layerEl, int expectedCount)
        {
            var dataEl = layerEl.Element("data");
            if (dataEl == null) return null;

            string encoding = ((string?)dataEl.Attribute("encoding") ?? "").Trim();
            if (string.Equals(encoding, "csv", StringComparison.OrdinalIgnoreCase))
            {
                var result = new uint[expectedCount];
                var parts = dataEl.Value.Split(new[] { ',', '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                int n = Math.Min(expectedCount, parts.Length);
                for (int i = 0; i < n; i++)
                {
                    if (uint.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint g))
                        result[i] = g;
                }
                return result;
            }

            if (string.IsNullOrEmpty(encoding))
            {
                var result = new uint[expectedCount];
                int i = 0;
                foreach (var tileEl in dataEl.Elements("tile"))
                {
                    if (i >= expectedCount) break;
                    result[i++] = (uint?)tileEl.Attribute("gid") ?? 0u;
                }
                return result;
            }

            return null;
        }
    }
}
