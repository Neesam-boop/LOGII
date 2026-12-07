using DrGero.Engine;
using DrGero.IO;
using DrGero.Rendering;
using DrGero.Types;

namespace Dragon_Radar
{
    // ---- adding and deleting maps: right-click a map in the tree. A new map is either an EMPTY one that looks like the clicked map
    // (same tiles, collision and music; no doors, people, enemies, items or scripts) or a full copy. Deleting refuses while doors or warp
    // scripts still lead there. The game finds maps by (zone, area), so every map needs its own pair. See DrGero.Engine.MapTable. ----
    public partial class DragonRadarUI
    {
        private void BuildMapManagement()
        {
            mapTreeView.NodeMouseClick += (_, e) =>
            {
                if (e.Button != MouseButtons.Right || e.Node?.Tag is not MapEntry entry || _rom == null || _game == null) return;
                mapTreeView.SelectedNode = e.Node;
                var menu = new ContextMenuStrip();
                menu.Items.Add("New empty map that looks like this one...", null, (_, _) => NewMap(entry, blank: true));
                menu.Items.Add("Copy this map (everything on it)...", null, (_, _) => NewMap(entry, blank: false));
                menu.Items.Add("Copy Weather / Scroll Layer (Rain, Clouds)...", null, (_, _) => CopyWeatherLayerDialog(entry));
                menu.Items.Add("Import Map PNG (assign BG0–BG3)...", null, (_, _) => ImportMapPngDialog(entry));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Delete this map...", null, (_, _) => DeleteMap(entry));
                menu.Show(mapTreeView, e.Location);
            };
        }



        private TilesetTable.AtlasTileMatcher? _cachedAtlasMatcher;
        private ROM? _cachedAtlasMatcherRom;

        private void ImportMapPngDialog(MapEntry targetEntry)
        {
            if (_rom == null || _game == null) return;
            var layouts = MapLayouts(targetEntry);
            if (layouts.Count == 0) return;

            using var ofd = new OpenFileDialog
            {
                Title = $"Import Map PNG into {MapLabelFor(targetEntry)}",
                Filter = "PNG Image|*.png|Image Files|*.png;*.bmp;*.jpg;*.jpeg"
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;

            Bitmap loadedBmp;
            try { loadedBmp = new Bitmap(ofd.FileName); }
            catch (Exception ex) { MessageBox.Show($"Could not open image: {ex.Message}", "Import Map PNG", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            using (loadedBmp)
            {
                int cols = Math.Min(256, Math.Max(1, loadedBmp.Width / TileSize));
                int rows = Math.Min(256, Math.Max(1, loadedBmp.Height / TileSize));
                int wPx = cols * TileSize, hPx = rows * TileSize;

                // Default: non-transparent cells assigned to BG3 (or BG0 if user switches with Fill All)
                int[,] assign = new int[cols, rows]; // -1 = skip, 0..3 = BG0..BG3
                bool[,] hasOpaque = new bool[cols, rows];
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        bool anyOpaque = false;
                        for (int py = 0; py < TileSize && !anyOpaque; py++)
                            for (int px = 0; px < TileSize; px++)
                                if (loadedBmp.GetPixel(c * TileSize + px, r * TileSize + py).A >= 128) { anyOpaque = true; break; }
                        hasOpaque[c, r] = anyOpaque;
                        assign[c, r] = anyOpaque ? 3 : -1;
                    }
                }

                using var form = new Form
                {
                    Text = $"Import Map PNG to {MapLabelFor(targetEntry)} ({wPx}x{hPx} px = {cols}x{rows} tiles)",
                    Size = new Size(980, 720), StartPosition = FormStartPosition.CenterParent,
                    MinimumSize = new Size(700, 500),
                };

                var topBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), WrapContents = true };
                var paintBgCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
                paintBgCombo.Items.AddRange(new object[] { "BG0 (Top / Treetops)", "BG1 (Walls / Props)", "BG2 (Details)", "BG3 (Ground)", "Skip (Do not write)" });
                paintBgCombo.SelectedIndex = 0;
                var brushCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 65 };
                brushCombo.Items.AddRange(new object[] { "1x1", "2x2", "4x4", "8x8" });
                brushCombo.SelectedIndex = 1;
                var fillAllBtn = new Button { Text = "Fill All with Selected BG", AutoSize = true };
                var clearTargetCheck = new CheckBox { Text = "Erase untouched cells in target BGs", AutoSize = true, Margin = new Padding(8, 6, 4, 0) };
                var importBtn = new Button { Text = "Import into Map", AutoSize = true };
                var cancelBtn = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };

                topBar.Controls.AddRange(new Control[]
                {
                    new Label { Text = "Assign BG:", AutoSize = true, Margin = new Padding(2, 6, 2, 0) },
                    paintBgCombo,
                    new Label { Text = "Brush:", AutoSize = true, Margin = new Padding(6, 6, 2, 0) },
                    brushCombo,
                    fillAllBtn,
                    clearTargetCheck,
                });

                var bottomBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
                bottomBar.Controls.AddRange(new Control[] { cancelBtn, importBtn });
                var legend = new Label
                {
                    Dock = DockStyle.Left, AutoSize = true, Padding = new Padding(4, 6, 0, 0),
                    Text = "Colors: Cyan = BG0 | Orange = BG1 | Green = BG2 | Blue = BG3 | Uncolored = Skip. Drag on the image to assign tiles."
                };
                var bottomHost = new Panel { Dock = DockStyle.Bottom, Height = 40 };
                bottomHost.Controls.Add(bottomBar);
                bottomHost.Controls.Add(legend);

                var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(28, 28, 32) };
                var pic = new PictureBox { Location = Point.Empty, Size = new Size(wPx, hPx), SizeMode = PictureBoxSizeMode.Normal };
                scroll.Controls.Add(pic);

                Color[] layerColors =
                {
                    Color.FromArgb(110, 0, 229, 255),  // BG0 Cyan
                    Color.FromArgb(110, 255, 160, 0),  // BG1 Orange
                    Color.FromArgb(110, 100, 221, 23), // BG2 Green
                    Color.FromArgb(90, 68, 138, 255),  // BG3 Blue
                };

                pic.Paint += (_, pe) =>
                {
                    var g = pe.Graphics;
                    g.DrawImage(loadedBmp, 0, 0, loadedBmp.Width, loadedBmp.Height);
                    for (int r = 0; r < rows; r++)
                    {
                        for (int c = 0; c < cols; c++)
                        {
                            int bg = assign[c, r];
                            if (bg is >= 0 and <= 3)
                            {
                                using var br = new SolidBrush(layerColors[bg]);
                                g.FillRectangle(br, c * TileSize, r * TileSize, TileSize, TileSize);
                            }
                        }
                    }
                    using var gridPen = new Pen(Color.FromArgb(45, 255, 255, 255));
                    for (int x = 0; x <= wPx; x += TileSize) g.DrawLine(gridPen, x, 0, x, hPx);
                    for (int y = 0; y <= hPx; y += TileSize) g.DrawLine(gridPen, 0, y, wPx, y);
                };

                void PaintAssign(Point pt)
                {
                    int val = paintBgCombo.SelectedIndex == 4 ? -1 : paintBgCombo.SelectedIndex;
                    int sz = brushCombo.SelectedIndex switch { 1 => 2, 2 => 4, 3 => 8, _ => 1 };
                    int cx0 = Math.Clamp(pt.X / TileSize, 0, cols - 1);
                    int cy0 = Math.Clamp(pt.Y / TileSize, 0, rows - 1);
                    for (int dy = 0; dy < sz; dy++)
                        for (int dx = 0; dx < sz; dx++)
                        {
                            int cx = cx0 + dx, cy = cy0 + dy;
                            if (cx < cols && cy < rows && (val == -1 || hasOpaque[cx, cy]))
                                assign[cx, cy] = val;
                        }
                    pic.Invalidate();
                }

                bool draggingAssign = false;
                pic.MouseDown += (_, me) => { if (me.Button == MouseButtons.Left) { draggingAssign = true; PaintAssign(me.Location); } };
                pic.MouseMove += (_, me) => { if (draggingAssign) PaintAssign(me.Location); };
                pic.MouseUp += (_, _) => draggingAssign = false;

                fillAllBtn.Click += (_, _) =>
                {
                    int val = paintBgCombo.SelectedIndex == 4 ? -1 : paintBgCombo.SelectedIndex;
                    for (int r = 0; r < rows; r++)
                        for (int c = 0; c < cols; c++)
                            assign[c, r] = (val == -1 || !hasOpaque[c, r]) ? -1 : val;
                    pic.Invalidate();
                };

                bool doImport = false;
                importBtn.Click += (_, _) => { doImport = true; form.Close(); };
                form.CancelButton = cancelBtn;
                form.Controls.Add(scroll);
                form.Controls.Add(topBar);
                form.Controls.Add(bottomHost);
                form.ShowDialog(this);
                if (!doImport) return;

                Cursor = Cursors.WaitCursor;
                try
                {
                    if (_cachedAtlasMatcher == null || !ReferenceEquals(_cachedAtlasMatcherRom, _rom))
                    {
                        statusLabel.Text = "Indexing ROM Tile Atlas (first import takes a moment)...";
                        Application.DoEvents();
                        _cachedAtlasMatcher = TilesetTable.AtlasTileMatcher.Build(_rom, _game.Config);
                        _cachedAtlasMatcherRom = _rom;
                    }

                    Color[] bgPal = MapRenderer.ReadBGPalette(_rom, _game.Config);
                    byte[] bmpIndexed = ImageImport.ToIndices(loadedBmp, bgPal, transparentZero: true);

                    int needChunkCols = Math.Max(1, (cols + 31) / 32);
                    int needChunkRows = Math.Max(1, (rows + 31) / 32);

                    var usedLayers = new HashSet<int>();
                    for (int r = 0; r < rows; r++)
                        for (int c = 0; c < cols; c++)
                            if (assign[c, r] is >= 0 and <= 3) usedLayers.Add(assign[c, r]);

                    if (usedLayers.Count == 0)
                    {
                        MessageBox.Show("No tiles were assigned to BG0–BG3.", "Import Map PNG", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }

                    int lay = layouts[0];
                    if (ReferenceEquals(_currentEntry, targetEntry) && _currentMapOffset > 0)
                        lay = _currentMapOffset;

                    var editors = new Dictionary<int, TileLayerEditor>();
                    foreach (int l in usedLayers)
                    {
                        int layerAddr = TilesetTable.EnsureLayerGrid(_rom, _game.Config, lay, l, needChunkCols, needChunkRows);
                        var ed = TileLayerEditor.Open(_rom, layerAddr, _game.Config);
                        if (ed != null) editors[l] = ed;
                    }

                    if (clearTargetCheck.Checked)
                    {
                        foreach (var (l, ed) in editors)
                            for (int r = 0; r < rows; r++)
                                for (int c = 0; c < cols; c++)
                                    ed.SetTile(c * TileSize, r * TileSize, 0);
                    }

                    var slotCache = new Dictionary<int, int>();
                    int written = 0;
                    for (int r = 0; r < rows; r++)
                    {
                        for (int c = 0; c < cols; c++)
                        {
                            int l = assign[c, r];
                            if (l < 0 || !editors.TryGetValue(l, out var ed)) continue;

                            byte[] block = new byte[64];
                            int sr = 0, sg = 0, sb = 0, opaque = 0;
                            for (int py = 0; py < TileSize; py++)
                            {
                                for (int px = 0; px < TileSize; px++)
                                {
                                    int x = c * TileSize + px, y = r * TileSize + py;
                                    byte idx = bmpIndexed[y * loadedBmp.Width + x];
                                    block[py * 8 + px] = idx;
                                    if (idx != 0)
                                    {
                                        Color col = bgPal[idx];
                                        sr += col.R; sg += col.G; sb += col.B;
                                        opaque++;
                                    }
                                }
                            }
                            if (opaque == 0) continue;

                            var (atlasIdx, flags) = _cachedAtlasMatcher.Match(block, sr / opaque, sg / opaque, sb / opaque);
                            if (!slotCache.TryGetValue(atlasIdx, out int slot))
                            {
                                slot = TilesetTable.EnsureAtlasTile(_rom, lay, atlasIdx);
                                if (slot < 0 || slot > 0x3FF)
                                    throw new InvalidOperationException($"Target map's tileset is full after {written} tiles (max 896 slots).");
                                slotCache[atlasIdx] = slot;
                            }

                            ushort entry = (ushort)(flags | (slot & 0x3FF));
                            if (ed.SetTile(c * TileSize, r * TileSize, entry))
                                written++;
                        }
                    }

                    _tileEditors.Clear();
                    _dirty = true;
                    if (ReferenceEquals(_currentEntry, targetEntry))
                    {
                        RefreshMapKeepingPending();
                        RefreshTilePaletteForLayer();
                    }
                    statusLabel.Text = $"Imported {written} tiles from PNG into {MapLabelFor(targetEntry)} ({string.Join(", ", usedLayers.OrderBy(x => x).Select(x => $"BG{x}"))}). Save ROM to keep.";
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Import failed: {ex.Message}", "Import Map PNG", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally
                {
                    Cursor = Cursors.Default;
                }
            }
        }

        private sealed record ScrollSource(MapEntry Entry, int Layout, int Layer, string Label)
        {
            public override string ToString() => Label;
        }

        private void CopyWeatherLayerDialog(MapEntry targetEntry)
        {
            if (_rom == null || _game == null) return;
            int scrollHandler = _game.Config.ScrollLayerHandler;
            if (scrollHandler == 0)
            {
                MessageBox.Show("ScrollLayerHandler is not configured for this ROM.", "Weather Layer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var sources = new List<ScrollSource>();
            foreach (var m in _game.MapEntries)
            {
                var layouts = MapLayouts(m);
                if (layouts.Count == 0) continue;
                int lay = layouts[0];
                for (int l = 0; l < 4; l++)
                {
                    uint p = (uint)BitConverter.ToInt32(_rom.ReadBytesAt(lay + 0x14 + l * 4, 4));
                    if (p is < 0x08000000 or >= 0x0A000000) continue;
                    int rec = (int)(p & 0x01FFFFFF);
                    if (rec + 32 > _rom.Length) continue;
                    int h = BitConverter.ToInt32(_rom.ReadBytesAt(rec, 4)) & 0x01FFFFFF;
                    if (h != scrollHandler) continue;
                    string hint = (m.Zone == 1 && m.Area == 5) ? " (Rain)" : "";
                    sources.Add(new ScrollSource(m, lay, l, $"{MapLabelFor(m)} — Layer {l}{hint}"));
                }
            }

            if (sources.Count == 0)
            {
                MessageBox.Show("No ScrollLayer (rain/cloud) layers were found in this ROM.", "Weather Layer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var targetLayouts = MapLayouts(targetEntry);
            if (targetLayouts.Count == 0) return;
            int dstLay0 = targetLayouts[0];

            using var form = new Form
            {
                Text = $"Copy Weather / Scroll Layer to {MapLabelFor(targetEntry)}",
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10),
            };

            var srcCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
            srcCombo.Items.AddRange(sources.ToArray());
            var preferredSrc = sources.FirstOrDefault(s => s.Entry.Zone == 1 && s.Entry.Area == 5) ?? sources[0];
            srcCombo.SelectedItem = preferredSrc;

            var dstCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
            int firstEmpty = -1;
            for (int l = 0; l < 4; l++)
            {
                uint p = (uint)BitConverter.ToInt32(_rom.ReadBytesAt(dstLay0 + 0x14 + l * 4, 4));
                string kind = "Empty";
                if (p is >= 0x08000000 and < 0x0A000000)
                {
                    int h = BitConverter.ToInt32(_rom.ReadBytesAt((int)(p & 0x01FFFFFF), 4)) & 0x01FFFFFF;
                    kind = h == scrollHandler ? "ScrollLayer (Weather)" : h == _game.Config.TiledLayerHandler ? "Tiled layer" : $"Layer 0x{h:X}";
                }
                else if (firstEmpty < 0) firstEmpty = l;
                dstCombo.Items.Add($"Layer {l} ({kind})");
            }
            dstCombo.SelectedIndex = firstEmpty >= 0 ? firstEmpty : 0;

            var note = new Label
            {
                AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = SystemColors.GrayText,
                Text = "Copies the scrolling tilemap and adds any needed weather tiles into this map's tileset. Pick an Empty layer slot if available (replacing an existing Tiled layer will hide that layer).",
            };
            var ok = new Button { Text = "Apply", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };

            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
            grid.Controls.Add(new Label { Text = "Source weather", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(srcCombo);
            grid.Controls.Add(new Label { Text = "Target slot", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(dstCombo);
            grid.Controls.Add(note); grid.SetColumnSpan(note, 2);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            buttons.Controls.AddRange([cancel, ok]);
            grid.Controls.Add(buttons); grid.SetColumnSpan(buttons, 2);
            form.Controls.Add(grid);
            form.AcceptButton = ok; form.CancelButton = cancel;

            if (form.ShowDialog(this) != DialogResult.OK || srcCombo.SelectedItem is not ScrollSource src) return;
            int dstLayer = dstCombo.SelectedIndex;

            try
            {
                foreach (int lay in targetLayouts)
                    TilesetTable.CopyScrollLayer(_rom, src.Layout, src.Layer, lay, dstLayer);

                _dirty = true;
                if (ReferenceEquals(_currentEntry, targetEntry))
                    RefreshMapKeepingPending();
                statusLabel.Text = $"Copied {src.Label} to {MapLabelFor(targetEntry)} Layer {dstLayer}. Save ROM to keep it.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not copy weather layer: {ex.Message}", "Weather Layer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private int IndexOfMap(MapEntry entry) => _game!.MapEntries.ToList().IndexOf(entry);

        private void NewMap(MapEntry from, bool blank)
        {
            if (_rom == null || _game == null) return;
            // Suggest the next free area in the same zone.
            int area = from.Area;
            while (area < 255 && MapTable.Find(_rom, from.Zone, area) >= 0) area++;
            using var form = new Form
            {
                Text = blank ? "New empty map" : "Copy map", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10),
            };
            var zoneBox = new NumericUpDown { Minimum = 0, Maximum = 254, Value = from.Zone, Width = 80 };
            var areaBox = new NumericUpDown { Minimum = 0, Maximum = 255, Value = Math.Min(255, area), Width = 80 };
            var note = new Label
            {
                AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = SystemColors.GrayText,
                Text = (blank ? $"Looks like Zone {from.Zone} Area {from.Area} (same tiles, walls and music) but has nothing on it: no doors, people, enemies, " +
                               "items or scripts. Add a door to it from another map, or a warp script, so the player can get there."
                              : $"Everything on Zone {from.Zone} Area {from.Area} is copied, but its doors, scripts and layout are SHARED with the original until " +
                                "you change them here.") + " Every map needs its own zone and area numbers.",
            };
            var ok = new Button { Text = "Create", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
            grid.Controls.Add(new Label { Text = "Zone", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(zoneBox);
            grid.Controls.Add(new Label { Text = "Area", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(areaBox);
            grid.Controls.Add(note); grid.SetColumnSpan(note, 2);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            buttons.Controls.AddRange([cancel, ok]);
            grid.Controls.Add(buttons); grid.SetColumnSpan(buttons, 2);
            form.Controls.Add(grid);
            form.AcceptButton = ok; form.CancelButton = cancel;
            if (form.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                byte z = (byte)zoneBox.Value, a = (byte)areaBox.Value;
                int index = blank ? MapTable.AddBlank(_rom, IndexOfMap(from), z, a) : MapTable.AddEntryFromCopy(_rom, IndexOfMap(from), z, a, 1);
                _dirty = true;
                ReloadMapsAndSelect(z, a);
                statusLabel.Text = $"Added Zone {z} Area {a} ({(blank ? "empty" : "a copy")}). Save the ROM to keep it.";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
            {
                MessageBox.Show(ex.Message, "New map", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void DeleteMap(MapEntry entry)
        {
            if (_rom == null || _game == null) return;
            int index = IndexOfMap(entry);
            if (MapTable.WhyNotDelete(_rom, index) is { } why)
            {
                MessageBox.Show($"Zone {entry.Zone} Area {entry.Area} can't be deleted yet. {why}", "Delete map", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show($"Delete Zone {entry.Zone} Area {entry.Area}? Nothing leads there any more. A saved game made on this map would no longer load.",
                    "Delete map", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                MapTable.Delete(_rom, index);
                _dirty = true;
                ReloadMapsAndSelect(-1, -1);
                statusLabel.Text = $"Deleted Zone {entry.Zone} Area {entry.Area}. Save the ROM to keep it.";
            }
            catch (InvalidOperationException ex) { MessageBox.Show(ex.Message, "Delete map", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void ReloadMapsAndSelect(int zone, int area)
        {
            _game!.Load(_rom!);
            PopulateMapTree();
            var maps = new List<TreeNode>();
            CollectMapNodes(mapTreeView.Nodes, maps);
            var node = maps.FirstOrDefault(n => n.Tag is MapEntry m && m.Zone == zone && m.Area == area);
            if (node != null) { mapTreeView.SelectedNode = node; node.EnsureVisible(); }
        }
    }
}
