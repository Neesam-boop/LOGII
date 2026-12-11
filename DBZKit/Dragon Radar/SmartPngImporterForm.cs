using DrGero.Config;
using DrGero.IO;
using DrGero.Rendering;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Dragon_Radar
{
    internal sealed class SmartPngImporterForm : Form
    {
        private const int TileSize = 8;
        private readonly ROM _rom;
        private readonly Game _game;
        private readonly int _mapOffset;
        private readonly bool[] _layerEditable = new bool[4];
        private readonly byte[] _layerPriority = new byte[4];
        private readonly Color[] _palette;
        private readonly int _freeVramSlots;

        private Bitmap _sourceBmp;
        private Bitmap? _quantizedBmp;
        private int _tilesW;
        private int _tilesH;
        private int[,] _assignments = new int[0, 0]; // -1 = unassigned, 0..3 = BG0..BG3

        private int _activeBrushLayer = 0; // -1 = unassign, 0..3 = BG0..BG3
        private int _zoom = 2;
        private bool _livePreview = false;
        private Point? _dragStartTile;
        private Point? _dragCurrentTile;
        private int _dragTargetLayer;

        private readonly CheckBox[] _brushButtons = new CheckBox[5]; // BG0, BG1, BG2, BG3, Unassign
        private readonly CheckBox[] _previewLayerChecks = new CheckBox[4];
        private CheckBox _livePreviewCheck = null!;
        private CheckBox _clearUnassignedCheck = null!;
        private CheckBox _replaceTilesetCheck = null!;
        private CheckBox _clearOtherLayersCheck = null!;
        private CheckBox _resizeMapCheck = null!;
        private ComboBox _zoomCombo = null!;
        private Panel _canvasPanel = null!;
        private BufferedCanvas _canvas = null!;
        private Label _statusLabel = null!;
        private Button _applyButton = null!;

        private static readonly Color[] LayerColors =
        [
            Color.FromArgb(115, 0, 220, 255),   // BG0: Cyan
            Color.FromArgb(115, 255, 150, 0),   // BG1: Orange
            Color.FromArgb(115, 50, 220, 90),   // BG2: Green
            Color.FromArgb(115, 70, 140, 255),  // BG3: Blue
        ];

        private sealed class BufferedCanvas : Control
        {
            public BufferedCanvas()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
                BackColor = Color.FromArgb(28, 28, 32);
            }
        }

        public Bitmap ImportedBitmap => _sourceBmp;
        public int[,] LayerAssignments => _assignments;
        public bool ClearUnassignedOnTouchedLayers => _clearUnassignedCheck.Checked;
        public bool ReplaceOldTileset => _replaceTilesetCheck.Checked;
        public bool ClearOtherEditableLayers => _clearOtherLayersCheck.Checked;
        public bool ResizeMapToPng => _resizeMapCheck.Checked;

        public SmartPngImporterForm(Bitmap initialBitmap, ROM rom, Game game, int mapOffset)
        {
            _sourceBmp = new Bitmap(initialBitmap);
            _rom = rom;
            _game = game;
            _mapOffset = mapOffset;
            _palette = MapRenderer.ReadBGPalette(rom, game);
            _freeVramSlots = TilesetTable.CountFreeVramSlots(rom, mapOffset);

            for (int l = 0; l < 4; l++)
            {
                rom.PushPosition(mapOffset + 0x04 + l);
                _layerPriority[l] = (byte)rom.ReadByte();
                rom.PopPosition();

                rom.PushPosition(mapOffset + 0x14 + l * 4);
                int addr = rom.ReadPointer();
                rom.PopPosition();
                _layerEditable[l] = TileLayerEditor.Open(rom, addr, game) != null;
            }

            _activeBrushLayer = Enumerable.Range(0, 4).FirstOrDefault(l => _layerEditable[l]);

            Text = "Smart PNG to BG Layer Importer";
            Width = 1040;
            Height = 760;
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(760, 540);

            BuildUi();
            LoadImage(_sourceBmp, resetAssignments: true);
        }

        private void BuildUi()
        {
            var topBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Padding = new Padding(8, 6, 8, 6),
                BackColor = SystemColors.Control,
            };

            var loadBtn = new Button { Text = "Load PNG...", AutoSize = true, Margin = new Padding(2, 3, 8, 3) };
            loadBtn.Click += (_, _) =>
            {
                using var dlg = new OpenFileDialog { Title = "Select PNG Image", Filter = "PNG Image (*.png)|*.png" };
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                using var loaded = new Bitmap(dlg.FileName);
                _sourceBmp.Dispose();
                _sourceBmp = new Bitmap(loaded);
                LoadImage(_sourceBmp, resetAssignments: true);
            };
            topBar.Controls.Add(loadBtn);

            topBar.Controls.Add(new Label { Text = "Assign to:", AutoSize = true, Margin = new Padding(4, 8, 2, 3) });
            for (int i = 0; i < 4; i++)
            {
                int layer = i;
                string suffix = _layerEditable[i] ? "" : " (N/A)";
                var chk = new CheckBox
                {
                    Text = $"BG{i}{suffix}",
                    Appearance = Appearance.Button,
                    AutoSize = true,
                    Checked = _activeBrushLayer == i,
                    Enabled = _layerEditable[i],
                    Margin = new Padding(2, 3, 2, 3),
                };
                chk.Click += (_, _) => SetActiveBrush(layer);
                _brushButtons[i] = chk;
                topBar.Controls.Add(chk);
            }

            var unassignBtn = new CheckBox
            {
                Text = "Unassign",
                Appearance = Appearance.Button,
                AutoSize = true,
                Checked = false,
                Margin = new Padding(2, 3, 8, 3),
            };
            unassignBtn.Click += (_, _) => SetActiveBrush(-1);
            _brushButtons[4] = unassignBtn;
            topBar.Controls.Add(unassignBtn);

            var fillAllBtn = new Button { Text = "Fill All", AutoSize = true, Margin = new Padding(2, 3, 2, 3) };
            fillAllBtn.Click += (_, _) =>
            {
                int target = _activeBrushLayer >= 0 ? _activeBrushLayer : 0;
                if (!_layerEditable[target]) return;
                for (int ty = 0; ty < _tilesH; ty++)
                    for (int tx = 0; tx < _tilesW; tx++)
                        _assignments[tx, ty] = target;
                UpdateStatus();
                _canvas.Invalidate();
            };
            topBar.Controls.Add(fillAllBtn);

            var clearAllBtn = new Button { Text = "Clear All", AutoSize = true, Margin = new Padding(2, 3, 8, 3) };
            clearAllBtn.Click += (_, _) =>
            {
                for (int ty = 0; ty < _tilesH; ty++)
                    for (int tx = 0; tx < _tilesW; tx++)
                        _assignments[tx, ty] = -1;
                UpdateStatus();
                _canvas.Invalidate();
            };
            topBar.Controls.Add(clearAllBtn);

            _livePreviewCheck = new CheckBox
            {
                Text = "Live Preview (256-color)",
                Appearance = Appearance.Button,
                AutoSize = true,
                Margin = new Padding(2, 3, 8, 3),
            };
            _livePreviewCheck.CheckedChanged += (_, _) =>
            {
                _livePreview = _livePreviewCheck.Checked;
                _canvas.Invalidate();
            };
            topBar.Controls.Add(_livePreviewCheck);

            topBar.Controls.Add(new Label { Text = "Show:", AutoSize = true, Margin = new Padding(2, 8, 2, 3) });
            for (int i = 0; i < 4; i++)
            {
                var pchk = new CheckBox { Text = $"BG{i}", AutoSize = true, Checked = true, Margin = new Padding(2, 6, 2, 3) };
                pchk.CheckedChanged += (_, _) => _canvas.Invalidate();
                _previewLayerChecks[i] = pchk;
                topBar.Controls.Add(pchk);
            }

            topBar.Controls.Add(new Label { Text = "Zoom:", AutoSize = true, Margin = new Padding(8, 8, 2, 3) });
            _zoomCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 58, Margin = new Padding(2, 4, 2, 3) };
            _zoomCombo.Items.AddRange(["1x", "2x", "3x", "4x"]);
            _zoomCombo.SelectedIndex = 1;
            _zoomCombo.SelectedIndexChanged += (_, _) =>
            {
                _zoom = _zoomCombo.SelectedIndex + 1;
                ResizeCanvas();
            };
            topBar.Controls.Add(_zoomCombo);

            _canvasPanel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(24, 24, 28) };
            _canvas = new BufferedCanvas();
            _canvas.Paint += Canvas_Paint;
            _canvas.MouseDown += Canvas_MouseDown;
            _canvas.MouseMove += Canvas_MouseMove;
            _canvas.MouseUp += Canvas_MouseUp;
            _canvasPanel.Controls.Add(_canvas);

            var bottomBar = new Panel { Dock = DockStyle.Bottom, Height = 104, Padding = new Padding(10, 6, 10, 6) };
            _statusLabel = new Label { Dock = DockStyle.Top, Height = 22, Text = "Drag on the image to assign 8x8 tile regions to BG0–BG3 (right-drag unassigns)." };
            _clearUnassignedCheck = new CheckBox
            {
                Text = "Replace old map tiles on modified layers",
                AutoSize = true,
                Location = new Point(10, 28),
                Checked = true,
            };
            _replaceTilesetCheck = new CheckBox
            {
                Text = "Replace old tileset (free up to 1,023 VRAM slots)",
                AutoSize = true,
                Location = new Point(10, 52),
                Checked = true,
            };
            _replaceTilesetCheck.CheckedChanged += (_, _) => UpdateStatus();
            _clearOtherLayersCheck = new CheckBox
            {
                Text = "Clear all other BG layers (full map replace)",
                AutoSize = true,
                Location = new Point(360, 28),
                Checked = true,
            };
            _resizeMapCheck = new CheckBox
            {
                Text = "Resize map bounds to match PNG size",
                AutoSize = true,
                Location = new Point(360, 52),
                Checked = true,
            };
            _applyButton = new Button
            {
                Text = "Apply to Map",
                DialogResult = DialogResult.OK,
                Width = 110,
                Height = 28,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                Location = new Point(bottomBar.Width - 220, 28),
            };
            var cancelBtn = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Width = 90,
                Height = 28,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                Location = new Point(bottomBar.Width - 102, 28),
            };
            bottomBar.Controls.AddRange([_statusLabel, _clearUnassignedCheck, _replaceTilesetCheck, _clearOtherLayersCheck, _resizeMapCheck, _applyButton, cancelBtn]);

            Controls.Add(_canvasPanel);
            Controls.Add(topBar);
            Controls.Add(bottomBar);
            AcceptButton = _applyButton;
            CancelButton = cancelBtn;
        }

        private void SetActiveBrush(int layer)
        {
            _activeBrushLayer = layer;
            for (int i = 0; i < 4; i++)
                _brushButtons[i].Checked = (layer == i);
            _brushButtons[4].Checked = (layer < 0);
        }

        private void LoadImage(Bitmap bmp, bool resetAssignments)
        {
            _tilesW = Math.Max(1, (bmp.Width + TileSize - 1) / TileSize);
            _tilesH = Math.Max(1, (bmp.Height + TileSize - 1) / TileSize);
            if (resetAssignments || _assignments.GetLength(0) != _tilesW || _assignments.GetLength(1) != _tilesH)
            {
                _assignments = new int[_tilesW, _tilesH];
                for (int ty = 0; ty < _tilesH; ty++)
                    for (int tx = 0; tx < _tilesW; tx++)
                        _assignments[tx, ty] = -1;
            }
            RebuildQuantizedPreview();
            ResizeCanvas();
            UpdateStatus();
        }

        private void RebuildQuantizedPreview()
        {
            _quantizedBmp?.Dispose();
            var q = new Bitmap(_sourceBmp.Width, _sourceBmp.Height, PixelFormat.Format32bppArgb);
            var cache = new Dictionary<int, Color>();
            for (int y = 0; y < _sourceBmp.Height; y++)
            {
                for (int x = 0; x < _sourceBmp.Width; x++)
                {
                    Color c = _sourceBmp.GetPixel(x, y);
                    if (c.A < 128)
                    {
                        q.SetPixel(x, y, Color.Transparent);
                        continue;
                    }
                    int key = c.ToArgb();
                    if (!cache.TryGetValue(key, out Color qc))
                    {
                        int bestIdx = 1;
                        int bestDist = int.MaxValue;
                        for (int i = 1; i < _palette.Length; i++)
                        {
                            int dr = c.R - _palette[i].R;
                            int dg = c.G - _palette[i].G;
                            int db = c.B - _palette[i].B;
                            int d = dr * dr + dg * dg + db * db;
                            if (d < bestDist) { bestDist = d; bestIdx = i; if (d == 0) break; }
                        }
                        qc = _palette[bestIdx];
                        cache[key] = qc;
                    }
                    q.SetPixel(x, y, qc);
                }
            }
            _quantizedBmp = q;
        }

        private void ResizeCanvas()
        {
            _canvas.Size = new Size(_tilesW * TileSize * _zoom, _tilesH * TileSize * _zoom);
            _canvas.Invalidate();
        }

        private Point ScreenToTile(Point p) => new(
            Math.Clamp(p.X / (TileSize * _zoom), 0, Math.Max(0, _tilesW - 1)),
            Math.Clamp(p.Y / (TileSize * _zoom), 0, Math.Max(0, _tilesH - 1)));

        private void Canvas_MouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right) return;
            _dragTargetLayer = e.Button == MouseButtons.Right ? -1 : _activeBrushLayer;
            _dragStartTile = ScreenToTile(e.Location);
            _dragCurrentTile = _dragStartTile;
            _canvas.Invalidate();
        }

        private void Canvas_MouseMove(object? sender, MouseEventArgs e)
        {
            var t = ScreenToTile(e.Location);
            if (_dragStartTile != null)
            {
                _dragCurrentTile = t;
                _canvas.Invalidate();
            }
            int assigned = (t.X < _tilesW && t.Y < _tilesH) ? _assignments[t.X, t.Y] : -1;
            string lText = assigned >= 0 ? $"BG{assigned}" : "Unassigned";
            UpdateStatus($"Tile ({t.X}, {t.Y}) [{lText}]");
        }

        private void Canvas_MouseUp(object? sender, MouseEventArgs e)
        {
            if (_dragStartTile is { } a && _dragCurrentTile is { } b)
            {
                int x0 = Math.Min(a.X, b.X), x1 = Math.Max(a.X, b.X);
                int y0 = Math.Min(a.Y, b.Y), y1 = Math.Max(a.Y, b.Y);
                for (int ty = y0; ty <= y1; ty++)
                    for (int tx = x0; tx <= x1; tx++)
                        _assignments[tx, ty] = _dragTargetLayer;
            }
            _dragStartTile = null;
            _dragCurrentTile = null;
            UpdateStatus();
            _canvas.Invalidate();
        }

        private void Canvas_Paint(object? sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            int cellPx = TileSize * _zoom;
            Bitmap activeImg = (_livePreview && _quantizedBmp != null) ? _quantizedBmp : _sourceBmp;

            if (_livePreview)
            {
                // Draw assigned tiles in priority order (highest priority number = back, lowest = front)
                var order = Enumerable.Range(0, 4)
                    .OrderByDescending(i => _layerPriority[i])
                    .ThenByDescending(i => i)
                    .ToArray();

                foreach (int layer in order)
                {
                    if (!_previewLayerChecks[layer].Checked) continue;
                    for (int ty = 0; ty < _tilesH; ty++)
                    {
                        for (int tx = 0; tx < _tilesW; tx++)
                        {
                            if (_assignments[tx, ty] != layer) continue;
                            var srcRect = new Rectangle(tx * TileSize, ty * TileSize,
                                Math.Min(TileSize, activeImg.Width - tx * TileSize),
                                Math.Min(TileSize, activeImg.Height - ty * TileSize));
                            if (srcRect.Width <= 0 || srcRect.Height <= 0) continue;
                            var dstRect = new Rectangle(tx * cellPx, ty * cellPx, srcRect.Width * _zoom, srcRect.Height * _zoom);
                            g.DrawImage(activeImg, dstRect, srcRect, GraphicsUnit.Pixel);
                        }
                    }
                }
            }
            else
            {
                g.DrawImage(activeImg, new Rectangle(0, 0, activeImg.Width * _zoom, activeImg.Height * _zoom),
                    0, 0, activeImg.Width, activeImg.Height, GraphicsUnit.Pixel);

                using var b0 = new SolidBrush(LayerColors[0]);
                using var b1 = new SolidBrush(LayerColors[1]);
                using var b2 = new SolidBrush(LayerColors[2]);
                using var b3 = new SolidBrush(LayerColors[3]);
                Brush[] brushes = [b0, b1, b2, b3];

                for (int ty = 0; ty < _tilesH; ty++)
                {
                    for (int tx = 0; tx < _tilesW; tx++)
                    {
                        int l = _assignments[tx, ty];
                        if (l is >= 0 and <= 3 && _previewLayerChecks[l].Checked)
                            g.FillRectangle(brushes[l], tx * cellPx, ty * cellPx, cellPx, cellPx);
                    }
                }
            }

            // 8x8 tile grid
            using (var gridPen = new Pen(Color.FromArgb(55, 255, 255, 255)))
            {
                for (int tx = 0; tx <= _tilesW; tx++)
                    g.DrawLine(gridPen, tx * cellPx, 0, tx * cellPx, _tilesH * cellPx);
                for (int ty = 0; ty <= _tilesH; ty++)
                    g.DrawLine(gridPen, 0, ty * cellPx, _tilesW * cellPx, ty * cellPx);
            }

            // Active drag selection rectangle
            if (_dragStartTile is { } a && _dragCurrentTile is { } b)
            {
                int x0 = Math.Min(a.X, b.X), x1 = Math.Max(a.X, b.X);
                int y0 = Math.Min(a.Y, b.Y), y1 = Math.Max(a.Y, b.Y);
                var selRect = new Rectangle(x0 * cellPx, y0 * cellPx, (x1 - x0 + 1) * cellPx, (y1 - y0 + 1) * cellPx);
                Color c = _dragTargetLayer >= 0 ? LayerColors[_dragTargetLayer] : Color.FromArgb(140, 220, 60, 60);
                using var fill = new SolidBrush(Color.FromArgb(90, c.R, c.G, c.B));
                using var border = new Pen(Color.White, 2f);
                g.FillRectangle(fill, selRect);
                g.DrawRectangle(border, selRect);
            }
        }

        private void UpdateStatus(string? hoverPrefix = null)
        {
            int[] counts = new int[4];
            for (int ty = 0; ty < _tilesH; ty++)
                for (int tx = 0; tx < _tilesW; tx++)
                    if (_assignments[tx, ty] is >= 0 and <= 3) counts[_assignments[tx, ty]]++;

            int totalAssigned = counts.Sum();
            _applyButton.Enabled = totalAssigned > 0;
            string prefix = string.IsNullOrEmpty(hoverPrefix) ? "" : hoverPrefix + " | ";
            int availSlots = _replaceTilesetCheck != null && _replaceTilesetCheck.Checked ? 1023 : _freeVramSlots;
            _statusLabel.Text = $"{prefix}PNG: {_sourceBmp.Width}x{_sourceBmp.Height} ({_tilesW}x{_tilesH} tiles) | " +
                                $"BG0:{counts[0]} BG1:{counts[1]} BG2:{counts[2]} BG3:{counts[3]} | Free VRAM slots: {availSlots}";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _sourceBmp.Dispose();
                _quantizedBmp?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
