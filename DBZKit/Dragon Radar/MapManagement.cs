using DrGero.Engine;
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
                menu.Items.Add("Import Parallax BG (PNG)...", null, (_, _) => ImportParallaxPngDialog(entry));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Delete this map...", null, (_, _) => DeleteMap(entry));
                menu.Show(mapTreeView, e.Location);
            };
        }




        private void ImportParallaxPngDialog(MapEntry targetEntry)
        {
            if (_rom == null || _game == null) return;
            var targetLayouts = MapLayouts(targetEntry);
            if (targetLayouts.Count == 0) return;

            using var ofd = new OpenFileDialog
            {
                Title = $"Import Parallax BG PNG into {MapLabelFor(targetEntry)}",
                Filter = "PNG Image|*.png|Image Files|*.png;*.bmp;*.jpg;*.jpeg"
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;

            Bitmap srcBmp;
            try { srcBmp = new Bitmap(ofd.FileName); }
            catch (Exception ex) { MessageBox.Show($"Could not open image: {ex.Message}", "Import Parallax BG", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            using (srcBmp)
            using (var form = new Form
            {
                Text = $"Import Parallax BG to {MapLabelFor(targetEntry)} ({srcBmp.Width}x{srcBmp.Height})",
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10),
            })
            {
                int lay0 = targetLayouts[0];
                var layerCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
                int firstEmpty = -1;
                for (int l = 0; l < 4; l++)
                {
                    uint p = (uint)BitConverter.ToInt32(_rom.ReadBytesAt(lay0 + 0x14 + l * 4, 4));
                    string kind = "Empty";
                    if (p is >= 0x08000000 and < 0x0A000000)
                    {
                        int h = BitConverter.ToInt32(_rom.ReadBytesAt((int)(p & 0x01FFFFFF), 4)) & 0x01FFFFFF;
                        kind = h == _game.Config.ScrollLayerHandler ? "ScrollLayer" : h == _game.Config.TiledLayerHandler ? "Tiled layer" : $"Layer 0x{h:X}";
                    }
                    else if (firstEmpty < 0) firstEmpty = l;
                    layerCombo.Items.Add($"BG{l} ({kind})");
                }
                layerCombo.SelectedIndex = firstEmpty >= 0 ? firstEmpty : 3;

                var typeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
                typeCombo.Items.AddRange(new object[] { "Parallax Tiled BG (moves slower than camera)", "Scrolling Weather / Sky (auto-drifts)" });
                typeCombo.SelectedIndex = 0;

                var paramXBox = new NumericUpDown { Minimum = -32768, Maximum = 32767, Value = 0x7A, Width = 90 };
                var paramYBox = new NumericUpDown { Minimum = -32768, Maximum = 32767, Value = 0x7A, Width = 90 };
                typeCombo.SelectedIndexChanged += (_, _) =>
                {
                    if (typeCombo.SelectedIndex == 0) { paramXBox.Value = 0x7A; paramYBox.Value = 0x7A; }
                    else { paramXBox.Value = 256; paramYBox.Value = 0; }
                };

                var prioBox = new NumericUpDown { Minimum = 0, Maximum = 3, Value = 3, Width = 60 };
                var blendCheck = new CheckBox { Text = "Alpha blend (semi-transparent)", AutoSize = true };
                var evaBox = new NumericUpDown { Minimum = 0, Maximum = 16, Value = 12, Width = 55, Enabled = false };
                var evbBox = new NumericUpDown { Minimum = 0, Maximum = 16, Value = 12, Width = 55, Enabled = false };
                blendCheck.CheckedChanged += (_, _) => evaBox.Enabled = evbBox.Enabled = blendCheck.Checked;

                var note = new Label
                {
                    AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = SystemColors.GrayText,
                    Text = "Fits/tiles the PNG into a 256x256 layer (max 255 unique 8x8 tiles). Parallax 0x7A ≈ 0.12x camera speed (like Z3A4); 0x400 = 1.0x. Priority 3 = behind map, 0 = in front.",
                };
                var ok = new Button { Text = "Import", DialogResult = DialogResult.OK, AutoSize = true };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };

                var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
                grid.Controls.Add(new Label { Text = "Target slot", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(layerCombo);
                grid.Controls.Add(new Label { Text = "Mode", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(typeCombo);
                grid.Controls.Add(new Label { Text = "Speed / Parallax X, Y", AutoSize = true, Margin = new Padding(3, 7, 8, 3) });
                var xyRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
                xyRow.Controls.AddRange(new Control[] { paramXBox, paramYBox });
                grid.Controls.Add(xyRow);
                grid.Controls.Add(new Label { Text = "Priority (0=front, 3=back)", AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); grid.Controls.Add(prioBox);
                grid.Controls.Add(blendCheck); grid.SetColumnSpan(blendCheck, 2);
                grid.Controls.Add(new Label { Text = "Blend EVA / EVB (0–16)", AutoSize = true, Margin = new Padding(3, 7, 8, 3) });
                var evRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
                evRow.Controls.AddRange(new Control[] { evaBox, evbBox });
                grid.Controls.Add(evRow);
                grid.Controls.Add(note); grid.SetColumnSpan(note, 2);
                var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
                btns.Controls.AddRange(new Control[] { cancel, ok });
                grid.Controls.Add(btns); grid.SetColumnSpan(btns, 2);
                form.Controls.Add(grid);
                form.AcceptButton = ok; form.CancelButton = cancel;

                if (form.ShowDialog(this) != DialogResult.OK) return;

                try
                {
                    using var work = new Bitmap(256, 256, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (var wg = Graphics.FromImage(work))
                    {
                        wg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        if (srcBmp.Width <= 256 && srcBmp.Height <= 256)
                        {
                            using var brush = new TextureBrush(srcBmp, System.Drawing.Drawing2D.WrapMode.Tile);
                            wg.FillRectangle(brush, 0, 0, 256, 256);
                        }
                        else
                        {
                            wg.DrawImage(srcBmp, 0, 0, 256, 256);
                        }
                    }

                    Color[] pal = MapRenderer.ReadBGPalette(_rom, _game.Config);
                    byte[] indexed = ImageImport.ToIndices(work, pal, transparentZero: true);
                    int dstLayer = layerCombo.SelectedIndex;
                    bool asScroll = typeCombo.SelectedIndex == 1;
                    int tilesUsed = 0;

                    foreach (int lay in targetLayouts)
                        tilesUsed = TilesetTable.ImportParallaxLayer(_rom, _game.Config, lay, dstLayer, indexed, asScroll,
                            (int)paramXBox.Value, (int)paramYBox.Value, (byte)prioBox.Value, blendCheck.Checked, (byte)evaBox.Value, (byte)evbBox.Value);

                    _tileEditors.Clear();
                    _dirty = true;
                    if (ReferenceEquals(_currentEntry, targetEntry))
                        RefreshMapKeepingPending();
                    statusLabel.Text = $"Imported parallax PNG ({tilesUsed} unique tiles) into {MapLabelFor(targetEntry)} BG{dstLayer}. Save ROM to keep.";
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Could not import parallax PNG: {ex.Message}", "Import Parallax BG", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
