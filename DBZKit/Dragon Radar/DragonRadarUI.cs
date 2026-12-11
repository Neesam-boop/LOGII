using Bulma;
using DrGero;
using DrGero.IO;
using DrGero.Loader;
using DrGero.Rendering;
using DrGero.Types;
using DrGero.UI;
using System.Drawing.Drawing2D;
using static DrGero.Types.MapEntry;
using FlagUsageScanner_FlagUsage = DrGero.Quests.FlagUsageScanner.FlagUsage;

namespace Dragon_Radar
{
    public partial class DragonRadarUI : Form
    {
        private IGame? _game;
        private ROM? _rom;
        private List<DrGero.Quests.QuestEntry> _quests = new();
        private List<DrGero.Quests.FlagUsageScanner.FlagUsage> _flagUsages = new();

        // File offset of the currently-selected trigger's 4-byte script/payload
        // pointer (dataPtr+0x10 -- see ResolveTriggerScriptPayload), so
        // editScriptButton_Click knows exactly where to patch on save. Null when
        // nothing's selected, the selection isn't a trigger, or the payload doesn't
        // resolve to a real ROM pointer.
        private int? _selectedTriggerPayloadFileOffset;
        private GroupBox? _actionsBox;
        private ComboBox? _previewCommandCombo;

        public DragonRadarUI()
        {
            InitializeComponent();
            _setCheckFlagButton = new Button { Text = "Edit Check Flag...", Height = 28, Enabled = false, Visible = false };
            _setCheckFlagButton.Click += (_, _) => EditSelectedPayload(condition: true);
            if (editDialogueButton.Parent is Control propHost)
            {
                int insertIdx = propHost.Controls.GetChildIndex(editScriptButton);
                foreach (var b in new[] { editScriptButton, editDialogueButton, deleteTriggerButton, addDialogueTriggerButton })
                    propHost.Controls.Remove(b);
                addDialogueTriggerButton.Visible = false;

                _actionsBox = new GroupBox
                {
                    Text = "Actions",
                    Dock = DockStyle.Top,
                    AutoSize = true,
                    Padding = new Padding(6, 4, 6, 6),
                };
                var actionsGrid = new TableLayoutPanel
                {
                    ColumnCount = 2,
                    RowCount = 4,
                    Dock = DockStyle.Top,
                    AutoSize = true,
                };
                actionsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
                actionsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

                _previewScriptButton = new Button { Text = "Preview Script", Height = 28, Enabled = false };
                _previewScriptButton.Click += (_, _) => ToggleScriptPreview();

                _previewCommandCombo = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(3),
                    Enabled = false,
                    Visible = false,
                };

                foreach (var b in new[] { editScriptButton, editDialogueButton, _setCheckFlagButton, _previewScriptButton, deleteTriggerButton })
                {
                    b.Dock = DockStyle.Fill;
                    b.Height = 30;
                    b.Margin = new Padding(3);
                    b.FlatStyle = FlatStyle.Flat;
                    b.BackColor = Color.White;
                    b.FlatAppearance.BorderColor = Color.FromArgb(205, 210, 218);
                    b.FlatAppearance.MouseOverBackColor = Color.FromArgb(236, 242, 252);
                    b.Cursor = Cursors.Hand;
                }
                deleteTriggerButton.ForeColor = Color.Firebrick;
                deleteTriggerButton.FlatAppearance.BorderColor = Color.FromArgb(230, 185, 185);
                deleteTriggerButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(255, 238, 238);
                propertiesTabPage.Padding = new Padding(6);
                propertiesTabPage.BackColor = Color.FromArgb(246, 248, 251);
                propertiesGroupBox.BackColor = Color.White;
                propertiesGroupBox.AutoSize = true;
                propertiesGroupBox.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                propertiesGroupBox.MinimumSize = new Size(0, 110);
                propertiesGroupBox.Padding = new Padding(6, 4, 6, 8);
                propertiesLabel.AutoSize = true;
                propertiesLabel.MaximumSize = new Size(365, 0);
                propertiesLabel.Font = new Font("Segoe UI", 9f);
                _actionsBox.BackColor = Color.White;

                actionsGrid.Controls.Add(editScriptButton, 0, 0);
                actionsGrid.Controls.Add(editDialogueButton, 1, 0);
                actionsGrid.Controls.Add(_setCheckFlagButton, 0, 1);
                actionsGrid.Controls.Add(_previewScriptButton, 1, 1);
                actionsGrid.Controls.Add(_previewCommandCombo, 0, 2);
                actionsGrid.SetColumnSpan(_previewCommandCombo, 2);
                actionsGrid.Controls.Add(deleteTriggerButton, 0, 3);
                actionsGrid.SetColumnSpan(deleteTriggerButton, 2);

                _actionsBox.Controls.Add(actionsGrid);
                propHost.Controls.Add(_actionsBox);
                propHost.Controls.SetChildIndex(_actionsBox, Math.Min(insertIdx, propHost.Controls.Count - 1));
            }

            // Fixed-size window: a bit bigger than the designer default, no maximize/resize -- and the
            // toolbar is locked in place (no drag grip).
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1440, 900);
            ClientSize = new Size(Math.Min(1600, Math.Max(1100, workArea.Width - 40)), Math.Min(940, Math.Max(720, workArea.Height - 40)));
            viewportToolStrip.GripStyle = ToolStripGripStyle.Hidden;
            viewportToolStrip.Padding = new Padding(6, 0, 4, 0);
            viewportToolStrip.CanOverflow = true;
            viewportToolStrip.LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow;

            mapPictureBox.Paint += mapPictureBox_Paint;
            // The mouse handlers work in map pixels; the picture is drawn at _zoom, so convert on the way in.
            mapPictureBox.MouseDown += (s, e) => mapPictureBox_MouseDown(s, ToMap(e));
            mapPictureBox.MouseMove += (s, e) => mapPictureBox_MouseMove(s, ToMap(e));
            mapPictureBox.MouseUp += (s, e) => mapPictureBox_MouseUp(s, ToMap(e));
            mapPictureBox.MouseWheel += mapPictureBox_MouseWheel;
            BuildMapScriptsMenu();
            listView1.SelectedIndexChanged += listView1_SelectedIndexChanged;
            KeyPreview = true;
            KeyDown += DragonRadarUI_KeyDown;

            mapTreeView.KeyDown += MapTreeView_KeyDown;
            BuildCompactMapTreePanel();
            BuildLevelGatePanel();
            BuildTriggerActivationPanel();
            BuildDecorVisiblePanel();
            BuildDecorTab();
            BuildEnemyStatsPanel();
            BuildMapManagement();
            npcListView.MouseUp += npcListView_MouseUp;
            BuildViewportPanel();
            BuildMapEntitiesBrowserPanel();
            BuildBreakableBoulderItemButton();
            mapPictureBox.Paint += DrawViewportOverlay; // after mapPictureBox_Paint so it draws on top
            BuildEditorTab();
        }

        // ---- Tile brush -------------------------------------------------------------------
        // Toggle "Paint tiles", pick a tile in the Tiles tab (it becomes the brush), then click
        // and HOLD on the map to paint it into the chosen BG layer. While painting is on, the
        // tile list's usual "highlight every use of this tile" is switched off -- those boxes
        // just get in the way of a brush. Edits go straight into the loaded ROM (see
        // TileLayerEditor); nothing reaches disk until Save ROM As.

        // These live in the sidebar's Editor tab (see BuildEditorTab), not the toolbar.
        private CheckBox _paintTilesButton = null!;
        private CheckBox _eraseButton = null!;
        private ComboBox _paintLayerCombo = null!;
        private ComboBox _brushSizeCombo = null!;
        private CheckBox _flipXButton = null!;
        private CheckBox _flipYButton = null!;
        private CheckBox _showGridCheck = null!;
        private CheckBox _showBgTagsCheck = null!;
        private CheckBox _moveBgBrushCheck = null!;
        private readonly CheckBox[] _bgNumButtons = new CheckBox[4];
        private bool _syncingBgNumButtons;
        private readonly Dictionary<int, int> _tileLayerMasks = new();
        private CheckBox _snapGridCheck = null!;
        private CheckBox _filterLayerTilesCheck = null!;
        private Button _copyTileStampButton = null!;
        private CheckBox _pasteTileStampCheck = null!;
        private ComboBox _stampModeCombo = null!;
        private readonly CheckBox[] _stampBgChecks = new CheckBox[4];
        private Button _saveStampButton = null!, _deleteStampButton = null!;
        private ComboBox _savedStampsCombo = null!;
        private PictureBox _savedStampPreviewBox = null!;
        private sealed record SavedTileStampCell(
            int Layer,
            int Cx,
            int Cy,
            int AtlasIndex,
            int Flags,
            int RawSlot = -1,
            int SourceMapOffset = 0,
            int AnimStripPtr = 0,
            int AnimFrameOffset = 0);
        private sealed record SavedTileStamp(string Name, int Cols, int Rows, List<SavedTileStampCell> Cells)
        {
            public string LayerSummary()
            {
                var layers = Cells.Select(c => c.Layer).Distinct().OrderBy(l => l).Select(l => $"BG{l}");
                return string.Join("+", layers);
            }
            public override string ToString() => $"{Name} ({Cols}x{Rows}, {LayerSummary()})";
        }
        private List<SavedTileStamp> _savedTileStamps = new();
        private bool _copyingTileStamp;
        private Point? _stampDragStart, _stampDragCurrent, _brushHover;
        private readonly record struct StampCell(
            int AtlasIndex,
            int Flags,
            int RawSlot = -1,
            int SourceMapOffset = 0,
            int AnimStripPtr = 0,
            int AnimFrameOffset = 0)
        {
            public bool IsAnimated => AtlasIndex < 0 && RawSlot > 0;
        }
        private sealed record TileStamp(int Cols, int Rows, Dictionary<(int Layer, int Cx, int Cy), StampCell> Cells, Bitmap? Preview);
        private TileStamp? _copiedTileStamp;

        private bool _painting;                 // a click-and-hold stroke is in progress
        private int _brushTileId = -1;          // tileset slot id chosen in the Tiles tab
        private List<(int Dx, int Dy, int TileId)> _brushMultiCells = new();
        private Dictionary<Range, Bitmap> _currentTilesets = new(); // for the live stroke preview
        // One editor per layer, kept across strokes so each chunk is only written to free space once.
        private readonly Dictionary<int, TileLayerEditor> _tileEditors = new();
        private int _tileEditorMapOffset = -1;

        // ---- Undo (tiles + collision) ----
        // A stroke = everything one click-and-hold changed (or one "block/clear tile uses").
        // Each edit remembers the cell's OLD value; Undo (Ctrl+Z / toolbar) puts them back. The
        // history is per map: it's cleared when you open another map. Tileset slots added for a
        // borrowed tile aren't removed on undo -- an unused extra slot is harmless.
        // Old = the cell's value before the edit, New = after (Undo restores Old, Redo re-applies New).
        private readonly record struct PaintEdit(bool IsCollision, int Layer, int X, int Y, int Old, int New);
        private List<PaintEdit> _currentStroke = new();
        private readonly List<List<PaintEdit>> _undoStack = new();
        private readonly List<List<PaintEdit>> _redoStack = new(); // strokes that were undone; a new stroke clears it
        private const int MaxUndoStrokes = 100;
        private Button _undoButton = null!;
        private Button _redoButton = null!;

        private void PushCurrentStroke()
        {
            if (_currentStroke.Count > 0)
            {
                _undoStack.Add(_currentStroke);
                if (_undoStack.Count > MaxUndoStrokes) _undoStack.RemoveAt(0);
                _redoStack.Clear(); // doing something new forks the history
            }
            _currentStroke = new();
            UpdateUndoButton();
        }

        private void UpdateUndoButton()
        {
            if (_undoButton != null)
            {
                _undoButton.Enabled = _undoStack.Count > 0;
                _undoButton.Text = _undoStack.Count > 0 ? $"Undo ({_undoStack.Count})" : "Undo";
            }
            if (_redoButton != null)
            {
                _redoButton.Enabled = _redoStack.Count > 0;
                _redoButton.Text = _redoStack.Count > 0 ? $"Redo ({_redoStack.Count})" : "Redo";
            }
        }

        // Re-applies the most recently undone stroke.
        private void RedoLastStroke()
        {
            if (_rom == null || _redoStack.Count == 0) return;

            var stroke = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);

            bool tilesTouched = false;
            foreach (var edit in stroke) // oldest first, the order they were originally made
            {
                if (edit.IsCollision)
                    SetCollisionAtWorld(edit.X, edit.Y, edit.New != 0, record: false);
                else if (GetTileEditor(edit.Layer) is { } editor && editor.SetTile(edit.X, edit.Y, (ushort)edit.New))
                    tilesTouched = true;
            }

            _undoStack.Add(stroke); // back on the undo stack (without clearing what's left to redo)
            if (tilesTouched) RerenderMapView();
            mapPictureBox.Invalidate();
            UpdateUndoButton();
            statusLabel.Text = $"Redid {stroke.Count} cell change(s).";
        }

        private void UndoLastStroke()
        {
            if (_rom == null || _undoStack.Count == 0) return;

            var stroke = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _redoStack.Add(stroke); // so it can be redone

            bool tilesTouched = false;
            for (int i = stroke.Count - 1; i >= 0; i--) // newest first, so overlapping edits unwind correctly
            {
                var edit = stroke[i];
                if (edit.IsCollision)
                    SetCollisionAtWorld(edit.X, edit.Y, edit.Old != 0, record: false);
                else if (GetTileEditor(edit.Layer) is { } editor && editor.SetTile(edit.X, edit.Y, (ushort)edit.Old))
                    tilesTouched = true;
            }

            if (tilesTouched) RerenderMapView(); // layer priority/blending, so the picture matches the ROM again
            mapPictureBox.Invalidate();
            UpdateUndoButton();
            statusLabel.Text = $"Undid {stroke.Count} cell change(s).";
        }
        private HashSet<Range> _currentUsedTilesets = new();
        private Point? _lastPaintPoint;         // previous stroke sample, so fast mouse moves leave no gaps

        // "Tiles from map #": browse another map's tileset and paint with its tiles. A tile id in a
        // layer is a SLOT in that map's own tileset, so a tile from another map is first resolved
        // to its atlas tile (source map's slot table) and then to a slot in THIS map's table,
        // adding one if needed (TilesetTable.EnsureAtlasTile).
        private ComboBox _tileSourceCombo = null!;
        private Button _importCustomTilesetButton = null!;
        private Button _smartPngButton = null!; // every map by Zone/Area; the item index is the map index
        private bool _suppressTileSourceEvents;
        private int _tileSourceMap = -1;                   // map index whose tiles the list shows (-1 = this map)
        private int[]? _sourceAtlasIndices;                // slot -> atlas tile for that other map; null = this map
        private readonly Dictionary<int, int> _atlasToSlot = new(); // atlas tile -> slot in THIS map, per map load

        // ---- Collision brush ---------------------------------------------------------------
        // "Paint collision" paints solid (Block) or clear (Clear) 8x8 cells with the same click-and-
        // hold stroke and brush size as tiles. "Tiles also block" makes the TILE brush set collision
        // under whatever it paints (and clear it when erasing); "Block/Clear tile uses" applies it
        // to every cell the selected tile appears in. Edits go straight into the loaded ROM.
        private CheckBox _paintCollisionButton = null!;
        private ComboBox _collisionModeCombo = null!;
        private CheckBox _tileAlsoCollidesButton = null!;
        private CollisionEditor? _collisionEditor;

        // Layer visibility ("Layers" menu) and the isolate-while-painting toggle -- see BuildRenderOptions.
        private readonly CheckBox[] _layerItems = new CheckBox[4];
        private CheckBox _isolateLayerButton = null!;
        private bool _suppressLayerEvents;

        private CollisionEditor? GetCollisionEditor()
        {
            if (_rom == null || _currentEntry == null) return null;
            if (_collisionEditor != null && ReferenceEquals(_collisionEditor.Rom, _rom) && _collisionEditor.MapOffset == _currentMapOffset)
                return _collisionEditor;

            _collisionEditor = CollisionEditor.Open(_rom, _currentMapOffset);
            return _collisionEditor;
        }

        // Sets collision for the 8x8 cell containing a world pixel, keeping the displayed grid in step.
        // `allowed` = the cell's collision bit: true (red on the overlay) = the player IS allowed to
        // walk there, false = barred. (The toolbar's Block/Clear labels are left as they were.)
        private bool SetCollisionAtWorld(int worldX, int worldY, bool allowed, bool record = true)
        {
            if (worldX < 0 || worldY < 0) return false;
            var editor = GetCollisionEditor();
            if (editor == null) return false;

            int tx = worldX / TileSize, ty = worldY / TileSize;
            bool was = editor.IsAllowed(tx, ty);
            if (!editor.SetAllowed(tx, ty, allowed)) return false;
            if (record && was != allowed) _currentStroke.Add(new PaintEdit(true, 0, worldX, worldY, was ? 1 : 0, allowed ? 1 : 0));
            if (_collisionGrid != null && tx < _collisionGrid.GetLength(0) && ty < _collisionGrid.GetLength(1))
                _collisionGrid[tx, ty] = allowed;
            return true;
        }

        private void PaintCollisionAt(Point p)
        {
            if (_rom == null || _currentMapBitmap == null) return;
            if (GetCollisionEditor() == null)
            {
                statusLabel.Text = "This map's collision data couldn't be read, so it can't be edited.";
                return;
            }

            bool block = _collisionModeCombo.SelectedIndex == 0;
            int size = _brushSizeCombo.SelectedIndex + 1;
            var origin = BrushOrigin(p, size, 0, 0); // collision is in plain world tiles, no layer offset
            var dirty = Rectangle.Empty;

            for (int dy = 0; dy < size; dy++)
            {
                for (int dx = 0; dx < size; dx++)
                {
                    int wx = origin.X + (dx * TileSize), wy = origin.Y + (dy * TileSize);
                    if (!SetCollisionAtWorld(wx, wy, block)) continue;

                    var cell = new Rectangle((wx / TileSize) * TileSize, (wy / TileSize) * TileSize, TileSize, TileSize);
                    dirty = dirty.IsEmpty ? cell : Rectangle.Union(dirty, cell);
                }
            }

            if (!dirty.IsEmpty)
            {
                _dirty = true;
                mapPictureBox.Invalidate(dirty);
            }
        }

        // Applies Block/Clear to every cell the brush tile is used in on this map.
        private void SetCollisionForTileUses(bool block)
        {
            if (_rom == null) return;
            if (_sourceAtlasIndices != null || _brushTileId < 0)
            {
                statusLabel.Text = "Pick a tile from THIS map's own tile list first (set Tiles from map # to this map).";
                return;
            }
            if (!_tileUsageIndex.TryGetValue(_brushTileId, out var uses) || uses.Count == 0)
            {
                statusLabel.Text = $"Tile {_brushTileId} isn't used anywhere on this map.";
                return;
            }

            int changed = 0;
            _currentStroke = new();
            foreach (var pt in uses)
                if (SetCollisionAtWorld(pt.X, pt.Y, block)) changed++;
            PushCurrentStroke(); // the whole batch is one undo step

            _dirty = true;
            toolStrip_ShowCollision.Checked = true;
            mapPictureBox.Invalidate();
            statusLabel.Text = block
                ? $"Painted collision on {changed} cell(s) where tile {_brushTileId} is used -- those cells are now ALLOWED space."
                : $"Removed collision from {changed} cell(s) where tile {_brushTileId} is used -- those cells are now barred.";
        }

        private bool _suppressVariantEvents;

        // Which layout of the open map's VariationArray is shown (0 = the one the game loads by default).
        // A map's "variations" are these layouts, not separate MapEntries: no two MapEntries in the
        // shipped ROM share a Zone/Area, so the old sibling-entry list was always a single item.
        private int _variantIndex;
        private MapEntry? _variantEntry;

        // The map's layouts: VariationArray has no count (scripts pick an index, MapEntry_GetVariation),
        // so follow it while each entry points at a layout ending in the shared tile atlas pointer (+0x4C)
        // -- the same rule DrGero.Catalog uses.
        private List<int> MapLayouts(MapEntry entry)
        {
            var layouts = new List<int>();
            if (_rom == null || entry.VariationArray <= 0) return layouts;
            int atlas = _game?.Config.TileAtlasOffset ?? 0;
            for (int i = 0; i < 16; i++)
            {
                int at = entry.VariationArray + i * 4;
                if (at + 4 > _rom.Length) break;
                _rom.PushPosition(at);
                uint p = (uint)_rom.ReadInt();
                _rom.PopPosition();
                int layout = (int)(p & 0x01FFFFFF);
                if (p is < 0x08000000 or >= 0x0A000000 || layout + 0x50 > _rom.Length) break;
                if (i > 0)
                {
                    if (atlas == 0) break;
                    _rom.PushPosition(layout + 0x4C);
                    int layoutAtlas = _rom.ReadInt() & 0x01FFFFFF;
                    _rom.PopPosition();
                    if (layoutAtlas != atlas) break;
                }
                layouts.Add(layout);
            }
            return layouts;
        }

        // Fills the toolbar's Variant box with every layout of the open map.
        private void SyncVariantBox()
        {
            if (_game == null || _currentEntry == null) return;
            _suppressVariantEvents = true;
            toolStrip_VariantCombo.Items.Clear();
            int count = MapLayouts(_currentEntry).Count;
            for (int i = 0; i < count; i++)
                toolStrip_VariantCombo.Items.Add(i == 0 ? "Variation 1 (default)" : $"Variation {i + 1}");
            if (count > 0) toolStrip_VariantCombo.SelectedIndex = Math.Min(_variantIndex, count - 1);
            toolStrip_VariantCombo.Enabled = count > 1;
            _suppressVariantEvents = false;
        }

        private void toolStrip_VariantCombo_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (_suppressVariantEvents || mapTreeView.SelectedNode == null) return;
            int index = toolStrip_VariantCombo.SelectedIndex;
            if (index < 0 || index == _variantIndex) return;
            _variantIndex = index;
            mapTreeView_AfterSelect(this, new TreeViewEventArgs(mapTreeView.SelectedNode)); // reload on the chosen layout
        }

        private int CurrentMapIndex()
        {
            if (_currentEntry == null || _game == null) return -1;
            for (int i = 0; i < _game.MapEntries.Count; i++)
                if (ReferenceEquals(_game.MapEntries[i], _currentEntry)) return i;
            return -1;
        }

        // Keeps the box in step with the map that was just opened (without re-triggering a load).
        private void SyncTileSourceBox()
        {
            if (_tileSourceCombo == null || _game == null) return;
            _suppressTileSourceEvents = true;

            // Fill the list once per ROM: "Z1 A2 - Pepper Town" (+ " v2" for a map variation).
            if (_tileSourceCombo.Items.Count != _game.MapEntries.Count)
            {
                _tileSourceCombo.BeginUpdate();
                _tileSourceCombo.Items.Clear();
                foreach (var entry in _game.MapEntries)
                    _tileSourceCombo.Items.Add(MapLabelFor(entry));
                _tileSourceCombo.EndUpdate();
            }

            int current = CurrentMapIndex();
            _tileSourceCombo.SelectedIndex = current < 0 ? -1 : current;
            _tileSourceMap = -1;
            _suppressTileSourceEvents = false;
        }

        private static string MapLabelFor(MapEntry entry)
        {
            string label = $"Z{entry.Zone} A{entry.Area}";
            if (entry.Variation > 1) label += $" v{entry.Variation}";
            return string.IsNullOrWhiteSpace(entry.Name) ? label : $"{label} - {entry.Name}";
        }

        private void TileSourceCombo_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (_suppressTileSourceEvents || _rom == null || _game == null) return;

            int index = _tileSourceCombo.SelectedIndex;
            if (index < 0 || index >= _game.MapEntries.Count) return;
            if (index == CurrentMapIndex())
            {
                // Back to this map: its own list of tiles in use.
                _tileSourceMap = -1;
                _sourceAtlasIndices = null;
                PopulateTileList(_currentTilesets, _currentUsedTilesets);
                statusLabel.Text = "Tile list: this map's own tiles.";
                return;
            }

            var entry = _game.MapEntries[index];
            _rom.PushPosition(entry.VariationArray);
            int otherMapOffset = _rom.ReadPointer();
            _rom.PopPosition();

            try
            {
                var all = MapRenderer.DrawTileset(_rom, _game.Config, otherMapOffset);
                // Only the static tileset (slots from 0) can be borrowed: animated sequences live in
                // per-map VRAM ranges and aren't atlas tiles you can drop into another map.
                var staticOnly = all.Where(kv => kv.Key.Start.Value == 0).ToDictionary(kv => kv.Key, kv => kv.Value);
                _sourceAtlasIndices = TilesetTable.ReadAtlasIndices(_rom, otherMapOffset);
                _tileSourceMap = index;
                PopulateTileList(staticOnly, new HashSet<Range>(staticOnly.Keys));
                statusLabel.Text = $"Tile list: borrowing tiles from {MapLabelFor(entry)}. Pick one and paint -- it's added to this map's tileset as needed.";
            }
            catch (Exception ex)
            {
                _sourceAtlasIndices = null;
                _tileSourceMap = -1;
                statusLabel.Text = $"Couldn't read the tileset for {MapLabelFor(entry)}: {ex.Message}";
            }
        }

        // The tileset slot to paint with on THIS map for the current brush: the brush itself when
        // the tile list is this map's own, otherwise the (found or freshly added) slot for the same
        // atlas tile. -1 = no brush / can't be placed (status says why).
        private int ResolveBrushSlot() => ResolveBrushSlot(_brushTileId);

        private int ResolveBrushSlot(int sourceTileId)
        {
            if (sourceTileId < 0 || _rom == null || _game == null) return -1;
            if (_sourceAtlasIndices == null) return sourceTileId;
            if (sourceTileId >= _sourceAtlasIndices.Length) return -1;

            int atlas = _sourceAtlasIndices[sourceTileId];
            if (_atlasToSlot.TryGetValue(atlas, out int known)) return known;

            int slot = TilesetTable.EnsureAtlasTile(_rom, _currentMapOffset, atlas);
            if (slot < 0)
            {
                statusLabel.Text = "This map's tileset can't take another tile (it's full, or the next slot is used by an animated tile).";
                return -1;
            }

            _atlasToSlot[atlas] = slot;
            _currentTilesets = MapRenderer.DrawTileset(_rom, _game.Config, _currentMapOffset); // now includes the new slot
            _dirty = true;
            return slot;
        }

        // A stroke sample: paint at the point, filling in along the line from the previous sample
        // so a quick drag doesn't skip cells.
        private void PaintStrokeTo(Point p)
        {
            void Paint(Point at)
            {
                if (_paintCollisionButton.Checked) PaintCollisionAt(at);
                else if (_moveBgBrushCheck != null && _moveBgBrushCheck.Checked) MoveTilesToLayerAt(at);
                else PaintTilesAt(at);
            }

            if (_lastPaintPoint is { } from)
            {
                int dx = p.X - from.X, dy = p.Y - from.Y;
                int steps = Math.Max(Math.Abs(dx), Math.Abs(dy)) / (TileSize / 2);
                for (int i = 1; i < steps; i++)
                    Paint(new Point(from.X + (dx * i / steps), from.Y + (dy * i / steps)));
            }
            Paint(p);
            _lastPaintPoint = p;
        }

        // Builds the sidebar's "Editor" tab: tile brush, collision brush, view options (layers, grid,
        // snap) and undo. They used to be toolbar items, which got crowded; the toolbar keeps its
        // original buttons. Everything here is an ordinary control so it can sit in a scrollable
        // column, and the fields keep their names so the painting code below didn't need to change.
        private void BuildEditorTab()
        {
            var tips = new ToolTip { AutoPopDelay = 12000 };

            CheckBox Check(string text, string tip, bool isChecked = false)
            {
                var c = new CheckBox { Text = text, AutoSize = true, Checked = isChecked, Margin = new Padding(3, 2, 3, 2) };
                tips.SetToolTip(c, tip);
                return c;
            }
            ComboBox Combo(int width, string tip, params object[] items)
            {
                var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
                c.Items.AddRange(items);
                c.SelectedIndex = 0;
                tips.SetToolTip(c, tip);
                return c;
            }
            Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
            FlowLayoutPanel Row(params Control[] controls)
            {
                var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
                row.Controls.AddRange(controls);
                return row;
            }
            GroupBox Group(string title, params Control[] rows)
            {
                var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
                flow.Controls.AddRange(rows);
                var box = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Width = 240, Padding = new Padding(6, 4, 6, 6) };
                box.Controls.Add(flow);
                return box;
            }

            // ---- tiles ----
            _paintTilesButton = Check("Paint tiles", "Click and hold on the map to paint the tile selected in the Tiles tab");
            _paintLayerCombo = Combo(120, "Which background layer to paint into", "BG0", "BG1", "BG2", "BG3");
            _brushSizeCombo = Combo(60, "Brush size in tiles", "1x1", "2x2", "3x3", "4x4");
            _flipXButton = Check("Flip X", "Paint the tile mirrored left-right");
            _flipYButton = Check("Flip Y", "Paint the tile mirrored top-bottom");
            _eraseButton = Check("Erase", "Paint blank (tile 0) instead of the selected tile");
            _filterLayerTilesCheck = Check("Only this BG's tiles", "Show only the tiles used in the selected BG layer (BG0–BG3)");
            _moveBgBrushCheck = new CheckBox
            {
                Text = "Move to BG", Appearance = Appearance.Button, AutoSize = true,
                Margin = new Padding(4, 2, 2, 2),
            };
            tips.SetToolTip(_moveBgBrushCheck, "Click/drag on the map to move existing tiles from their current BG layer into the selected Layer (BG0–BG3).");
            Color[] bgBtnColors = [Color.Cyan, Color.Orange, Color.LimeGreen, Color.DodgerBlue];
            for (int b = 0; b < 4; b++)
            {
                int idx = b;
                var numBtn = new CheckBox
                {
                    Text = b.ToString(), Appearance = Appearance.Button, AutoSize = false,
                    Width = 28, Height = 24, TextAlign = ContentAlignment.MiddleCenter,
                    Font = new Font(FontFamily.GenericSansSerif, 8.5f, FontStyle.Bold),
                    ForeColor = bgBtnColors[b], BackColor = Color.FromArgb(40, 40, 46),
                    Margin = new Padding(2, 2, 2, 2),
                };
                tips.SetToolTip(numBtn, $"Select {b} to paint tiles onto BG{b} on the map");
                numBtn.CheckedChanged += (_, _) =>
                {
                    if (_syncingBgNumButtons) return;
                    _syncingBgNumButtons = true;
                    try
                    {
                        if (numBtn.Checked)
                        {
                            for (int k = 0; k < 4; k++)
                                if (k != idx) _bgNumButtons[k].Checked = false;
                            _paintLayerCombo.SelectedIndex = idx;
                            _moveBgBrushCheck.Checked = true;
                        }
                        else if (!_bgNumButtons.Any(x => x.Checked))
                        {
                            _moveBgBrushCheck.Checked = false;
                        }
                    }
                    finally { _syncingBgNumButtons = false; }
                };
                _bgNumButtons[b] = numBtn;
            }
            _moveBgBrushCheck.CheckedChanged += (_, _) =>
            {
                if (_moveBgBrushCheck.Checked)
                {
                    _paintTilesButton.Checked = false;
                    if (_moveBgBrushCheck != null) _moveBgBrushCheck.Checked = false;
                    _paintCollisionButton.Checked = false;
                    _pasteTileStampCheck.Checked = false;
                    _copyingTileStamp = false;
                    if (_showBgTagsCheck != null) _showBgTagsCheck.Checked = true;
                }
                if (!_syncingBgNumButtons)
                {
                    _syncingBgNumButtons = true;
                    try
                    {
                        int sel = Math.Clamp(_paintLayerCombo.SelectedIndex, 0, 3);
                        for (int k = 0; k < 4; k++)
                            _bgNumButtons[k].Checked = _moveBgBrushCheck.Checked && k == sel;
                    }
                    finally { _syncingBgNumButtons = false; }
                }
                UpdateStatusLabel();
                mapPictureBox.Invalidate();
            };
            _copyTileStampButton = new Button { Text = "Copy tile area...", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            tips.SetToolTip(_copyTileStampButton, "Drag a rectangle on any map to copy its tiles (BG0–BG3) as a stamp you can paste onto another map.");
            _copyTileStampButton.Click += (_, _) =>
            {
                if (_rom == null || _currentEntry == null) return;
                CancelAllPlacement();
                _paintCollisionButton.Checked = false;
                _pasteTileStampCheck.Checked = false;
                _copyingTileStamp = true;
                mapPictureBox.Cursor = Cursors.Cross;
                statusLabel.Text = "Copy tile area: drag a rectangle over the tiles to copy (Esc to cancel).";
            };
            _stampModeCombo = Combo(145, "How Copy/Paste tiles maps Stamp BGs: Keep checked BGs keeps each checked BG0–BG3 layer separate; Into selected BG flattens checked BGs into the Layer dropdown; Only selected BG copies & pastes only the Layer dropdown.",
                "Keep checked BGs", "Into selected BG", "Only selected BG");
            for (int l = 0; l < 4; l++)
            {
                var bgChk = new CheckBox
                {
                    Text = $"BG{l}",
                    Appearance = Appearance.Button,
                    AutoSize = true,
                    Checked = true,
                    Margin = new Padding(2, 2, 2, 2),
                };
                tips.SetToolTip(bgChk, $"Include BG{l} when copying, pasting, and saving tile stamps.");
                _stampBgChecks[l] = bgChk;
            }
            _saveStampButton = new Button { Text = "Save stamp...", AutoSize = true, Enabled = false, Margin = new Padding(3, 2, 3, 2) };
            tips.SetToolTip(_saveStampButton, "Save the copied tile area with a name (e.g. Tree, Door) so you can reuse it across sessions.");
            _saveStampButton.Click += (_, _) => SaveCurrentTileStamp();
            _savedStampsCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175, DropDownWidth = 240 };
            tips.SetToolTip(_savedStampsCombo, "Pick a saved tile stamp (Tree, Door, etc.) to paste onto any map.");
            _savedStampsCombo.SelectedIndexChanged += (_, _) => LoadSelectedSavedStamp();
            _deleteStampButton = new Button { Text = "Del", AutoSize = true, Enabled = false, Margin = new Padding(3, 2, 3, 2) };
            tips.SetToolTip(_deleteStampButton, "Delete the selected saved tile stamp.");
            _deleteStampButton.Click += (_, _) => DeleteSelectedSavedStamp();
            _savedStampPreviewBox = new PictureBox
            {
                Width = 64, Height = 64, BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(36, 36, 40), SizeMode = PictureBoxSizeMode.Zoom,
                Margin = new Padding(3, 2, 3, 2), Cursor = Cursors.Hand,
            };
            tips.SetToolTip(_savedStampPreviewBox, "Preview of the selected/copied tile stamp. Click to toggle Paste tiles.");
            _savedStampPreviewBox.Click += (_, _) => { if (_copiedTileStamp != null) _pasteTileStampCheck.Checked = !_pasteTileStampCheck.Checked; };
            LoadSavedTileStamps();
            _pasteTileStampCheck = new CheckBox
            {
                Text = "Paste tiles", Appearance = Appearance.Button, AutoSize = true, Enabled = false,
                Margin = new Padding(3, 2, 3, 2),
            };
            tips.SetToolTip(_pasteTileStampCheck, "Click on any map to paste the copied tile stamp onto BG0–BG3 (Esc to exit).");
            _pasteTileStampCheck.CheckedChanged += (_, _) =>
            {
                if (_pasteTileStampCheck.Checked)
                {
                    _placingItemId = null;
                    _placingCustomPickup = false;
                    _placingCharacterSpriteId = null;
                    _placingEnemy = null;
                    _placingDecoration = null;
                    _placingGate = false;
                    _copyingTileStamp = false;
                    _stampDragStart = null;
                    _stampDragCurrent = null;
                    _paintCollisionButton.Checked = false;
                    mapPictureBox.Cursor = Cursors.Cross;
                    statusLabel.Text = _copiedTileStamp == null
                        ? "No tile stamp copied yet."
                        : $"Paste tile stamp ({_copiedTileStamp.Cols}x{_copiedTileStamp.Rows} tiles): click on the map to paste (Esc to stop).";
                }
                else
                {
                    mapPictureBox.Cursor = Cursors.Default;
                }
                mapPictureBox.Invalidate();
            };
            _tileSourceCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 215, DropDownWidth = 320, MaxDropDownItems = 20 };
            _tileSourceCombo.SelectedIndexChanged += TileSourceCombo_SelectedIndexChanged;
            tips.SetToolTip(_tileSourceCombo, "Pick any map to browse its tileset in the Tiles tab and paint with its tiles. Pick this map again to go back to its own tiles.");
            _importCustomTilesetButton = new Button { Text = "Import Custom Tileset (.png)...", AutoSize = true, Margin = new Padding(3, 4, 3, 2) };
            tips.SetToolTip(_importCustomTilesetButton, "Slice a custom PNG into 8x8 tiles (quantized to the BG palette) and add them to this map's VRAM.");
            _importCustomTilesetButton.Click += (_, _) => ImportCustomTilesetPng();
            _smartPngButton = new Button { Text = "Smart PNG to BG Layers...", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            tips.SetToolTip(_smartPngButton, "Import a PNG image, assign regions to BG0–BG3 with live preview, and apply them to the map.");
            _smartPngButton.Click += (_, _) => OpenSmartPngImporter();

            // ---- collision ----
            _paintCollisionButton = Check("Paint collision", "Click and hold on the map to paint collision. Red cells are where you ARE allowed to walk; anything not red is barred.");
            _collisionModeCombo = Combo(70, "Block = paint collision (red = ALLOWED space you can walk on). Clear = remove it (that cell becomes barred).", "Block", "Clear");
            _tileAlsoCollidesButton = Check("Tiles also block", "Painting a tile also paints collision under it (red = ALLOWED space); erasing removes it, making the cell barred");
            // These act on the tile selected in the palette, so they live right under it (see the assembly below).
            var blockUses = new Button { Text = "Paint collision where used", AutoSize = true };
            var clearUses = new Button { Text = "Clear collision where used", AutoSize = true };
            tips.SetToolTip(blockUses, "Paint collision on every cell of this map that uses the selected tile (red = ALLOWED space you can walk on)");
            tips.SetToolTip(clearUses, "Remove collision from every cell of this map that uses the selected tile (those cells become barred)");
            _selectedTileInfo = new Label { AutoSize = false, Dock = DockStyle.Top, Height = 34, Text = "No tile selected.", Padding = new Padding(2, 4, 2, 0) };
            blockUses.Click += (_, _) => SetCollisionForTileUses(block: true);
            clearUses.Click += (_, _) => SetCollisionForTileUses(block: false);

            // ---- view ----
            var layerBoxes = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Width = 220, Margin = new Padding(0) };
            for (int i = 0; i < 4; i++)
            {
                var box = Check($"BG{i}", $"Show or hide background layer {i}", isChecked: true);
                box.CheckedChanged += (_, _) => { if (!_suppressLayerEvents) RerenderMapView(); };
                _layerItems[i] = box;
                layerBoxes.Controls.Add(box);
            }
            _isolateLayerButton = Check("Dim other layers", "While painting tiles, dim non-selected BG layers so the edited layer stands out", isChecked: true);
            _showGridCheck = Check("Show grid", "Draw the 8x8 tile grid over the map (brighter lines mark 256-pixel chunk edges)");
            _snapGridCheck = Check("Snap to grid", "Tile brush: snap to a grid of brush-sized blocks so strokes line up. Dragging things on the map snaps to 8-pixel tiles.");
            _showGridCheck.CheckedChanged += (_, _) => mapPictureBox.Invalidate();
            _showBgTagsCheck = Check("Show BG tags", "Mark tiles with color-coded BG0–BG3 tags (0=Cyan, 1=Orange, 2=Green, 3=Blue) in the palette and on the map.");
            _showBgTagsCheck.CheckedChanged += (_, _) => { listView1.Invalidate(); mapPictureBox.Invalidate(); };

            // ---- undo ----
            _undoButton = new Button { Text = "Undo", AutoSize = true, Enabled = false };
            tips.SetToolTip(_undoButton, "Undo the last tile/collision stroke (Ctrl+Z)");
            _undoButton.Click += (_, _) => UndoLastStroke();
            _redoButton = new Button { Text = "Redo", AutoSize = true, Enabled = false };
            tips.SetToolTip(_redoButton, "Redo the stroke you just undid (Ctrl+Y or Ctrl+Shift+Z)");
            _redoButton.Click += (_, _) => RedoLastStroke();

            // ---- behaviour ----
            // Tile and collision painting are exclusive modes; collision painting also needs the overlay visible.
            _paintCollisionButton.CheckedChanged += (_, _) =>
            {
                if (_paintCollisionButton.Checked)
                {
                    _paintTilesButton.Checked = false;
                    toolStrip_ShowCollision.Checked = true;
                }
                UpdateStatusLabel();
            };
            _paintTilesButton.CheckedChanged += (_, _) =>
            {
                if (_paintTilesButton.Checked) { _paintCollisionButton.Checked = false; if (_moveBgBrushCheck != null) _moveBgBrushCheck.Checked = false; }
                // Paint mode owns the tile list selection: no highlight boxes while it's on.
                if (_paintTilesButton.Checked) _highlightedTileId = null;
                else RefreshTileHighlightFromList();
                if (_isolateLayerButton.Checked) RerenderMapView(); // isolating depends on paint mode
                UpdateStatusLabel();
                mapPictureBox.Invalidate();
            };
            _paintLayerCombo.SelectedIndexChanged += (_, _) =>
            {
                if (!_suppressLayerEvents && _isolateLayerButton.Checked && _paintTilesButton.Checked) RerenderMapView();
                if (!_suppressLayerEvents && _filterLayerTilesCheck.Checked) RefreshTilePaletteForLayer();
                if (!_suppressLayerEvents && !_syncingBgNumButtons && _moveBgBrushCheck != null && _moveBgBrushCheck.Checked)
                {
                    _syncingBgNumButtons = true;
                    try
                    {
                        int sel = Math.Clamp(_paintLayerCombo.SelectedIndex, 0, 3);
                        for (int k = 0; k < 4; k++) _bgNumButtons[k].Checked = (k == sel);
                    }
                    finally { _syncingBgNumButtons = false; }
                }
            };
            _filterLayerTilesCheck.CheckedChanged += (_, _) => RefreshTilePaletteForLayer();
            _isolateLayerButton.CheckedChanged += (_, _) => { if (_paintTilesButton.Checked) RerenderMapView(); };

            // ---- assemble the tab ----
            var mapProps = new Button { Text = "Map properties...", AutoSize = true };
            tips.SetToolTip(mapProps, "Change this map's width and height");
            mapProps.Click += (_, _) => ShowMapProperties();

            // Layout, top to bottom, so painting never needs a tab switch:
            //   brush controls  ->  the TILE PALETTE (fills the spare height)  ->  collision / view / history.
            // The palette is the old Tiles tab's list, moved here.
            var tilesGroup = Group("Tiles",
                Row(_paintTilesButton, _moveBgBrushCheck),
                Row(Caption("Set BG"), _bgNumButtons[0], _bgNumButtons[1], _bgNumButtons[2], _bgNumButtons[3]),
                Row(Caption("Layer"), _paintLayerCombo, Caption("Brush"), _brushSizeCombo),
                Row(_flipXButton, _flipYButton, _eraseButton),
                _filterLayerTilesCheck,
                Row(_copyTileStampButton, _pasteTileStampCheck, _saveStampButton),
                Row(Caption("Stamp"), _stampModeCombo),
                Row(Caption("Stamp BGs"), _stampBgChecks[0], _stampBgChecks[1], _stampBgChecks[2], _stampBgChecks[3]),
                Row(Caption("Saved"), _savedStampsCombo, _deleteStampButton),
                Row(Caption("Preview"), _savedStampPreviewBox),
                Caption("Tiles from map (Zone / Area)"),
                _tileSourceCombo,
                _importCustomTilesetButton,
                _smartPngButton);

            tilesTabPage.Controls.Remove(listView1);
            listView1.Dock = DockStyle.Fill;
            listView1.MultiSelect = true;
            listView1.ShowItemToolTips = true;
            listView1.BackColor = Color.FromArgb(36, 36, 40);
            listView1.OwnerDraw = true;
            listView1.HandleCreated += (_, _) => SetListViewIconSpacing(listView1, 38, 38);
            listView1.DrawItem += (_, e) =>
            {
                var g = e.Graphics;
                var iconRect = new Rectangle(e.Bounds.X + (e.Bounds.Width - 32) / 2, e.Bounds.Y + (e.Bounds.Height - 32) / 2, 32, 32);
                using (var bg = new SolidBrush(Color.FromArgb(48, 48, 54)))
                    g.FillRectangle(bg, iconRect);
                if (e.Item.ImageIndex >= 0 && e.Item.ImageIndex < _tileThumbnails.Images.Count)
                    g.DrawImage(_tileThumbnails.Images[e.Item.ImageIndex], iconRect);
                if (_showBgTagsCheck != null && _showBgTagsCheck.Checked && _tileSourceMap < 0 && e.Item.Tag is int tid
                    && _tileLayerMasks.TryGetValue(tid, out int mask) && mask != 0)
                {
                    Color[] bgColors = [Color.Cyan, Color.Orange, Color.LimeGreen, Color.DodgerBlue];
                    using var tagFont = new Font(FontFamily.GenericSansSerif, 6.5f, FontStyle.Bold);
                    int bx = iconRect.X;
                    for (int l = 0; l < 4; l++)
                    {
                        if ((mask & (1 << l)) == 0) continue;
                        var badge = new Rectangle(bx, iconRect.Bottom - 10, 8, 10);
                        using var bBrush = new SolidBrush(Color.FromArgb(215, 16, 16, 20));
                        using var tBrush = new SolidBrush(bgColors[l]);
                        g.FillRectangle(bBrush, badge);
                        g.DrawString(l.ToString(), tagFont, tBrush, bx - 1, iconRect.Bottom - 10);
                        bx += 8;
                    }
                }
                bool selected = e.Item.Selected;
                using var pen = new Pen(selected ? Color.DeepSkyBlue : Color.FromArgb(72, 72, 80), selected ? 2f : 1f);
                g.DrawRectangle(pen, iconRect.X - 1, iconRect.Y - 1, iconRect.Width + 1, iconRect.Height + 1);
            };
            var uses = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
            uses.Controls.AddRange(new Control[] { blockUses, clearUses });
            var palette = new GroupBox { Text = "Tile palette -- click a tile to use it as the brush", Dock = DockStyle.Fill, Padding = new Padding(6, 4, 6, 6), MinimumSize = new Size(0, 260), Height = 280 };
            palette.Controls.Add(listView1);      // Fill first, then the edge-docked pieces
            palette.Controls.Add(uses);
            palette.Controls.Add(_selectedTileInfo);

            var lower = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            lower.Controls.Add(Group("Collision (red = allowed to walk)",
                _paintCollisionButton,
                Row(Caption("Mode"), _collisionModeCombo),
                _tileAlsoCollidesButton));
            lower.Controls.Add(Group("View",
                layerBoxes,
                Row(_isolateLayerButton),
                Row(_showGridCheck, _snapGridCheck, _showBgTagsCheck)));
            lower.Controls.Add(Group("History / Map", Row(_undoButton, _redoButton, mapProps)));

            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 3, Padding = new Padding(4) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 320));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(tilesGroup, 0, 0);
            layout.Controls.Add(palette, 0, 1);
            layout.Controls.Add(lower, 0, 2);

            var tab = new TabPage("Editor") { Padding = new Padding(0), AutoScroll = true };
            tab.Controls.Add(layout);
            sidebarTabControl.TabPages.Add(tab);
            sidebarTabControl.TabPages.Remove(tilesTabPage); // its list now lives in the Editor tab
            sidebarTabControl.SelectedTab = tab;
            sidebarTabControl.Width = 400;                    // room for the palette + controls side by side
        }

        private Label _selectedTileInfo = null!;

        // What the palette's selected tile is, and how much of this map uses it -- shown right above the
        // "collision where used" buttons that act on it.
        private void UpdateSelectedTileInfo()
        {
            if (_selectedTileInfo == null) return;
            if (_brushMultiCells.Count > 1)
            {
                int w = _brushMultiCells.Max(c => c.Dx) + 1;
                int h = _brushMultiCells.Max(c => c.Dy) + 1;
                _selectedTileInfo.Text = $"{_brushMultiCells.Count} tiles selected ({w}x{h} multi-tile brush). Click/drag on the map to paint them.";
                return;
            }
            if (_brushTileId < 0) { _selectedTileInfo.Text = "No tile selected. Click or drag-select tiles below."; return; }
            if (_sourceAtlasIndices != null)
            {
                _selectedTileInfo.Text = $"Tile {_brushTileId} from another map. The collision buttons work on this map's own tiles.";
                return;
            }
            int uses = _tileUsageIndex.TryGetValue(_brushTileId, out var list) ? list.Count : 0;
            _selectedTileInfo.Text = $"Selected tile {_brushTileId}: used {uses} time(s) on this map. The buttons below apply to every one of them.";
        }

        // Map properties: the map's pixel size (see MapResizer for how the stored fields map to it).
        // Growing it can also add empty chunks to the layers so the new area can be painted; both
        // changes go straight into the loaded ROM.
        private void ShowMapProperties()
        {
            if (_rom == null || _currentEntry == null || _currentMapBitmap == null)
            {
                MessageBox.Show("Open a map first.", "Map properties", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var (width, height) = MapResizer.ReadSize(_rom, _currentMapOffset);
            var (layerW, layerH) = MapResizer.LayerCoverage(_rom, _currentMapOffset);

            using var form = new Form
            {
                Text = $"Map properties -- Zone {_currentEntry.Zone} Area {_currentEntry.Area}",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ClientSize = new Size(400, 230),
                ShowIcon = false
            };

            var widthBox = new NumericUpDown { Minimum = MapResizer.ScreenWidth, Maximum = MapResizer.MaxSize, Value = Math.Clamp(width, MapResizer.ScreenWidth, MapResizer.MaxSize), Width = 90, Location = new Point(110, 18) };
            var heightBox = new NumericUpDown { Minimum = MapResizer.ScreenHeight, Maximum = MapResizer.MaxSize, Value = Math.Clamp(height, MapResizer.ScreenHeight, MapResizer.MaxSize), Width = 90, Location = new Point(110, 50) };
            var grow = new CheckBox { Text = "Also add empty layer chunks so the new area can be painted", Checked = true, AutoSize = false, Size = new Size(370, 36), Location = new Point(16, 120) };
            var info = new Label
            {
                AutoSize = false,
                Size = new Size(370, 40),
                Location = new Point(16, 78),
                Text = $"Currently {width} x {height} pixels. The background layers cover {layerW} x {layerH}. Anything past the layers is empty until you grow them and paint it."
            };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(220, 185), Width = 80 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(310, 185), Width = 80 };
            form.Controls.AddRange(new Control[]
            {
                new Label { Text = "Width (pixels)", AutoSize = true, Location = new Point(16, 21) }, widthBox,
                new Label { Text = "Height (pixels)", AutoSize = true, Location = new Point(16, 53) }, heightBox,
                info, grow, ok, cancel
            });
            form.AcceptButton = ok;
            form.CancelButton = cancel;

            if (form.ShowDialog(this) != DialogResult.OK) return;

            int newWidth = (int)widthBox.Value, newHeight = (int)heightBox.Value;
            if (newWidth == width && newHeight == height && !grow.Checked) return;

            string? error = MapResizer.Resize(_rom, _currentMapOffset, newWidth, newHeight, grow.Checked, out int layersGrown);
            if (error != null)
            {
                MessageBox.Show(error, "Map properties", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _tileEditors.Clear(); // a grown layer is a new struct -- drop the cached editors for the old one
            _dirty = true;
            RerenderMapView();
            RefreshPaintLayerChoices();
            statusLabel.Text = $"Map is now {newWidth} x {newHeight}" + (layersGrown > 0 ? $"; {layersGrown} layer(s) extended." : ".");
        }

        private static int FloorDiv(int a, int b) => (int)Math.Floor(a / (double)b);

        // The layer scroll offsets the grid should line up with: the layer being painted while
        // painting tiles, else 0 (collision and entities use plain world pixels).
        private (int X, int Y) GridOffsets()
        {
            if (_paintTilesButton.Checked && GetTileEditor() is { } editor) return (editor.OffX, editor.OffY);
            return (0, 0);
        }

        // Top-left world pixel of a brush of `size` cells around p. Normally it's centred on the
        // cursor's cell; with "Snap to grid" it snaps to a grid of brush-sized blocks instead, so
        // 2x2/3x3/4x4 strokes tile together without overlapping or leaving gaps.
        private Point BrushOrigin(Point p, int size, int offX, int offY)
        {
            int cx = FloorDiv(p.X + offX, TileSize), cy = FloorDiv(p.Y + offY, TileSize);
            if (_snapGridCheck.Checked)
            {
                cx = FloorDiv(cx, size) * size;
                cy = FloorDiv(cy, size) * size;
            }
            else
            {
                int first = -((size - 1) / 2); // 2x2 extends right/down of the cursor cell, 3x3 is centred
                cx += first;
                cy += first;
            }
            return new Point((cx * TileSize) - offX, (cy * TileSize) - offY);
        }

        // 8x8 tile grid over the repainted area; brighter lines every 256 px, where the map's chunks meet.

        private void DrawBgTagsOverlay(Graphics g, Rectangle clip)
        {
            if (_currentMapBitmap == null) return;
            var editors = new TileLayerEditor?[4];
            for (int l = 0; l < 4; l++) editors[l] = GetTileEditor(l);

            Color[] bgColors = [Color.Cyan, Color.Orange, Color.LimeGreen, Color.DodgerBlue];
            int startX = Math.Max(0, FloorDiv(clip.Left, TileSize) * TileSize);
            int startY = Math.Max(0, FloorDiv(clip.Top, TileSize) * TileSize);
            int endX = Math.Min(_currentMapBitmap.Width, clip.Right);
            int endY = Math.Min(_currentMapBitmap.Height, clip.Bottom);

            using var font = new Font(FontFamily.GenericSansSerif, 5.5f, FontStyle.Bold);
            using var bgBrush = new SolidBrush(Color.FromArgb(145, 0, 0, 0));
            for (int y = startY; y < endY; y += TileSize)
            {
                for (int x = startX; x < endX; x += TileSize)
                {
                    int topLayer = -1;
                    for (int l = 0; l < 4; l++)
                    {
                        if (!_layerItems[l].Checked || editors[l] == null) continue;
                        ushort? t = editors[l]!.GetTile(x, y);
                        if (t.HasValue && (t.Value & 0x3FF) != 0) { topLayer = l; break; }
                    }
                    if (topLayer < 0) continue;
                    using var brush = new SolidBrush(Color.FromArgb(55, bgColors[topLayer]));
                    g.FillRectangle(brush, x, y, TileSize, TileSize);
                    g.FillRectangle(bgBrush, x, y, 7, 7);
                    using var txtBrush = new SolidBrush(bgColors[topLayer]);
                    g.DrawString(topLayer.ToString(), font, txtBrush, x - 1, y - 1);
                }
            }
        }

        private void DrawGrid(Graphics g, Rectangle clip)
        {
            if (_currentMapBitmap == null) return;
            clip = Rectangle.Intersect(clip, new Rectangle(0, 0, _currentMapBitmap.Width, _currentMapBitmap.Height));
            if (clip.Width <= 0 || clip.Height <= 0) return;

            var (offX, offY) = GridOffsets();
            const int chunk = 256;
            using var thin = new Pen(Color.FromArgb(70, 255, 255, 255));
            using var thick = new Pen(Color.FromArgb(170, 255, 220, 0));

            int startX = clip.Left - ((((clip.Left + offX) % TileSize) + TileSize) % TileSize);
            for (int x = startX; x <= clip.Right; x += TileSize)
                g.DrawLine(((x + offX) % chunk) == 0 ? thick : thin, x, clip.Top, x, clip.Bottom);

            int startY = clip.Top - ((((clip.Top + offY) % TileSize) + TileSize) % TileSize);
            for (int y = startY; y <= clip.Bottom; y += TileSize)
                g.DrawLine(((y + offY) % chunk) == 0 ? thick : thin, clip.Left, y, clip.Right, y);
        }

        private void RefreshTileHighlightFromList()
        {
            _highlightedTileId = listView1.SelectedItems.Count > 0 && listView1.SelectedItems[0].Tag is int tileId ? tileId : null;
        }

        // The editor for a layer (default: the one picked in the toolbar). Reused while it's still for
        // the same ROM object and map; a different ROM/map starts fresh.
        private TileLayerEditor? GetTileEditor(int? layerOverride = null)
        {
            if (_rom == null || _currentEntry == null) return null;
            int layer = layerOverride ?? _paintLayerCombo.SelectedIndex;
            if (layer < 0) return null;

            if (_tileEditorMapOffset != _currentMapOffset) { _tileEditors.Clear(); _tileEditorMapOffset = _currentMapOffset; }
            if (_tileEditors.TryGetValue(layer, out var existing))
            {
                if (ReferenceEquals(existing.Rom, _rom)) return existing;
                _tileEditors.Clear(); // the ROM object was replaced (e.g. a reload) -- drop stale chunk caches
            }

            _rom.PushPosition(_currentMapOffset + 0x14 + (layer * 4));
            int layerAddress = _rom.ReadPointer();
            _rom.PopPosition();

            var opened = TileLayerEditor.Open(_rom, layerAddress, _game?.Config);
            if (opened != null) _tileEditors[layer] = opened;
            return opened;
        }

        // Paints the brush around a map point: N x N cells centred on it, into the chosen layer,
        // and draws them straight onto the displayed bitmap so the stroke shows up live (the full
        // layered/blended re-render happens once when the mouse is released).


        private void MoveSingleCellToLayer(Point p, int targetLayer)
        {
            if (_paintLayerCombo != null) _paintLayerCombo.SelectedIndex = targetLayer;
            _currentStroke = new();
            MoveTilesToLayerAt(p);
            PushCurrentStroke();
            RerenderMapView();
            if (_tileSourceMap < 0 && _showBgTagsCheck != null && _showBgTagsCheck.Checked) RefreshTileLayerMasks();
            UpdateStatusLabel();
            mapPictureBox.Invalidate();
        }

        private void MoveTilesToLayerAt(Point p)
        {
            if (_rom == null || _game == null || _currentMapBitmap == null || _currentMapOffset <= 0) return;
            int targetLayer = Math.Clamp(_paintLayerCombo.SelectedIndex, 0, 3);

            int needCols = Math.Max(1, (_currentMapBitmap.Width + 255) / 256);
            int needRows = Math.Max(1, (_currentMapBitmap.Height + 255) / 256);
            var existingDst = GetTileEditor(targetLayer);
            if (existingDst == null || existingDst.NumCols < needCols || existingDst.NumRows < needRows)
            {
                TilesetTable.EnsureLayerGrid(_rom, _game.Config, _currentMapOffset, targetLayer, needCols, needRows);
                _tileEditors.Remove(targetLayer);
                existingDst = GetTileEditor(targetLayer);
            }
            if (existingDst == null) return;

            var editors = new TileLayerEditor?[4];
            for (int l = 0; l < 4; l++) editors[l] = GetTileEditor(l);

            int size = _brushSizeCombo.SelectedIndex + 1;
            var origin = BrushOrigin(p, size, existingDst.OffX, existingDst.OffY);
            var dirty = Rectangle.Empty;

            for (int dy = 0; dy < size; dy++)
            {
                for (int dx = 0; dx < size; dx++)
                {
                    int wx = origin.X + (dx * TileSize), wy = origin.Y + (dy * TileSize);
                    int srcLayer = -1;
                    ushort srcVal = 0;
                    for (int l = 0; l < 4; l++)
                    {
                        if (!_layerItems[l].Checked || editors[l] == null) continue;
                        ushort? v = editors[l]!.GetTile(wx, wy);
                        if (v.HasValue && (v.Value & 0x3FF) != 0)
                        {
                            srcLayer = l;
                            srcVal = v.Value;
                            break;
                        }
                    }
                    if (srcLayer < 0 || srcLayer == targetLayer) continue;

                    ushort? dstBefore = existingDst.GetTile(wx, wy);
                    if (!dstBefore.HasValue) continue;
                    if (!existingDst.SetTile(wx, wy, srcVal)) continue;
                    if (!editors[srcLayer]!.SetTile(wx, wy, 0)) continue;

                    _currentStroke.Add(new PaintEdit(false, targetLayer, wx, wy, dstBefore.Value, srcVal));
                    _currentStroke.Add(new PaintEdit(false, srcLayer, wx, wy, srcVal, 0));

                    var cell = existingDst.CellOrigin(wx, wy);
                    dirty = dirty.IsEmpty ? new Rectangle(cell, new Size(TileSize, TileSize)) : Rectangle.Union(dirty, new Rectangle(cell, new Size(TileSize, TileSize)));
                }
            }

            if (!dirty.IsEmpty)
            {
                _dirty = true;
                mapPictureBox.Invalidate(dirty);
                UpdateStatusLabelFast();
            }
        }

        private void PaintTilesAt(Point p)
        {
            if (_rom == null || _currentMapBitmap == null) return;

            var editor = GetTileEditor();
            if (editor == null)
            {
                statusLabel.Text = $"{_paintLayerCombo.SelectedItem} isn't an editable layer on this map (empty, or a format that isn't supported yet).";
                return;
            }

            bool erase = _eraseButton.Checked;
            bool flipX = !erase && _flipXButton.Checked, flipY = !erase && _flipYButton.Checked;

            using var g = Graphics.FromImage(_currentMapBitmap);
            var dirty = Rectangle.Empty;

            if (!erase && _brushMultiCells.Count > 1)
            {
                int baseWx = FloorDiv(p.X + editor.OffX, TileSize) * TileSize - editor.OffX;
                int baseWy = FloorDiv(p.Y + editor.OffY, TileSize) * TileSize - editor.OffY;
                foreach (var mc in _brushMultiCells)
                {
                    int resolved = ResolveBrushSlot(mc.TileId);
                    if (resolved < 0) continue;
                    ushort mEntry = (ushort)((resolved & 0x3FF) | (flipX ? 1 << 10 : 0) | (flipY ? 1 << 11 : 0));
                    int wx = baseWx + mc.Dx * TileSize, wy = baseWy + mc.Dy * TileSize;
                    ushort? before = editor.GetTile(wx, wy);
                    if (!editor.SetTile(wx, wy, mEntry)) continue;
                    if (before.HasValue && before.Value != mEntry)
                        _currentStroke.Add(new PaintEdit(false, _paintLayerCombo.SelectedIndex, wx, wy, before.Value, mEntry));
                    var cell = editor.CellOrigin(wx, wy);
                    if (_tileAlsoCollidesButton.Checked) SetCollisionAtWorld(cell.X, cell.Y, allowed: true);
                    MapRenderer.DrawTileInto(g, _currentTilesets, resolved, flipX, flipY, cell.X, cell.Y);
                    dirty = dirty.IsEmpty ? new Rectangle(cell, new Size(TileSize, TileSize)) : Rectangle.Union(dirty, new Rectangle(cell, new Size(TileSize, TileSize)));
                }
            }
            else
            {
                int tileId = erase ? 0 : ResolveBrushSlot();
                if (tileId < 0)
                {
                    if (!erase && _brushTileId < 0) statusLabel.Text = "Pick a tile in the Tiles tab first -- it becomes the brush.";
                    return;
                }

                ushort entry = (ushort)((tileId & 0x3FF) | (flipX ? 1 << 10 : 0) | (flipY ? 1 << 11 : 0));
                int size = _brushSizeCombo.SelectedIndex + 1;
                var origin = BrushOrigin(p, size, editor.OffX, editor.OffY);

                for (int dy = 0; dy < size; dy++)
                {
                    for (int dx = 0; dx < size; dx++)
                    {
                        int wx = origin.X + (dx * TileSize), wy = origin.Y + (dy * TileSize);
                        ushort? before = editor.GetTile(wx, wy);
                        if (!editor.SetTile(wx, wy, entry)) continue;
                        if (before.HasValue && before.Value != entry)
                            _currentStroke.Add(new PaintEdit(false, _paintLayerCombo.SelectedIndex, wx, wy, before.Value, entry));

                        var cell = editor.CellOrigin(wx, wy);
                        if (_tileAlsoCollidesButton.Checked) SetCollisionAtWorld(cell.X, cell.Y, allowed: !erase);
                        if (!erase)
                            MapRenderer.DrawTileInto(g, _currentTilesets, tileId, flipX, flipY, cell.X, cell.Y);
                        dirty = dirty.IsEmpty ? new Rectangle(cell, new Size(TileSize, TileSize)) : Rectangle.Union(dirty, new Rectangle(cell, new Size(TileSize, TileSize)));
                    }
                }
            }

            if (!dirty.IsEmpty)
            {
                _dirty = true;
                mapPictureBox.Invalidate(dirty);
            }
        }

        // End of a stroke: rebuild the map picture properly (layer priority, blending, the tile
        // list and usage index) from the ROM, without touching the entity list -- a plain
        // map reload would drop anything placed this session that hasn't been saved yet.
        private void FinishTileStroke()
        {
            _painting = false;
            PushCurrentStroke(); // this stroke becomes one undo step
            if (_rom == null || _game == null || _currentEntry == null) return;

            // A collision stroke already updated the displayed grid cell by cell -- nothing to re-render.
            if (_paintCollisionButton.Checked)
            {
                mapPictureBox.Invalidate();
                UpdateStatusLabel();
                return;
            }

            RerenderMapView();
            if (_tileSourceMap < 0 && _showBgTagsCheck != null && _showBgTagsCheck.Checked) RefreshTileLayerMasks();
            UpdateStatusLabel();
        }

        // Which background layers to draw. Normally the "Layers" menu's checkboxes; while painting
        // tiles with "Show only edited layer" on, JUST the layer being painted -- so what you see is
        // exactly what you're editing, with nothing above it hiding your strokes.
        private MapRenderOptions BuildRenderOptions()
        {
            bool dimOthers = _isolateLayerButton is { Checked: true } && _paintTilesButton is { Checked: true };
            int edited = _paintLayerCombo?.SelectedIndex ?? -1;
            bool Show(int i) => _layerItems[i]?.Checked ?? true;
            return new MapRenderOptions
            {
                ShowBG0 = Show(0),
                ShowBG1 = Show(1),
                ShowBG2 = Show(2),
                ShowBG3 = Show(3),
                DimExceptLayer = dimOthers && edited is >= 0 and <= 3 ? edited : null,
            };
        }

        // Re-renders the map picture from the ROM (layer priority, blending, layer visibility) plus
        // the tile usage index, WITHOUT touching the entity list -- a full map reload would drop
        // anything placed this session that hasn't been saved yet.
        private void RerenderMapView()
        {
            if (_rom == null || _game == null || _currentEntry == null || _currentMapBitmap == null) return;

            MapRenderer.ResetCache(_game.Config);
            var (bitmap, tilesets, _, hasUnsupportedLayer, collisionGrid) =
                MapRenderer.RenderMap(_rom, _game.Config, _currentMapOffset, BuildRenderOptions());

            _currentMapBitmap?.Dispose();
            _currentMapBitmap = bitmap;
            SizeMapPicture(); // a resized map changes the picture's size
            _currentTilesets = tilesets;
            _hasUnsupportedLayer = hasUnsupportedLayer;
            _collisionGrid = collisionGrid;
            _tileUsageIndex = MapRenderer.BuildTileUsageIndex(_rom, _currentMapOffset, _game?.Config);
            mapPictureBox.Invalidate();
            UpdateSelectedTileInfo(); // the use count for the selected tile may have changed
        }

        // Fills the layer picker for the map just opened: which of BG0-3 can actually be painted
        // (empty layers and the unsupported 0x4FCD format can't), and defaults to the first that can.
        // Painting into a layer that isn't editable used to fail silently -- now it's labelled.
        private void RefreshPaintLayerChoices()
        {
            if (_paintLayerCombo == null || _rom == null || _currentEntry == null) return;

            var labels = new string[4];
            int firstEditable = -1;
            var editable = new bool[4];
            for (int i = 0; i < 4; i++)
            {
                _rom.PushPosition(_currentMapOffset + 0x14 + (i * 4));
                int address = _rom.ReadPointer();
                _rom.PopPosition();

                editable[i] = TileLayerEditor.Open(_rom, address, _game?.Config) != null;
                labels[i] = editable[i] ? $"BG{i}" : (address == 0 ? $"BG{i} (empty)" : $"BG{i} (unsupported)");
                if (editable[i] && firstEditable < 0) firstEditable = i;
            }

            int keep = _paintLayerCombo.SelectedIndex;
            _suppressLayerEvents = true;
            _paintLayerCombo.Items.Clear();
            _paintLayerCombo.Items.AddRange(labels);
            _paintLayerCombo.SelectedIndex = keep >= 0 && editable[keep] ? keep : Math.Max(0, firstEditable);
            _suppressLayerEvents = false;
        }

        // Up/Down in the map tree step from map to map, straight across the Zone/Area header
        // rows. Those headers aren't maps and can't be selected (see mapTreeView_BeforeSelect),
        // so the tree's own arrow-key handling used to just stop at the first one instead of
        // continuing into the next zone.
        private void MapTreeView_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down) return;

            var maps = new List<TreeNode>();
            CollectMapNodes(mapTreeView.Nodes, maps);
            if (maps.Count == 0) return;

            int current = mapTreeView.SelectedNode == null ? -1 : maps.IndexOf(mapTreeView.SelectedNode);
            int next = current < 0 ? 0 : Math.Clamp(current + (e.KeyCode == Keys.Down ? 1 : -1), 0, maps.Count - 1);

            mapTreeView.SelectedNode = maps[next];
            maps[next].EnsureVisible(); // also expands the zone/area it sits in
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        private static void CollectMapNodes(TreeNodeCollection nodes, List<TreeNode> into)
        {
            foreach (TreeNode node in nodes)
            {
                if (node.Tag is MapEntry) into.Add(node);
                CollectMapNodes(node.Nodes, into);
            }
        }

        // "Required level" editor shown in the Properties tab for a selected Level Gate. Built
        // in code (not the Designer) and only visible for that entity kind. The requirement is
        // one byte at +6 of the gate's 8-byte record (x s16, y s16, graphicId, style, level,
        // character -- see EntityReader.ReadLevelGates). That byte is only the text; the real
        // check is in the barrier's script, which LevelGateNud_ValueChanged keeps in step.
        private Panel _levelGatePanel = null!;
        private NumericUpDown _levelGateNud = null!;
        private bool _suppressLevelGateEvents;

        // "Decor" tab: place decorations and level gates. A decoration's look is a frame of the LAYOUT's own sprite
        // sheet (graphicObjects +0x10..+0x17 are OAM shape/size, tile index, depth), so the palette offers the kinds
        // already on the open layout and a placed one copies such a record (see LevelGates.PersistNewDecorations).
        private ListView _decorListView = null!;
        private ImageList _decorThumbnails = null!;
        private ComboBox _gateCharacterCombo = null!;
        private Label _gateSelectedDecorLabel = null!;
        private DecorKind? _selectedDecorKind;
        private NumericUpDown _gateLevelNud = null!;
        private Button _placeGateButton = null!;
        private CheckBox _decorAddItemCheck = null!;
        private Button _setCheckFlagButton = null!;
        private Button? _previewScriptButton;
        private Label _gateNoteLabel = null!;
        private DecorKind? _placingDecoration;   // the look the next map click places
        private bool _placingGate;

        // A decoration look: a graphicObjects record to copy, and its layout when it's on another map (0 = the open one).
        private sealed record DecorKind(int Template, int Layout, string Label)
        {
            public override string ToString() => Label;
        }

        // Every distinct decoration look in the ROM (built once per ROM, on first use): record -> sprite.
        private List<DecorKind>? _allDecorKinds;
        private readonly Dictionary<int, Bitmap> _allDecorSprites = new();
        private ROM? _allDecorRom;

        private Bitmap? DecorSprite(int record) =>
            _decorationSprites.TryGetValue(record, out var s) ? s : _allDecorSprites.TryGetValue(record, out var a) ? a : null;

        private List<DecorKind> AllDecorKinds()
        {
            if (_allDecorKinds != null && ReferenceEquals(_allDecorRom, _rom)) return _allDecorKinds;
            foreach (var s in _allDecorSprites.Values) s.Dispose();
            _allDecorSprites.Clear();
            _allDecorKinds = new();
            _allDecorRom = _rom;
            if (_rom == null || _game == null) return _allDecorKinds;

            Cursor = Cursors.WaitCursor;
            var seen = new HashSet<string>();
            var doneLayouts = new HashSet<int>();
            foreach (var entry in _game.MapEntries)
            {
                foreach (int layout in MapLayouts(entry))
                {
                    if (!doneLayouts.Add(layout)) continue;
                    Dictionary<int, Bitmap> sprites;
                    try { sprites = MapRenderer.RenderGraphicObjectSprites(_rom, _game.Config, layout); }
                    catch { continue; }
                    foreach (var (record, sprite) in sprites.OrderBy(kv => kv.Key))
                    {
                        string key = SpriteKey(sprite);
                        if (!seen.Add(key)) { sprite.Dispose(); continue; }
                        _allDecorSprites[record] = sprite;
                        int index = (record - (BitConverter.ToInt32(_rom.ReadBytesAt(layout + 0x28, 4)) & 0x01FFFFFF)) / 24; // graphicObjects records are 24 bytes
                        _allDecorKinds.Add(new DecorKind(record, layout, $"{MapLabelFor(entry)} #{index} {sprite.Width}x{sprite.Height}"));
                    }
                }
            }
            Cursor = Cursors.Default;
            return _allDecorKinds;
        }

        // Same pixels = same look, whichever map it came from.
        private static string SpriteKey(Bitmap b)
        {
            var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var bytes = new byte[data.Stride * b.Height];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                return $"{b.Width}x{b.Height}:{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes))}";
            }
            finally { b.UnlockBits(data); }
        }

        private void BuildBreakableBoulderItemButton()
        {
            var btn = new Button
            {
                Text = "Place Breakable Boulder",
                Dock = DockStyle.Bottom,
                Height = 28,
            };
            btn.Click += (_, _) => StartPlacingBreakableBoulder();
            itemsTabPage.Controls.Add(btn);
        }

        private void StartPlacingBreakableBoulder()
        {
            if (_rom == null || _currentEntry == null) return;
            var boulder = _selectedDecorKind
                ?? _decorListView?.Items.Cast<ListViewItem>()
                    .Select(it => it.Tag as DecorKind)
                    .FirstOrDefault(k => k != null && k.Label.Contains("gate rock"))
                ?? _decorListView?.Items.Cast<ListViewItem>()
                    .Select(it => it.Tag as DecorKind)
                    .FirstOrDefault(k => k != null);
            if (boulder == null)
            {
                MessageBox.Show("No boulder decoration was found on this map or in the ROM.", "Breakable Boulder", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            CancelAllPlacement();
            _decorAddItemCheck.Checked = true;
            _placingDecoration = boulder;
            statusLabel.Text = $"Placing Breakable Boulder ({boulder.Label}) -- click the map to place it (Esc to cancel). Save ROM to write its drop script.";
        }

        private void BuildDecorTab()
        {
            _decorThumbnails = new ImageList { ImageSize = new Size(48, 48), ColorDepth = ColorDepth.Depth32Bit };
            _decorListView = new ListView { Dock = DockStyle.Fill, View = View.LargeIcon, LargeImageList = _decorThumbnails, MultiSelect = false };
            _decorListView.MouseDown += (_, e) =>
            {
                if (_decorListView.GetItemAt(e.X, e.Y)?.Tag is not DecorKind kind) return;
                _selectedDecorKind = kind;
                if (_gateSelectedDecorLabel != null)
                    _gateSelectedDecorLabel.Text = $"Decoration: {kind.Label}";
                CancelAllPlacement();
                _placingDecoration = kind;
                statusLabel.Text = kind.Layout == 0
                    ? "Placing a decoration -- click the map to put it there (Esc to cancel), or click 'Place Gate' below to turn it into a Level Gate."
                    : "Placing a decoration from another map -- click the map (Esc to cancel), or click 'Place Gate' below to turn it into a Level Gate.";
            };
            _decorListView.SelectedIndexChanged += (_, _) =>
            {
                if (_decorListView.SelectedItems.Count > 0 && _decorListView.SelectedItems[0].Tag is DecorKind kind)
                {
                    _selectedDecorKind = kind;
                    if (_gateSelectedDecorLabel != null)
                        _gateSelectedDecorLabel.Text = $"Decoration: {kind.Label}";
                }
            };
            _decorAddItemCheck = new CheckBox { Text = "Also add Kind: Item (breakable boulder)", Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(2, 6, 2, 2) };
            var decorGroup = new GroupBox { Text = "Decorations from every map (this map's first) -- click one, then click the map", Dock = DockStyle.Fill, Padding = new Padding(6, 4, 6, 6) };
            decorGroup.Controls.Add(_decorListView);
            decorGroup.Controls.Add(_decorAddItemCheck);

            _gateCharacterCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
            _gateCharacterCombo.Items.AddRange(LevelGates.CharacterNames);
            _gateCharacterCombo.SelectedIndex = 4;
            _gateLevelNud = new NumericUpDown { Minimum = 1, Maximum = 99, Value = 10, Width = 55 };
            _gateSelectedDecorLabel = new Label
            {
                Text = "Decoration: (select a decoration above)",
                AutoSize = true,
                MaximumSize = new Size(320, 0),
                ForeColor = SystemColors.ControlText,
                Margin = new Padding(0, 2, 0, 4),
            };
            _placeGateButton = new Button { Text = "Place Gate", AutoSize = true };
            _placeGateButton.Click += (_, _) =>
            {
                if (_selectedDecorKind == null)
                {
                    MessageBox.Show("Select a decoration from the Decorations list above first.", "Level Gate", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                CancelAllPlacement();
                _placingGate = true;
                statusLabel.Text = $"Placing Level Gate ({_gateCharacterCombo.SelectedItem} – Required Level {_gateLevelNud.Value} – {_selectedDecorKind.Label}) -- click the map (Esc to cancel). Built when you Save ROM.";
            };
            _gateNoteLabel = new Label { AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = SystemColors.GrayText };

            var gateFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            Control Line(params Control[] cs) { var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) }; p.Controls.AddRange(cs); return p; }
            Label Cap(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(0, 6, 2, 0) };
            gateFlow.Controls.Add(_gateSelectedDecorLabel);
            gateFlow.Controls.Add(Line(_gateCharacterCombo, Cap("– Required Level"), _gateLevelNud, _placeGateButton));
            gateFlow.Controls.Add(_gateNoteLabel);
            var gateGroup = new GroupBox { Text = "Level gate", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(6, 4, 6, 6) };
            gateGroup.Controls.Add(gateFlow);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(4) };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(decorGroup, 0, 0);
            layout.Controls.Add(gateGroup, 0, 1);

            var tab = new TabPage("Decor") { Padding = new Padding(0) };
            tab.Controls.Add(layout);
            sidebarTabControl.TabPages.Add(tab);
        }

        // One entry per distinct look (sprite frame + shape + depth + size) among the open layout's decorations.
        private void PopulateDecorTab()
        {
            _decorListView.Items.Clear();
            _decorThumbnails.Images.Clear();
            _selectedDecorKind = null;
            if (_gateSelectedDecorLabel != null)
                _gateSelectedDecorLabel.Text = "Decoration: (select a decoration above)";
            if (_rom == null || _currentEntry == null)
            {
                _placeGateButton.Enabled = false;
                _gateNoteLabel.Text = "";
                return;
            }

            var gateRocks = new HashSet<int>(); // decorations shipped gates use as their rock
            foreach (var gate in _currentEntities.Where(e => e.Kind == EntityKind.LevelGate && e.SourceAddress != 0))
                if (LevelGates.Read(_rom, _currentEntry, gate.SourceAddress) is { } b)
                    gateRocks.Add(b.GraphicId);

            // This layout's own looks first (no copying needed), one per distinct sprite.
            var seen = new HashSet<string>();
            var kinds = new List<DecorKind>();
            foreach (var d in _currentEntities.Where(e => e.Kind == EntityKind.Decoration && e.SourceAddress != 0))
            {
                if (!_decorationSprites.TryGetValue(d.SourceAddress, out var sprite) || !seen.Add(SpriteKey(sprite))) continue;
                bool rock = gateRocks.Contains(d.TypeId);
                kinds.Add(new DecorKind(d.SourceAddress, 0, $"This map #{d.TypeId} {d.Width}x{d.Height}{(rock ? " (a gate rock)" : "")}"));
            }

            // Then every other map's: placing one copies its tiles into this layout's sheet on save.
            foreach (var k in AllDecorKinds())
                    if (k.Layout != _currentMapOffset && DecorSprite(k.Template) is { } sprite && seen.Add(SpriteKey(sprite)))
                        kinds.Add(k);

            foreach (var kind in kinds)
            {
                var thumb = new Bitmap(48, 48);
                using (var g = Graphics.FromImage(thumb))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    if (DecorSprite(kind.Template) is { } sprite)
                    {
                        float scale = Math.Min(1f, Math.Min(48f / sprite.Width, 48f / sprite.Height));
                        int w = (int)(sprite.Width * scale), h = (int)(sprite.Height * scale);
                        g.DrawImage(sprite, (48 - w) / 2, (48 - h) / 2, w, h);
                    }
                }
                _decorThumbnails.Images.Add(thumb);
                _decorListView.Items.Add(new ListViewItem(kind.Label, _decorThumbnails.Images.Count - 1) { Tag = kind });
            }

            // Level Gate uses the decoration selected directly from _decorListView.
            static bool HasVisiblePixels(Bitmap? bmp)
            {
                if (bmp == null) return false;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                        if (bmp.GetPixel(x, y).A > 0) return true;
                return false;
            }
            var preferred = kinds.FirstOrDefault(k => k.Label.EndsWith("(a gate rock)"))
                ?? kinds.FirstOrDefault(k => k.Layout != 0 && HasVisiblePixels(DecorSprite(k.Template)) && k.Label.Contains("32x32"))
                ?? kinds.FirstOrDefault(k => HasVisiblePixels(DecorSprite(k.Template)))
                ?? kinds.FirstOrDefault();
            if (preferred != null)
            {
                _selectedDecorKind = preferred;
                if (_gateSelectedDecorLabel != null)
                    _gateSelectedDecorLabel.Text = $"Decoration: {preferred.Label}";
            }
            int sheetBytes = 0;
            try
            {
                int sheet = BitConverter.ToInt32(_rom.ReadBytesAt(_currentMapOffset + 0x2C, 4)) & 0x01FFFFFF;
                if (sheet != 0) sheetBytes = DrGero.Rendering.JCALG1.Decompress(_rom, sheet).Length;
            }
            catch { }

            int layouts = MapLayouts(_currentEntry).Count;
            _placeGateButton.Enabled = layouts >= 1 && kinds.Count > 0;
            _gateNoteLabel.Text = layouts < 1
                ? "This map has no layouts."
                : kinds.Count == 0 ? "No decorations could be read to use as a rock."
                : "A placed gate gets the whole set: the number, a rock, a breakable barrier for that character and level, " +
                  "its own story flag so a broken rock stays broken, and blocked collision under the rock.";
            _gateNoteLabel.Text +=$"\r\n\r\nThis layout's sprite sheet: {sheetBytes} of {Decorations.MaxSheetBytes} bytes. A decoration from another map " +
                    "adds its graphic once (a 32x32 adds 1024); decorations share sprite memory with characters and enemies.";
        }

        private void CancelAllPlacement()
        {
            _copyingTileStamp = false;
            _stampDragStart = null;
            _stampDragCurrent = null;
            if (_pasteTileStampCheck != null) _pasteTileStampCheck.Checked = false;
            _placingItemId = null;
            _placingCustomPickup = false;
            _placingCharacterSpriteId = null;
            _placingEnemy = null;
            _placingDecoration = null;
            _placingGate = false;
        }

        // "Activates" dropdown for a selected trigger: rewrites the record's activator getter (+4, see TriggerActivations),
        // which decides whether the trigger fires once per map visit or every time, and on what input.
        private Panel _triggerActivationPanel = null!;
        private ComboBox _triggerActivationCombo = null!;
        private bool _suppressTriggerActivationEvents;

        // "Shown when the map loads" for a selected saved decoration (record +0x17, see Decorations.VisibleFlagOffset).
        private Panel _decorVisiblePanel = null!;
        private CheckBox _decorVisibleCheck = null!;
        private bool _suppressDecorVisibleEvents;

        private GroupBox _entityBrowserGroup = null!;
        private ComboBox _entityFilterCombo = null!;
        private ListBox _entityBrowserList = null!;
        private bool _suppressEntityBrowserEvents;

        private sealed record EntityBrowserItem(int Index, string Text)
        {
            public override string ToString() => Text;
        }

        private void BuildMapEntitiesBrowserPanel()
        {
            _entityFilterCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Top
            };
            _entityFilterCombo.Items.AddRange(new object[]
            {
                "All Entities",
                "Enemies",
                "Warps",
                "Triggers / Scripts",
                "Characters / NPCs",
                "Items",
                "Objects",
                "Decorations",
                "Level Gates"
            });
            _entityFilterCombo.SelectedIndex = 0;
            _entityFilterCombo.SelectedIndexChanged += (_, _) =>
            {
                if (!_suppressEntityBrowserEvents) RefreshEntityBrowserList();
            };

            _entityBrowserList = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
                HorizontalScrollbar = true,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 8.75f),
            };
            _entityBrowserList.SelectedIndexChanged += (_, _) =>
            {
                if (_suppressEntityBrowserEvents) return;
                if (_entityBrowserList.SelectedItem is not EntityBrowserItem item) return;
                if (item.Index < 0 || item.Index >= _currentEntities.Count) return;
                _selectedIndex = item.Index;
                var ent = _currentEntities[item.Index];
                if (mapPictureBox.Parent is ScrollableControl sc)
                {
                    int tx = Math.Max(0, (int)(ent.X * _zoom) - sc.ClientSize.Width / 2);
                    int ty = Math.Max(0, (int)(ent.Y * _zoom) - sc.ClientSize.Height / 2);
                    sc.AutoScrollPosition = new Point(tx, ty);
                }
                UpdatePropertiesPanel();
                mapPictureBox.Invalidate();
            };

            _entityBrowserGroup = new GroupBox
            {
                Text = "Map Entities (Select to Jump)",
                Dock = DockStyle.Top,
                Height = 220,
                Padding = new Padding(6, 4, 6, 6),
                BackColor = Color.White,
            };
            _entityBrowserGroup.Controls.Add(_entityBrowserList);
            _entityBrowserGroup.Controls.Add(_entityFilterCombo);
            propertiesTabPage.Controls.Add(_entityBrowserGroup);
            propertiesTabPage.Controls.SetChildIndex(_entityBrowserGroup, propertiesTabPage.Controls.Count - 1);
        }

        private void RefreshEntityBrowserList()
        {
            if (_entityBrowserList == null || _entityFilterCombo == null) return;
            _suppressEntityBrowserEvents = true;
            try
            {
                int filter = _entityFilterCombo.SelectedIndex;
                var items = new List<EntityBrowserItem>();
                for (int i = 0; i < _currentEntities.Count; i++)
                {
                    var e = _currentEntities[i];
                    bool match = filter switch
                    {
                        1 => e.Kind == EntityKind.Enemy,
                        2 => e.Kind == EntityKind.Trigger && FindWarps(e).Count > 0,
                        3 => (e.Kind == EntityKind.Trigger && FindWarps(e).Count == 0) || e.Kind == EntityKind.SpawnScript,
                        4 => e.Kind == EntityKind.Character,
                        5 => e.Kind == EntityKind.Item,
                        6 => e.Kind == EntityKind.Object,
                        7 => e.Kind == EntityKind.Decoration,
                        8 => e.Kind == EntityKind.LevelGate,
                        _ => true
                    };
                    if (match)
                        items.Add(new EntityBrowserItem(i, $"{DescribeEntityAt(i)}  @ ({e.X}, {e.Y})"));
                }

                _entityBrowserList.BeginUpdate();
                _entityBrowserList.Items.Clear();
                foreach (var it in items) _entityBrowserList.Items.Add(it);
                int selIdx = items.FindIndex(x => x.Index == _selectedIndex);
                if (selIdx >= 0) _entityBrowserList.SelectedIndex = selIdx;
                _entityBrowserList.EndUpdate();
                int maxW = 0;
                foreach (var it in items)
                    maxW = Math.Max(maxW, TextRenderer.MeasureText(it.Text, _entityBrowserList.Font).Width);
                _entityBrowserList.HorizontalExtent = maxW + 16;
                _entityBrowserGroup.Text = $"Map Entities ({items.Count})";
            }
            finally
            {
                _suppressEntityBrowserEvents = false;
            }
        }

        private void BuildDecorVisiblePanel()
        {
            _decorVisibleCheck = new CheckBox { Text = "Shown when the map loads (scripts can still show or hide it)", AutoSize = true, Location = new Point(8, 10) };
            _decorVisiblePanel = new Panel { Dock = DockStyle.Top, Height = 36, Visible = false };
            _decorVisiblePanel.Controls.Add(_decorVisibleCheck);
            propertiesTabPage.Controls.Add(_decorVisiblePanel);
            _decorVisibleCheck.CheckedChanged += (_, _) =>
            {
                if (_suppressDecorVisibleEvents || _rom == null || _selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
                var d = _currentEntities[_selectedIndex];
                if (d.Kind != EntityKind.Decoration || d.SourceAddress == 0) return;
                Decorations.SetVisible(_rom, d.SourceAddress, _decorVisibleCheck.Checked); // live, like every other edit
                _dirty = true;
                statusLabel.Text = _decorVisibleCheck.Checked ? "Decoration now shows when the map loads." : "Decoration now starts hidden (a script has to show it).";
                UpdatePropertiesPanel();
                mapPictureBox.Invalidate();
            };
        }

        private void BuildTriggerActivationPanel()
        {
            _triggerActivationCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, Location = new Point(80, 8) };
            var label = new Label { Text = "Activates:", AutoSize = true, Location = new Point(8, 11) };
            _triggerActivationPanel = new Panel { Dock = DockStyle.Top, Height = 40, Visible = false };
            _triggerActivationPanel.Controls.Add(label);
            _triggerActivationPanel.Controls.Add(_triggerActivationCombo);
            propertiesTabPage.Controls.Add(_triggerActivationPanel);
            _triggerActivationCombo.SelectedIndexChanged += TriggerActivationCombo_SelectedIndexChanged;
        }

        // Fills the dropdown for this trigger's current getter; an unrecognised getter gets its own entry so it can be kept.
        private void ShowTriggerActivation(uint getter)
        {
            _suppressTriggerActivationEvents = true;
            _triggerActivationCombo.Items.Clear();
            _triggerActivationCombo.Items.AddRange(TriggerActivations);
            var current = DescribeTriggerActivation(getter);
            if (current == null)
            {
                current = new TriggerActivation(getter, $"Unknown (0x{getter:X8})", "unknown", false);
                _triggerActivationCombo.Items.Add(current);
            }
            _triggerActivationCombo.SelectedItem = current;
            _suppressTriggerActivationEvents = false;
            _triggerActivationPanel.Visible = true;
        }

        private void TriggerActivationCombo_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (_suppressTriggerActivationEvents || _rom == null) return;
            if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
            if (_triggerActivationCombo.SelectedItem is not TriggerActivation chosen) return;

            var entity = _currentEntities[_selectedIndex];
            int record = TriggerRecordAddress(entity);
            if (record <= 0 || record + 8 > _rom.Length) return;

            uint handler = (uint)BitConverter.ToInt32(_rom.ReadBytesAt(record, 4));
            _rom.PatchInt32(record + 4, unchecked((int)chosen.Getter)); // live, like every other edit -- Save ROM As writes it out
            _dirty = true;

            bool warpHandler = handler is TriggerDoorHandler or TriggerEdgeHandler;
            statusLabel.Text = warpHandler && chosen.Getter != 0x0800D8AF
                ? $"Trigger now activates: {chosen.Summary}. Note: every door and edge exit in the game uses \"every frame inside\"; others are untested on warps."
                : $"Trigger now activates: {chosen.Summary}.";
            UpdatePropertiesPanel();
        }

        private void BuildLevelGatePanel()
        {
            _levelGateNud = new NumericUpDown { Minimum = 0, Maximum = 255, Width = 70, Location = new Point(110, 8) };
            var label = new Label { Text = "Required level:", AutoSize = true, Location = new Point(8, 11) };
            _levelGatePanel = new Panel { Dock = DockStyle.Top, Height = 40, Visible = false };
            _levelGatePanel.Controls.Add(label);
            _levelGatePanel.Controls.Add(_levelGateNud);
            propertiesTabPage.Controls.Add(_levelGatePanel);
            _levelGateNud.ValueChanged += LevelGateNud_ValueChanged;
        }

        private void LevelGateNud_ValueChanged(object? sender, EventArgs e)
        {
            if (_suppressLevelGateEvents || _rom == null) return;
            if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;

            var entity = _currentEntities[_selectedIndex];
            if (entity.Kind != EntityKind.LevelGate || entity.SourceAddress == 0) return;

            byte level = (byte)_levelGateNud.Value;
            _rom.PatchByte(entity.SourceAddress + 6, level); // live, like drags -- Save ROM As copies _rom
            _currentEntities[_selectedIndex] = entity with { TypeId = level };
            _dirty = true;

            // +6 is only the number drawn on the barrier; the real limit is in the condition
            // script of the barrier's MapItem (see EntityReader.FindLevelGateChecks), so keep it in step.
            int synced = _currentEntry == null ? 0 : EntityReader.SyncLevelGateChecks(_rom, _currentEntry, entity.SourceAddress, level);
            statusLabel.Text = synced > 0
                ? $"Level gate set to {level}; updated the barrier's level check to match."
                : $"Level gate text set to {level}. This barrier has no level check to update (it opens on a story flag, or has no barrier item).";

            UpdatePropertiesPanel();
            mapPictureBox.Invalidate();
        }

        // "Show GBA viewport" (Properties tab): a movable 240x160 rectangle on the map, so the
        // top-left the PanCameraToPosition(x, y, speed) opcode wants can be read off instead of
        // worked out by hand. The map is drawn 1:1, so picture-box coordinates are world pixels.
        // Drag the outline to move it; the labels show its top-left, its centre and the call.
        private const int GbaViewWidth = 240, GbaViewHeight = 160, ViewportGrabMargin = 6;
        private CheckBox _showViewportCheck = null!;
        private Panel _viewportPanel = null!;
        private Label _viewportTopLeftLabel = null!, _viewportCentreLabel = null!, _viewportCallLabel = null!;
        private Point _viewportPos;
        private bool _draggingViewport;
        private Point _viewportGrabOffset;

        private void BuildViewportPanel()
        {
            _showViewportCheck = new CheckBox { Text = "Show GBA viewport", AutoSize = true, Location = new Point(8, 8) };
            _viewportTopLeftLabel = new Label { AutoSize = true, Location = new Point(8, 34), Enabled = false };
            _viewportCentreLabel = new Label { AutoSize = true, Location = new Point(8, 54), Enabled = false };
            _viewportCallLabel = new Label { AutoSize = false, Size = new Size(190, 34), Location = new Point(8, 74), Enabled = false };
            _viewportPanel = new Panel { Dock = DockStyle.Bottom, Height = 116 };
            _viewportPanel.Controls.AddRange(new Control[] { _showViewportCheck, _viewportTopLeftLabel, _viewportCentreLabel, _viewportCallLabel });
            propertiesTabPage.Controls.Add(_viewportPanel);
            new ToolTip().SetToolTip(_showViewportCheck, "Draws the 240x160 GBA screen on the map. Drag its outline to move it; the labels give the top-left (x, y) that PanCameraToPosition wants.");
            _showViewportCheck.CheckedChanged += (_, _) =>
            {
                _draggingViewport = false;
                UpdateViewportLabels();
                mapPictureBox.Invalidate();
            };
            UpdateViewportLabels();
        }

        private void UpdateViewportLabels()
        {
            bool on = _showViewportCheck.Checked;
            _viewportTopLeftLabel.Enabled = _viewportCentreLabel.Enabled = _viewportCallLabel.Enabled = on;
            _viewportTopLeftLabel.Text = $"Top-left: ({_viewportPos.X}, {_viewportPos.Y})";
            _viewportCentreLabel.Text = $"Centre: ({_viewportPos.X + GbaViewWidth / 2}, {_viewportPos.Y + GbaViewHeight / 2})";
            _viewportCallLabel.Text = $"PanCameraToPosition({_viewportPos.X}, {_viewportPos.Y}, speed)";
        }

        private Rectangle ViewportRect => new(_viewportPos.X, _viewportPos.Y, GbaViewWidth, GbaViewHeight);

        // True when p is on the rectangle's outline (a band either side of the edge), so clicks in
        // the middle still select entities underneath.
        private bool IsOnViewportEdge(Point p)
        {
            if (!_showViewportCheck.Checked) return false;
            var outer = Rectangle.Inflate(ViewportRect, ViewportGrabMargin, ViewportGrabMargin);
            var inner = Rectangle.Inflate(ViewportRect, -ViewportGrabMargin, -ViewportGrabMargin);
            return outer.Contains(p) && !inner.Contains(p);
        }

        private void MoveViewportTo(Point topLeft)
        {
            int maxX = Math.Max(0, (_currentMapBitmap?.Width ?? GbaViewWidth) - GbaViewWidth);
            int maxY = Math.Max(0, (_currentMapBitmap?.Height ?? GbaViewHeight) - GbaViewHeight);
            _viewportPos = new Point(Math.Clamp(topLeft.X, 0, maxX), Math.Clamp(topLeft.Y, 0, maxY));
            UpdateViewportLabels();
            mapPictureBox.Invalidate();
        }

        // ---- enemy stats: they belong to a stat-table entry that every enemy of that type shares (DrGero.EnemyStats).
        // One enemy: the Properties tab (click it on the map) -- applying gives it its own entry if others share it.
        // A whole type: right-click it in Place: Enemies -- either for enemies placed from now on, or for every one already placed. ----
        private Panel _enemyStatsPanel = null!;
        private NumericUpDown _enemyHp = null!, _enemyStr = null!, _enemyPow = null!, _enemyEnd = null!;
        private ExpEditor _enemyExp = null!;
        private CheckBox _enemyBossBar = null!, _enemyStayStanding = null!;
        private Label _enemyStatsNote = null!, _enemyCountLabel = null!;

        private static NumericUpDown StatBox(int max) => new() { Minimum = 0, Maximum = max, Width = 90 };

        private void BuildEnemyStatsPanel()
        {
            _enemyHp = StatBox(999999); _enemyStr = StatBox(255); _enemyPow = StatBox(255); _enemyEnd = StatBox(255);
            _enemyExp = new ExpEditor(null);
            var grid = new TableLayoutPanel { ColumnCount = 4, AutoSize = true };
            void Cell(string label, Control c)
            {
                grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 4, 0) });
                grid.Controls.Add(c);
            }
            Cell("HP", _enemyHp); Cell("STR", _enemyStr);
            Cell("POW", _enemyPow); Cell("END", _enemyEnd);
            _enemyBossBar = new CheckBox { Text = "Boss HP bar (top-right bar on map entry; hides small bar)", AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(0, 6, 0, 0) };
            _enemyStayStanding = new CheckBox { Text = "Stay standing at 0 HP (run dialog/script instead of exploding)", AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
            var apply = new Button { Text = "Apply to this enemy", AutoSize = true };
            apply.Click += (_, _) => ApplySelectedEnemyStats();
            _enemyStatsNote = new Label { AutoSize = true, MaximumSize = new Size(330, 0), ForeColor = SystemColors.GrayText };
            _enemyCountLabel = new Label { AutoSize = true, MaximumSize = new Size(330, 0), Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) };
            var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Location = new Point(8, 6) };
            stack.Controls.AddRange([_enemyCountLabel, grid, _enemyBossBar, _enemyStayStanding, new Label { Text = "EXP", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 6, 0, 0) },
                _enemyExp, apply, _enemyStatsNote]);
            _enemyStatsPanel = new Panel { Dock = DockStyle.Top, Height = 410, Visible = false, AutoScroll = true };
            _enemyStatsPanel.Controls.Add(stack);
            propertiesTabPage.Controls.Add(_enemyStatsPanel);
            BuildEnemyBehaviourPanel();
            // Top-docked controls stack from the highest index down: a lower index than the stats puts it below them.
            propertiesTabPage.Controls.SetChildIndex(_enemyBehaviourPanel, propertiesTabPage.Controls.GetChildIndex(_enemyStatsPanel));
            propertiesTabPage.AutoScroll = true; // the stats panel plus the text can be taller than the tab
        }

        // Fills the panel for the selected enemy (called from UpdatePropertiesPanel).
        private void ShowEnemyStatsPanel(Entity entity)
        {
            if (_rom == null || _game == null || EnemyStats.Read(_rom, _game.Config, entity.StatIndex) is not { } s)
            {
                _enemyStatsPanel.Visible = false;
                _enemyBehaviourPanel.Visible = false;
                return;
            }
            _enemyHp.Value = Math.Clamp(s.Hp, 0, (int)_enemyHp.Maximum);
            _enemyStr.Value = s.Str; _enemyPow.Value = s.Pow; _enemyEnd.Value = s.End;
            _enemyExp.ExpTable = EnemyStats.ExpTable(_rom, _game.Config); // this ROM's table (a different ROM may be open now)
            _enemyExp.ExactAllowed = true; // an unsaved enemy is written into the ROM on Apply
            _enemyExp.Load(s.Exp, entity.SourceAddress != 0 ? EnemyRecords.ReadExactExp(_rom, entity.SourceAddress) : null);
            bool canToggle = EnemyStats.SupportsBossToggle(_game.Config);
            _enemyBossBar.Enabled = canToggle;
            _enemyStayStanding.Enabled = canToggle;
            var (bossBar, stayStanding) = canToggle ? EnemyStats.ReadDefeatFlags(_rom, _game.Config, entity.StatIndex) : (false, false);
            _enemyBossBar.Checked = bossBar;
            _enemyStayStanding.Checked = stayStanding;
            int sharing = EnemyStats.CountUsers(_rom, _game.MapEntries, entity.StatIndex);
            if (entity.SourceAddress == 0) sharing++; // this one isn't written into the ROM yet
            int total = EnemyRecords.EnumerateRecords(_rom, _game.MapEntries).Count();
            string name = EnemyStats.Name(_rom, _game.Config, s, entity.TypeId) ?? $"stat entry {s.Index}";
            _enemyCountLabel.Text = $"{name} (Enemy {s.Index}): {sharing} in the ROM, of {total} enemies in total";
            _enemyStatsNote.Text = sharing > 1
                ? $"{sharing} enemies share these stats. Applying here gives this enemy its own copy, so the others keep theirs. "
                + "To change the whole type, right-click it in NPCs > Place: Enemies."
                : "Only this enemy uses these stats.";
            _enemyStatsPanel.Visible = true;
            ShowEnemyBehaviour(entity, s); // how it moves and attacks, below the stats
        }

        private void ApplySelectedEnemyStats()
        {
            if (_rom == null || _game == null || _selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
            var entity = _currentEntities[_selectedIndex];
            if (entity.Kind != EntityKind.Enemy || EnemyStats.Read(_rom, _game.Config, entity.StatIndex) is not { } s) return;
            try
            {
                if (entity.SourceAddress == 0)
                {
                    if (!MaterializeSelected()) return;
                    entity = _currentEntities[_selectedIndex];
                }
                // Exact EXP goes into this enemy's own defeat script (and the scaled EXP base becomes 0); switching back to a
                // scaled value takes the AddEXP out again. Done first so a refusal changes nothing.
                int? hadExact = EnemyRecords.ReadExactExp(_rom, entity.SourceAddress);
                if (_enemyExp.IsExact || hadExact != null)
                {
                    string? refused = EnemyRecords.SetExactExp(_rom, entity.SourceAddress, _enemyExp.IsExact ? _enemyExp.ExactAmount : null);
                    if (refused != null)
                    {
                        MessageBox.Show(refused, "Enemy stats", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }

                int index = entity.StatIndex;
                if (EnemyStats.CountUsers(_rom, _game.MapEntries, index) > 1)
                {
                    index = EnemyStats.MakeUnique(_rom, _game.Config, _game.MapEntries, entity.SourceAddress);
                    _currentEntities[_selectedIndex] = entity with { StatIndex = index };
                    _enemyTemplates = null; // the palette's counts changed
                }
                EnemyStats.Write(_rom, _game.Config, s with
                {
                    Index = index, Hp = (int)_enemyHp.Value, Str = (int)_enemyStr.Value, Pow = (int)_enemyPow.Value,
                    End = (int)_enemyEnd.Value, Exp = _enemyExp.Value, // 0 in Exact mode
                });
                if (_enemyBossBar.Enabled)
                {
                    EnemyStats.SetDefeatFlags(_rom, _game.Config, index, _enemyBossBar.Checked, _enemyStayStanding.Checked);
                    if (_currentEntry != null && CurrentMapEntryAddress() is int mapEntryAddr)
                        EnemyStats.SetEntryScriptBossBar(_rom, _currentEntry, mapEntryAddr, entity.TypeId, _enemyBossBar.Checked);
                }
                _dirty = true;
                string expText = _enemyExp.IsExact ? $" It gives exactly {_enemyExp.ExactAmount:N0} EXP at every level." : "";
                statusLabel.Text = (index != s.Index
                    ? $"This enemy now has its own stats (entry {index}); the rest of its type are unchanged."
                    : "Stats updated for this enemy.") + expText + " Save the ROM to keep it.";
                UpdatePropertiesPanel();
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "Enemy stats", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // Right-click in Place: Enemies.
        private void npcListView_MouseUp(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            if (npcListView.GetItemAt(e.X, e.Y) is not { Tag: EnemyRecords.Template t }) return;
            var menu = new ContextMenuStrip();
            string typeLabel = _rom != null && _game != null && ScouterNames.ForEnemy(_rom, _game.Config, t.StatIndex, t.SpriteId) is { } typeName
                ? $"{typeName}, Enemy {t.StatIndex}" : $"Enemy {t.StatIndex}";
            menu.Items.Add($"Edit stats for this enemy type ({typeLabel})...", null, (_, _) => EditEnemyTypeStats(t));
            menu.Show(npcListView, e.Location);
        }

        private void EditEnemyTypeStats(EnemyRecords.Template template)
        {
            if (_rom == null || _game == null) return;
            if (EnemyStats.Read(_rom, _game.Config, template.StatIndex) is not { } stats)
            {
                MessageBox.Show($"Stat entry {template.StatIndex} isn't in this ROM's stat table.", "Edit stats", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string typeName = EnemyStats.Name(_rom, _game.Config, stats, template.SpriteId) ?? $"stat entry {stats.Index}";
            int placed = EnemyStats.CountUsers(_rom, _game.MapEntries, stats.Index);

            using var form = new Form
            {
                Text = $"Edit enemy type -- {typeName} (Enemy {stats.Index})", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(10)
            };
            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
            var hp = StatBox(999999); hp.Value = Math.Clamp(stats.Hp, 0, 999999);
            var str = StatBox(255); str.Value = stats.Str;
            var pow = StatBox(255); pow.Value = stats.Pow;
            var end = StatBox(255); end.Value = stats.End;
            var expTable = EnemyStats.ExpTable(_rom, _game.Config);
            var exp = new ExpEditor(expTable) { ExactAllowed = placed > 0 };
            exp.Load(stats.Exp, null);
            void Row(string label, Control c)
            {
                grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) });
                grid.Controls.Add(c);
            }
            Row("HP", hp);
            Row("STR", str);
            Row("POW", pow);
            Row("END", end);
            Row("EXP", exp);

            if (expTable != null)
            {
                var rewardBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300, MaxDropDownItems = 20 };
                void FillRewards()
                {
                    int keep = Math.Max(0, rewardBox.SelectedIndex), b = exp.Value;
                    rewardBox.BeginUpdate();
                    rewardBox.Items.Clear();
                    for (int level = 1; level <= EnemyStats.MaxLevel; level++)
                    {
                        int got = exp.IsExact ? exp.ExactAmount : EnemyStats.Reward(b, level, expTable);
                        string why = exp.IsExact ? "exact" : b <= 0 ? "no EXP set" : b <= 5 ? "small values are exact"
                            : level >= EnemyStats.MaxLevel ? "max level, no EXP"
                            : got > b ? "raised to 1/128 of a level" : got < b ? "capped at 1/2 of a level" : "exactly as set";
                        rewardBox.Items.Add($"Level {level}: {got:N0} EXP  ({why})");
                    }
                    rewardBox.SelectedIndex = Math.Min(keep, rewardBox.Items.Count - 1);
                    rewardBox.EndUpdate();
                }
                FillRewards();
                exp.ValueChanged += (_, _) => FillRewards();
                Row("Rewards at level", rewardBox);
            }

            var applyToPlaced = new CheckBox
            {
                AutoSize = true, Margin = new Padding(3, 10, 3, 3), Checked = false, Enabled = placed > 0,
                Text = $"Apply to enemies already placed ({placed})",
            };
            grid.Controls.Add(applyToPlaced);
            grid.SetColumnSpan(applyToPlaced, 2);
            var note = new Label
            {
                AutoSize = true, MaximumSize = new Size(400, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 4, 3, 8),
                Text = "Unticked: only enemies you place from now on get these stats; the ones already on maps keep theirs. " +
                       "Ticked: every enemy of this type in the game changes, and new ones too.",
            };
            grid.Controls.Add(note);
            grid.SetColumnSpan(note, 2);

            var ok = new Button { Text = "Apply", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            grid.Controls.Add(buttons);
            grid.SetColumnSpan(buttons, 2);
            form.Controls.Add(grid);
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            if (form.ShowDialog(this) != DialogResult.OK) return;
            if (exp.IsExact && !applyToPlaced.Checked)
            {
                MessageBox.Show("Exact EXP is written into each enemy's own defeat script, so for a type it can only go to enemies already " +
                    "placed: tick \"Apply to enemies already placed\", or set it on one enemy in its Properties tab.",
                    "Edit stats", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                // Exact EXP (or taking it out again) for every enemy of this type, before the stats change so a refusal is reported.
                int exactRefused = 0;
                if (applyToPlaced.Checked)
                {
                    foreach (var (_, record) in EnemyRecords.EnumerateRecords(_rom, _game.MapEntries).ToList())
                    {
                        if (BitConverter.ToInt32(_rom.ReadBytesAt(record + EnemyRecords.StatIndexOffset, 4)) != stats.Index) continue;
                        if (!exp.IsExact && EnemyRecords.ReadExactExp(_rom, record) == null) continue;
                        if (EnemyRecords.SetExactExp(_rom, record, exp.IsExact ? exp.ExactAmount : null) != null) exactRefused++;
                    }
                }

                // Unticked with enemies already using the entry: new placements get a new entry of their own, so those keep theirs.
                int index = stats.Index;
                if (!applyToPlaced.Checked && placed > 0)
                    index = EnemyStats.AddEntry(_rom, _game.Config, _game.MapEntries, stats.Index);
                EnemyStats.Write(_rom, _game.Config, stats with
                {
                    Index = index, Hp = (int)hp.Value, Str = (int)str.Value, Pow = (int)pow.Value, End = (int)end.Value, Exp = exp.Value,
                });

                if (index != stats.Index && _enemyTemplates != null)
                {
                    // The palette entry now places the new entry. (Next time the ROM is opened it is listed under its own number
                    // once at least one enemy uses it.)
                    int at = _enemyTemplates.IndexOf(template);
                    var replaced = template with { StatIndex = index, Count = 0 };
                    if (at >= 0) _enemyTemplates[at] = replaced; else _enemyTemplates.Insert(0, replaced);
                    if (_placingEnemy is { } p && p.StatIndex == stats.Index && p.SpriteId == template.SpriteId) _placingEnemy = (index, template.SpriteId);
                }
                else _enemyTemplates = null; // counts are re-read

                _dirty = true;
                PopulateNpcList();
                statusLabel.Text = index != stats.Index
                    ? $"{typeName}: enemies you place from now on get the new stats (entry {index}); the {placed} already placed keep theirs. Save the ROM to keep it."
                    : $"{typeName}: stats changed for all {placed} enemies of this type and for new ones."
                      + (exp.IsExact ? $" Each gives exactly {exp.ExactAmount:N0} EXP." : "")
                      + (exactRefused > 0 ? $" {exactRefused} of them have a conversation as their defeat action, so they can't take exact EXP and now give none." : "")
                      + " Save the ROM to keep it.";
                UpdatePropertiesPanel();
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "Edit stats", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ---- map scripts: MapEntry +0x30 runs every time the map loads (Map_LoadInternal / Map_LoadCutscene, skipped when 0),
        // +0x34 runs as the player leaves it (read from the outgoing map before the new one loads). Gates that stay open, NPCs that
        // move after a story event and similar "remember what happened" logic live here. ----
        private const int MapNameScriptOffset = 0x0C, MusicScriptOffset = 0x24, VariationScriptOffset = 0x28, EnterScriptOffset = 0x30, LeaveScriptOffset = 0x34;
        private readonly ToolStripDropDownButton _mapScriptsButton = new("Map Scripts") { DisplayStyle = ToolStripItemDisplayStyle.Text };
        private TabPage? _mapScriptsTabPage;
        private Button? _tabMapNameBtn, _tabMusicBtn, _tabVariationBtn, _tabEntryBtn, _tabLeaveBtn, _tabJumpEditBtn;
        private Button? _tabMapNameIdApplyBtn, _tabMapNameTextApplyBtn, _tabMusicIdApplyBtn;
        private NumericUpDown? _tabMapNameIdNud, _tabMusicIdNud;
        private CheckBox? _tabCombatEnabledCheck;
        private TextBox? _tabMapNameTextBox;
        private bool _suppressMapTabEvents;
        private Label? _tabMapNameLbl, _tabMapScriptLbl, _tabMusicLbl, _tabVariationLbl, _tabEntryLbl, _tabLeaveLbl, _tabJumpLbl;
        private ListBox? _tabJumpList;
        private readonly ToolStripDropDownButton _incomingWarpsButton = new("Incoming (0)") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Scripts, doors, and map edges from other maps that warp or load into this map" };
        private readonly ToolStripDropDownButton _outgoingWarpsButton = new("Outgoing (0)") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Doors, map edges, and scripts on this map that warp or load into another map" };
        private readonly ToolStripButton _pickCoordsButton = new("Pick X/Y") { CheckOnClick = true, DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Click anywhere on the map to mark an X, Y location and copy it for scripts" };
        private readonly ToolStripDropDownButton _pickedCoordsMenu = new("Point: (none)") { DisplayStyle = ToolStripItemDisplayStyle.Text, Enabled = false, ToolTipText = "Copy the picked X, Y or a WarpToMap / WalkToPosition script line" };
        private readonly ToolStripLabel _cursorCoordsLabel = new("X: -, Y: -") { Margin = new Padding(6, 0, 4, 0) };
        private readonly ToolStripButton _inGameViewButton = new("In-Game View") { CheckOnClick = true, DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Hide editor overlays (triggers, grid, collision, dots) so the map looks like in-game" };
        private readonly ToolStripButton _zoomOutButton = new("-") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Zoom out" };
        private readonly ToolStripButton _zoomResetButton = new("100%") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Reset zoom to 100%" };
        private readonly ToolStripButton _zoomInButton = new("+") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Zoom in" };
        private Point? _pickedMapPoint;
        private readonly ToolStripButton _addSavePointButton = new("Add Save Point") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Click and drag on the map to place a new save point trigger (0x08010AC7)" };
        private readonly ToolStripButton _addScouterLogButton = new("Add Scouter Log") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Click and drag on the map to place a new Scouter log screen trigger (0x080191CB)" };
        private readonly ToolStripButton _addWarpButton = new("Add Warp") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Click and drag on the map to place a new door/warp trigger (0x0800C233)" };
        private readonly ToolStripMenuItem _mapNameScriptItem = new(), _musicScriptItem = new(), _variationScriptItem = new(), _enterScriptItem = new(), _leaveScriptItem = new(), _mode5JumpsMenu = new("Mode 5 Jumps (0)");

        private void BuildMapScriptsTab()
        {
            _mapScriptsTabPage = new TabPage("Map Scripts") { AutoScroll = true, Padding = new Padding(6) };
            var stack = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(2),
            };

            (Button btn, Label lbl) AddScriptRow(string buttonText, Action onClick)
            {
                var btn = new Button
                {
                    Text = buttonText,
                    Width = 185,
                    Height = 28,
                    Margin = new Padding(0, 6, 0, 2),
                    Enabled = false,
                };
                btn.Click += (_, _) => onClick();
                var lbl = new Label
                {
                    Text = "(no map open)",
                    AutoSize = true,
                    MaximumSize = new Size(185, 0),
                    ForeColor = SystemColors.GrayText,
                    Margin = new Padding(2, 0, 0, 4),
                };
                stack.Controls.Add(btn);
                stack.Controls.Add(lbl);
                return (btn, lbl);
            }

            (_tabMapNameBtn, _tabMapNameLbl) = AddScriptRow("Map Name Script...", () => EditMapScript(MapNameScriptOffset));

            var mapNameRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
            mapNameRow.Controls.Add(new Label { Text = "Name ID:", AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
            _tabMapNameIdNud = new NumericUpDown { Minimum = 0, Maximum = 65535, Width = 68, Enabled = false };
            _tabMapNameIdApplyBtn = new Button { Text = "Set ID", Width = 58, Height = 23, Enabled = false, Margin = new Padding(4, 0, 0, 0) };
            mapNameRow.Controls.Add(_tabMapNameIdNud);
            mapNameRow.Controls.Add(_tabMapNameIdApplyBtn);
            stack.Controls.Add(mapNameRow);

            _tabMapNameTextBox = new TextBox { Width = 185, Enabled = false, Margin = new Padding(0, 2, 0, 2) };
            _tabMapNameTextApplyBtn = new Button { Text = "Save Map Name Text", Width = 185, Height = 25, Enabled = false, Margin = new Padding(0, 0, 0, 6) };
            stack.Controls.Add(_tabMapNameTextBox);
            stack.Controls.Add(_tabMapNameTextApplyBtn);

            _tabMapNameIdNud.ValueChanged += (_, _) =>
            {
                if (_suppressMapTabEvents) return;
                RefreshMapNameTextPreview((int)_tabMapNameIdNud.Value);
            };
            _tabMapNameIdApplyBtn.Click += (_, _) => ApplyMapNameId();
            _tabMapNameTextApplyBtn.Click += (_, _) => ApplyMapNameText();

            var mapScriptHeading = new Label
            {
                Text = "Map Script (Actors / Spawns)",
                AutoSize = true,
                Font = new Font(Font, FontStyle.Bold),
                Margin = new Padding(0, 8, 0, 2),
            };
            _tabMapScriptLbl = new Label
            {
                Text = "(no map open)",
                AutoSize = true,
                MaximumSize = new Size(185, 0),
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(2, 0, 0, 4),
            };
            stack.Controls.Add(mapScriptHeading);
            stack.Controls.Add(_tabMapScriptLbl);

            (_tabMusicBtn, _tabMusicLbl) = AddScriptRow("Music Script...", () => EditMapScript(MusicScriptOffset));

            var musicRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
            musicRow.Controls.Add(new Label { Text = "Music ID:", AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
            _tabMusicIdNud = new NumericUpDown { Minimum = 0, Maximum = 255, Width = 65, Enabled = false };
            _tabMusicIdApplyBtn = new Button { Text = "Set ID", Width = 58, Height = 23, Enabled = false, Margin = new Padding(4, 0, 0, 0) };
            musicRow.Controls.Add(_tabMusicIdNud);
            musicRow.Controls.Add(_tabMusicIdApplyBtn);
            stack.Controls.Add(musicRow);

            _tabMusicIdApplyBtn.Click += (_, _) => ApplyMusicId();

            _tabCombatEnabledCheck = new CheckBox
            {
                Text = "Combat Enabled (Map Flags = 1)",
                AutoSize = true,
                Enabled = false,
                Margin = new Padding(0, 2, 0, 8),
            };
            _tabCombatEnabledCheck.CheckedChanged += (_, _) => ApplyCombatEnabledFlag();
            stack.Controls.Add(_tabCombatEnabledCheck);
            (_tabVariationBtn, _tabVariationLbl) = AddScriptRow("Variation Script...", () => EditMapScript(VariationScriptOffset));
            (_tabEntryBtn, _tabEntryLbl) = AddScriptRow("Entry Map Script...", () => EditMapScript(EnterScriptOffset));
            (_tabLeaveBtn, _tabLeaveLbl) = AddScriptRow("Leaving Map Script...", () => EditMapScript(LeaveScriptOffset));

            _tabJumpLbl = new Label
            {
                Text = "Modify Jump 3 (Mode 5 Jumps: 0)",
                AutoSize = true,
                Font = new Font(Font, FontStyle.Bold),
                Margin = new Padding(0, 10, 0, 2),
            };
            _tabJumpList = new ListBox
            {
                Width = 185,
                Height = 140,
                Margin = new Padding(0, 2, 0, 4),
                IntegralHeight = false,
            };
            _tabJumpEditBtn = new Button
            {
                Text = "Modify Jump 3...",
                Width = 185,
                Height = 28,
                Enabled = false,
                Margin = new Padding(0, 0, 0, 6),
            };
            async void EditSelectedJump()
            {
                if (_tabJumpList == null || _tabJumpList.SelectedIndex < 0 || _tabJumpList.SelectedIndex >= _mode5JumpsCache.Count) return;
                var jmp = _mode5JumpsCache[_tabJumpList.SelectedIndex];
                await LaunchLegacyForSelectedEntity($"--kind=dialog --field=0x{jmp.PointerFieldOffset:X} --title=\"Mode 5 Jump 0x{0x08000000 | jmp.TargetAddress:X8}\"");
            }
            _tabJumpEditBtn.Click += (_, _) => EditSelectedJump();
            _tabJumpList.DoubleClick += (_, _) => EditSelectedJump();
            _tabJumpList.SelectedIndexChanged += (_, _) =>
            {
                if (_tabJumpEditBtn != null)
                    _tabJumpEditBtn.Enabled = _tabJumpList.SelectedIndex >= 0 && _tabJumpList.SelectedIndex < _mode5JumpsCache.Count;
            };

            stack.Controls.Add(_tabJumpLbl);
            stack.Controls.Add(_tabJumpList);
            stack.Controls.Add(_tabJumpEditBtn);

            _mapScriptsTabPage.Controls.Add(stack);
            sidebarTabControl.Controls.Add(_mapScriptsTabPage);
        }

        private TabPage? _visualScriptTabPage;
        private Panel? _visualScriptHeaderBar;
        private Panel? _visualScriptContentHost;
        private Label? _visualScriptTitleLabel;
        private ToolStripDropDownButton? _visualScriptEditMenuBtn;
        private string? _loadedVisualScriptKey;
        private string? _activeVisualMicroArgs;
        private Legacy.VisualScriptStepPreview? _visualScriptStepPreview;
        private bool _visualScriptPreviewNavigating;
        private bool _visualScriptCommitting;

        private void BuildVisualScriptTab()
        {
            _visualScriptTabPage = new TabPage("Visual Script") { Padding = new Padding(0) };

            _visualScriptHeaderBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 28,
                BackColor = Color.FromArgb(226, 234, 246),
                Padding = new Padding(4, 2, 4, 2),
            };

            var strip = new ToolStrip
            {
                Dock = DockStyle.Left,
                AutoSize = true,
                GripStyle = ToolStripGripStyle.Hidden,
                RenderMode = ToolStripRenderMode.System,
                BackColor = Color.Transparent,
                Padding = new Padding(0),
            };

            _visualScriptEditMenuBtn = new ToolStripDropDownButton("Script Edit")
            {
                ToolTipText = "Switch to Check Flag, Entry Map, Leaving Map, or Variation Script",
            };
            _visualScriptEditMenuBtn.DropDownItems.Add("Check Flag Script", null, (_, _) => OpenVisualScriptMenuChoice("checkflag"));
            _visualScriptEditMenuBtn.DropDownItems.Add("Entry Map Script", null, (_, _) => OpenVisualScriptMenuChoice("enter"));
            _visualScriptEditMenuBtn.DropDownItems.Add("Leaving Map Script", null, (_, _) => OpenVisualScriptMenuChoice("leave"));
            _visualScriptEditMenuBtn.DropDownItems.Add("Variation Script", null, (_, _) => OpenVisualScriptMenuChoice("variation"));

            var backToEntityBtn = new ToolStripButton("Selected")
            {
                ToolTipText = "Load the currently selected trigger/entity's main script",
            };
            backToEntityBtn.Click += (_, _) => LoadSelectedIntoVisualScriptTab(forceReload: true);

            strip.Items.Add(_visualScriptEditMenuBtn);
            strip.Items.Add(backToEntityBtn);

            _visualScriptTitleLabel = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Visual Script",
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(28, 56, 96),
                AutoEllipsis = true,
                Padding = new Padding(4, 0, 4, 0),
            };

            var wideBtn = new Button { Text = "Wide", AutoSize = true, Dock = DockStyle.Right, Height = 23 };
            wideBtn.Click += (_, _) =>
            {
                if (!string.IsNullOrEmpty(_activeVisualMicroArgs))
                    OpenEmbeddedLegacyEditor(_activeVisualMicroArgs);
                else
                    EditSelectedPayload();
            };

            _visualScriptHeaderBar.Controls.Add(_visualScriptTitleLabel);
            _visualScriptHeaderBar.Controls.Add(strip);
            _visualScriptHeaderBar.Controls.Add(wideBtn);

            _visualScriptContentHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0) };

            _visualScriptTabPage.Controls.Add(_visualScriptContentHost);
            _visualScriptTabPage.Controls.Add(_visualScriptHeaderBar);

            sidebarTabControl.Controls.Add(_visualScriptTabPage);
            sidebarTabControl.SelectedIndexChanged += (_, _) =>
            {
                if (sidebarTabControl.SelectedTab == _visualScriptTabPage)
                    LoadSelectedIntoVisualScriptTab();
            };
            ShowVisualScriptMessage("Select a trigger, object, item, or NPC on the map — or use Script Edit above.");
        }

        private void OpenVisualScriptMenuChoice(string choice)
        {
            if (_rom == null)
            {
                ShowVisualScriptMessage("Open a ROM first.");
                return;
            }

            if (choice == "checkflag")
            {
                if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count)
                {
                    ShowVisualScriptMessage("Select a trigger, object, item, NPC, or enemy on the map first to edit its Check Flag Script.");
                    return;
                }
                if (!MaterializeSelected()) return;
                var entity = _currentEntities[_selectedIndex];
                int condAddr = 0;
                switch (entity.Kind)
                {
                    case EntityKind.Trigger when IsMainListTrigger(entity):
                        condAddr = entity.SourceAddress;
                        break;
                    case EntityKind.Object when entity.SourceAddress > 0:
                        int objPtr = BitConverter.ToInt32(_rom.ReadBytesAt(entity.SourceAddress, 4)) & 0x01FFFFFF;
                        if (objPtr > 0 && objPtr + 4 <= _rom.Length) condAddr = objPtr;
                        break;
                    case EntityKind.Item:
                        condAddr = entity.SourceAddress;
                        break;
                    case EntityKind.Character:
                    case EntityKind.Enemy:
                        if (entity.SourceAddress > 0) condAddr = entity.SourceAddress + 4;
                        break;
                }
                if (condAddr <= 0 || condAddr + 4 > _rom.Length)
                {
                    ShowVisualScriptMessage("The selected entity does not have a Check Flag Script.");
                    return;
                }
                string title = $"{DescribeEntityAt(_selectedIndex)} — Check Flag Script";
                string key = $"checkflag:{_currentMapOffset}:{condAddr}";
                LoadPayloadIntoVisualScriptTab("npc", condAddr, title, null, false, key);
                return;
            }

            if (_currentEntry == null || CurrentMapEntryAddress() is not int entry)
            {
                ShowVisualScriptMessage("Open a map first to edit map scripts.");
                return;
            }

            int offset = choice switch
            {
                "enter" => EnterScriptOffset,
                "leave" => LeaveScriptOffset,
                _ => VariationScriptOffset,
            };
            string label = choice switch
            {
                "enter" => "Entry Map Script",
                "leave" => "Leaving Map Script",
                _ => "Variation Script",
            };
            string mapTitle = $"Z{_currentEntry.Zone} A{_currentEntry.Area} — {label}";
            string mapKey = $"map:{entry}:{offset}";
            LoadPayloadIntoVisualScriptTab("script", entry + offset, mapTitle, null, false, mapKey);
        }

        private void ShowVisualScriptMessage(string text)
        {
            if (_visualScriptContentHost == null) return;
            _loadedVisualScriptKey = null;
            _activeVisualMicroArgs = null;
            if (_visualScriptStepPreview != null)
            {
                _visualScriptStepPreview = null;
                mapPictureBox.Invalidate();
            }
            if (_visualScriptEditMenuBtn != null) _visualScriptEditMenuBtn.Visible = true;
            if (_visualScriptTitleLabel != null) _visualScriptTitleLabel.Text = "Visual Script";
            while (_visualScriptContentHost.Controls.Count > 0)
                _visualScriptContentHost.Controls[0].Dispose();
            _visualScriptContentHost.Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                Text = text,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(16),
                ForeColor = Color.DimGray,
                Font = new Font("Segoe UI", 9.5f),
            });
        }

        private void LoadSelectedIntoVisualScriptTab(bool forceReload = false)
        {
            if (_visualScriptContentHost == null || _visualScriptCommitting) return;
            if (_visualScriptPreviewNavigating && !forceReload) return;
            if (_rom == null || _selectedIndex < 0 || _selectedIndex >= _currentEntities.Count)
            {
                ShowVisualScriptMessage("Select a trigger, object, item, or NPC on the map — or use Script Edit above.");
                return;
            }

            if (!MaterializeSelected()) return;
            var entity = _currentEntities[_selectedIndex];
            string title = DescribeEntityAt(_selectedIndex);
            string? kind = null;
            int field = 0;
            int? condField = null;
            bool forceDialogue = false;

            switch (entity.Kind)
            {
                case EntityKind.Trigger when ReadDoorWarp(entity) != null:
                    ShowVisualScriptMessage("Door warps use a destination map and coordinates instead of a script.\r\nUse the Properties tab to edit this warp, or Script Edit above for map scripts.");
                    return;

                case EntityKind.Trigger when IsSavePoint(entity):
                    if (SavePointDialogField() is not { } saveField)
                    {
                        ShowVisualScriptMessage("Save point dialogue offset could not be located in this ROM.");
                        return;
                    }
                    kind = "trigger";
                    field = saveField;
                    title = "Save Point Dialogue (shared)";
                    break;

                case EntityKind.Trigger:
                case EntityKind.Object:
                    {
                        var payload = entity.Kind == EntityKind.Trigger ? ResolveTriggerScriptPayload(entity) : ResolveObjectScriptPayload(entity);
                        if (payload == null)
                        {
                            ShowVisualScriptMessage("This entity has no script or dialogue payload yet (or hasn't been saved into the ROM).");
                            return;
                        }
                        kind = entity.Kind == EntityKind.Trigger ? "trigger" : "object";
                        field = payload.Value.PayloadFieldOffset;
                        if (entity.Kind == EntityKind.Trigger && IsMainListTrigger(entity) && entity.SourceAddress > 0)
                            condField = entity.SourceAddress;
                        break;
                    }

                case EntityKind.Item:
                    if (entity.SourceAddress <= 0)
                    {
                        ShowVisualScriptMessage("Save this item into the ROM first to edit its script.");
                        return;
                    }
                    kind = "trigger";
                    field = entity.SourceAddress + 0xC;
                    break;

                case EntityKind.Character:
                    if (entity.SourceAddress <= 0)
                    {
                        ShowVisualScriptMessage("Save this NPC into the ROM first to edit its script or dialogue.");
                        return;
                    }
                    if (IsTalkableNpc(entity))
                    {
                        kind = "dialog";
                        field = entity.SourceAddress + 0xC;
                        forceDialogue = true;
                    }
                    else
                    {
                        kind = "npc";
                        field = entity.SourceAddress + 4;
                    }
                    break;

                case EntityKind.Enemy:
                    {
                        int actionObj = entity.SourceAddress == 0 ? 0 : EnemyRecords.ActionObject(_rom, entity.SourceAddress);
                        if (actionObj <= 0 || actionObj + 8 > _rom.Length)
                        {
                            ShowVisualScriptMessage("This enemy has no action script payload.");
                            return;
                        }
                        kind = "enemy";
                        field = actionObj + 4;
                        break;
                    }
            }

            if (kind == null || field <= 0)
            {
                ShowVisualScriptMessage("Select a trigger, object, item, or NPC on the map to edit its Visual Script.");
                return;
            }

            string key = $"{_currentMapOffset}:{entity.Kind}:{entity.SourceAddress}:{field}:{kind}";
            LoadPayloadIntoVisualScriptTab(kind, field, title, condField, forceDialogue, key, forceReload);
        }

        private void LoadPayloadIntoVisualScriptTab(string kind, int field, string title, int? condField, bool forceDialogue, string key, bool forceReload = false)
        {
            if (_rom == null || _visualScriptContentHost == null || _visualScriptCommitting) return;
            if (!forceReload && key == _loadedVisualScriptKey && _visualScriptContentHost.Controls.OfType<Form>().Any())
                return;

            try
            {
                var form = Legacy.MicroEditor.CreateEditorForm(
                    _rom,
                    kind,
                    field,
                    title,
                    _currentMapOffset,
                    condField,
                    forceDialogue,
                    null,
                    onCommitted: () =>
                    {
                        _visualScriptCommitting = true;
                        try
                        {
                            _dirty = true;
                            RescanQuestsAndFlags();
                            RefreshMapKeepingPending();
                            statusLabel.Text = $"Saved Visual Script changes at {DateTime.Now:T} (unsaved ROM).";
                        }
                        finally
                        {
                            _visualScriptCommitting = false;
                        }
                    },
                    visualSequenceOnly: true,
                    onScriptEditSelect: OpenVisualScriptMenuChoice,
                    onStepPreviewChanged: preview =>
                    {
                        _visualScriptStepPreview = preview;
                        if (preview is { Kind: Legacy.VisualScriptPreviewKind.WarpToMap } && _game != null)
                        {
                            int targetVarIdx = preview.Variation > 0 ? preview.Variation - 1 : 0;
                            bool sameMap = _currentEntry != null
                                && _currentEntry.Zone == preview.Zone
                                && _currentEntry.Area == preview.Area
                                && _variantIndex == targetVarIdx;
                            if (!sameMap)
                            {
                                _visualScriptPreviewNavigating = true;
                                try
                                {
                                    GoToWarp(new WarpTarget(preview.Zone, preview.Area, preview.Variation, (int)preview.TargetX, (int)preview.TargetY));
                                }
                                finally
                                {
                                    _visualScriptPreviewNavigating = false;
                                }
                            }
                            else
                            {
                                CenterMapOn((int)preview.TargetX, (int)preview.TargetY);
                            }
                        }
                        mapPictureBox.Invalidate();
                    });

                if (form == null)
                {
                    ShowVisualScriptMessage("Could not load a visual script for the selected item.");
                    return;
                }

                while (_visualScriptContentHost.Controls.Count > 0)
                    _visualScriptContentHost.Controls[0].Dispose();

                form.TopLevel = false;
                form.FormBorderStyle = FormBorderStyle.None;
                form.MinimumSize = Size.Empty;
                form.Dock = DockStyle.Fill;

                _visualScriptContentHost.Controls.Add(form);
                form.Show();
                _loadedVisualScriptKey = key;
                if (_visualScriptEditMenuBtn != null)
                    _visualScriptEditMenuBtn.Visible = false;
                if (_visualScriptTitleLabel != null) _visualScriptTitleLabel.Text = title;
                string condArg = condField is > 0 ? $" --cond-field=0x{condField.Value:X}" : "";
                string dlgArg = forceDialogue && kind == "enemy" ? " --dialogue" : "";
                _activeVisualMicroArgs = $"--kind={kind} --field=0x{field:X} --title=\"{title.Replace('"', '\'')}\"{condArg}{dlgArg}";
            }
            catch (Exception ex)
            {
                ShowVisualScriptMessage($"Could not load Visual Script:\r\n{ex.Message}");
            }
        }

        private void BuildMapScriptsMenu()
        {
            _mapNameScriptItem.Click += (_, _) => EditMapScript(MapNameScriptOffset);
            _musicScriptItem.Click += (_, _) => EditMapScript(MusicScriptOffset);
            _variationScriptItem.Click += (_, _) => EditMapScript(VariationScriptOffset);
            _enterScriptItem.Click += (_, _) => EditMapScript(EnterScriptOffset);
            _leaveScriptItem.Click += (_, _) => EditMapScript(LeaveScriptOffset);
            _mapScriptsButton.DropDownItems.AddRange([_mapNameScriptItem, _musicScriptItem, _variationScriptItem, _enterScriptItem, _leaveScriptItem, new ToolStripSeparator(), _mode5JumpsMenu]);
            _mapScriptsButton.ToolTipText = "The scripts this map runs for map name, music, variation selection, entering, and leaving";
            BuildMapScriptsTab();
            BuildVisualScriptTab();
            int addTrigIdx = viewportToolStrip.Items.IndexOf(toolStrip_AddTrigger);
            _addSavePointButton.Click += toolStrip_AddSavePoint_Click;
            _addScouterLogButton.Click += toolStrip_AddScouterLog_Click;
            _addWarpButton.Click += toolStrip_AddWarp_Click;
            viewportToolStrip.Items.Insert(addTrigIdx + 1, _addWarpButton);
            viewportToolStrip.Items.Insert(addTrigIdx + 2, _addSavePointButton);
            viewportToolStrip.Items.Insert(addTrigIdx + 3, _addScouterLogButton);
            viewportToolStrip.Items.Insert(addTrigIdx + 4, _incomingWarpsButton);
            viewportToolStrip.Items.Insert(addTrigIdx + 5, _outgoingWarpsButton);
            _pickCoordsButton.CheckedChanged += (_, _) =>
            {
                if (_pickCoordsButton.Checked)
                    statusLabel.Text = "Pick X/Y active: click anywhere on the map to mark X, Y.";
                UpdateResizeCursor(Point.Empty);
            };
            viewportToolStrip.Items.Insert(addTrigIdx + 6, _pickCoordsButton);
            viewportToolStrip.Items.Insert(addTrigIdx + 7, _pickedCoordsMenu);
            viewportToolStrip.Items.Insert(addTrigIdx + 8, _cursorCoordsLabel);
            _inGameViewButton.CheckedChanged += (_, _) =>
            {
                mapPictureBox.Invalidate();
                statusLabel.Text = _inGameViewButton.Checked ? "In-Game View: editor overlays hidden." : "Editor View: overlays shown.";
            };
            _zoomOutButton.Click += (_, _) => StepZoom(-1);
            _zoomResetButton.Click += (_, _) => SetZoom(1f);
            _zoomInButton.Click += (_, _) => StepZoom(1);
            viewportToolStrip.Items.Insert(addTrigIdx + 9, new ToolStripSeparator());
            viewportToolStrip.Items.Insert(addTrigIdx + 10, _inGameViewButton);
            viewportToolStrip.Items.Insert(addTrigIdx + 11, new ToolStripSeparator());
            viewportToolStrip.Items.Insert(addTrigIdx + 12, _zoomOutButton);
            viewportToolStrip.Items.Insert(addTrigIdx + 13, _zoomResetButton);
            viewportToolStrip.Items.Insert(addTrigIdx + 14, _zoomInButton);
            var legacyBtn = new ToolStripDropDownButton("Legacy Scripts") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Open Legacy script/dialogue editor inside Dragon Radar" };
            legacyBtn.DropDownOpening += (_, _) => PopulateLegacyToolbarMenu(legacyBtn);
            var tiledBtn = new ToolStripDropDownButton("Tiled") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Export or import this map with Tiled (.tmx + .png + tileset)" };
            tiledBtn.DropDownItems.Add("Export Map to Tiled (.tmx + .png)...", null, (_, _) => ExportCurrentMapToTiled());
            tiledBtn.DropDownItems.Add("Import Map from Tiled (.tmx)...", null, (_, _) => ImportCurrentMapFromTiled());
            tiledBtn.DropDownItems.Add("Smart PNG to BG Layers...", null, (_, _) => OpenSmartPngImporter());
            tiledBtn.DropDownItems.Add(new ToolStripSeparator());
            tiledBtn.DropDownItems.Add("Export Current Map BG0-BG3 PNGs...", null, (_, _) => ExportCurrentMapBgLayers());
            tiledBtn.DropDownItems.Add("Export All Areas (BG0-BG3 PNGs)...", null, (_, _) => ExportAllAreasBgLayers());
            tiledBtn.DropDownItems.Add(new ToolStripSeparator());
            tiledBtn.DropDownItems.Add("Export BG Palette (.pal)...", null, (_, _) => ExportPalettePal(isObj: false));
            tiledBtn.DropDownItems.Add("Export OBJ Palette (.pal)...", null, (_, _) => ExportPalettePal(isObj: true));
            tiledBtn.DropDownItems.Add("Export BG & OBJ Palettes (.pal)...", null, (_, _) => ExportBothPalettesPal());
            viewportToolStrip.Items.Insert(addTrigIdx + 15, new ToolStripSeparator());
            viewportToolStrip.Items.Insert(addTrigIdx + 16, legacyBtn);
            viewportToolStrip.Items.Insert(addTrigIdx + 17, tiledBtn);
            UpdateMapScriptsMenu();
        }

        private int MapScriptPointer(int offset)
        {
            if (_rom == null || CurrentMapEntryAddress() is not int entry) return 0;
            _rom.PushPosition(entry + offset);
            uint p = (uint)_rom.ReadInt();
            _rom.PopPosition();
            return p is >= 0x08000000 and < 0x0A000000 ? (int)(p & 0x01FFFFFF) : 0;
        }

        private uint MapScriptRawValue(int offset)
        {
            if (_rom == null || CurrentMapEntryAddress() is not int entry) return 0;
            _rom.PushPosition(entry + offset);
            uint raw = (uint)_rom.ReadInt();
            _rom.PopPosition();
            return raw;
        }

        private void UpdateMapScriptsMenu()
        {
            bool open = _rom != null && _currentEntry != null;
            _mapScriptsButton.Enabled = open;
            string State(int offset, bool canBeStaticId = false)
            {
                if (!open) return "";
                if (MapScriptPointer(offset) is int p and > 0)
                    return $"  (0x{0x08000000 | p:X8})";
                if (canBeStaticId)
                    return $"  (static ID {MapScriptRawValue(offset)})";
                return "  (none -- add one)";
            }
            _mapNameScriptItem.Text = "Map name script..." + State(MapNameScriptOffset, canBeStaticId: true);
            _musicScriptItem.Text = "Music script..." + State(MusicScriptOffset, canBeStaticId: true);
            _variationScriptItem.Text = "Variation script..." + State(VariationScriptOffset);
            _enterScriptItem.Text = "When entering this map..." + State(EnterScriptOffset);
            _leaveScriptItem.Text = "When leaving this map..." + State(LeaveScriptOffset);

            foreach (var b in new[] { _tabMapNameBtn, _tabMusicBtn, _tabVariationBtn, _tabEntryBtn, _tabLeaveBtn })
                if (b != null) b.Enabled = open;
            if (_tabMapNameLbl != null) _tabMapNameLbl.Text = open ? State(MapNameScriptOffset, canBeStaticId: true).Trim() : "(no map open)";
            if (_tabMapScriptLbl != null)
            {
                _tabMapScriptLbl.Text = open && _currentEntry != null
                    ? (_currentEntry.MapScripts > 0 ? $"0x{0x08000000 | _currentEntry.MapScripts:X8} ({_currentEntry.ScriptCount} entries)" : "(none)")
                    : "(no map open)";
            }
            if (_tabMusicLbl != null) _tabMusicLbl.Text = open ? State(MusicScriptOffset, canBeStaticId: true).Trim() : "(no map open)";
            if (_tabVariationLbl != null) _tabVariationLbl.Text = open ? State(VariationScriptOffset).Trim() : "(no map open)";
            if (_tabEntryLbl != null) _tabEntryLbl.Text = open ? State(EnterScriptOffset).Trim() : "(no map open)";
            if (_tabLeaveLbl != null) _tabLeaveLbl.Text = open ? State(LeaveScriptOffset).Trim() : "(no map open)";

            _suppressMapTabEvents = true;
            try
            {
                uint rawName = open ? MapScriptRawValue(MapNameScriptOffset) : 0;
                uint rawMusic = open ? MapScriptRawValue(MusicScriptOffset) : 0;
                if (_tabMapNameIdNud != null)
                {
                    _tabMapNameIdNud.Enabled = open;
                    _tabMapNameIdNud.Value = open && rawName < 0x08000000 ? Math.Clamp((int)rawName, 0, 65535) : 0;
                }
                if (_tabMapNameIdApplyBtn != null) _tabMapNameIdApplyBtn.Enabled = open;
                if (_tabMusicIdNud != null)
                {
                    _tabMusicIdNud.Enabled = open;
                    _tabMusicIdNud.Value = open && rawMusic < 0x08000000 ? Math.Clamp((int)rawMusic, 0, 255) : 0;
                }
                if (_tabMusicIdApplyBtn != null) _tabMusicIdApplyBtn.Enabled = open;
                if (_tabCombatEnabledCheck != null)
                {
                    _tabCombatEnabledCheck.Enabled = open;
                    _tabCombatEnabledCheck.Checked = open && _currentEntry != null && (_currentEntry.Flags & 1) != 0;
                }
                if (open && rawName < 0x08000000)
                    RefreshMapNameTextPreview((int)rawName);
                else if (_tabMapNameTextBox != null && _tabMapNameTextApplyBtn != null)
                {
                    _tabMapNameTextBox.Text = open ? "(dynamic script)" : "";
                    _tabMapNameTextBox.Enabled = false;
                    _tabMapNameTextApplyBtn.Enabled = false;
                }
            }
            finally { _suppressMapTabEvents = false; }

            UpdateIncomingWarpsMenu();
            _pickedMapPoint = null;
            UpdatePickedCoordsMenu();
        }

        private void RefreshMapNameTextPreview(int nameId)
        {
            if (_tabMapNameTextBox == null || _tabMapNameTextApplyBtn == null) return;
            if (_rom == null || !DrGero.Engine.GameText.IsSupported(_rom))
            {
                _tabMapNameTextBox.Text = "";
                _tabMapNameTextBox.Enabled = false;
                _tabMapNameTextApplyBtn.Enabled = false;
                return;
            }
            int count = DrGero.Engine.GameText.Count(_rom);
            if (nameId >= 0 && nameId < count)
            {
                _tabMapNameTextBox.Text = DrGero.Engine.GameText.Read(_rom, nameId);
                _tabMapNameTextBox.Enabled = true;
                _tabMapNameTextApplyBtn.Enabled = true;
            }
            else
            {
                _tabMapNameTextBox.Text = "";
                _tabMapNameTextBox.Enabled = false;
                _tabMapNameTextApplyBtn.Enabled = false;
            }
        }

        private void ApplyMapNameId()
        {
            if (_rom == null || _currentEntry == null || _tabMapNameIdNud == null || CurrentMapEntryAddress() is not int entry) return;
            int id = (int)_tabMapNameIdNud.Value;
            _rom.PatchInt32(entry + MapNameScriptOffset, id);
            _currentEntry.RefreshFrom(_rom, entry);
            if (DrGero.Engine.GameText.IsSupported(_rom) && id >= 0 && id < DrGero.Engine.GameText.Count(_rom))
            {
                _currentEntry.Name = DrGero.Engine.GameText.Read(_rom, id);
                if (mapTreeView.SelectedNode != null)
                    mapTreeView.SelectedNode.Text = $"Z{_currentEntry.Zone}A{_currentEntry.Area}v{_currentEntry.Variation}: {_currentEntry.Name}";
            }
            _dirty = true;
            UpdateMapScriptsMenu();
            statusLabel.Text = $"Updated Map Name ID to {id} (unsaved).";
        }

        private void ApplyMapNameText()
        {
            if (_rom == null || _currentEntry == null || _tabMapNameIdNud == null || _tabMapNameTextBox == null) return;
            if (!DrGero.Engine.GameText.IsSupported(_rom)) return;
            int id = (int)_tabMapNameIdNud.Value;
            if (id < 0 || id >= DrGero.Engine.GameText.Count(_rom)) return;
            string text = _tabMapNameTextBox.Text;
            DrGero.Engine.GameText.Write(_rom, id, text);
            if (_currentEntry.MapNameIndex == (uint)id)
            {
                _currentEntry.Name = text;
                if (mapTreeView.SelectedNode != null)
                    mapTreeView.SelectedNode.Text = $"Z{_currentEntry.Zone}A{_currentEntry.Area}v{_currentEntry.Variation}: {_currentEntry.Name}";
            }
            _dirty = true;
            statusLabel.Text = $"Saved Map Name text for ID {id} (unsaved).";
        }

        private void ApplyMusicId()
        {
            if (_rom == null || _currentEntry == null || _tabMusicIdNud == null || CurrentMapEntryAddress() is not int entry) return;
            int id = (int)_tabMusicIdNud.Value;
            _rom.PatchInt32(entry + MusicScriptOffset, id);
            _currentEntry.RefreshFrom(_rom, entry);
            _dirty = true;
            UpdateMapScriptsMenu();
            statusLabel.Text = $"Updated Music ID to {id} (unsaved).";
        }

        private void ApplyCombatEnabledFlag()
        {
            if (_suppressMapTabEvents || _rom == null || _currentEntry == null || _tabCombatEnabledCheck == null || CurrentMapEntryAddress() is not int entry) return;
            uint newFlags = _tabCombatEnabledCheck.Checked ? (_currentEntry.Flags | 1u) : (_currentEntry.Flags & ~1u);
            _rom.PatchInt32(entry + 8, (int)newFlags);
            _currentEntry.RefreshFrom(_rom, entry);
            _dirty = true;
            statusLabel.Text = $"Updated Combat Enabled to {(_tabCombatEnabledCheck.Checked ? "ON (Flags = 1)" : "OFF (Flags = 0)")} (unsaved).";
        }

        private async void EditMapScript(int offset)
        {
            if (_rom == null || _currentEntry == null || CurrentMapEntryAddress() is not int entry) return;
            string when = offset switch
            {
                MapNameScriptOffset => "map name",
                MusicScriptOffset => "music",
                VariationScriptOffset => "variation",
                EnterScriptOffset => "enter",
                _ => "leave",
            };
            string title = $"Z{_currentEntry.Zone} A{_currentEntry.Area} {when} script";
            await LaunchLegacyForSelectedEntity($"--kind=script --field=0x{entry + offset:X} --title=\"{title}\"");
        }

        private sealed record IncomingWarpSource(
            MapEntry SourceMap,
            Entity? SourceEntity,
            string Label,
            int ScriptFieldAddress = 0,
            string? ScriptTitle = null);

        private ROM? _incomingCacheRom;
        private bool _incomingCacheDirty;
        private sealed record OutgoingWarpTarget(
            int TargetZone,
            int TargetArea,
            int TargetVariation,
            int TargetX,
            int TargetY,
            Entity? SourceEntity,
            string Label,
            int ScriptFieldAddress = 0,
            string ScriptTitle = "");

        private Dictionary<(int Zone, int Area), List<IncomingWarpSource>> _incomingCache = new();
        private sealed record Mode5JumpEntry(MapEntry SourceMap, int TargetAddress, int PointerFieldOffset, string Label);
        private Dictionary<(int Zone, int Area), List<OutgoingWarpTarget>> _outgoingCache = new();
        private List<Mode5JumpEntry> _mode5JumpsCache = [];

        private static string MapWarpOpcodeName(int stepIndex) => stepIndex switch
        {
            35 => "LoadMapWithSpawns",
            36 => "LoadMapNoSpawns",
            38 => "WarpToMapWithSpawns",
            39 => "WarpToMapNoSpawns",
            _ => $"Op{stepIndex}"
        };

        private List<(int StepIndex, int Zone, int Area, int Variation, int X, int Y)> ExtractScriptMapWarps(int address, bool isDialog)
        {
            var results = new List<(int, int, int, int, int, int)>();
            if (_rom == null || address <= 0 || address >= _rom.Length) return results;
            var scripts = new List<byte[]>();
            try
            {
                if (!isDialog)
                {
                    scripts.Add(_rom.ReadBytesAt(address, Math.Min(512, _rom.Length - address)));
                }
                else
                {
                    var visitedTables = new HashSet<int>();
                    var pendingTables = new Queue<int>();
                    pendingTables.Enqueue(address);
                    while (pendingTables.Count > 0)
                    {
                        int tblAddr = pendingTables.Dequeue();
                        if (tblAddr <= 0 || tblAddr >= _rom.Length || !visitedTables.Add(tblAddr)) continue;
                        if (DrGero.Quests.DialogTableReader.Read(_rom, tblAddr, out _) is { } table)
                        {
                            foreach (var slot in table)
                            {
                                if (slot.Line is { Kind: DrGero.Quests.DialogLineKind.Script })
                                    scripts.Add(slot.Line.ScriptBytes);
                                else if (slot.RawEntry != null && slot.JumpTarget > 0)
                                    pendingTables.Enqueue(slot.JumpTarget);
                            }
                        }
                        else
                        {
                            foreach (var l in DrGero.Quests.DialogReader.Read(_rom, tblAddr).Lines)
                            {
                                if (l.Kind == DrGero.Quests.DialogLineKind.Script)
                                    scripts.Add(l.ScriptBytes);
                                else if (l.Kind == DrGero.Quests.DialogLineKind.Jump && l.TargetSequenceAddress > 0)
                                    pendingTables.Enqueue(l.TargetSequenceAddress);
                            }
                        }
                    }
                }
            }
            catch { return results; }

            foreach (var bytes in scripts)
            {
                var pushed = new List<long>();
                foreach (var ins in DrGero.Quests.InstructionDecoder.Decode(bytes))
                {
                    if (ins.Opcode is 0x00 or 0x01 or 0x1D) { pushed.AddRange(ins.Args); continue; }
                    if (ins.Opcode == 0x06 && pushed.Count >= 1) { pushed[^1] = -pushed[^1]; continue; }
                    if (ins.Opcode is 0x07 or 0x08 or 0x09 && pushed.Count >= 2)
                    {
                        long r = pushed[^1], l = pushed[^2];
                        pushed.RemoveRange(pushed.Count - 2, 2);
                        pushed.Add(ins.Opcode == 0x07 ? l + r : ins.Opcode == 0x08 ? l - r : l * r);
                        continue;
                    }
                    if (ins.Opcode == 0x02 && ins.StepIndex is 35 or 36 or 38 or 39 && pushed.Count >= 5)
                    {
                        var a = pushed.Skip(pushed.Count - 5).ToArray();
                        var item = ((int)ins.StepIndex.Value, (int)a[0], (int)a[1], (int)a[2], (int)a[3], (int)a[4]);
                        if (!results.Contains(item)) results.Add(item);
                    }
                    pushed.Clear();
                }
            }
            return results;
        }

        private void RebuildIncomingWarpsCache()
        {
            _incomingCache = new();
            _outgoingCache = new();
            _mode5JumpsCache = [];
            var seenMode5Tables = new HashSet<int>();
            void ScanMode5(MapEntry srcMap, int tblAddr, string prefix)
            {
                if (_rom == null || tblAddr <= 0 || tblAddr >= _rom.Length || !seenMode5Tables.Add(tblAddr)) return;
                try
                {
                    if (DrGero.Quests.DialogTableReader.Read(_rom, tblAddr, out _) is { } tbl)
                    {
                        for (int si = 0; si < tbl.Count; si++)
                        {
                            var slot = tbl[si];
                            if (slot.RawEntry != null && slot.JumpTarget > 0 && slot.EntryOffset > 0)
                            {
                                _mode5JumpsCache.Add(new Mode5JumpEntry(
                                    srcMap,
                                    slot.JumpTarget,
                                    slot.EntryOffset + 4,
                                    $"{prefix} (step {si}) -> 0x{0x08000000 | slot.JumpTarget:X8}"));
                                ScanMode5(srcMap, slot.JumpTarget, $"{prefix} -> 0x{0x08000000 | slot.JumpTarget:X8}");
                            }
                        }
                        return;
                    }
                    // Fallback: scan raw 4-byte entry pointers up to END so a single unreadable step doesn't hide Mode 5 jumps.
                    for (int si = 0; si < 256 && tblAddr + si * 4 + 4 <= _rom.Length; si++)
                    {
                        uint v = BitConverter.ToUInt32(_rom.ReadBytesAt(tblAddr + si * 4, 4), 0);
                        int entry = (int)(v & 0x00FFFFFF);
                        if ((v >> 24) != 0x08 || entry + 8 > _rom.Length) break;
                        byte[] entryBytes = _rom.ReadBytesAt(entry, 8);
                        byte mode = entryBytes[2];
                        if (mode > 5) break;
                        if (mode == 5)
                        {
                            uint tgtPtr = BitConverter.ToUInt32(entryBytes, 4);
                            int tgt = (tgtPtr >> 24) == 0x08 ? (int)(tgtPtr & 0x00FFFFFF) : 0;
                            if (tgt > 0)
                            {
                                _mode5JumpsCache.Add(new Mode5JumpEntry(
                                    srcMap,
                                    tgt,
                                    entry + 4,
                                    $"{prefix} (step {si}) -> 0x{0x08000000 | tgt:X8}"));
                                ScanMode5(srcMap, tgt, $"{prefix} -> 0x{0x08000000 | tgt:X8}");
                            }
                        }
                    }
                }
                catch { }
            }
            _incomingCacheRom = _rom;
            _incomingCacheDirty = _dirty;
            if (_rom == null || _game == null) return;

            void Add(int tz, int ta, IncomingWarpSource src)
            {
                if (!_incomingCache.TryGetValue((tz, ta), out var list))
                    _incomingCache[(tz, ta)] = list = [];
                list.Add(src);
            }

            void AddOut(int sz, int sa, OutgoingWarpTarget dst)
            {
                if (!_outgoingCache.TryGetValue((sz, sa), out var list))
                    _outgoingCache[(sz, sa)] = list = [];
                list.Add(dst);
            }

            int mapTableBase = _game.Config.MapEntriesOffset;
            for (int mi = 0; mi < _game.MapEntries.Count; mi++)
            {
                var m = _game.MapEntries[mi];
                int entryAddr = mapTableBase + mi * MapEntry.RecordSize;
                string mapTag = $"Z{m.Zone} A{m.Area}";

                // 1. Triggers (doors/edges + script/dialog warps)
                foreach (var ent in EntityReader.ReadMapTriggers(_rom, m))
                {
                    if (ReadDoorWarp(ent, m) is { } door)
                    {
                        string kind = door.Edge ? "Map edge" : "Door / warp";
                        Add(door.Zone, door.Area, new IncomingWarpSource(
                            m, ent, $"{kind} from {mapTag} -> ({door.X}, {door.Y})"));
                        AddOut(m.Zone, m.Area, new OutgoingWarpTarget(
                            door.Zone, door.Area, door.Variation, door.X, door.Y, ent,
                            $"{kind} -> Z{door.Zone} A{door.Area} ({door.X}, {door.Y})"));
                        continue;
                    }
                    int rec = TriggerRecordAddress(ent, m);
                    if (rec <= 0 || ResolveTriggerScriptPayload(ent, m) is not { } payload) continue;
                    _rom.PushPosition(rec);
                    uint handler = (uint)_rom.ReadInt();
                    _rom.PopPosition();
                    bool isDialog = handler != TriggerScriptHandler;
                    if (isDialog) ScanMode5(m, payload.ScriptAddress, $"{mapTag} Trigger");
                    foreach (var w in ExtractScriptMapWarps(payload.ScriptAddress, isDialog))
                    {
                        string op = MapWarpOpcodeName(w.StepIndex);
                        int fieldAddr = isDialog ? 0 : rec + 0x10;
                        Add(w.Zone, w.Area, new IncomingWarpSource(
                            m, ent, $"{mapTag} Trigger: {op} -> ({w.X}, {w.Y})",
                            fieldAddr, $"{mapTag} trigger script"));
                        AddOut(m.Zone, m.Area, new OutgoingWarpTarget(
                            w.Zone, w.Area, w.Variation, w.X, w.Y, ent,
                            $"Trigger: {op} -> Z{w.Zone} A{w.Area} ({w.X}, {w.Y})",
                            fieldAddr, $"{mapTag} trigger script"));
                    }
                }

                // 2. Map Entry / Exit / Variation scripts
                foreach (var (ptr, off, label) in new[] {
                    (m.EntryScript, EnterScriptOffset, "Enter script"),
                    (m.ExitScript, LeaveScriptOffset, "Exit script"),
                    (m.VariationScript, 0x28, "Variation script") })
                {
                    if (ptr <= 0) continue;
                    foreach (var w in ExtractScriptMapWarps(ptr, false))
                    {
                        string op = MapWarpOpcodeName(w.StepIndex);
                        Add(w.Zone, w.Area, new IncomingWarpSource(
                            m, null, $"{mapTag} {label}: {op} -> ({w.X}, {w.Y})",
                            entryAddr + off, $"{mapTag} {label}"));
                        AddOut(m.Zone, m.Area, new OutgoingWarpTarget(
                            w.Zone, w.Area, w.Variation, w.X, w.Y, null,
                            $"{label}: {op} -> Z{w.Zone} A{w.Area} ({w.X}, {w.Y})",
                            entryAddr + off, $"{mapTag} {label}"));
                    }
                }

                // 3. Enemies / Characters with RunScriptFunc or RunDialogFunc
                foreach (var ent in EntityReader.ReadMapScripts(_rom, m, _game.Config))
                {
                    if (ent.Kind is not (EntityKind.Enemy or EntityKind.Character) || ent.SourceAddress <= 0) continue;
                    int actionObj = EnemyRecords.ActionObject(_rom, ent.SourceAddress);
                    if (actionObj <= 0 || actionObj + 8 > _rom.Length) continue;
                    int func = BitConverter.ToInt32(_rom.ReadBytesAt(actionObj, 4), 0);
                    if (func is not (EnemyRecords.RunScriptFunc or EnemyRecords.RunDialogFunc)) continue;
                    uint ptr = (uint)BitConverter.ToInt32(_rom.ReadBytesAt(actionObj + 4, 4), 0);
                    if (ptr is < 0x08000000 or >= 0x0A000000) continue;
                    int addr = (int)(ptr & 0x01FFFFFF);
                    bool isDialog = func == EnemyRecords.RunDialogFunc;
                    if (isDialog) ScanMode5(m, addr, $"{mapTag} {ent.Kind}");
                    foreach (var w in ExtractScriptMapWarps(addr, isDialog))
                    {
                        string op = MapWarpOpcodeName(w.StepIndex);
                        int fieldAddr = isDialog ? 0 : actionObj + 4;
                        Add(w.Zone, w.Area, new IncomingWarpSource(
                            m, ent, $"{mapTag} {ent.Kind}: {op} -> ({w.X}, {w.Y})",
                            fieldAddr, $"{mapTag} {ent.Kind} script"));
                        AddOut(m.Zone, m.Area, new OutgoingWarpTarget(
                            w.Zone, w.Area, w.Variation, w.X, w.Y, ent,
                            $"{ent.Kind}: {op} -> Z{w.Zone} A{w.Area} ({w.X}, {w.Y})",
                            fieldAddr, $"{mapTag} {ent.Kind} script"));
                    }
                }
            }
        }

        private void UpdateIncomingWarpsMenu()
        {
            bool open = _rom != null && _currentEntry != null && _game != null;
            _incomingWarpsButton.Enabled = open;
            _incomingWarpsButton.DropDownItems.Clear();
            _outgoingWarpsButton.Enabled = open;
            _outgoingWarpsButton.DropDownItems.Clear();
            if (!open)
            {
                _incomingWarpsButton.Text = "Incoming (0)";
                _outgoingWarpsButton.Text = "Outgoing (0)";
                return;
            }
            if (_incomingCacheRom != _rom || _incomingCacheDirty != _dirty)
                RebuildIncomingWarpsCache();

            var key = (_currentEntry!.Zone, _currentEntry.Area);
            _incomingCache.TryGetValue(key, out var list);
            list ??= [];
            _incomingWarpsButton.Text = $"Incoming ({list.Count})";

            if (list.Count == 0)
            {
                _incomingWarpsButton.DropDownItems.Add(new ToolStripMenuItem("No scripts or warps point to this map.") { Enabled = false });
            }
            else
            {
                foreach (var src in list)
                {
                    var item = new ToolStripMenuItem(src.Label);
                    if (src.ScriptFieldAddress > 0)
                    {
                        var goItem = new ToolStripMenuItem("Go to source map");
                        goItem.Click += (_, _) => GoToIncomingSource(src);
                        var editItem = new ToolStripMenuItem("Open source script in Legacy...");
                        editItem.Click += async (_, _) =>
                            await LaunchLegacyForSelectedEntity($"--kind=script --field=0x{src.ScriptFieldAddress:X} --title=\"{src.ScriptTitle}\"");
                        item.DropDownItems.Add(goItem);
                        item.DropDownItems.Add(editItem);
                    }
                    else
                    {
                        item.Click += (_, _) => GoToIncomingSource(src);
                    }
                    _incomingWarpsButton.DropDownItems.Add(item);
                }
            }

            _outgoingCache.TryGetValue(key, out var outList);
            outList ??= [];
            _outgoingWarpsButton.Text = $"Outgoing ({outList.Count})";

            if (outList.Count == 0)
            {
                _outgoingWarpsButton.DropDownItems.Add(new ToolStripMenuItem("No scripts or warps leave this map.") { Enabled = false });
            }
            else
            {
                foreach (var dst in outList)
                {
                    var item = new ToolStripMenuItem(dst.Label);
                    var goItem = new ToolStripMenuItem("Go to destination map");
                    goItem.Click += (_, _) => GoToOutgoingDestination(dst);
                    item.DropDownItems.Add(goItem);

                    if (dst.SourceEntity is { } srcEnt)
                    {
                        var selItem = new ToolStripMenuItem("Select on this map");
                        selItem.Click += (_, _) =>
                        {
                            for (int i = 0; i < _currentEntities.Count; i++)
                            {
                                var e = _currentEntities[i];
                                if (e.Kind == srcEnt.Kind && e.SourceAddress == srcEnt.SourceAddress)
                                {
                                    SelectEntity(i);
                                    CenterMapOn(e.X, e.Y);
                                    break;
                                }
                            }
                        };
                        item.DropDownItems.Add(selItem);
                    }

                    if (dst.ScriptFieldAddress > 0)
                    {
                        var editItem = new ToolStripMenuItem("Open script in Legacy...");
                        editItem.Click += async (_, _) =>
                            await LaunchLegacyForSelectedEntity($"--kind=script --field=0x{dst.ScriptFieldAddress:X} --title=\"{dst.ScriptTitle}\"");
                        item.DropDownItems.Add(editItem);
                    }

                    _outgoingWarpsButton.DropDownItems.Add(item);
                }
            }

            _mode5JumpsMenu.DropDownItems.Clear();
            _mode5JumpsMenu.Text = $"Mode 5 Jumps ({_mode5JumpsCache.Count})";
            if (_tabJumpLbl != null) _tabJumpLbl.Text = $"Modify Jump 3 (Mode 5 Jumps: {_mode5JumpsCache.Count})";
            if (_tabJumpList != null)
            {
                _tabJumpList.BeginUpdate();
                _tabJumpList.Items.Clear();
                foreach (var jmp in _mode5JumpsCache)
                    _tabJumpList.Items.Add(jmp.Label);
                _tabJumpList.EndUpdate();
                if (_tabJumpEditBtn != null)
                    _tabJumpEditBtn.Enabled = _tabJumpList.SelectedIndex >= 0 && _tabJumpList.SelectedIndex < _mode5JumpsCache.Count;
            }
            if (_mode5JumpsCache.Count == 0)
            {
                _mode5JumpsMenu.DropDownItems.Add(new ToolStripMenuItem("No Mode 5 jumps found.") { Enabled = false });
            }
            else
            {
                foreach (var jmp in _mode5JumpsCache)
                {
                    var jItem = new ToolStripMenuItem(jmp.Label);
                    jItem.Click += async (_, _) =>
                        await LaunchLegacyForSelectedEntity($"--kind=dialog --field=0x{jmp.PointerFieldOffset:X} --title=\"Mode 5 Jump 0x{0x08000000 | jmp.TargetAddress:X8}\"");
                    _mode5JumpsMenu.DropDownItems.Add(jItem);
                }
            }
        }

        private void GoToOutgoingDestination(OutgoingWarpTarget dst)
        {
            if (_game == null) return;
            var dest = _game.MapEntries.FirstOrDefault(e => e.Zone == dst.TargetZone && e.Area == dst.TargetArea);
            var node = dest == null ? null : FindMapNode(mapTreeView.Nodes, dest);
            if (dest == null || node == null)
            {
                statusLabel.Text = $"This warp goes to Z{dst.TargetZone} A{dst.TargetArea}, which isn't a map in this ROM.";
                return;
            }
            _variantEntry = dest;
            _variantIndex = dst.TargetVariation > 0 ? dst.TargetVariation - 1 : 0;
            mainViewTabControl.SelectedTab = mapViewerTabPage;
            if (mapTreeView.SelectedNode == node) mapTreeView_AfterSelect(this, new TreeViewEventArgs(node));
            else mapTreeView.SelectedNode = node;
            node.EnsureVisible();

            CenterMapOn(dst.TargetX, dst.TargetY);
            statusLabel.Text = $"Jumped to Z{dst.TargetZone} A{dst.TargetArea} ({dst.TargetX}, {dst.TargetY}).";
        }

        private void GoToIncomingSource(IncomingWarpSource src)
        {
            if (_game == null) return;
            var node = FindMapNode(mapTreeView.Nodes, src.SourceMap);
            if (node == null)
            {
                statusLabel.Text = $"Couldn't find Z{src.SourceMap.Zone} A{src.SourceMap.Area} in the map tree.";
                return;
            }
            _variantEntry = src.SourceMap;
            _variantIndex = Math.Max(0, src.SourceMap.Variation - 1);
            mainViewTabControl.SelectedTab = mapViewerTabPage;
            if (mapTreeView.SelectedNode == node) mapTreeView_AfterSelect(this, new TreeViewEventArgs(node));
            else mapTreeView.SelectedNode = node;
            node.EnsureVisible();

            if (src.SourceEntity is { } targetEnt)
            {
                for (int i = 0; i < _currentEntities.Count; i++)
                {
                    var e = _currentEntities[i];
                    if (e.Kind == targetEnt.Kind && e.SourceAddress == targetEnt.SourceAddress)
                    {
                        _selectedIndex = i;
                        CenterMapOn(e.X, e.Y);
                        UpdatePropertiesPanel();
                        mapPictureBox.Invalidate();
                        break;
                    }
                }
            }
            statusLabel.Text = $"Jumped to incoming source: {src.Label}";
        }

        private void UpdatePickedCoordsMenu()
        {
            _pickedCoordsMenu.DropDownItems.Clear();
            if (_pickedMapPoint is not Point pt || _currentEntry == null)
            {
                _pickedCoordsMenu.Text = "Point: (none)";
                _pickedCoordsMenu.Enabled = false;
                return;
            }

            int x = pt.X, y = pt.Y;
            int z = _currentEntry.Zone, a = _currentEntry.Area, v = Math.Max(1, (int)_currentEntry.Variation);
            _pickedCoordsMenu.Text = $"Point: ({x}, {y})";
            _pickedCoordsMenu.Enabled = true;

            void AddCopy(string label, string text)
            {
                var item = new ToolStripMenuItem(label);
                item.Click += (_, _) =>
                {
                    Clipboard.SetText(text);
                    statusLabel.Text = $"Copied to clipboard: {text}";
                };
                _pickedCoordsMenu.DropDownItems.Add(item);
            }

            AddCopy($"Copy {x}, {y}", $"{x}, {y}");
            _pickedCoordsMenu.DropDownItems.Add(new ToolStripSeparator());
            AddCopy($"WarpToMapWithSpawns({z}, {a}, {v}, {x}, {y});", $"WarpToMapWithSpawns({z}, {a}, {v}, {x}, {y});");
            AddCopy($"WarpToMapNoSpawns({z}, {a}, {v}, {x}, {y});", $"WarpToMapNoSpawns({z}, {a}, {v}, {x}, {y});");
            AddCopy($"LoadMapWithSpawns({z}, {a}, {v}, {x}, {y});", $"LoadMapWithSpawns({z}, {a}, {v}, {x}, {y});");
            AddCopy($"LoadMapNoSpawns({z}, {a}, {v}, {x}, {y});", $"LoadMapNoSpawns({z}, {a}, {v}, {x}, {y});");
            _pickedCoordsMenu.DropDownItems.Add(new ToolStripSeparator());
            AddCopy($"WalkToPosition(0, {x}, {y});", $"WalkToPosition(0, {x}, {y});");
            AddCopy($"FlyToPosition(0, {x}, {y});", $"FlyToPosition(0, {x}, {y});");
            AddCopy($"SetCharPositionInstant(0, {x}, {y});", $"SetCharPositionInstant(0, {x}, {y});");
            _pickedCoordsMenu.DropDownItems.Add(new ToolStripSeparator());
            var clear = new ToolStripMenuItem("Clear point marker");
            clear.Click += (_, _) =>
            {
                _pickedMapPoint = null;
                UpdatePickedCoordsMenu();
                mapPictureBox.Invalidate();
            };
            _pickedCoordsMenu.DropDownItems.Add(clear);
        }

        private abstract record PreviewStep;
        private sealed record PreviewMoveStep(int CharId, int TargetX, int TargetY, bool Instant, bool Fly, bool Relative = false, bool Glide = false) : PreviewStep;
        private sealed record PreviewSpawnStep(int CharId, int X, int Y) : PreviewStep;
        private sealed record PreviewDespawnStep(int CharId) : PreviewStep;
        private sealed record PreviewWarpStep(int Zone, int Area, int Variation, int X, int Y) : PreviewStep;
        private sealed record PreviewPanStep(int X, int Y, int Speed) : PreviewStep;
        private sealed record PreviewPathSegment(int CharId, PointF From, PointF To, bool Fly);

        private sealed class PreviewCommandItem
        {
            public string Label { get; }
            public PreviewStep? Step { get; }
            public List<PreviewStep>? AllSteps { get; }

            public PreviewCommandItem(string label, PreviewStep? step, List<PreviewStep>? allSteps = null)
            {
                Label = label;
                Step = step;
                AllSteps = allSteps;
            }

            public override string ToString() => Label;
        }

        private List<PreviewStep> GetPreviewStepsForEntity(Entity entity)
        {
            if (entity.Kind is EntityKind.Character or EntityKind.Enemy)
            {
                var mapMoves = FindMapMovesForChar(entity.TypeId);
                if (mapMoves.Count > 0)
                    return mapMoves.Select(mr => (PreviewStep)mr.Step).ToList();
            }
            return ExtractPreviewSteps(entity);
        }

        private static string FormatPreviewStepLabel(int index, PreviewStep step) => step switch
        {
            PreviewMoveStep mv => mv.Instant
                ? $"{index}. SetCharPosition (Char {mv.CharId} -> {mv.TargetX}, {mv.TargetY})"
                : mv.Relative
                    ? $"{index}. WalkByOffset (Char {mv.CharId} += {mv.TargetX}, {mv.TargetY})"
                    : mv.Glide
                        ? $"{index}. GlideToPosition (Char {mv.CharId} -> {mv.TargetX}, {mv.TargetY})"
                        : mv.Fly
                            ? $"{index}. FlyToPosition (Char {mv.CharId} -> {mv.TargetX}, {mv.TargetY})"
                            : $"{index}. WalkToPosition (Char {mv.CharId} -> {mv.TargetX}, {mv.TargetY})",
            PreviewSpawnStep sp => $"{index}. SpawnCharacter (Char {sp.CharId} at {sp.X}, {sp.Y})",
            PreviewDespawnStep ds => $"{index}. DespawnCharacter (Char {ds.CharId})",
            PreviewWarpStep wp => $"{index}. WarpToMap (Zone {wp.Zone}, Area {wp.Area} @ {wp.X}, {wp.Y})",
            PreviewPanStep pn => $"{index}. PanCamera ({pn.X}, {pn.Y})",
            _ => $"{index}. Command"
        };

        private System.Windows.Forms.Timer? _previewTimer;
        private bool _previewRunning;
        private List<PreviewStep> _previewSteps = new();
        private int _previewStepIdx;
        private float _previewProgress;
        private PointF _previewStepFrom;
        private readonly Dictionary<int, PointF> _previewCharPos = new();
        private readonly List<PreviewPathSegment> _previewCompletedPaths = new();

        private void ToggleScriptPreview()
        {
            if (_previewRunning)
            {
                StopScriptPreview("Preview stopped.");
                return;
            }
            StartScriptPreview();
        }

        private void StopScriptPreview(string? status = null)
        {
            _previewRunning = false;
            _previewTimer?.Stop();
            if (_previewScriptButton != null)
            {
                _previewScriptButton.Text = "Preview Script";
                _previewScriptButton.Enabled = editScriptButton.Enabled || editDialogueButton.Enabled;
            }
            if (status != null) statusLabel.Text = status;
            mapPictureBox.Invalidate();
        }

        private sealed record CharMoveRef(string SourceLabel, PreviewMoveStep Step, Entity? SourceEntity);

        private List<string> DescribeTriggerPayloadSummary(int addr, bool isDialog)
        {
            var summary = new List<string>();
            if (_rom == null || addr <= 0 || addr >= _rom.Length) return summary;
            try
            {
                if (isDialog)
                {
                    var table = DrGero.Quests.DialogBranches.Analyze(_rom, addr);
                    int shown = 0;
                    foreach (var br in table.Branches)
                    {
                        if (shown >= 8) break;
                        if (table.Branches.Count > 1)
                        {
                            summary.Add($"Branch ({br.ConditionText}):");
                            shown++;
                        }
                        foreach (var st in br.Steps)
                        {
                            if (shown >= 8) break;
                            if (st.IsScript)
                            {
                                var parts = new List<string>();
                                foreach (var fw in st.FlagWrites) parts.Add($"{(fw.IsSet ? "Set" : "Clear")}Flag({fw.FlagId})");
                                foreach (var ft in st.FlagsTested) parts.Add($"IfFlag({ft})");
                                summary.Add(parts.Count > 0 ? $"[{st.Slot}] Script: {string.Join(", ", parts)}" : $"[{st.Slot}] Script");
                            }
                            else if (st.Mode == 5)
                            {
                                summary.Add($"[{st.Slot}] Jump -> another table");
                            }
                            else
                            {
                                string txt = (st.Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                                if (txt.Length > 48) txt = txt[..45] + "...";
                                summary.Add($"[{st.Slot}] Speaker {st.CharacterId}: \"{txt}\"");
                            }
                            shown++;
                        }
                    }
                    if (summary.Count == 0) summary.Add("(empty dialog table)");
                }
                else
                {
                    var steps = ExtractPreviewStepsFromAddress(addr, false);
                    foreach (var st in steps.Take(6))
                    {
                        summary.Add(st switch
                        {
                            PreviewMoveStep mv => $"Script: {(mv.Fly ? "Fly" : mv.Instant ? "SetPos" : "Walk")}(#{mv.CharId} -> {mv.TargetX},{mv.TargetY})",
                            PreviewWarpStep wp => $"Script: Warp(Z{wp.Zone} A{wp.Area} {wp.X},{wp.Y})",
                            PreviewPanStep pn => $"Script: PanCamera({pn.X},{pn.Y})",
                            PreviewSpawnStep sp => $"Script: Spawn(#{sp.CharId} @ {sp.X},{sp.Y})",
                            _ => "Script step"
                        });
                    }
                    if (summary.Count == 0) summary.Add("Plain Zenkai script");
                }
            }
            catch
            {
                summary.Add("(unable to summarize)");
            }
            return summary;
        }

        private void CollectDialogScripts(int addr, List<byte[]> scripts, HashSet<int> visited)
        {
            if (_rom == null || addr <= 0 || addr + 4 > _rom.Length || !visited.Add(addr)) return;
            int reach = DrGero.Quests.DialogBranches.ReachableSlotCount(_rom, addr);
            if (reach <= 0)
            {
                if (DrGero.Quests.DialogTableReader.Read(_rom, addr, out _) is { } table)
                    scripts.AddRange(table.Where(s => s.Line is { Kind: DrGero.Quests.DialogLineKind.Script }).Select(s => s.Line!.ScriptBytes));
                else
                    scripts.AddRange(DrGero.Quests.DialogReader.Read(_rom, addr).Lines.Where(l => l.Kind == DrGero.Quests.DialogLineKind.Script).Select(l => l.ScriptBytes));
                return;
            }

            int extent = 0;
            for (int n = 1; n <= 512 && addr + n * 4 <= _rom.Length; n++)
            {
                uint p = BitConverter.ToUInt32(_rom.ReadBytesAt(addr + (n - 1) * 4, 4), 0);
                if (p == 0) { if (n >= reach) break; continue; }
                if (p < 0x08000000 || (p & 0x01FFFFFF) + 4 > (uint)_rom.Length)
                {
                    if (n - 1 > extent && n - 1 >= reach) break;
                    continue;
                }
                int entry = (int)(p & 0x01FFFFFF);
                byte[] hdr = _rom.ReadBytesAt(entry, Math.Min(8, _rom.Length - entry));
                if (hdr.Length < 3) break;
                byte mode = hdr[2];
                if (mode > 5)
                {
                    if (n - 1 > extent && n - 1 >= reach) break;
                    continue;
                }
                extent = Math.Max(extent, BitConverter.ToUInt16(hdr, 0));
                switch (mode)
                {
                    case 0 when entry + 3 < _rom.Length:
                        scripts.Add(_rom.ReadBytesAt(entry + 3, Math.Min(1024, _rom.Length - (entry + 3))));
                        break;
                    case 3 when entry + 8 < _rom.Length:
                        scripts.Add(_rom.ReadBytesAt(entry + 8, Math.Min(1024, _rom.Length - (entry + 8))));
                        break;
                    case 4 when hdr.Length >= 8:
                        {
                            uint sp = BitConverter.ToUInt32(hdr, 4);
                            if (sp >= 0x08000000 && (sp & 0x01FFFFFF) < (uint)_rom.Length)
                            {
                                int sOff = (int)(sp & 0x01FFFFFF);
                                scripts.Add(_rom.ReadBytesAt(sOff, Math.Min(1024, _rom.Length - sOff)));
                            }
                            break;
                        }
                    case 5 when hdr.Length >= 8:
                        {
                            uint jp = BitConverter.ToUInt32(hdr, 4);
                            if (jp >= 0x08000000 && (jp & 0x01FFFFFF) < (uint)_rom.Length)
                                CollectDialogScripts((int)(jp & 0x01FFFFFF), scripts, visited);
                            break;
                        }
                }
            }
        }

        private List<PreviewStep> ExtractPreviewStepsFromAddress(int addr, bool isDialog)
        {
            var steps = new List<PreviewStep>();
            if (_rom == null || addr <= 0 || addr >= _rom.Length) return steps;
            var scripts = new List<byte[]>();
            try
            {
                if (!isDialog)
                    scripts.Add(_rom.ReadBytesAt(addr, Math.Min(1024, _rom.Length - addr)));
                else
                    CollectDialogScripts(addr, scripts, new HashSet<int>());
            }
            catch { return steps; }

            foreach (var bytes in scripts)
            {
                var pushed = new List<long>();
                foreach (var ins in DrGero.Quests.InstructionDecoder.Decode(bytes))
                {
                    if (ins.Opcode is 0x00 or 0x01 or 0x1D) { pushed.AddRange(ins.Args); continue; }
                    if (ins.Opcode == 0x06 && pushed.Count >= 1) { pushed[^1] = -pushed[^1]; continue; }
                    if (ins.Opcode is 0x07 or 0x08 or 0x09 && pushed.Count >= 2)
                    {
                        long r = pushed[^1], l = pushed[^2];
                        pushed.RemoveRange(pushed.Count - 2, 2);
                        pushed.Add(ins.Opcode == 0x07 ? l + r : ins.Opcode == 0x08 ? l - r : l * r);
                        continue;
                    }
                    if (ins.Opcode == 0x02)
                    {
                        if (ins.StepIndex is 35 or 36 or 38 or 39 && pushed.Count >= 5)
                        {
                            var a = pushed.Skip(pushed.Count - 5).ToArray();
                            steps.Add(new PreviewWarpStep((int)a[0], (int)a[1], (int)a[2], (int)a[3], (int)a[4]));
                        }
                        else if (ins.StepIndex == 31 && pushed.Count >= 3)
                        {
                            var a = pushed.Skip(pushed.Count - 3).ToArray();
                            steps.Add(new PreviewPanStep((int)a[0], (int)a[1], (int)a[2]));
                        }
                        else if (ins.StepIndex == 51 && pushed.Count >= 3)
                        {
                            var a = pushed.Skip(pushed.Count - 3).ToArray();
                            steps.Add(new PreviewSpawnStep((int)a[0], (int)a[1], (int)a[2]));
                        }
                        else if (ins.StepIndex == 52 && pushed.Count >= 1)
                        {
                            steps.Add(new PreviewDespawnStep((int)pushed[^1]));
                        }
                        else if (ins.StepIndex is 53 or 54 or 62 or 144 && pushed.Count >= 3)
                        {
                            var a = pushed.Skip(pushed.Count - 3).ToArray();
                            steps.Add(new PreviewMoveStep((int)a[0], (int)a[1], (int)a[2], Instant: ins.StepIndex is 62 or 144, Fly: ins.StepIndex == 54));
                        }
                        else if (ins.StepIndex == 89 && pushed.Count >= 4)
                        {
                            var a = pushed.Skip(pushed.Count - 4).ToArray();
                            steps.Add(new PreviewMoveStep((int)a[0], (int)a[2], (int)a[3], Instant: false, Fly: false, Relative: true));
                        }
                        else if (ins.StepIndex == 136 && pushed.Count >= 4)
                        {
                            var a = pushed.Skip(pushed.Count - 4).ToArray();
                            steps.Add(new PreviewMoveStep((int)a[0], (int)a[1], (int)a[2], Instant: false, Fly: false, Glide: true));
                        }
                    }
                    pushed.Clear();
                }
            }
            return steps;
        }

        private List<CharMoveRef> FindMapMovesForChar(int charId)
        {
            var results = new List<CharMoveRef>();
            if (_rom == null || _currentEntry == null) return results;

            void ScanSteps(string label, List<PreviewStep> steps, Entity? srcEnt)
            {
                foreach (var st in steps)
                {
                    if (st is PreviewMoveStep mv && mv.CharId == charId)
                        results.Add(new CharMoveRef(label, mv, srcEnt));
                }
            }

            foreach (var ent in _currentEntities)
            {
                if (ent.Kind is EntityKind.Trigger or EntityKind.Character or EntityKind.Enemy or EntityKind.Item or EntityKind.Object)
                    ScanSteps($"{ent.Kind} ({ent.X},{ent.Y})", ExtractPreviewSteps(ent), ent);
            }

            foreach (var (ptr, label) in new[] {
                (_currentEntry.EntryScript, "Enter script"),
                (_currentEntry.ExitScript, "Exit script"),
                (_currentEntry.VariationScript, "Variation script") })
            {
                if (ptr > 0) ScanSteps(label, ExtractPreviewStepsFromAddress(ptr, false), null);
            }

            return results;
        }

        private List<PreviewStep> ExtractPreviewSteps(Entity entity)
        {
            var steps = new List<PreviewStep>();
            if (_rom == null) return steps;

            if (entity.Kind == EntityKind.Trigger)
            {
                if (ReadDoorWarp(entity) is { } door)
                {
                    steps.Add(new PreviewWarpStep(door.Zone, door.Area, door.Variation, door.X, door.Y));
                    return steps;
                }
                int rec = TriggerRecordAddress(entity);
                if (rec <= 0 || ResolveTriggerScriptPayload(entity) is not { } payload) return steps;
                _rom.PushPosition(rec);
                uint handler = (uint)_rom.ReadInt();
                _rom.PopPosition();
                return ExtractPreviewStepsFromAddress(payload.ScriptAddress, handler != TriggerScriptHandler);
            }
            if (entity.Kind == EntityKind.Character && IsTalkableNpc(entity) && entity.SourceAddress > 0)
            {
                _rom.PushPosition(entity.SourceAddress + 0xC);
                int dlgAddr = _rom.ReadPointer();
                _rom.PopPosition();
                if (dlgAddr > 0)
                    return ExtractPreviewStepsFromAddress(dlgAddr, true);
            }
            if (entity.Kind is EntityKind.Enemy or EntityKind.Character && entity.SourceAddress > 0)
            {
                int actionObj = EnemyRecords.ActionObject(_rom, entity.SourceAddress);
                if (actionObj <= 0 || actionObj + 8 > _rom.Length) return steps;
                int func = BitConverter.ToInt32(_rom.ReadBytesAt(actionObj, 4), 0);
                if (func is not (EnemyRecords.RunScriptFunc or EnemyRecords.RunDialogFunc)) return steps;
                uint ptr = (uint)BitConverter.ToInt32(_rom.ReadBytesAt(actionObj + 4, 4), 0);
                if (ptr is < 0x08000000 or >= 0x0A000000) return steps;
                return ExtractPreviewStepsFromAddress((int)(ptr & 0x01FFFFFF), func == EnemyRecords.RunDialogFunc);
            }
            if (entity.Kind == EntityKind.Item && entity.SourceAddress > 0)
            {
                _rom.PushPosition(entity.SourceAddress + 0xC);
                int addr = _rom.ReadPointer();
                _rom.PopPosition();
                if (addr > 0)
                    return ExtractPreviewStepsFromAddress(addr, DrGero.Quests.DialogScanner.LooksLikeDialogSequence(_rom, addr));
            }
            if (entity.Kind == EntityKind.Object && ResolveObjectScriptPayload(entity) is { } objPayload)
            {
                return ExtractPreviewStepsFromAddress(objPayload.ScriptAddress, DrGero.Quests.DialogScanner.LooksLikeDialogSequence(_rom, objPayload.ScriptAddress));
            }
            return steps;
        }

        private PointF InitialCharPosForPreview(int charId, Entity triggerOrSource)
        {
            if (_previewCharPos.TryGetValue(charId, out var existing)) return existing;
            foreach (var ent in _currentEntities)
            {
                if (ent.Kind is EntityKind.Character or EntityKind.Enemy && ent.TypeId == charId)
                    return new PointF(ent.X, ent.Y);
            }
            return new PointF(triggerOrSource.X + triggerOrSource.Width / 2f, triggerOrSource.Y + triggerOrSource.Height / 2f);
        }

        private void StartScriptPreview()
        {
            if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
            var entity = _currentEntities[_selectedIndex];
            _previewCompletedPaths.Clear();
            _previewCharPos.Clear();

            var allSteps = GetPreviewStepsForEntity(entity);
            List<PreviewStep> steps;
            if (_previewCommandCombo?.SelectedItem is PreviewCommandItem selectedItem)
            {
                if (selectedItem.AllSteps != null)
                    steps = new List<PreviewStep>(selectedItem.AllSteps);
                else if (selectedItem.Step != null)
                    steps = new List<PreviewStep> { selectedItem.Step };
                else
                    steps = allSteps;
            }
            else
            {
                steps = allSteps;
            }

            if (steps.Count == 0)
            {
                statusLabel.Text = "No WalkToPosition / FlyToPosition / WarpToMap / PanCamera steps found in this script.";
                mapPictureBox.Invalidate();
                return;
            }

            foreach (var st in steps)
            {
                if (st is PreviewMoveStep mv && !_previewCharPos.ContainsKey(mv.CharId))
                    _previewCharPos[mv.CharId] = InitialCharPosForPreview(mv.CharId, entity);
            }

            _previewSteps = steps;
            _previewStepIdx = 0;
            _previewProgress = 0f;
            _previewRunning = true;
            if (_previewScriptButton != null) _previewScriptButton.Text = "Stop Preview";

            _previewTimer ??= new System.Windows.Forms.Timer { Interval = 33 };
            _previewTimer.Tick -= PreviewTimer_Tick;
            _previewTimer.Tick += PreviewTimer_Tick;
            BeginCurrentPreviewStep();
            _previewTimer.Start();
        }

        private void BeginCurrentPreviewStep()
        {
            while (_previewRunning && _previewStepIdx < _previewSteps.Count)
            {
                var step = _previewSteps[_previewStepIdx];
                if (step is PreviewSpawnStep sp)
                {
                    _previewCharPos[sp.CharId] = new PointF(sp.X, sp.Y);
                    _previewStepIdx++;
                    continue;
                }
                if (step is PreviewDespawnStep ds)
                {
                    _previewCharPos.Remove(ds.CharId);
                    statusLabel.Text = $"Preview: DespawnCharacter({ds.CharId})";
                    _previewStepIdx++;
                    continue;
                }
                if (step is PreviewPanStep pan)
                {
                    CenterMapOn(pan.X, pan.Y);
                    statusLabel.Text = $"Preview: PanCameraToPosition({pan.X}, {pan.Y})";
                    _previewStepIdx++;
                    continue;
                }
                if (step is PreviewWarpStep warp)
                {
                    statusLabel.Text = $"Preview: Warping to Z{warp.Zone} A{warp.Area} ({warp.X}, {warp.Y})...";
                    _previewCompletedPaths.Clear();
                    _previewCharPos.Clear();
                    _previewCharPos[0] = new PointF(warp.X, warp.Y);
                    GoToWarp(new WarpTarget(warp.Zone, warp.Area, warp.Variation, warp.X, warp.Y));
                    _previewStepIdx++;
                    continue;
                }
                if (step is PreviewMoveStep mv)
                {
                    if (!_previewCharPos.TryGetValue(mv.CharId, out var from))
                        from = mv.Relative ? new PointF(0, 0) : new PointF(mv.TargetX, mv.TargetY);
                    var to = mv.Relative ? new PointF(from.X + mv.TargetX, from.Y + mv.TargetY) : new PointF(mv.TargetX, mv.TargetY);
                    if (mv.Relative)
                    {
                        mv = mv with { TargetX = (int)Math.Round(to.X), TargetY = (int)Math.Round(to.Y), Relative = false };
                        _previewSteps[_previewStepIdx] = mv;
                    }
                    _previewStepFrom = from;
                    if (mv.Instant)
                    {
                        _previewCompletedPaths.Add(new PreviewPathSegment(mv.CharId, from, to, false));
                        _previewCharPos[mv.CharId] = to;
                        statusLabel.Text = $"Preview: Char #{mv.CharId} set to ({(int)to.X}, {(int)to.Y})";
                        _previewStepIdx++;
                        continue;
                    }
                    _previewProgress = 0f;
                    CenterMapOn((int)from.X, (int)from.Y);
                    string action = mv.Glide ? "gliding" : mv.Fly ? "flying" : "walking";
                    statusLabel.Text = $"Preview: Char #{mv.CharId} {action} ({from.X:0},{from.Y:0}) -> ({(int)to.X}, {(int)to.Y})";
                    mapPictureBox.Invalidate();
                    return;
                }
                _previewStepIdx++;
            }

            if (_previewStepIdx >= _previewSteps.Count)
                StopScriptPreview("Preview finished.");
        }

        private void PreviewTimer_Tick(object? sender, EventArgs e)
        {
            if (!_previewRunning || _previewStepIdx >= _previewSteps.Count)
            {
                StopScriptPreview();
                return;
            }
            if (_previewSteps[_previewStepIdx] is not PreviewMoveStep mv)
            {
                BeginCurrentPreviewStep();
                return;
            }

            float dx = mv.TargetX - _previewStepFrom.X;
            float dy = mv.TargetY - _previewStepFrom.Y;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            float speedPxPerTick = mv.Fly ? 5.0f : 2.5f;
            float stepFrac = dist < 1f ? 1f : Math.Min(0.15f, speedPxPerTick / dist);
            _previewProgress = Math.Min(1f, _previewProgress + stepFrac);

            float cx = _previewStepFrom.X + dx * _previewProgress;
            float cy = _previewStepFrom.Y + dy * _previewProgress;
            _previewCharPos[mv.CharId] = new PointF(cx, cy);
            mapPictureBox.Invalidate();

            if (_previewProgress >= 1f)
            {
                _previewCompletedPaths.Add(new PreviewPathSegment(mv.CharId, _previewStepFrom, new PointF(mv.TargetX, mv.TargetY), mv.Fly));
                _previewStepIdx++;
                BeginCurrentPreviewStep();
            }
        }

        private void DrawVisualScriptStepPreview(Graphics g, Legacy.VisualScriptStepPreview vp)
        {
            static void DrawTag(Graphics gr, string text, float x, float y, Color textColor, int maxW)
            {
                using var font = new Font("Consolas", 7.5f, FontStyle.Bold);
                var sz = gr.MeasureString(text, font);
                float bx = Math.Max(0, Math.Min(x, Math.Max(0, maxW - sz.Width - 4)));
                float by = Math.Max(0, y);
                using var bg = new SolidBrush(Color.FromArgb(215, 16, 18, 26));
                using var border = new Pen(textColor, 1f);
                using var fg = new SolidBrush(textColor);
                gr.FillRectangle(bg, bx, by, sz.Width + 4, sz.Height + 2);
                gr.DrawRectangle(border, bx, by, sz.Width + 4, sz.Height + 2);
                gr.DrawString(text, font, fg, bx + 2, by + 1);
            }

            static void DrawArrowHead(Graphics gr, PointF from, PointF to, Color color)
            {
                float dx = to.X - from.X;
                float dy = to.Y - from.Y;
                float len = MathF.Sqrt(dx * dx + dy * dy);
                if (len < 6f) return;
                float ux = dx / len;
                float uy = dy / len;
                float px = -uy;
                float py = ux;
                const float arrowLen = 8f;
                const float arrowHalfW = 4f;
                var tip = to;
                var left = new PointF(tip.X - ux * arrowLen + px * arrowHalfW, tip.Y - uy * arrowLen + py * arrowHalfW);
                var right = new PointF(tip.X - ux * arrowLen - px * arrowHalfW, tip.Y - uy * arrowLen - py * arrowHalfW);
                using var brush = new SolidBrush(color);
                gr.FillPolygon(brush, new[] { tip, left, right });
            }

            int mapW = _currentMapBitmap?.Width ?? 4096;

            if (vp.Kind == Legacy.VisualScriptPreviewKind.WarpToMap)
            {
                if (_currentEntry == null || _currentEntry.Zone != vp.Zone || _currentEntry.Area != vp.Area)
                    return;

                float wx = vp.TargetX;
                float wy = vp.TargetY;
                int wtx = (int)wx / TileSize;
                int wty = (int)wy / TileSize;
                bool warpBlocked = IsBlockedTile(wtx, wty);
                if (warpBlocked)
                    DrawCollisionTileMark(g, wtx, wty);

                var warpColor = warpBlocked ? Color.OrangeRed : Color.Gold;
                using var darkPen = new Pen(Color.Black, 3f);
                using var warpPen = new Pen(warpColor, 2f);
                using var warpFill = new SolidBrush(warpColor);
                var diamond = new[]
                {
                    new PointF(wx, wy - 8),
                    new PointF(wx + 8, wy),
                    new PointF(wx, wy + 8),
                    new PointF(wx - 8, wy),
                };
                g.DrawPolygon(darkPen, diamond);
                g.DrawPolygon(warpPen, diamond);
                g.FillEllipse(warpFill, wx - 2.5f, wy - 2.5f, 5, 5);
                string colSuffix = warpBlocked ? " [Collision]" : "";
                DrawTag(g, $"Warp Z{vp.Zone} A{vp.Area} v{vp.Variation} ({(int)wx}, {(int)wy}){colSuffix}", wx + 10, wy - 10, warpColor, mapW);
                return;
            }

            if (vp.Kind == Legacy.VisualScriptPreviewKind.CollisionRect)
            {
                float x1 = vp.StartX ?? vp.TargetX;
                float y1 = vp.StartY ?? vp.TargetY;
                float x2 = vp.TargetX;
                float y2 = vp.TargetY;
                float left = MathF.Min(x1, x2);
                float top = MathF.Min(y1, y2);
                float w = MathF.Max(1f, MathF.Abs(x2 - x1));
                float h = MathF.Max(1f, MathF.Abs(y2 - y1));

                var rectColor = vp.Label == "RemoveRectFromMask2" ? Color.DeepSkyBlue : Color.OrangeRed;
                using var fill = new SolidBrush(Color.FromArgb(90, rectColor));
                using var darkPen = new Pen(Color.FromArgb(210, 0, 0, 0), 3f);
                using var rectPen = new Pen(rectColor, 2f) { DashStyle = DashStyle.Dash };
                using var ptBrush = new SolidBrush(rectColor);
                g.FillRectangle(fill, left, top, w, h);
                g.DrawRectangle(darkPen, left, top, w, h);
                g.DrawRectangle(rectPen, left, top, w, h);
                g.FillEllipse(ptBrush, x1 - 3, y1 - 3, 6, 6);
                g.FillEllipse(ptBrush, x2 - 3, y2 - 3, 6, 6);

                string shortName = vp.Label == "SetCollisionRect" ? "Collision Rect" : vp.Label;
                DrawTag(g, $"{shortName} ({(int)x1}, {(int)y1}) - ({(int)x2}, {(int)y2})", left, Math.Max(0, top - 16), rectColor, mapW);
                return;
            }

            if (vp.Kind == Legacy.VisualScriptPreviewKind.CameraPan)
            {
                var camColor = Color.FromArgb(255, 70, 220);
                float cx = vp.TargetX;
                float cy = vp.TargetY;
                using var darkPen = new Pen(Color.FromArgb(200, 0, 0, 0), 3f);
                using var camPen = new Pen(camColor, 1.5f);
                using var boxPen = new Pen(camColor, 1.5f) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(darkPen, cx - 18, cy - 12, 36, 24);
                g.DrawRectangle(boxPen, cx - 18, cy - 12, 36, 24);
                g.DrawLine(darkPen, cx - 9, cy, cx + 9, cy);
                g.DrawLine(darkPen, cx, cy - 9, cx, cy + 9);
                g.DrawLine(camPen, cx - 9, cy, cx + 9, cy);
                g.DrawLine(camPen, cx, cy - 9, cx, cy + 9);
                g.DrawEllipse(camPen, cx - 4, cy - 4, 8, 8);
                DrawTag(g, $"Camera ({(int)cx}, {(int)cy})", cx + 10, cy - 22, camColor, mapW);
                return;
            }

            bool IsBlockedTile(int tx, int ty)
            {
                if (_collisionGrid == null) return false;
                if (tx < 0 || ty < 0 || tx >= _collisionGrid.GetLength(0) || ty >= _collisionGrid.GetLength(1))
                    return false;
                return !_collisionGrid[tx, ty];
            }

            static void DrawCollisionTileMark(Graphics gr, int tx, int ty)
            {
                int rx = tx * TileSize;
                int ry = ty * TileSize;
                using var fill = new SolidBrush(Color.FromArgb(145, 255, 45, 45));
                using var border = new Pen(Color.Red, 1f);
                using var cross = new Pen(Color.Yellow, 1f);
                gr.FillRectangle(fill, rx, ry, TileSize, TileSize);
                gr.DrawRectangle(border, rx, ry, TileSize, TileSize);
                gr.DrawLine(cross, rx + 1, ry + 1, rx + TileSize - 1, ry + TileSize - 1);
                gr.DrawLine(cross, rx + TileSize - 1, ry + 1, rx + 1, ry + TileSize - 1);
            }

            if (vp.Kind == Legacy.VisualScriptPreviewKind.SpawnCharacter)
            {
                float sx = vp.TargetX;
                float sy = vp.TargetY;
                int stx = (int)sx / TileSize;
                int sty = (int)sy / TileSize;
                bool spawnBlocked = IsBlockedTile(stx, sty);
                if (spawnBlocked)
                    DrawCollisionTileMark(g, stx, sty);

                var spawnColor = spawnBlocked ? Color.OrangeRed : Color.DeepSkyBlue;
                Bitmap? icon = (_rom != null && _game != null && vp.CharId >= 0) ? CharacterIconReader.GetIcon(_rom, _game.Config, vp.CharId) : null;
                if (icon != null)
                    g.DrawImage(icon, sx - icon.Width / 2f, sy - icon.Height / 2f, icon.Width, icon.Height);
                using var darkRing = new Pen(Color.Black, 3f);
                using var ring = new Pen(spawnColor, 2f);
                g.DrawEllipse(darkRing, sx - 8, sy - 8, 16, 16);
                g.DrawEllipse(ring, sx - 8, sy - 8, 16, 16);
                string colSuffix = spawnBlocked ? " [Collision]" : "";
                DrawTag(g, $"Spawn: {vp.Label} ({(int)sx}, {(int)sy}){colSuffix}", sx + 10, sy - 14, spawnColor, mapW);
                return;
            }

            // WalkTo / FlyTo / SetPosition
            var destColor = vp.Kind switch
            {
                Legacy.VisualScriptPreviewKind.FlyTo => Color.Cyan,
                Legacy.VisualScriptPreviewKind.SetPosition => Color.Gold,
                _ => Color.LimeGreen,
            };
            string verb = vp.Kind switch
            {
                Legacy.VisualScriptPreviewKind.FlyTo => "Fly To",
                Legacy.VisualScriptPreviewKind.SetPosition => "Set Pos",
                _ => "Walk To",
            };

            PointF? startPt = null;
            if (vp.StartX.HasValue && vp.StartY.HasValue)
            {
                startPt = new PointF(vp.StartX.Value, vp.StartY.Value);
            }
            else if (vp.CharId >= 0)
            {
                var match = _currentEntities.FirstOrDefault(e => e.Kind is EntityKind.Character or EntityKind.Enemy && e.TypeId == vp.CharId);
                if (match != null)
                    startPt = new PointF(match.X, match.Y);
            }

            var to = new PointF(vp.TargetX, vp.TargetY);
            int collisionHits = 0;
            var markedTiles = new HashSet<(int tx, int ty)>();

            if (vp.Kind != Legacy.VisualScriptPreviewKind.FlyTo && _collisionGrid != null)
            {
                if (vp.Kind == Legacy.VisualScriptPreviewKind.WalkTo && startPt is PointF pathFrom)
                {
                    float dx = to.X - pathFrom.X;
                    float dy = to.Y - pathFrom.Y;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    int samples = Math.Max(1, (int)MathF.Ceiling(dist / (TileSize / 2f)));
                    for (int i = 0; i <= samples; i++)
                    {
                        float t = i / (float)samples;
                        int px = (int)MathF.Round(pathFrom.X + dx * t);
                        int py = (int)MathF.Round(pathFrom.Y + dy * t);
                        int tx = px / TileSize;
                        int ty = py / TileSize;
                        if (markedTiles.Add((tx, ty)) && IsBlockedTile(tx, ty))
                        {
                            DrawCollisionTileMark(g, tx, ty);
                            collisionHits++;
                        }
                    }
                }
                else
                {
                    int ttx = (int)to.X / TileSize;
                    int tty = (int)to.Y / TileSize;
                    if (markedTiles.Add((ttx, tty)) && IsBlockedTile(ttx, tty))
                    {
                        DrawCollisionTileMark(g, ttx, tty);
                        collisionHits++;
                    }
                }
            }

            if (collisionHits > 0 && vp.Kind == Legacy.VisualScriptPreviewKind.WalkTo)
                destColor = Color.OrangeRed;

            if (startPt is PointF from)
            {
                using var bgLine = new Pen(Color.FromArgb(190, 0, 0, 0), 4f);
                using var fgLine = new Pen(destColor, 2f) { DashStyle = DashStyle.Dash };
                g.DrawLine(bgLine, from, to);
                g.DrawLine(fgLine, from, to);
                DrawArrowHead(g, from, to, destColor);

                var startColor = Color.DeepSkyBlue;
                Bitmap? icon = (_rom != null && _game != null && vp.CharId >= 0) ? CharacterIconReader.GetIcon(_rom, _game.Config, vp.CharId) : null;
                if (icon != null)
                    g.DrawImage(icon, from.X - icon.Width / 2f, from.Y - icon.Height / 2f, icon.Width, icon.Height);
                else
                {
                    using var fill = new SolidBrush(startColor);
                    g.FillEllipse(fill, from.X - 5, from.Y - 5, 10, 10);
                }
                using var sRing = new Pen(startColor, 1.5f);
                g.DrawEllipse(sRing, from.X - 7, from.Y - 7, 14, 14);
                DrawTag(g, $"{vp.Label} ({(int)from.X}, {(int)from.Y})", from.X + 9, from.Y - 14, startColor, mapW);
            }

            using var tDark = new Pen(Color.Black, 3f);
            using var tPen = new Pen(destColor, 2f);
            using var tFill = new SolidBrush(destColor);
            g.DrawEllipse(tDark, to.X - 6, to.Y - 6, 12, 12);
            g.DrawEllipse(tPen, to.X - 6, to.Y - 6, 12, 12);
            g.FillEllipse(tFill, to.X - 2.5f, to.Y - 2.5f, 5, 5);
            string hitSuffix = collisionHits > 1 ? $" [Collision x{collisionHits}]" : (collisionHits == 1 ? " [Collision]" : "");
            DrawTag(g, $"{verb}: {vp.Label} ({(int)to.X}, {(int)to.Y}){hitSuffix}", to.X + 9, to.Y + 4, destColor, mapW);
        }

        private void DrawScriptPreviewOverlay(Graphics g)
        {
            foreach (var seg in _previewCompletedPaths)
            {
                using var pen = new Pen(seg.Fly ? Color.Cyan : Color.Lime, 2f) { DashStyle = DashStyle.Dash };
                g.DrawLine(pen, seg.From, seg.To);
                g.FillEllipse(Brushes.Yellow, seg.To.X - 3, seg.To.Y - 3, 6, 6);
            }

            if (_previewRunning && _previewStepIdx < _previewSteps.Count && _previewSteps[_previewStepIdx] is PreviewMoveStep mv)
            {
                using var pen = new Pen(mv.Fly ? Color.Cyan : Color.Lime, 2f) { DashStyle = DashStyle.Dash };
                var to = new PointF(mv.TargetX, mv.TargetY);
                g.DrawLine(pen, _previewStepFrom, to);
                g.DrawEllipse(Pens.Yellow, to.X - 5, to.Y - 5, 10, 10);
                using var font = new Font("Consolas", 7f, FontStyle.Bold);
                g.DrawString($"({mv.TargetX}, {mv.TargetY})", font, Brushes.Yellow, to.X + 6, to.Y - 6);
            }

            foreach (var kvp in _previewCharPos)
            {
                int charId = kvp.Key;
                var pos = kvp.Value;
                Bitmap? icon = (_rom != null && _game != null) ? CharacterIconReader.GetIcon(_rom, _game.Config, charId) : null;
                if (icon != null)
                {
                    g.DrawImage(icon, pos.X - icon.Width / 2f, pos.Y - icon.Height / 2f, icon.Width, icon.Height);
                }
                else
                {
                    g.FillEllipse(Brushes.OrangeRed, pos.X - 6, pos.Y - 6, 12, 12);
                    g.DrawEllipse(Pens.White, pos.X - 6, pos.Y - 6, 12, 12);
                }
                using var tagFont = new Font("Consolas", 7f, FontStyle.Bold);
                g.DrawString($"#{charId}", tagFont, Brushes.White, pos.X + 7, pos.Y - 7);
            }
        }

        // ---- zoom: mouse wheel over the map. Everything else stays in map pixels; only drawing,
        // the picture's size and incoming mouse positions are scaled. ----
        private static readonly float[] ZoomLevels = [0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f, 4f];
        private float _zoom = 1f;

        private MouseEventArgs ToMap(MouseEventArgs e) => _zoom == 1f ? e
            : new MouseEventArgs(e.Button, e.Clicks, (int)Math.Floor(e.X / _zoom), (int)Math.Floor(e.Y / _zoom), e.Delta);

        private Point ToScreen(Point mapPoint) => new((int)(mapPoint.X * _zoom), (int)(mapPoint.Y * _zoom));

        // The picture box is the map's size times the zoom, so the panel scrolls over the zoomed map.
        private void SizeMapPicture()
        {
            if (_currentMapBitmap == null) return;
            mapPictureBox.Size = new Size((int)Math.Ceiling(_currentMapBitmap.Width * _zoom), (int)Math.Ceiling(_currentMapBitmap.Height * _zoom));
        }

        // Scrolls so map point (x, y) is in the middle of the view.
        private void CenterMapOn(int x, int y)
        {
            var p = ToScreen(new Point(x, y));
            mapScrollPanel.AutoScrollPosition = new Point(
                Math.Max(0, p.X - mapScrollPanel.ClientSize.Width / 2),
                Math.Max(0, p.Y - mapScrollPanel.ClientSize.Height / 2));
        }

        private void mapPictureBox_MouseWheel(object? sender, MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true; // the wheel zooms instead of scrolling the panel
            if (_currentMapBitmap == null || e.Delta == 0) return;

            int level = Array.FindIndex(ZoomLevels, z => z >= _zoom - 0.001f);
            if (level < 0) level = ZoomLevels.Length - 1;
            level = Math.Clamp(level + (e.Delta > 0 ? 1 : -1), 0, ZoomLevels.Length - 1);
            float zoom = ZoomLevels[level];
            if (zoom == _zoom) return;

            // Keep the map pixel under the cursor under the cursor.
            float mapX = e.X / _zoom, mapY = e.Y / _zoom;
            var inPanel = mapScrollPanel.PointToClient(mapPictureBox.PointToScreen(e.Location));
            _zoom = zoom;
            _zoomResetButton.Text = $"{_zoom * 100:0}%";
            SizeMapPicture();
            mapScrollPanel.AutoScrollPosition = new Point(
                Math.Max(0, (int)(mapX * _zoom) - inPanel.X),
                Math.Max(0, (int)(mapY * _zoom) - inPanel.Y));
            mapPictureBox.Invalidate();
            statusLabel.Text = $"Zoom {_zoom * 100:0}%  (mouse wheel over the map to zoom)";
        }

        private void StepZoom(int delta)
        {
            int level = Array.FindIndex(ZoomLevels, z => z >= _zoom - 0.001f);
            if (level < 0) level = ZoomLevels.Length - 1;
            level = Math.Clamp(level + delta, 0, ZoomLevels.Length - 1);
            SetZoom(ZoomLevels[level]);
        }

        private void SetZoom(float zoom)
        {
            if (_currentMapBitmap == null || Math.Abs(zoom - _zoom) < 0.001f) return;
            var scroll = mapScrollPanel.AutoScrollPosition;
            float cx = (-scroll.X + mapScrollPanel.ClientSize.Width / 2f) / _zoom;
            float cy = (-scroll.Y + mapScrollPanel.ClientSize.Height / 2f) / _zoom;
            _zoom = zoom;
            _zoomResetButton.Text = $"{_zoom * 100:0}%";
            SizeMapPicture();
            mapScrollPanel.AutoScrollPosition = new Point(
                Math.Max(0, (int)(cx * _zoom - mapScrollPanel.ClientSize.Width / 2f)),
                Math.Max(0, (int)(cy * _zoom - mapScrollPanel.ClientSize.Height / 2f)));
            mapPictureBox.Invalidate();
            statusLabel.Text = $"Zoom {_zoom * 100:0}%";
        }

        private void DrawViewportOverlay(object? sender, PaintEventArgs e)
        {
            if (_inGameViewButton.Checked || !_showViewportCheck.Checked || _currentMapBitmap == null) return;
            e.Graphics.ResetTransform();
            e.Graphics.ScaleTransform(_zoom, _zoom);
            var rect = ViewportRect;
            using var fill = new SolidBrush(Color.FromArgb(28, 0, 200, 255));
            using var pen = new Pen(Color.FromArgb(230, 0, 200, 255), 2);
            e.Graphics.FillRectangle(fill, rect);
            e.Graphics.DrawRectangle(pen, rect);
            using var thin = new Pen(Color.FromArgb(160, 0, 200, 255)) { DashStyle = DashStyle.Dot };
            int cx = rect.X + rect.Width / 2, cy = rect.Y + rect.Height / 2;
            e.Graphics.DrawLine(thin, cx - 6, cy, cx + 6, cy);
            e.Graphics.DrawLine(thin, cx, cy - 6, cx, cy + 6);
        }

        private void DragonRadarUI_KeyDown(object? sender, KeyEventArgs e)
        {
            // Ctrl+Z undoes the last tile/collision stroke (not while typing in a text/number box,
            // where it means "undo typing").
            if (e.Control && ActiveControl is not (TextBoxBase or NumericUpDown or ComboBox))
            {
                // Ctrl+Z undo; Ctrl+Y or Ctrl+Shift+Z redo.
                if (e.KeyCode == Keys.Z && !e.Shift) { UndoLastStroke(); e.Handled = e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Y || (e.KeyCode == Keys.Z && e.Shift)) { RedoLastStroke(); e.Handled = e.SuppressKeyPress = true; return; }

                if (mainViewTabControl.SelectedTab == mapViewerTabPage)
                {
                    if (e.KeyCode == Keys.C && _selectedIndex >= 0 && _selectedIndex < _currentEntities.Count)
                    {
                        CopyEntityAt(_selectedIndex);
                        e.Handled = e.SuppressKeyPress = true;
                        return;
                    }
                    if (e.KeyCode == Keys.V && _copiedEntity != null)
                    {
                        var clientPt = mapPictureBox.PointToClient(Cursor.Position);
                        int px, py;
                        if (clientPt.X >= 0 && clientPt.Y >= 0 && clientPt.X < mapPictureBox.Width && clientPt.Y < mapPictureBox.Height)
                        {
                            px = (int)Math.Floor(clientPt.X / _zoom);
                            py = (int)Math.Floor(clientPt.Y / _zoom);
                        }
                        else
                        {
                            px = _copiedEntity.TemplateEntity.X + 16;
                            py = _copiedEntity.TemplateEntity.Y + 16;
                        }
                        if (_snapGridCheck.Checked) { px = (int)Math.Round(px / (double)TileSize) * TileSize; py = (int)Math.Round(py / (double)TileSize) * TileSize; }
                        PasteCopiedEntityAt(px, py);
                        e.Handled = e.SuppressKeyPress = true;
                        return;
                    }
                }
            }

            // Delete removes the selected trigger/object/NPC/level gate -- but never while you're
            // typing somewhere (a text box, the level-gate box, the map tree, a list), where Delete
            // means "delete a character/row" and must be left alone.
            if (!e.Control && ActiveControl is not (TextBoxBase or NumericUpDown or ComboBox)
                && mainViewTabControl.SelectedTab == mapViewerTabPage)
            {
                int? bgKey = e.KeyCode switch
                {
                    Keys.D0 or Keys.NumPad0 => 0,
                    Keys.D1 or Keys.NumPad1 => 1,
                    Keys.D2 or Keys.NumPad2 => 2,
                    Keys.D3 or Keys.NumPad3 => 3,
                    _ => null
                };
                if (bgKey is int bg && _paintLayerCombo != null)
                {
                    _paintLayerCombo.SelectedIndex = bg;
                    statusLabel.Text = $"Target layer set to BG{bg}.";
                    e.Handled = e.SuppressKeyPress = true;
                    return;
                }
            }

            if (e.KeyCode == Keys.Delete)
            {
                // (TreeView/ListView deliberately aren't here: they don't use Delete, and clicking
                // the map leaves them as the active control, which would swallow the key.)
                bool typing = ActiveControl is TextBoxBase or NumericUpDown or ComboBox;
                if (!typing && mainViewTabControl.SelectedTab == mapViewerTabPage
                    && _selectedIndex >= 0 && _selectedIndex < _currentEntities.Count)
                {
                    DeleteEntityAt(_selectedIndex);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
                return;
            }

            if (e.KeyCode != Keys.Escape) return;

            if (_placingItemId.HasValue)
            {
                _placingItemId = null;
                _placingCustomPickup = false;
                UpdateStatusLabel();
            }

            if (_placingCharacterSpriteId.HasValue)
            {
                _placingCharacterSpriteId = null;
                UpdateStatusLabel();
            }

            if (_placingEnemy.HasValue)
            {
                _placingEnemy = null;
                UpdateStatusLabel();
            }

            if (_placingDecoration != null || _placingGate)
            {
                _placingDecoration = null;
                _placingGate = false;
                UpdateStatusLabel();
            }
        }

        private TextBox? _mapSearchBox;

        private void BuildCompactMapTreePanel()
        {
            if (mapTreeView.Parent is not Control host) return;
            int idx = host.Controls.GetChildIndex(mapTreeView);
            host.Controls.Remove(mapTreeView);

            var panel = new Panel
            {
                Dock = DockStyle.Left,
                Width = 235,
                Padding = new Padding(4),
                BackColor = Color.FromArgb(246, 248, 251),
            };

            _mapSearchBox = new TextBox
            {
                Dock = DockStyle.Top,
                PlaceholderText = "Search maps (name, Z2, A20)...",
                Font = new Font("Segoe UI", 8.75f),
                Margin = new Padding(0, 0, 0, 4),
            };
            _mapSearchBox.TextChanged += (_, _) => PopulateMapTree();

            var spacer = new Panel { Dock = DockStyle.Top, Height = 4 };

            mapTreeView.Dock = DockStyle.Fill;
            mapTreeView.Font = new Font("Segoe UI", 8.75f);
            mapTreeView.ItemHeight = 20;
            mapTreeView.FullRowSelect = true;
            mapTreeView.HideSelection = false;
            mapTreeView.BorderStyle = BorderStyle.FixedSingle;

            panel.Controls.Add(mapTreeView);
            panel.Controls.Add(spacer);
            panel.Controls.Add(_mapSearchBox);

            var splitter = new Splitter
            {
                Dock = DockStyle.Left,
                Width = 4,
                BackColor = Color.FromArgb(228, 232, 238),
                MinSize = 170,
                MinExtra = 300,
            };

            host.Controls.Add(splitter);
            host.Controls.Add(panel);
            host.Controls.SetChildIndex(panel, Math.Min(idx, host.Controls.Count - 1));
            host.Controls.SetChildIndex(splitter, Math.Max(0, host.Controls.GetChildIndex(panel) - 1));
        }

        private void PopulateMapTree()
        {
            if (_game == null) return;

            string query = _mapSearchBox?.Text.Trim() ?? "";
            var entries = _game.MapEntries.Where(m => !(m.Zone == 0xFF && m.Area == 0xFF)); // deleted maps (tombstones) hidden
            if (query.Length > 0)
            {
                entries = entries.Where(m =>
                    $"Z{m.Zone}A{m.Area}v{m.Variation}".Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    $"Zone {m.Zone}".Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    $"Area {m.Area}".Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (m.Name != null && m.Name.Contains(query, StringComparison.OrdinalIgnoreCase)));
            }

            mapTreeView.BeginUpdate();
            mapTreeView.Nodes.Clear();

            foreach (var zoneNode in MapTreeBuilder.Build(entries))
            {
                var tv = BuildTreeNode(zoneNode);
                if (query.Length > 0) tv.Expand();
                mapTreeView.Nodes.Add(tv);
            }

            mapTreeView.EndUpdate();
        }

        private static TreeNode BuildTreeNode(MapTreeNode node)
        {
            var tvNode = new TreeNode(node.Text) { Tag = node.Entry };
            foreach (var child in node.Children)
                tvNode.Nodes.Add(BuildTreeNode(child));
            return tvNode;
        }

        private const int TileSize = 8;
        private const int DotRadius = 3;
        private const int HitTestPadding = 4; // extra pixels of forgiveness when clicking a point-like entity

        private Bitmap? _currentMapBitmap;
        private readonly ImageList _tileThumbnails = new ImageList
        {
            ImageSize = new Size(32, 32),
            ColorDepth = ColorDepth.Depth32Bit
        };
        private readonly ImageList _itemThumbnails = new ImageList
        {
            ImageSize = new Size(32, 32),
            ColorDepth = ColorDepth.Depth32Bit
        };
        private readonly ImageList _npcThumbnails = new ImageList
        {
            ImageSize = new Size(32, 32),
            ColorDepth = ColorDepth.Depth32Bit
        };

        // Set by clicking an entry in the Items tab; the next click on the map
        // places a new EntityKind.Item marker there instead of selecting/dragging.
        // SourceAddress is 0 for these -- they don't exist in the ROM yet, so
        // Save ROM As can't write them back (see toolStrip_SaveROM_Click).
        private int? _placingItemId;
        private (int OnPickup, int CollectionMsg) _placingTemplate;

        // Same idea as _placingItemId, for the NPCs tab -- next map click places a new
        // EntityKind.Character (spriteId = _placingCharacterSpriteId) instead of
        // selecting/dragging. See EntityWriter.PersistNewCharacters for why saving this
        // only works on maps that already have at least one character.
        private int? _placingCharacterSpriteId;

        // Armed by clicking an entry in the NPCs tab while its mode box is on "Enemies": the
        // next map click drops a new EntityKind.Enemy with this (statIndex, spriteId) pair --
        // always a pair the game itself already ships (see EnemyRecords.FindTemplates).
        private (int StatIndex, int SpriteId)? _placingEnemy;
        private int _placingNpcVariant; // Entity.Variant for the next placed NPC: 0 standing, 1 wandering, 2 script actor

        private bool IsTalkableNpc(Entity entity) =>
            entity.Kind == EntityKind.Character &&
            (entity.Handler == (_game?.Config.NpcSpawnHandler ?? EntityReader.SpriteSpawnHandlerOffset) || (entity.SourceAddress == 0 && entity.Variant != 2));
        private List<EnemyRecords.Template>? _enemyTemplates;

        // Scans g_ItemsInGame once per ROM load and fills the Items tab with an
        // icon + id for every entry that looks real (see EnumerateValidItemIds).
        private void PopulateItemList()
        {
            itemsListView.Items.Clear();
            _itemThumbnails.Images.Clear();
            itemsListView.LargeImageList = _itemThumbnails;
            itemsListView.View = View.LargeIcon;

            if (_rom == null || _game == null) return;

            var images = new List<Image>();
            var items = new List<ListViewItem>();

            foreach (int itemId in ItemIconReader.EnumerateValidItemIds(_rom))
            {
                var icon = ItemIconReader.GetIcon(_rom, _game.Config, itemId) ?? new Bitmap(_itemThumbnails.ImageSize.Width, _itemThumbnails.ImageSize.Height);
                images.Add(icon);
                items.Add(new ListViewItem($"Item {itemId}", images.Count - 1) { Tag = itemId });
            }

            _itemThumbnails.Images.AddRange(images.ToArray());

            itemsListView.BeginUpdate();
            itemsListView.Items.AddRange(items.ToArray());
            itemsListView.EndUpdate();
        }

        private void itemsListView_MouseDown(object? sender, MouseEventArgs e)
        {
            var item = itemsListView.GetItemAt(e.X, e.Y);
            if (item?.Tag is not int itemId) return;

            ArmPlacementWithDisambiguation(itemId, itemsListView, e.Location);
        }

        // Shared by the Items tab (place a fresh item of a chosen type) and the Objects tab
        // (place another copy of an item type that already exists somewhere) -- if the item
        // id has more than one distinct onPickup/collectionMsg pair already in the ROM, asks
        // which one the new placement should reuse rather than silently guessing which
        // pickup script applies.
        private void ArmPlacementWithDisambiguation(int itemId, Control menuOwner, Point menuAnchor)
        {
            if (_rom == null || _game == null)
            {
                ArmPlacement(itemId, 0, 0);
                return;
            }

            var templates = EntityReader.FindPickupTemplates(_rom, _game.MapEntries, itemId);

            // Always shown (even with 0 or 1 existing templates) so "Custom..." is always
            // reachable: reuse an existing pickup script from the ROM, or author a new one.
            var menu = new ContextMenuStrip();
            if (templates.Count == 0)
                menu.Items.Add("Default (no pickup script)", null, (_, _) => ArmPlacement(itemId, 0, 0));

            foreach (var t in templates)
            {
                string label = string.IsNullOrEmpty(t.MapName) ? $"onPickup=0x{t.OnPickup:X} msg=0x{t.CollectionMsg:X}" : $"{t.MapName} (onPickup=0x{t.OnPickup:X} msg=0x{t.CollectionMsg:X})";
                var onPickup = t.OnPickup;
                var collectionMsg = t.CollectionMsg;
                menu.Items.Add(label, null, (_, _) => ArmPlacement(itemId, onPickup, collectionMsg));
            }

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Custom...", null, (_, _) =>
            {
                ArmPlacement(itemId, GenericPickupHandler, 0);
                _placingCustomPickup = true;
                statusLabel.Text = $"Placing item {itemId} with a custom pickup script — click the map to place it (Legacy opens right after), Esc to cancel";
            });
            menu.Show(menuOwner, menuAnchor);
        }

        // Set by the placement menu's "Custom..." entry: the next map click places the item
        // as usual and THEN opens Legacy on it (see BeginCustomPickupEditing).
        private bool _placingCustomPickup;

        // MapObject_OnPickup_RunCollectionMsg (0x800FFE6, Thumb so |1) -- the native handler
        // every pickup uses; it runs the object's collectionMsg as a dialog sequence (confirmed
        // via IDA). A custom pickup is therefore just: this handler + a new collectionMsg.
        private const int GenericPickupHandler = 0x0800FFE7;

        /// <summary>
        /// The "Custom..." flow, run right after the item is placed on the map: gives it a fresh
        /// pickup sequence (one empty script entry -- the thing you then fill in), writes the new
        /// object into the ROM now (so Legacy has a real object to open), reloads the map, and
        /// launches Legacy focused on that sequence through the same path as Edit Script --
        /// including its live save-watch, so each Save in Legacy reaches this window at once.
        /// </summary>
        /// <summary>
        /// Lets an entity you just placed be edited straight away: writes every pending new entity into the in-memory ROM
        /// (the same persist calls Save ROM As makes -- nothing reaches disk), reloads the map, and reselects the entity by
        /// its new record. Returns false (after telling the user) if that can't be done. A no-op for an entity that is
        /// already in the ROM.
        /// </summary>
        // Writes EVERY not-yet-saved placement (items, NPCs, enemies, decorations, level gates) into _rom, reloads
        // the map and reselects what was selected. Needed before anything that replaces _rom with a copy made
        // from it -- Legacy edits do (they reload from Legacy's saved copy), and pending placements only live in
        // _currentEntities, so they used to vanish when Legacy closed.
        private bool MaterializeSelected()
        {
            if (_rom == null || _game == null || _currentEntry == null) return false;
            if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return false;

            var want = _currentEntities[_selectedIndex];
            if (!_currentEntities.Any(e => e.SourceAddress == 0)) return true;

            int? mapEntryAddress = CurrentMapEntryAddress();
            if (mapEntryAddress == null) return false;

            try
            {
                foreach (var e2 in _currentEntities)
                    WriteEntityPositionLive(e2);

                EntityWriter.PersistNewObjects(_rom, _currentEntry, mapEntryAddress.Value, _currentEntities);
                EntityWriter.PersistNewCharacters(_rom, _currentEntry, mapEntryAddress.Value, _currentEntities);
                EnemyRecords.PersistNewEnemies(_rom, _game.MapEntries, _currentEntry, mapEntryAddress.Value, _currentEntities);
                LevelGates.PersistNewDecorations(_rom, _currentEntry, mapEntryAddress.Value, _currentMapOffset, _currentEntities);
                LevelGates.PersistNewGates(_rom, _currentEntry, mapEntryAddress.Value, MapLayouts(_currentEntry), _currentEntities);
                _currentEntry.RefreshFrom(_rom, mapEntryAddress.Value);
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "Couldn't write it into the ROM yet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            RescanQuestsAndFlags();
            if (mapTreeView.SelectedNode != null)
                mapTreeView_AfterSelect(this, new TreeViewEventArgs(mapTreeView.SelectedNode));
            _dirty = true;

            // By what it is and where, not by address: saving rebuilds arrays, so a saved object's slot can move too.
            int idx = _currentEntities.FindLastIndex(e => e.Kind == want.Kind && e.SourceAddress != 0 && e.X == want.X && e.Y == want.Y
                && (want.Kind is EntityKind.Decoration or EntityKind.Trigger || e.TypeId == want.TypeId)
                && (want.Kind != EntityKind.Enemy || e.StatIndex == want.StatIndex));
            if (idx < 0)
            {
                MessageBox.Show("It was written to the ROM but couldn't be found on the reloaded map.", "Edit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            _selectedIndex = idx;
            UpdateStatusLabel();
            UpdatePropertiesPanel();
            mapPictureBox.Invalidate();
            return true;
        }

        private void BeginCustomPickupEditing(int entityIndex)
        {
            if (_rom == null || _game == null || _currentEntry == null) return;
            if (entityIndex < 0 || entityIndex >= _currentEntities.Count) return;

            int entryIndex = -1;
            for (int i = 0; i < _game.MapEntries.Count; i++)
            {
                if (ReferenceEquals(_game.MapEntries[i], _currentEntry)) { entryIndex = i; break; }
            }
            if (entryIndex < 0) return;
            int mapEntryAddress = _game.Config.MapEntriesOffset + (entryIndex * MapEntry.RecordSize);

            var placed = _currentEntities[entityIndex];
            int itemId = placed.TypeId;

            // A single mode-0 entry holding just END (0x11): an empty script Legacy shows as a
            // blank script node to type into. The generic pickup handler runs it on pickup.
            int sequenceAddress = DrGero.Quests.DialogWriter.WriteSequence(_rom, new[] { DrGero.Quests.DialogLine.Script(new byte[] { 0x11 }) });
            _currentEntities[entityIndex] = placed with { OnPickup = GenericPickupHandler, CollectionMsg = sequenceAddress };

            try
            {
                foreach (var e2 in _currentEntities)
                    WriteEntityPositionLive(e2);

                // Same persist calls Save ROM As makes -- all pending new objects/characters go
                // in together so the reload below can't drop any of them.
                EntityWriter.PersistNewObjects(_rom, _currentEntry, mapEntryAddress, _currentEntities);
                EntityWriter.PersistNewCharacters(_rom, _currentEntry, mapEntryAddress, _currentEntities);
                EnemyRecords.PersistNewEnemies(_rom, _game!.MapEntries, _currentEntry, mapEntryAddress, _currentEntities);
                LevelGates.PersistNewDecorations(_rom, _currentEntry, mapEntryAddress, _currentMapOffset, _currentEntities);
                LevelGates.PersistNewGates(_rom, _currentEntry, mapEntryAddress, MapLayouts(_currentEntry), _currentEntities);
                _currentEntry.RefreshFrom(_rom, mapEntryAddress);
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "Couldn't place the item", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _dirty = true;
            RescanQuestsAndFlags();
            if (mapTreeView.SelectedNode != null)
                mapTreeView_AfterSelect(this, new TreeViewEventArgs(mapTreeView.SelectedNode));

            int idx = _currentEntities.FindIndex(e => e.Kind == EntityKind.Object && e.TypeId == itemId && e.CollectionMsg == sequenceAddress);
            if (idx < 0)
            {
                MessageBox.Show("The item was written to the ROM but couldn't be found on the reloaded map, so Legacy wasn't opened.",
                    "Custom pickup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _selectedIndex = idx;
            UpdateStatusLabel();
            UpdatePropertiesPanel(); // resolves the object's pickup-sequence field for the launch below
            mapPictureBox.Invalidate();

            EditSelectedPayload();
        }

        private void ArmPlacement(int itemId, int onPickup, int collectionMsg)
        {
            _placingItemId = itemId;
            _placingCustomPickup = false; // the Custom... menu entry sets this AFTER arming
            _placingTemplate = (onPickup, collectionMsg);
            statusLabel.Text = $"Placing item {itemId} — click the map to place it, Esc to cancel";
        }

        // Zone/Area group nodes (built by MapTreeBuilder -- Tag is null for anything
        // that isn't an actual map leaf) aren't maps and have nothing to show -- cancel
        // the selection outright so clicking one leaves whatever map was already open
        // in place instead of clearing the view.
        private void mapTreeView_BeforeSelect(object? sender, TreeViewCancelEventArgs e)
        {
            if (e.Node?.Tag is not MapEntry)
            {
                // Zone/Area headers can't be "opened" as a map, but clicking one should still do
                // something useful: expand or collapse it.
                e.Cancel = true;
                e.Node?.Toggle();
            }
        }

        private void RefreshMapKeepingPending()
        {
            Entity? prevSelected = (_selectedIndex >= 0 && _selectedIndex < _currentEntities.Count)
                ? _currentEntities[_selectedIndex]
                : null;
            Point prevScroll = mapScrollPanel.AutoScrollPosition;
            bool wasDirty = _dirty;
            var pending = _currentEntities.Where(e => e.SourceAddress == 0).ToList();
            toolStrip_RefreshMap_Click(this, EventArgs.Empty);
            if (wasDirty) _dirty = true;
            if (pending.Count > 0)
                _currentEntities.AddRange(pending);

            if (prevSelected is { } sel)
            {
                int match = -1;
                if (sel.SourceAddress != 0)
                {
                    match = _currentEntities.FindIndex(e => e.Kind == sel.Kind && e.SourceAddress == sel.SourceAddress);
                    if (match < 0 && sel.PositionAddress != 0)
                        match = _currentEntities.FindIndex(e => e.Kind == sel.Kind && e.PositionAddress == sel.PositionAddress);
                }
                else
                {
                    match = _currentEntities.FindIndex(e => e.Kind == sel.Kind && e.SourceAddress == 0 && e.X == sel.X && e.Y == sel.Y && e.TypeId == sel.TypeId);
                }
                if (match >= 0)
                {
                    _selectedIndex = match;
                    UpdateStatusLabel();
                    UpdatePropertiesPanel();
                }
            }
            mapScrollPanel.AutoScrollPosition = new Point(-prevScroll.X, -prevScroll.Y);
            mapPictureBox.Invalidate();
        }

        private void toolStrip_RefreshMap_Click(object? sender, EventArgs e)
        {
            if (mapTreeView.SelectedNode != null)
                mapTreeView_AfterSelect(this, new TreeViewEventArgs(mapTreeView.SelectedNode));
        }

        private void mapTreeView_AfterSelect(object? sender, TreeViewEventArgs e)
        {
            _currentMapBitmap?.Dispose();
            _currentMapBitmap = null;
            _selectedIndex = -1;
            _dragging = false;
            _dirty = false;

            _highlightedTileId = null;

            if (_rom == null || _game == null || e.Node?.Tag is not MapEntry entry)
            {
                listView1.Items.Clear();
                _tileThumbnails.Images.Clear();
                _currentEntities.Clear();
                _hasUnsupportedLayer = false;
                _collisionGrid = null;
                _tileUsageIndex = new();
                DisposeDecorationSprites();
                PopulateDecorTab();
                mapPictureBox.Invalidate();
                UpdateStatusLabel();
                UpdatePropertiesPanel();
                return;
            }

            if (!ReferenceEquals(entry, _variantEntry)) { _variantEntry = entry; _variantIndex = 0; } // a different map starts on its default layout
            _currentEntry = entry;
            SyncVariantBox();
            UpdateMapScriptsMenu();

            // Enemies an older Dragon Radar placed with a lone waypoint hang the game (see EnemyRecords.StationaryBehavior).
            int repairedEnemies = 0;
            if (CurrentMapEntryAddress() is int repairAt)
            {
                repairedEnemies = EnemyRecords.RepairLoneWaypointEnemies(_rom, _game.MapEntries, entry);
                if (repairedEnemies > 0) entry.RefreshFrom(_rom, repairAt);
            }

            var layouts = MapLayouts(entry);
            int mapOffset;
            if (layouts.Count > 0) mapOffset = layouts[Math.Min(_variantIndex, layouts.Count - 1)];
            else
            {
                _rom.PushPosition(entry.VariationArray);
                mapOffset = _rom.ReadPointer();
                _rom.PopPosition();
            }
            _currentMapOffset = mapOffset;

            RefreshPaintLayerChoices(); // needs _currentMapOffset (set above); picks the first editable layer
            var (bitmap, tilesets, usedTilesets, hasUnsupportedLayer, collisionGrid) = MapRenderer.RenderMap(_rom, _game.Config, mapOffset, BuildRenderOptions());
            _currentMapBitmap = bitmap;
            _currentTilesets = tilesets;           // for the brush's live preview
            _currentUsedTilesets = usedTilesets;   // to restore this map's own tile list after browsing another map's
            _tileEditors.Clear();                  // layer chunk caches belong to the previous map
            _undoStack.Clear();                    // and so does the undo/redo history
            _redoStack.Clear();
            _currentStroke = new();
            UpdateUndoButton();
            _collisionEditor = null;
            _atlasToSlot.Clear();
            _sourceAtlasIndices = null;            // tile source back to "this map"
            SyncTileSourceBox();
            _hasUnsupportedLayer = hasUnsupportedLayer;
            _collisionGrid = collisionGrid;
            _tileUsageIndex = MapRenderer.BuildTileUsageIndex(_rom, mapOffset, _game?.Config);

            // mapPictureBox draws the bitmap manually (see mapPictureBox_Paint), not via
            // the Image property, so it doesn't auto-size to the map's real dimensions --
            // do it explicitly so mapScrollPanel's AutoScroll can reach every part of maps
            // bigger than the visible viewport (previously silently clipped, which is what
            // made entities/triggers near map edges look misplaced).
            SizeMapPicture();

            _currentEntities = EntityReader.ReadLevelGates(_rom, entry);
            _currentEntities.AddRange(EntityReader.ReadMapTriggers(_rom, entry));
            _currentEntities.AddRange(EntityReader.ReadVariationTriggers(_rom, mapOffset));
            _currentEntities.AddRange(EntityReader.ReadObjectArray(_rom, entry));
            _currentEntities.AddRange(EntityReader.ReadMapScripts(_rom, entry, _game?.Config));
            _currentEntities.AddRange(EntityReader.ReadMapItems(_rom, entry, mapOffset));
            _currentEntities.AddRange(EntityReader.ReadGraphicObjects(_rom, mapOffset));

            DisposeDecorationSprites();
            _decorationSprites = MapRenderer.RenderGraphicObjectSprites(_rom, _game.Config, mapOffset);
            PopulateTileList(tilesets, usedTilesets);
            PopulateDecorTab();

            mapPictureBox.Invalidate();
            UpdateStatusLabel();
            UpdatePropertiesPanel();
            if (repairedEnemies > 0)
            {
                _dirty = true;
                statusLabel.Text = $"Fixed {repairedEnemies} placed enemy/enemies that would hang the game (they stood on a single waypoint; " +
                    "they now stand and wait, like the game's own stationary enemies). Save the ROM to keep it.";
            }
        }

        private void DisposeDecorationSprites()
        {
            foreach (var sprite in _decorationSprites.Values)
                sprite.Dispose();
            _decorationSprites = new();
        }

        // Slices every used tileset sheet into individual TileSize x TileSize tiles
        // and shows one icon per tile in listView1, labeled with its absolute tile id.


        private static string SavedTileStampsPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBZKit", "tile_stamps.json");

        private void LoadSavedTileStamps()
        {
            _savedTileStamps.Clear();
            try
            {
                if (File.Exists(SavedTileStampsPath))
                {
                    var loaded = System.Text.Json.JsonSerializer.Deserialize<List<SavedTileStamp>>(File.ReadAllText(SavedTileStampsPath));
                    if (loaded != null) _savedTileStamps = loaded;
                }
            }
            catch { }
            RefreshSavedStampsCombo();
        }

        private void PersistSavedTileStamps()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SavedTileStampsPath)!);
                File.WriteAllText(SavedTileStampsPath, System.Text.Json.JsonSerializer.Serialize(_savedTileStamps, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not save tile stamps: {ex.Message}", "Saved stamps", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void RefreshSavedStampsCombo(string? selectName = null)
        {
            if (_savedStampsCombo == null) return;
            _savedStampsCombo.BeginUpdate();
            _savedStampsCombo.Items.Clear();
            foreach (var s in _savedTileStamps)
                _savedStampsCombo.Items.Add(s);
            _savedStampsCombo.EndUpdate();
            if (selectName != null)
            {
                var match = _savedTileStamps.FirstOrDefault(s => string.Equals(s.Name, selectName, StringComparison.OrdinalIgnoreCase));
                if (match != null) _savedStampsCombo.SelectedItem = match;
            }
            _deleteStampButton.Enabled = _savedStampsCombo.SelectedItem is SavedTileStamp;
        }

        private void SaveCurrentTileStamp()
        {
            if (_copiedTileStamp == null) return;
            using var dlg = new Form
            {
                Text = "Save Tile Stamp", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10),
            };
            var nameBox = new TextBox { Width = 240, PlaceholderText = "e.g. Tree, Door, Gate, Bridge..." };
            var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            flow.Controls.Add(new Label { Text = "Stamp name (Tree, Door, House, etc.):", AutoSize = true });
            flow.Controls.Add(nameBox);
            var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
            btns.Controls.AddRange([cancel, ok]);
            flow.Controls.Add(btns);
            dlg.Controls.Add(flow);
            dlg.AcceptButton = ok; dlg.CancelButton = cancel;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            string name = nameBox.Text.Trim();
            if (string.IsNullOrEmpty(name)) return;

            var filteredCells = _copiedTileStamp.Cells
                .Where(kv => _stampBgChecks[kv.Key.Layer] == null || _stampBgChecks[kv.Key.Layer].Checked)
                .ToList();
            if (filteredCells.Count == 0)
                filteredCells = _copiedTileStamp.Cells.ToList();

            var cells = filteredCells
                .Select(kv => new SavedTileStampCell(
                    kv.Key.Layer, kv.Key.Cx, kv.Key.Cy,
                    kv.Value.AtlasIndex, kv.Value.Flags,
                    kv.Value.RawSlot, kv.Value.SourceMapOffset,
                    kv.Value.AnimStripPtr, kv.Value.AnimFrameOffset))
                .ToList();
            _savedTileStamps.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            _savedTileStamps.Add(new SavedTileStamp(name, _copiedTileStamp.Cols, _copiedTileStamp.Rows, cells));
            _savedTileStamps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            PersistSavedTileStamps();
            RefreshSavedStampsCombo(name);
            statusLabel.Text = $"Saved tile stamp '{name}' ({_copiedTileStamp.Cols}x{_copiedTileStamp.Rows}, {string.Join("+", cells.Select(c => c.Layer).Distinct().OrderBy(l => l).Select(l => $"BG{l}"))}).";
        }

        private void LoadSelectedSavedStamp()
        {
            _deleteStampButton.Enabled = _savedStampsCombo.SelectedItem is SavedTileStamp;
            if (_savedStampsCombo.SelectedItem is not SavedTileStamp saved) return;

            var cells = new Dictionary<(int Layer, int Cx, int Cy), StampCell>();
            var presentLayers = new HashSet<int>();
            foreach (var c in saved.Cells)
            {
                cells[(c.Layer, c.Cx, c.Cy)] = new StampCell(c.AtlasIndex, c.Flags, c.RawSlot, c.SourceMapOffset, c.AnimStripPtr, c.AnimFrameOffset);
                presentLayers.Add(c.Layer);
            }
            if (presentLayers.Count > 0)
            {
                for (int l = 0; l < 4; l++)
                    if (_stampBgChecks[l] != null) _stampBgChecks[l].Checked = presentLayers.Contains(l);
            }

            Bitmap? preview = null;
            if (_rom != null && _game != null)
            {
                try
                {
                    preview = new Bitmap(saved.Cols * TileSize, saved.Rows * TileSize);
                    var pal = MapRenderer.ReadBGPalette(_rom, _game.Config);
                    using var pg = Graphics.FromImage(preview);
                    pg.InterpolationMode = InterpolationMode.NearestNeighbor;
                    pg.PixelOffsetMode = PixelOffsetMode.Half;
                    foreach (var kv in cells.OrderByDescending(k => k.Key.Layer))
                    {
                        if (kv.Value.AtlasIndex < 0) continue;
                        var sheet = MapRenderer.GetTilesetImage(_rom, _game.Config, kv.Value.AtlasIndex, pal);
                        int local = kv.Value.AtlasIndex % 256;
                        var srcRect = new Rectangle((local % 16) * TileSize, (local / 16) * TileSize, TileSize, TileSize);
                        using var tileBmp = new Bitmap(TileSize, TileSize);
                        using (var tg = Graphics.FromImage(tileBmp))
                            tg.DrawImage(sheet, new Rectangle(0, 0, TileSize, TileSize), srcRect, GraphicsUnit.Pixel);
                        bool fx = (kv.Value.Flags & (1 << 10)) != 0;
                        bool fy = (kv.Value.Flags & (1 << 11)) != 0;
                        if (fx && fy) tileBmp.RotateFlip(RotateFlipType.RotateNoneFlipXY);
                        else if (fx) tileBmp.RotateFlip(RotateFlipType.RotateNoneFlipX);
                        else if (fy) tileBmp.RotateFlip(RotateFlipType.RotateNoneFlipY);
                        pg.DrawImageUnscaled(tileBmp, kv.Key.Cx * TileSize, kv.Key.Cy * TileSize);
                    }
                }
                catch { }
            }

            _copiedTileStamp?.Preview?.Dispose();
            _copiedTileStamp = new TileStamp(saved.Cols, saved.Rows, cells, preview);
            if (_savedStampPreviewBox != null) _savedStampPreviewBox.Image = preview;
            _pasteTileStampCheck.Enabled = true;
            _saveStampButton.Enabled = true;
            _pasteTileStampCheck.Checked = true;
            statusLabel.Text = $"Loaded stamp '{saved.Name}' ({saved.Cols}x{saved.Rows}, {saved.LayerSummary()}) -- click on any map to paste.";
        }

        private void DeleteSelectedSavedStamp()
        {
            if (_savedStampsCombo.SelectedItem is not SavedTileStamp saved) return;
            _savedTileStamps.Remove(saved);
            PersistSavedTileStamps();
            RefreshSavedStampsCombo();
            if (_savedStampPreviewBox != null && _copiedTileStamp == null) _savedStampPreviewBox.Image = null;
            statusLabel.Text = $"Deleted saved stamp '{saved.Name}'.";
        }

        private void CaptureTileStamp(int worldX, int worldY, int cols, int rows)
        {
            if (_rom == null || _currentMapOffset <= 0) return;
            int[] atlas = TilesetTable.ReadAtlasIndices(_rom, _currentMapOffset);
            var animSeqs = TilesetTable.ReadAnimatedSequences(_rom, _currentMapOffset);
            var cells = new Dictionary<(int Layer, int Cx, int Cy), StampCell>();

            int stampMode = _stampModeCombo?.SelectedIndex ?? 0;
            int activeLayer = Math.Clamp(_paintLayerCombo.SelectedIndex, 0, 3);
            int minLayer = stampMode == 2 ? activeLayer : 0;
            int maxLayer = stampMode == 2 ? activeLayer : 3;

            if (stampMode != 2 && Enumerable.Range(0, 4).All(l => _stampBgChecks[l] != null && !_stampBgChecks[l].Checked))
            {
                statusLabel.Text = "Check at least one Stamp BG layer (BG0–BG3) to copy.";
                return;
            }

            for (int layer = minLayer; layer <= maxLayer; layer++)
            {
                if (stampMode != 2 && _stampBgChecks[layer] != null && !_stampBgChecks[layer].Checked) continue;
                var editor = GetTileEditor(layer);
                if (editor == null) continue;
                for (int cy = 0; cy < rows; cy++)
                {
                    for (int cx = 0; cx < cols; cx++)
                    {
                        ushort? raw = editor.GetTile(worldX + cx * TileSize, worldY + cy * TileSize);
                        if (raw is not ushort entry) continue;
                        int slot = entry & 0x3FF;
                        if (slot == 0) continue;
                        int flags = entry & ~0x3FF;

                        if (slot < atlas.Length)
                        {
                            cells[(layer, cx, cy)] = new StampCell(atlas[slot], flags);
                        }
                        else
                        {
                            foreach (var seq in animSeqs)
                            {
                                if (slot >= seq.VramOffset && slot < seq.VramOffset + seq.Frames)
                                {
                                    cells[(layer, cx, cy)] = new StampCell(
                                        AtlasIndex: -1,
                                        Flags: flags,
                                        RawSlot: slot,
                                        SourceMapOffset: _currentMapOffset,
                                        AnimStripPtr: seq.FirstStripPtr,
                                        AnimFrameOffset: slot - seq.VramOffset);
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            if (cells.Count == 0)
            {
                statusLabel.Text = "No static or animated tiles found in that rectangle.";
                return;
            }

            Bitmap? preview = null;
            if (_currentMapBitmap != null)
            {
                int w = cols * TileSize, h = rows * TileSize;
                var srcRect = Rectangle.Intersect(new Rectangle(worldX, worldY, w, h), new Rectangle(0, 0, _currentMapBitmap.Width, _currentMapBitmap.Height));
                if (srcRect.Width > 0 && srcRect.Height > 0)
                {
                    preview = new Bitmap(w, h);
                    using var pg = Graphics.FromImage(preview);
                    pg.DrawImage(_currentMapBitmap, srcRect.X - worldX, srcRect.Y - worldY, srcRect, GraphicsUnit.Pixel);
                }
            }

            _copiedTileStamp?.Preview?.Dispose();
            _copiedTileStamp = new TileStamp(cols, rows, cells, preview);
            if (_savedStampPreviewBox != null) _savedStampPreviewBox.Image = preview;
            _pasteTileStampCheck.Enabled = true;
            _saveStampButton.Enabled = true;
            _pasteTileStampCheck.Checked = true;
            int animCount = cells.Values.Count(c => c.IsAnimated);
            string animNote = animCount > 0 ? $", {animCount} animated" : "";
            string layerNote = string.Join("+", cells.Keys.Select(k => k.Layer).Distinct().OrderBy(l => l).Select(l => $"BG{l}"));
            statusLabel.Text = $"Copied {cols}x{rows} tile stamp ({layerNote}: {cells.Count} tiles{animNote}) -- click on any map to paste (Esc to stop).";
        }

        private void PasteTileStampAt(Point p)
        {
            if (_rom == null || _currentEntry == null || _copiedTileStamp == null) return;
            int baseX = FloorDiv(p.X, TileSize) * TileSize;
            int baseY = FloorDiv(p.Y, TileSize) * TileSize;

            var editors = new TileLayerEditor?[4];
            for (int l = 0; l < 4; l++) editors[l] = GetTileEditor(l);

            _currentStroke = new();
            var slotCache = new Dictionary<int, int>();
            var targetAnimSeqs = TilesetTable.ReadAnimatedSequences(_rom, _currentMapOffset);
            int placed = 0;
            int skippedAnim = 0;

            int stampMode = _stampModeCombo?.SelectedIndex ?? 0;
            int targetSingleLayer = Math.Clamp(_paintLayerCombo.SelectedIndex, 0, 3);

            var checkedMask = Enumerable.Range(0, 4).Select(l => _stampBgChecks[l]?.Checked ?? true).ToArray();
            bool anyChecked = checkedMask.Any(x => x);

            IEnumerable<KeyValuePair<(int Layer, int Cx, int Cy), StampCell>> toWrite;
            if (stampMode == 0)
            {
                toWrite = anyChecked
                    ? _copiedTileStamp.Cells.Where(kv => checkedMask[kv.Key.Layer])
                    : _copiedTileStamp.Cells;
            }
            else
            {
                // Flatten into targetSingleLayer: if multiple layers occupy (cx, cy), pick lowest layer index (topmost BG0 > BG1 > BG2 > BG3).
                var flattened = new Dictionary<(int Layer, int Cx, int Cy), StampCell>();
                foreach (var kv in _copiedTileStamp.Cells.OrderBy(k => k.Key.Layer))
                {
                    if (stampMode == 1 && anyChecked && !checkedMask[kv.Key.Layer]) continue;
                    var key = (targetSingleLayer, kv.Key.Cx, kv.Key.Cy);
                    if (!flattened.ContainsKey(key))
                        flattened[key] = kv.Value;
                }
                toWrite = flattened;
            }

            foreach (var ((layer, cx, cy), cell) in toWrite)
            {
                var editor = editors[layer];
                if (editor == null) continue;

                int targetSlot = -1;
                if (cell.IsAnimated)
                {
                    if (_currentMapOffset == cell.SourceMapOffset && cell.RawSlot > 0 && cell.RawSlot <= 0x3FF)
                    {
                        targetSlot = cell.RawSlot;
                    }
                    else
                    {
                        foreach (var seq in targetAnimSeqs)
                        {
                            if (seq.FirstStripPtr == cell.AnimStripPtr &&
                                cell.AnimFrameOffset >= 0 && cell.AnimFrameOffset < seq.Frames)
                            {
                                targetSlot = seq.VramOffset + cell.AnimFrameOffset;
                                break;
                            }
                        }
                    }

                    if (targetSlot <= 0 || targetSlot > 0x3FF)
                    {
                        skippedAnim++;
                        continue;
                    }
                }
                else
                {
                    if (!slotCache.TryGetValue(cell.AtlasIndex, out targetSlot))
                    {
                        targetSlot = TilesetTable.EnsureAtlasTile(_rom, _currentMapOffset, cell.AtlasIndex);
                        if (targetSlot < 0 || targetSlot > 0x3FF)
                        {
                            MessageBox.Show("This map's tileset is full (or overlaps animated tile slots), so not all tiles could be pasted.", "Paste tiles", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            break;
                        }
                        slotCache[cell.AtlasIndex] = targetSlot;
                    }
                }

                int wx = baseX + cx * TileSize;
                int wy = baseY + cy * TileSize;
                ushort? oldVal = editor.GetTile(wx, wy);
                if (oldVal == null) continue;
                ushort newVal = (ushort)(cell.Flags | targetSlot);
                if (editor.SetTile(wx, wy, newVal))
                {
                    _currentStroke.Add(new PaintEdit(false, layer, wx, wy, oldVal.Value, newVal));
                    placed++;
                }
            }

            PushCurrentStroke();
            if (placed > 0)
            {
                _dirty = true;
                RerenderMapView();
                _currentUsedTilesets = new HashSet<Range>(_currentTilesets.Keys);
                if (_tileSourceMap < 0) RefreshTilePaletteForLayer();
                if (_tileSourceMap < 0) RefreshTilePaletteForLayer();
                UpdateStatusLabel();
                mapPictureBox.Invalidate();
                statusLabel.Text = skippedAnim > 0
                    ? $"Pasted {placed} tile(s) at ({baseX}, {baseY}); skipped {skippedAnim} animated tile(s) (this map lacks that animation sequence)."
                    : $"Pasted {placed} tile(s) at ({baseX}, {baseY}).";
            }
            else if (skippedAnim > 0)
            {
                statusLabel.Text = $"Skipped {skippedAnim} animated tile(s) (this map lacks that animation sequence).";
            }
        }


        private void RefreshTileLayerMasks()
        {
            _tileLayerMasks.Clear();
            if (_rom == null || _game == null || _currentMapOffset <= 0 || _currentMapOffset + 0x24 > _rom.Length) return;
            for (int l = 0; l < 4; l++)
            {
                foreach (int tid in CollectLayerTileIds(_rom, _game.Config, _currentMapOffset, l))
                {
                    _tileLayerMasks.TryGetValue(tid, out int m);
                    _tileLayerMasks[tid] = m | (1 << l);
                }
            }
        }

        private void RefreshTilePaletteForLayer()
        {
            if (_rom == null || _game == null) return;
            if (_tileSourceMap >= 0 && _tileSourceMap < _game.MapEntries.Count)
            {
                TileSourceCombo_SelectedIndexChanged(this, EventArgs.Empty);
                return;
            }
            PopulateTileList(_currentTilesets, _currentUsedTilesets);
        }

        private HashSet<int>? GetSelectedLayerTileFilter()
        {
            if (_filterLayerTilesCheck == null || !_filterLayerTilesCheck.Checked || _rom == null || _game == null)
                return null;
            int layerIdx = Math.Clamp(_paintLayerCombo.SelectedIndex, 0, 3);
            int mapOffset = _currentMapOffset;
            if (_tileSourceMap >= 0 && _tileSourceMap < _game.MapEntries.Count)
            {
                var entry = _game.MapEntries[_tileSourceMap];
                _rom.PushPosition(entry.VariationArray);
                mapOffset = _rom.ReadPointer();
                _rom.PopPosition();
            }
            if (mapOffset <= 0 || mapOffset + 0x24 > _rom.Length) return null;
            return CollectLayerTileIds(_rom, _game.Config, mapOffset, layerIdx);
        }

        private static HashSet<int> CollectLayerTileIds(ROM rom, DrGero.Config.Game game, int mapOffset, int layerIndex)
        {
            var ids = new HashSet<int>();
            rom.PushPosition(mapOffset + 0x14 + layerIndex * 4);
            int layerAddr = rom.ReadPointer();
            rom.PopPosition();
            if (layerAddr <= 0 || layerAddr + 4 > rom.Length) return ids;

            rom.PushPosition(layerAddr);
            int handler = rom.ReadPointer();
            try
            {
                if (handler == game.TiledLayerHandler)
                {
                    if (layerAddr + 0x18 > rom.Length) return ids;
                    rom.Skip(0x10);
                    int numCols = rom.ReadByte();
                    int numRows = rom.ReadByte();
                    int total = numCols * numRows;
                    for (int c = 0; c < total; c++)
                    {
                        int chunkPtr = rom.ReadPointer();
                        if (chunkPtr <= 0 || chunkPtr >= rom.Length) continue;
                        byte[] bytes = JCALG1.Decompress(rom, chunkPtr);
                        for (int i = 0; i + 1 < bytes.Length; i += 2)
                        {
                            int tid = (bytes[i] | (bytes[i + 1] << 8)) & 0x3FF;
                            if (tid != 0) ids.Add(tid);
                        }
                    }
                }
                else if (handler == game.ScrollLayerHandler && handler != 0 && layerAddr + 0x20 <= rom.Length)
                {
                    rom.Skip(0x18);
                    int tilemapPtr = rom.ReadPointer();
                    if (tilemapPtr > 0 && tilemapPtr < rom.Length)
                    {
                        byte[] bytes = JCALG1.Decompress(rom, tilemapPtr);
                        for (int i = 0; i + 1 < bytes.Length; i += 2)
                        {
                            int tid = (bytes[i] | (bytes[i + 1] << 8)) & 0x3FF;
                            if (tid != 0) ids.Add(tid);
                        }
                    }
                }
                else if (handler == game.TwoFrameLayerHandler && handler != 0 && layerAddr + 8 <= rom.Length)
                {
                    int frame0Ptr = rom.ReadPointer();
                    if (frame0Ptr > 0 && frame0Ptr < rom.Length)
                    {
                        byte[] bytes = JCALG1.Decompress(rom, frame0Ptr);
                        for (int i = 0; i + 1 < bytes.Length; i += 2)
                        {
                            int tid = (bytes[i] | (bytes[i + 1] << 8)) & 0x3FF;
                            if (tid != 0) ids.Add(tid);
                        }
                    }
                }
            }
            catch { }
            finally { rom.PopPosition(); }
            return ids;
        }

        private void PopulateTileList(Dictionary<Range, Bitmap> tilesets, HashSet<Range> usedTilesets)
        {
            listView1.Items.Clear();
            _tileThumbnails.Images.Clear();
            listView1.LargeImageList = _tileThumbnails;
            listView1.View = View.LargeIcon;

            RefreshTileLayerMasks();
            var layerFilter = GetSelectedLayerTileFilter();
            int outputSize = _tileThumbnails.ImageSize.Width;

            var images = new List<Image>();
            var items = new List<ListViewItem>();

            foreach (var range in usedTilesets.OrderBy(r => r.Start.Value))
            {
                if (!tilesets.TryGetValue(range, out var sheet))
                    continue;

                int columns = sheet.Width / TileSize;
                int rows = sheet.Height / TileSize;
                int rangeStart = range.Start.Value;

                for (int row = 0; row < rows; row++)
                {
                    for (int col = 0; col < columns; col++)
                    {
                        int tileId = rangeStart + (row * columns) + col;
                        if (tileId > range.End.Value)
                            break;
                        if (layerFilter != null && !layerFilter.Contains(tileId))
                            continue;

                        var tileBmp = new Bitmap(outputSize, outputSize);
                        using (var g = Graphics.FromImage(tileBmp))
                        {
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImage(sheet,
                                new Rectangle(0, 0, outputSize, outputSize),
                                new Rectangle(col * TileSize, row * TileSize, TileSize, TileSize),
                                GraphicsUnit.Pixel);
                        }

                        images.Add(tileBmp);
                        string tip = $"Tile {tileId}";
                        if (_tileSourceMap < 0 && _tileLayerMasks.TryGetValue(tileId, out int lm) && lm != 0)
                            tip += " (" + string.Join(", ", Enumerable.Range(0, 4).Where(l => (lm & (1 << l)) != 0).Select(l => $"BG{l}")) + ")";
                        items.Add(new ListViewItem($"Tile {tileId}", images.Count - 1) { Tag = tileId, ToolTipText = tip });
                    }
                }
            }

            _tileThumbnails.Images.AddRange(images.ToArray());

            listView1.BeginUpdate();
            listView1.Items.AddRange(items.ToArray());
            listView1.EndUpdate();
            if (listView1.IsHandleCreated) SetListViewIconSpacing(listView1, 38, 38);

            foreach (var img in images)
                img.Dispose();

            UpdateSelectedTileInfo(); // the palette just changed (new map, or another map's tiles)
        }

        // Highlights every occurrence of the clicked tile on the map (see
        // MapRenderer.BuildTileUsageIndex and mapPictureBox_Paint's highlight box).
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private static void SetListViewIconSpacing(ListView lv, int cx, int cy)
        {
            const int LVM_SETICONSPACING = 0x1035;
            SendMessage(lv.Handle, LVM_SETICONSPACING, IntPtr.Zero, (IntPtr)((cy << 16) | (cx & 0xFFFF)));
        }

        private void listView1_SelectedIndexChanged(object? sender, EventArgs e)
        {
            var sel = new List<(int Col, int Row, int TileId)>();
            foreach (ListViewItem item in listView1.SelectedItems)
            {
                if (item.Tag is not int tid) continue;
                int col = Math.Max(0, item.Position.X / 38);
                int row = Math.Max(0, item.Position.Y / 38);
                sel.Add((col, row, tid));
            }

            _brushMultiCells.Clear();
            int? selected = sel.Count > 0 ? sel[0].TileId : null;
            if (sel.Count > 1)
            {
                int minC = sel.Min(s => s.Col);
                int minR = sel.Min(s => s.Row);
                foreach (var s in sel)
                    _brushMultiCells.Add((s.Col - minC, s.Row - minR, s.TileId));
            }

            if (selected.HasValue) _brushTileId = selected.Value;
            _highlightedTileId = _paintTilesButton is { Checked: true } || _tileSourceMap >= 0 && _sourceAtlasIndices != null ? null : selected;
            UpdateSelectedTileInfo();
            mapPictureBox.Invalidate();
        }

        // Overlay markers on top of _currentMapBitmap, plus editor state (selection/drag).
        private List<Entity> _currentEntities = new();
        private MapEntry? _currentEntry;
        private int _currentMapOffset;
        private int _selectedIndex = -1;
        private bool _dragging = false;
        private bool _resizing = false;
        private ResizeHandle _resizeHandle = ResizeHandle.None;
        private Point _dragGrabOffset; // cursor position relative to the entity's own X/Y at drag start
        private bool _dirty = false;
        private bool _hasUnsupportedLayer = false; // see MapRenderer.DrawLayer's 0x4FCD comment

        // Tile-list click-to-highlight: tileId -> every world-pixel position that tile
        // appears at across all 4 BG layers (see MapRenderer.BuildTileUsageIndex).
        private Dictionary<int, List<Point>> _tileUsageIndex = new();
        private int? _highlightedTileId;

        // graphicObjects decorations (trees, rocks, flight pads, etc) -- read as real
        // Entity records (EntityKind.Decoration, in _currentEntities) so they can be
        // selected/dragged like item pickups, instead of the old baked-into-the-bitmap
        // behavior. Keyed by Entity.SourceAddress (see MapRenderer.RenderGraphicObjectSprites).
        private Dictionary<int, Bitmap> _decorationSprites = new();

        // See MapRenderer.ReadCollisionMap's doc for how the collision grid was traced.
        private bool[,]? _collisionGrid;

        private static Color ColorFor(EntityKind kind) => kind switch
        {
            EntityKind.LevelGate => Color.Cyan,
            EntityKind.Object => Color.Yellow,
            EntityKind.SpawnScript => Color.Red,
            EntityKind.Trigger => Color.Lime,
            EntityKind.Character => Color.Orange,
            EntityKind.Enemy => Color.OrangeRed,
            EntityKind.Item => Color.Magenta,
            EntityKind.Decoration => Color.SpringGreen,
            _ => Color.White
        };

        private static GraphicsPath RoundedRectPath(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Max(0f, Math.Min(radius * 2f, Math.Min(r.Width, r.Height)));
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void DrawModernTriggerBox(Graphics g, Entity entity, int triggerNum, bool selected)
        {
            Color accent = Color.FromArgb(20, 184, 166); // teal for story/script triggers
            string label = $"Trigger {triggerNum}";

            if (ReadDoorWarp(entity) is { } warp)
            {
                accent = Color.FromArgb(245, 158, 11); // warm amber for warps/doors
                label = warp.Edge ? $"Edge -> Z{warp.Zone} A{warp.Area}" : $"Warp -> Z{warp.Zone} A{warp.Area}";
            }
            else if (IsSavePoint(entity))
            {
                accent = Color.FromArgb(168, 85, 247); // purple for save points
                label = $"Save {triggerNum}";
            }
            else if (_rom != null && TriggerRecordAddress(entity) is int rec and > 0 && rec + 4 <= _rom.Length)
            {
                uint handler = (uint)BitConverter.ToInt32(_rom.ReadBytesAt(rec, 4), 0);
                if (handler == 0x080191CBu)
                {
                    accent = Color.FromArgb(168, 85, 247);
                    label = $"Scouter {triggerNum}";
                }
                else if (handler == TriggerScriptHandler)
                {
                    label = $"Script {triggerNum}";
                }
            }

            var rect = new RectangleF(entity.X, entity.Y, Math.Max(2, entity.Width), Math.Max(2, entity.Height));
            var prevSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            try
            {
                float radius = Math.Min(4f, Math.Min(rect.Width, rect.Height) / 4f);
                using var path = RoundedRectPath(rect, radius);
                using (var fill = new SolidBrush(Color.FromArgb(selected ? 52 : 30, accent)))
                    g.FillPath(fill, path);

                if (selected)
                {
                    using var selPen = new Pen(Color.FromArgb(230, 245, 255), 1.6f);
                    g.DrawPath(selPen, path);
                }
                else
                {
                    using var borderPen = new Pen(Color.FromArgb(215, accent), 1.25f);
                    g.DrawPath(borderPen, path);
                }

                // Compact dark-glass pill badge in top-left corner when box is large enough
                if (rect.Width >= 24 && rect.Height >= 13)
                {
                    using var font = new Font("Segoe UI", 6.2f, FontStyle.Bold);
                    string shownLabel = label;
                    var sz = g.MeasureString(shownLabel, font);
                    if (sz.Width + 6f > rect.Width - 4f)
                    {
                        shownLabel = ReadDoorWarp(entity) is { } w2 ? (w2.Edge ? "Edge" : "Warp")
                            : label.StartsWith("Save") ? "Save"
                            : label.StartsWith("Scouter") ? "Scouter"
                            : $"T{triggerNum}";
                        sz = g.MeasureString(shownLabel, font);
                    }
                    float pw = Math.Min(rect.Width - 4f, sz.Width + 6f);
                    float ph = Math.Min(rect.Height - 4f, sz.Height + 1f);
                    if (pw >= 14f && ph >= 9f)
                    {
                        var pill = new RectangleF(rect.X + 2.5f, rect.Y + 2.5f, pw, ph);
                        using var pillPath = RoundedRectPath(pill, 2.5f);
                        using var pillBg = new SolidBrush(Color.FromArgb(195, 18, 22, 28));
                        using var pillBorder = new Pen(Color.FromArgb(180, accent), 0.8f);
                        using var txtBrush = new SolidBrush(Color.White);
                        g.FillPath(pillBg, pillPath);
                        g.DrawPath(pillBorder, pillPath);
                        var prevClip = g.Clip;
                        g.SetClip(pill, CombineMode.Intersect);
                        g.DrawString(shownLabel, font, txtBrush, pill.X + 3f, pill.Y + 0.5f);
                        g.Clip = prevClip;
                    }
                }

                // Corner resize handles on selected trigger
                if (selected)
                {
                    const float hs = 3.5f;
                    PointF[] corners =
                    [
                        new(rect.Left, rect.Top),
                        new(rect.Right, rect.Top),
                        new(rect.Left, rect.Bottom),
                        new(rect.Right, rect.Bottom),
                    ];
                    using var hFill = new SolidBrush(Color.White);
                    using var hPen = new Pen(accent, 1f);
                    foreach (var c in corners)
                    {
                        var hr = new RectangleF(c.X - hs / 2f, c.Y - hs / 2f, hs, hs);
                        g.FillRectangle(hFill, hr);
                        g.DrawRectangle(hPen, hr.X, hr.Y, hr.Width, hr.Height);
                    }
                }
            }
            finally
            {
                g.SmoothingMode = prevSmooth;
            }
        }

        private void mapPictureBox_Paint(object? sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            if (_currentMapBitmap == null)
            {
                g.Clear(Color.Black);
                return;
            }

            // Draw in map pixels at _zoom; the repaint area arrives in screen pixels, so convert it too.
            g.ScaleTransform(_zoom, _zoom);
            var mapClip = _zoom == 1f ? e.ClipRectangle : Rectangle.FromLTRB(
                (int)Math.Floor(e.ClipRectangle.Left / _zoom), (int)Math.Floor(e.ClipRectangle.Top / _zoom),
                (int)Math.Ceiling(e.ClipRectangle.Right / _zoom), (int)Math.Ceiling(e.ClipRectangle.Bottom / _zoom));
            e = new PaintEventArgs(g, mapClip);

            g.DrawImage(_currentMapBitmap, 0, 0, _currentMapBitmap.Width, _currentMapBitmap.Height);

            bool inGame = _inGameViewButton.Checked;
            if (!inGame && toolStrip_ShowCollision.Checked && _collisionGrid != null)
            {
                // Draw straight onto the screen via a throwaway same-size overlay bitmap rather
                // than mutating _currentMapBitmap -- the cached map bitmap must stay pristine
                // for the tile list (which reads from the tilesets dictionary, not the
                // composite, but best not to risk compounding tints anyway).
                //
                // Only the part being repainted (snapped out to whole 8x8 cells): building a
                // full-map-sized overlay on EVERY repaint made click-and-drag painting crawl.
                var bounds = new Rectangle(0, 0, _currentMapBitmap.Width, _currentMapBitmap.Height);
                var clip = Rectangle.Intersect(bounds, Rectangle.FromLTRB(
                    (e.ClipRectangle.Left / TileSize) * TileSize, (e.ClipRectangle.Top / TileSize) * TileSize,
                    ((e.ClipRectangle.Right + TileSize - 1) / TileSize) * TileSize, ((e.ClipRectangle.Bottom + TileSize - 1) / TileSize) * TileSize));
                if (clip.Width > 0 && clip.Height > 0)
                {
                    using var overlay = new Bitmap(clip.Width, clip.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    MapRenderer.DrawCollisionOverlay(_collisionGrid, overlay, clip.X / TileSize, clip.Y / TileSize);
                    g.DrawImage(overlay, clip.X, clip.Y);
                }
            }

            if (!inGame && _showBgTagsCheck != null && _showBgTagsCheck.Checked && _rom != null && _currentMapOffset > 0)
                DrawBgTagsOverlay(g, e.ClipRectangle);

            if (!inGame && _showGridCheck.Checked) DrawGrid(g, e.ClipRectangle);

            // Decorations are drawn as a background pass first: they're real, often-opaque
            // sprite art (rocks, save point consoles, etc) and previously rendered blank, so
            // drawing them in normal entity order (after triggers) never mattered. Now that
            // they render real pixels, a decoration sharing a trigger's exact spot (e.g. a
            // save point's console and its save trigger) would otherwise paint over and hide
            // the trigger's outline -- reported as "triggers not showing now that rocks are".
            // Points/rects/gates always draw in a second pass on top so they stay visible
            // regardless of what decoration art happens to sit under them.
            for (int i = 0; i < _currentEntities.Count; i++)
            {
                var entity = _currentEntities[i];
                if (entity.Kind == EntityKind.LevelGate && entity.SourceAddress == 0 && DecorSprite(entity.Handler) is { } rockSprite)
                    g.DrawImage(rockSprite, entity.X - rockSprite.Width / 2, entity.Y - rockSprite.Height / 2); // the rock a placed gate will get
                if (entity.Kind != EntityKind.Decoration) continue;

                // A placed, not-yet-saved decoration draws with its template's sprite (Handler = template record).
                if (DecorSprite(entity.SourceAddress != 0 ? entity.SourceAddress : entity.Handler) is { } sprite)
                {
                    if (entity.SourceAddress != 0 && _rom != null && !Decorations.IsVisible(_rom, entity.SourceAddress))
                    {
                        if (!inGame)
                        {
                            // Starts hidden in the game (record +0x17 = 0): faded so it doesn't look like it's there.
                            using var faded = new System.Drawing.Imaging.ImageAttributes();
                            faded.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = 0.35f });
                            g.DrawImage(sprite, new Rectangle(entity.X, entity.Y, sprite.Width, sprite.Height), 0, 0, sprite.Width, sprite.Height, GraphicsUnit.Pixel, faded);
                        }
                    }
                    else g.DrawImage(sprite, entity.X, entity.Y);
                }
                else if (!inGame)
                    using (var pen = new Pen(ColorFor(entity.Kind), 1))
                        g.DrawRectangle(pen, entity.X, entity.Y, entity.Width, entity.Height);

                if (!inGame && i == _selectedIndex && entity.Kind != EntityKind.Trigger)
                {
                    using var selectPen = new Pen(Color.White, 1) { DashStyle = DashStyle.Dash };
                    int w = entity.Width + 4;
                    int h = entity.Height + 4;
                    g.DrawRectangle(selectPen, entity.X - 2, entity.Y - 2, w, h);
                }
            }

            int triggerDrawIdx = 0;
            for (int i = 0; i < _currentEntities.Count; i++)
            {
                var entity = _currentEntities[i];
                if (entity.Kind == EntityKind.Decoration) continue;

                var color = ColorFor(entity.Kind);

                using var pen = new Pen(color, 1);

                if (entity.Width > 0 || entity.Height > 0)
                {
                    if (!inGame)
                    {
                        if (entity.Kind == EntityKind.Trigger)
                            DrawModernTriggerBox(g, entity, triggerDrawIdx++, i == _selectedIndex);
                        else
                            g.DrawRectangle(pen, entity.X, entity.Y, entity.Width, entity.Height);
                    }
                    else if (entity.Kind == EntityKind.Trigger)
                        triggerDrawIdx++;
                }
                else if (entity.Kind == EntityKind.LevelGate)
                {
                    // Mirrors the game's own overlay (see LevelGate_Create/sub_8010304 in
                    // IDA): a small number badge showing the required level. The real game
                    // sometimes shows '?' instead until the barrier's been scanned, but the
                    // editor always shows the actual value since that's more useful here.
                    string label = entity.TypeId.ToString();
                    using var font = new Font(FontFamily.GenericSansSerif, 7f, FontStyle.Bold);
                    var textSize = g.MeasureString(label, font);
                    var badgeRect = new RectangleF(entity.X - textSize.Width / 2 - 1, entity.Y - textSize.Height / 2, textSize.Width + 2, textSize.Height);

                    using (var bg = new SolidBrush(Color.FromArgb(200, 0, 0, 0)))
                        g.FillRectangle(bg, badgeRect);
                    g.DrawRectangle(pen, badgeRect.X, badgeRect.Y, badgeRect.Width, badgeRect.Height);
                    using (var textBrush = new SolidBrush(color))
                        g.DrawString(label, font, textBrush, badgeRect.X + 1, badgeRect.Y);
                }
                else
                {
                    // Object.TypeId is a real g_ItemsInGame id (see ReadObjectArray) --
                    // safe to use as an icon lookup. Item.TypeId is NOT: it's MapItem's
                    // itemIndex, an index into the map's decoration table (graphicObjects[],
                    // see ReadMapItems), a completely different numbering. Feeding it into
                    // ItemIconReader was drawing whatever pickup happened to share that
                    // small index (e.g. index 0-2) instead of the actual rock/object --
                    // confirmed against real ROM data for Zone1/Area1's three rocks.
                    // Character.TypeId IS the real spriteId (see ReadMapScripts) -- same
                    // value CharacterIconReader/the NPCs tab placement flow already use.
                    Bitmap? icon = _rom == null || _game == null ? null : entity.Kind switch
                    {
                        EntityKind.Object => ItemIconReader.GetIcon(_rom, _game.Config, entity.TypeId),
                        EntityKind.Character or EntityKind.Enemy => CharacterIconReader.GetIcon(_rom, _game.Config, entity.TypeId),
                        _ => null
                    };

                    if (icon != null)
                    {
                        g.DrawImage(icon, entity.X - icon.Width / 2, entity.Y - icon.Height / 2, icon.Width, icon.Height);
                    }
                    else if (!inGame)
                    {
                        using var brush = new SolidBrush(color);
                        g.FillEllipse(brush, entity.X - DotRadius, entity.Y - DotRadius, DotRadius * 2, DotRadius * 2);
                    }
                }

                if (!inGame && i == _selectedIndex)
                {
                    // Triggers resize from anywhere on their border (see GetResizeHandleAt),
                    // not a discrete handle, so the dashed outline itself IS the grab target --
                    // no separate handle square to draw.
                    using var selectPen = new Pen(Color.White, 1) { DashStyle = DashStyle.Dash };

                    if (entity.Width > 0 || entity.Height > 0)
                    {
                        // FIXED: X/Y is this rect's top-left corner, not a center point --
                        // expand outward from the real rect instead of the point-entity
                        // centered math below, which previously shifted the outline by half
                        // the trigger's own size instead of hugging its actual bounds.
                        g.DrawRectangle(selectPen, entity.X - 2, entity.Y - 2, entity.Width + 4, entity.Height + 4);
                    }
                    else
                    {
                        int w = (DotRadius * 2) + 4;
                        int h = (DotRadius * 2) + 4;
                        g.DrawRectangle(selectPen, entity.X - w / 2, entity.Y - h / 2, w, h);
                    }
                }
            }

            if (!_previewRunning && !inGame && _selectedIndex >= 0 && _selectedIndex < _currentEntities.Count)
            {
                var selEnt = _currentEntities[_selectedIndex];
                if (selEnt.Kind is EntityKind.Character or EntityKind.Enemy)
                {
                    var curFrom = new PointF(selEnt.X, selEnt.Y);
                    foreach (var mr in FindMapMovesForChar(selEnt.TypeId))
                    {
                        var to = new PointF(mr.Step.TargetX, mr.Step.TargetY);
                        using var pen = new Pen(mr.Step.Fly ? Color.Cyan : Color.Lime, 2f) { DashStyle = DashStyle.Dash };
                        g.DrawLine(pen, curFrom, to);
                        g.DrawEllipse(Pens.Yellow, to.X - 5, to.Y - 5, 10, 10);
                        using var font = new Font("Consolas", 7f, FontStyle.Bold);
                        g.DrawString($"({mr.Step.TargetX}, {mr.Step.TargetY})", font, Brushes.Yellow, to.X + 6, to.Y - 6);
                        curFrom = to;
                    }
                }
            }

            if (_previewRunning || _previewCompletedPaths.Count > 0)
            {
                DrawScriptPreviewOverlay(g);
            }

            if (!inGame && _visualScriptStepPreview is { } vsPreview)
            {
                DrawVisualScriptStepPreview(g, vsPreview);
            }

            if (!inGame && _pickedMapPoint is Point picked)
            {
                using var outerPen = new Pen(Color.Black, 3);
                using var innerPen = new Pen(Color.Yellow, 1);
                g.DrawLine(outerPen, picked.X - 8, picked.Y, picked.X + 8, picked.Y);
                g.DrawLine(outerPen, picked.X, picked.Y - 8, picked.X, picked.Y + 8);
                g.DrawLine(innerPen, picked.X - 8, picked.Y, picked.X + 8, picked.Y);
                g.DrawLine(innerPen, picked.X, picked.Y - 8, picked.X, picked.Y + 8);
                g.DrawEllipse(innerPen, picked.X - 4, picked.Y - 4, 8, 8);
                string tag = $"({picked.X}, {picked.Y})";
                using var font = new Font("Consolas", 7f, FontStyle.Bold);
                var sz = g.MeasureString(tag, font);
                float bx = Math.Min(picked.X + 6, Math.Max(0, _currentMapBitmap.Width - sz.Width - 2));
                float by = Math.Max(0, picked.Y - sz.Height - 4);
                using var bg = new SolidBrush(Color.FromArgb(200, 0, 0, 0));
                g.FillRectangle(bg, bx, by, sz.Width + 2, sz.Height);
                g.DrawString(tag, font, Brushes.Yellow, bx + 1, by);
            }

            // Tile-list click-to-highlight: outline every occurrence of the selected tile.
            if (!inGame && _highlightedTileId.HasValue && _tileUsageIndex.TryGetValue(_highlightedTileId.Value, out var highlightPositions))
            {
                using var highlightPen = new Pen(Color.Cyan, 1);
                foreach (var p in highlightPositions)
                {
                    g.DrawRectangle(highlightPen, p.X, p.Y, TileSize - 1, TileSize - 1);
                }
            }

            // Live preview while dragging out a new trigger's zone (see toolStrip_AddTrigger_Click).
            if (_stampDragStart != null && _stampDragCurrent != null)
            {
                int x1 = FloorDiv(Math.Min(_stampDragStart.Value.X, _stampDragCurrent.Value.X), TileSize) * TileSize;
                int y1 = FloorDiv(Math.Min(_stampDragStart.Value.Y, _stampDragCurrent.Value.Y), TileSize) * TileSize;
                int x2 = (FloorDiv(Math.Max(_stampDragStart.Value.X, _stampDragCurrent.Value.X), TileSize) + 1) * TileSize;
                int y2 = (FloorDiv(Math.Max(_stampDragStart.Value.Y, _stampDragCurrent.Value.Y), TileSize) + 1) * TileSize;
                using var fill = new SolidBrush(Color.FromArgb(45, 0, 220, 255));
                using var pen = new Pen(Color.Cyan, 1.5f) { DashStyle = DashStyle.Dash };
                g.FillRectangle(fill, x1, y1, x2 - x1, y2 - y1);
                g.DrawRectangle(pen, x1, y1, x2 - x1, y2 - y1);
            }

            if (_pasteTileStampCheck.Checked && _copiedTileStamp != null && _brushHover is { } hoverPt)
            {
                int px = FloorDiv(hoverPt.X, TileSize) * TileSize;
                int py = FloorDiv(hoverPt.Y, TileSize) * TileSize;
                int pw = _copiedTileStamp.Cols * TileSize;
                int ph = _copiedTileStamp.Rows * TileSize;
                if (_copiedTileStamp.Preview != null)
                {
                    using var attr = new System.Drawing.Imaging.ImageAttributes();
                    attr.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = 0.7f });
                    g.DrawImage(_copiedTileStamp.Preview, new Rectangle(px, py, pw, ph), 0, 0, pw, ph, GraphicsUnit.Pixel, attr);
                }
                using var pen = new Pen(Color.Lime, 1.5f) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(pen, px, py, pw, ph);
            }

            if (_placingTriggerStart != null && _placingTriggerCurrent != null)
            {
                var start = _placingTriggerStart.Value;
                var end = _placingTriggerCurrent.Value;
                int left = Math.Min(start.X, end.X);
                int top = Math.Min(start.Y, end.Y);
                int width = Math.Abs(end.X - start.X);
                int height = Math.Abs(end.Y - start.Y);

                using var previewPen = new Pen(Color.Yellow, 1) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(previewPen, left, top, width, height);
            }
        }

        // Resize grabs anywhere within this many pixels of a trigger's border (not a
        // discrete handle square) -- edges resize one dimension, corners resize both,
        // matching standard bounding-box-editor conventions.
        private const int EdgeGrabMargin = 4;

        private enum ResizeHandle { None, Top, Bottom, Left, Right, TopLeft, TopRight, BottomLeft, BottomRight }

        private static ResizeHandle GetResizeHandleAt(Entity entity, Point p)
        {
            var rect = new Rectangle(entity.X, entity.Y, entity.Width, entity.Height);

            bool nearLeft = Math.Abs(p.X - rect.Left) <= EdgeGrabMargin && p.Y >= rect.Top - EdgeGrabMargin && p.Y <= rect.Bottom + EdgeGrabMargin;
            bool nearRight = Math.Abs(p.X - rect.Right) <= EdgeGrabMargin && p.Y >= rect.Top - EdgeGrabMargin && p.Y <= rect.Bottom + EdgeGrabMargin;
            bool nearTop = Math.Abs(p.Y - rect.Top) <= EdgeGrabMargin && p.X >= rect.Left - EdgeGrabMargin && p.X <= rect.Right + EdgeGrabMargin;
            bool nearBottom = Math.Abs(p.Y - rect.Bottom) <= EdgeGrabMargin && p.X >= rect.Left - EdgeGrabMargin && p.X <= rect.Right + EdgeGrabMargin;

            if (nearTop && nearLeft) return ResizeHandle.TopLeft;
            if (nearTop && nearRight) return ResizeHandle.TopRight;
            if (nearBottom && nearLeft) return ResizeHandle.BottomLeft;
            if (nearBottom && nearRight) return ResizeHandle.BottomRight;
            if (nearLeft) return ResizeHandle.Left;
            if (nearRight) return ResizeHandle.Right;
            if (nearTop) return ResizeHandle.Top;
            if (nearBottom) return ResizeHandle.Bottom;
            return ResizeHandle.None;
        }

        private static Cursor CursorFor(ResizeHandle handle) => handle switch
        {
            ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
            ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
            ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
            ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
            _ => Cursors.Default
        };

        private int HitTest(Point clickLocation, bool skipTriggers = false)
        {
            // Iterate back-to-front so entities drawn last (on top) are picked first.
            for (int i = _currentEntities.Count - 1; i >= 0; i--)
            {
                var entity = _currentEntities[i];
                if (skipTriggers && entity.Kind == EntityKind.Trigger) continue; // Ctrl+Click passthrough -- see mapPictureBox_MouseDown

                if (entity.Width > 0 || entity.Height > 0)
                {
                    var rect = new Rectangle(entity.X, entity.Y, entity.Width, entity.Height);
                    if (rect.Contains(clickLocation))
                        return i;
                }
                else
                {
                    int dx = clickLocation.X - entity.X;
                    int dy = clickLocation.Y - entity.Y;
                    if (dx * dx + dy * dy <= (DotRadius + HitTestPadding) * (DotRadius + HitTestPadding))
                        return i;
                }
            }

            return -1;
        }

        // Every entity whose clickable region contains the point, topmost first -- for the
        // right-click disambiguation menu, where overlapping entities (e.g. a save trigger
        // sitting on top of its decoration) all need to be reachable, not just whichever one
        // HitTest's single-result would normally pick.
        private List<int> HitTestAll(Point p)
        {
            var results = new List<int>();
            for (int i = _currentEntities.Count - 1; i >= 0; i--)
            {
                var entity = _currentEntities[i];
                bool hit = entity.Width > 0 || entity.Height > 0
                    ? new Rectangle(entity.X, entity.Y, entity.Width, entity.Height).Contains(p)
                    : Math.Pow(p.X - entity.X, 2) + Math.Pow(p.Y - entity.Y, 2) <= Math.Pow(DotRadius + HitTestPadding, 2);

                if (hit) results.Add(i);
            }
            return results;
        }

        // 1-based position of the entity among entities of its own kind, in map/array order
        // ("Object #2 of 5") -- so several triggers/objects on one map are told apart in menus
        // and the Properties panel, and match the numbering Legacy's tree uses.
        private (int Ordinal, int Total) OrdinalOf(int index)
        {
            var kind = _currentEntities[index].Kind;
            int ordinal = 1 + _currentEntities.Take(index).Count(e => e.Kind == kind);
            int total = _currentEntities.Count(e => e.Kind == kind);
            return (ordinal, total);
        }

        // An enemy's or NPC's name, read live from the ROM's scouter entries (so a renamed entry shows its new name); null if none.
        private string? ScouterName(Entity entity) => _rom == null || _game == null ? null : entity.Kind switch
        {
            EntityKind.Enemy => ScouterNames.ForEnemy(_rom, _game.Config, entity.StatIndex, entity.TypeId),
            EntityKind.Character => ScouterNames.ForSprite(_rom, _game.Config, entity.TypeId),
            _ => null
        };

        private string NamePrefix(Entity entity) => ScouterName(entity) is { } name ? $"{name}, " : "";

        private string DescribeTriggerEntity(Entity entity, int zeroIdx)
        {
            var warps = FindWarps(entity);
            bool isWarp = warps.Count > 0;
            int separateIdx = 0;
            foreach (var e in _currentEntities)
            {
                if (e == entity) break;
                if (e.Kind == EntityKind.Trigger && (FindWarps(e).Count > 0) == isWarp)
                    separateIdx++;
            }
            string cond = entity.TypeId != 0 ? $" if {DescribeTriggerCondition(entity.TypeId)}" : "";
            if (isWarp)
                return $"Warp #{separateIdx} -> {DescribeWarpTarget(warps[0])} ({entity.Width}x{entity.Height}){cond}";
            return $"Trigger #{separateIdx} ({entity.Width}x{entity.Height}){cond}";
        }

        private string DescribeEntityAt(int index)
        {
            var entity = _currentEntities[index];
            int n = OrdinalOf(index).Ordinal;
            return entity.Kind switch
            {
                // TypeId for a mapTriggers[] trigger is its spawn condition (Condition_Evaluate), 0 for layout triggers.
                EntityKind.Trigger => DescribeTriggerEntity(entity, n - 1),
                EntityKind.Object => $"Object #{n} — item id {entity.TypeId}",
                EntityKind.Item => $"Item #{n} — id {entity.TypeId} (position approximate)",
                EntityKind.Decoration => $"Decoration #{n} — frame {entity.TypeId}",
                EntityKind.LevelGate => $"Level Gate #{n} — requires level {entity.TypeId}",
                EntityKind.Character => $"{(IsTalkableNpc(entity) || entity.SourceAddress == 0 && entity.Variant != 2 ? "NPC" : "Actor")} #{n} — {NamePrefix(entity)}sprite {entity.TypeId}",
                EntityKind.Enemy => $"Enemy #{n} — {NamePrefix(entity)}sprite {entity.TypeId}, stat {entity.StatIndex}",
                EntityKind.SpawnScript => $"Spawn Script #{n}",
                _ => entity.Kind.ToString()
            };
        }

        // Right-click, VS-style "select at cursor" menu: lists every entity overlapping the
        // click point so you can pick exactly which one, rather than only ever getting
        // whichever is topmost. Complements Ctrl+Click (which passes through triggers to
        // whatever's underneath in one step) -- this covers picking between anything else
        // that overlaps too, trigger or not.
        private void ShowEntityContextMenu(Point location)
        {
            var hits = HitTestAll(location);
            if (hits.Count == 0)
            {
                bool showBgMove = _showBgTagsCheck != null && _showBgTagsCheck.Checked;
                var emptyMenu = new ContextMenuStrip();
                int rx = location.X, ry = location.Y;
                emptyMenu.Items.Add($"Mark point ({rx}, {ry})", null, (_, _) =>
                {
                    _pickedMapPoint = location;
                    UpdatePickedCoordsMenu();
                    statusLabel.Text = $"Picked location: X={rx}, Y={ry}";
                    mapPictureBox.Invalidate();
                });
                emptyMenu.Items.Add($"Copy {rx}, {ry}", null, (_, _) =>
                {
                    Clipboard.SetText($"{rx}, {ry}");
                    statusLabel.Text = $"Copied to clipboard: {rx}, {ry}";
                });
                if (_currentEntry != null)
                {
                    int rz = _currentEntry.Zone, ra = _currentEntry.Area, rv = Math.Max(1, (int)_currentEntry.Variation);
                    emptyMenu.Items.Add($"Copy WarpToMapWithSpawns({rz}, {ra}, {rv}, {rx}, {ry});", null, (_, _) =>
                    {
                        string s = $"WarpToMapWithSpawns({rz}, {ra}, {rv}, {rx}, {ry});";
                        Clipboard.SetText(s);
                        statusLabel.Text = $"Copied: {s}";
                    });
                    emptyMenu.Items.Add($"Copy WalkToPosition(0, {rx}, {ry});", null, (_, _) =>
                    {
                        string s = $"WalkToPosition(0, {rx}, {ry});";
                        Clipboard.SetText(s);
                        statusLabel.Text = $"Copied: {s}";
                    });
                }
                if (_copiedEntity != null || showBgMove) emptyMenu.Items.Add(new ToolStripSeparator());
                if (_copiedEntity != null)
                {
                    emptyMenu.Items.Add($"Paste {_copiedEntity.Label} here", null, (_, _) =>
                    {
                        int px = location.X, py = location.Y;
                        if (_snapGridCheck.Checked) { px = (int)Math.Round(px / (double)TileSize) * TileSize; py = (int)Math.Round(py / (double)TileSize) * TileSize; }
                        PasteCopiedEntityAt(px, py);
                    });
                }
                if (showBgMove)
                {
                    if (emptyMenu.Items.Count > 0) emptyMenu.Items.Add(new ToolStripSeparator());
                    for (int bg = 0; bg < 4; bg++)
                    {
                        int targetBg = bg;
                        emptyMenu.Items.Add($"Move tile here to BG{bg}", null, (_, _) => MoveSingleCellToLayer(location, targetBg));
                    }
                }
                emptyMenu.Show(mapPictureBox, ToScreen(location));
                return;
            }

            // Flat menu -- no layers to dig through, so right-clicking anywhere inside a
            // (transparent) trigger works. With one thing under the cursor it's just
            //     Edit Trigger code... / Select / Delete
            // and with several overlapping, each action lists them by name + number.
            bool multi = hits.Count > 1;
            string Name(int idx) => multi ? DescribeEntityAt(idx) : KindName(_currentEntities[idx].Kind);

            var menu = new ContextMenuStrip();

            // NPCs and enemies: two choices, Quest Dialogue and Idle Dialogue (EntityDialogue.cs). Each opens that half of
            // what the sprite says, with an Edit button for the whole table. Greyed out when it has none of that kind.
            int viewItems = 0;
            foreach (int idx in hits)
            {
                int captured = idx;
                if (_currentEntities[captured].Kind is not (EntityKind.Character or EntityKind.Enemy)) continue;
                var (quest, idle) = CountDialogue(captured);
                string who = multi ? $"{Name(captured)}: " : "";
                menu.Items.Add(new ToolStripMenuItem($"{who}Quest Dialogue ({quest})...", null, (_, _) => OpenDialogueEditor(captured, quest: true)));
                menu.Items.Add(new ToolStripMenuItem($"{who}Idle Dialogue ({idle})...", null, (_, _) => OpenDialogueEditor(captured, quest: false)));
                viewItems++;
            }
            if (viewItems > 0) menu.Items.Add(new ToolStripSeparator());

            var editable = hits.Where(i => _currentEntities[i].Kind is EntityKind.Trigger or EntityKind.Object or EntityKind.Character or EntityKind.Enemy
                || (_currentEntities[i].Kind == EntityKind.Item && _currentEntities[i].SourceAddress != 0)).ToList();
            foreach (int idx in editable)
            {
                int captured = idx;
                var ent = _currentEntities[captured];
                if (ent.Kind is EntityKind.Character or EntityKind.Enemy)
                {
                    // NPCs and enemies get separate entries for what they SAY/DO and for when they appear (Check Flag).
                    bool talkable = IsTalkableNpc(ent);
                    if (ent.Kind == EntityKind.Enemy)
                    {
                        menu.Items.Add($"Edit {Name(captured)} script / dialogue...", null, (_, _) => { SelectEntity(captured); EditSelectedPayload(dialogue: false); });
                        if (ent.SourceAddress > 0)
                            menu.Items.Add($"Edit {Name(captured)} check flag (spawn)...", null, (_, _) => { SelectEntity(captured); EditSelectedPayload(condition: true); });
                    }

                    if (ent.Kind == EntityKind.Character)
                    {
                        if (talkable)
                            menu.Items.Add($"Edit {Name(captured)} dialogue...", null, (_, _) => { SelectEntity(captured); EditSelectedPayload(dialogue: true); });
                        menu.Items.Add($"Edit {Name(captured)} check flag (spawn)...", null, (_, _) => { SelectEntity(captured); EditSelectedPayload(condition: true); });
                    }

                    if (!talkable)
                        menu.Items.Add($"Add a dialogue trigger over {Name(captured)}...", null, (_, _) => { SelectEntity(captured); AddDialogueTriggerForSelected(); });
                }
                else
                {
                    if (ent.Kind == EntityKind.Trigger)
                    {
                        string who = multi ? $"{Name(captured)}: " : "";
                        bool mainList = IsMainListTrigger(ent);
                        menu.Items.Add(new ToolStripMenuItem(mainList
                            ? $"{who}Appears when {DescribeTriggerCondition(ent.TypeId)}"
                            : $"{who}Always present (map layout trigger, no condition)") { Enabled = false });
                        if (mainList)
                            menu.Items.Add($"Edit {Name(captured)} check flag...", null, (_, _) => { SelectEntity(captured); EditSelectedPayload(condition: true); });
                        foreach (var target in FindWarps(ent))
                        {
                            var t = target;
                            menu.Items.Add($"{who}Go to {DescribeWarpTarget(t)}", null, (_, _) => GoToWarp(t));
                        }
                        if (ReadDoorWarp(ent) != null)
                        {
                            menu.Items.Add($"Edit {Name(captured)} warp destination...", null, (_, _) => { SelectEntity(captured); EditDoorWarp(captured); });
                            continue; // a door has no script; its payload is the destination above
                        }
                    }
                    else if (ent.SourceAddress > 0)
                    {
                        menu.Items.Add($"Edit {Name(captured)} check flag...", null, (_, _) => { SelectEntity(captured); EditSelectedPayload(condition: true); });
                    }
                    menu.Items.Add($"Edit {Name(captured)} script / dialogue...", null, (_, _) =>
                    {
                        SelectEntity(captured);
                        EditSelectedPayload();
                    });
                }
            }
            if (editable.Count > 0) menu.Items.Add(new ToolStripSeparator());

            foreach (int idx in hits)
            {
                int captured = idx;
                menu.Items.Add(multi ? $"Select {Name(captured)}" : "Select", null, (_, _) => SelectEntity(captured));
            }
            foreach (int idx in hits)
            {
                int captured = idx;
                if (CanCopyEntity(_currentEntities[captured]))
                    menu.Items.Add(multi ? $"Copy {Name(captured)}" : "Copy", null, (_, _) => CopyEntityAt(captured));
            }
            if (_showBgTagsCheck != null && _showBgTagsCheck.Checked)
            {
                var bgSub = new ToolStripMenuItem("Move tile here to...");
                for (int bg = 0; bg < 4; bg++)
                {
                    int targetBg = bg;
                    bgSub.DropDownItems.Add($"BG{bg}", null, (_, _) => MoveSingleCellToLayer(location, targetBg));
                }
                menu.Items.Add(bgSub);
            }
            if (_copiedEntity != null)
            {
                menu.Items.Add($"Paste {_copiedEntity.Label} here", null, (_, _) =>
                {
                    int px = location.X, py = location.Y;
                    if (_snapGridCheck.Checked) { px = (int)Math.Round(px / (double)TileSize) * TileSize; py = (int)Math.Round(py / (double)TileSize) * TileSize; }
                    PasteCopiedEntityAt(px, py);
                });
            }
            menu.Items.Add(new ToolStripSeparator());

            foreach (int idx in hits)
            {
                int captured = idx;
                menu.Items.Add(multi ? $"Delete {Name(captured)}" : "Delete", null, (_, _) => DeleteEntityAt(captured));
            }

            menu.Show(mapPictureBox, ToScreen(location)); // location is in map pixels
        }


        private sealed record CopiedEntity(
            EntityKind Kind,
            string Label,
            Entity TemplateEntity,
            byte[]? RawRecord = null,
            int PositionOffset = -1,
            int TriggerVTable = 0,
            byte[]? TriggerData = null
        );

        private CopiedEntity? _copiedEntity;

        private static bool CanCopyEntity(Entity entity) => entity.Kind is
            EntityKind.Trigger or EntityKind.Character or EntityKind.Enemy or EntityKind.SpawnScript or
            EntityKind.Object or EntityKind.Decoration or EntityKind.LevelGate;

        private void CopyEntityAt(int index)
        {
            if (_rom == null || index < 0 || index >= _currentEntities.Count) return;
            var entity = _currentEntities[index];
            if (!CanCopyEntity(entity)) return;

            string label = $"{NamePrefix(entity)}{KindName(entity.Kind)}";

            if (entity.Kind == EntityKind.Trigger)
            {
                if (entity.SourceAddress == 0) return;
                int vTableFull;
                int dataPtr;
                if (IsMainListTrigger(entity))
                {
                    vTableFull = BitConverter.ToInt32(_rom.ReadBytesAt(entity.SourceAddress, 4));
                    _rom.PushPosition(entity.SourceAddress + 4);
                    dataPtr = _rom.ReadPointer();
                    _rom.PopPosition();
                    if (dataPtr <= 0) return;
                }
                else
                {
                    _rom.PushPosition(entity.SourceAddress);
                    dataPtr = _rom.ReadPointer();
                    _rom.PopPosition();
                    if (dataPtr <= 0) return;
                    vTableFull = NewTriggerVTable;
                }
                byte[] triggerData = _rom.ReadBytesAt(dataPtr, 24);
                _copiedEntity = new CopiedEntity(entity.Kind, label, entity, TriggerVTable: vTableFull, TriggerData: triggerData);
                statusLabel.Text = $"Copied {label} -- right-click any map (or press Ctrl+V) to paste.";
                return;
            }

            if (entity.Kind is EntityKind.Character or EntityKind.Enemy or EntityKind.SpawnScript && entity.SourceAddress != 0)
            {
                int recSize = 32;
                if (entity.Kind == EntityKind.Enemy)
                {
                    int bCount = BitConverter.ToInt32(_rom.ReadBytesAt(entity.SourceAddress + EnemyRecords.BehaviorCountOffset, 4));
                    if (bCount is > 0 and <= 64)
                        recSize = Math.Max(32, EnemyRecords.BehaviorListOffset + bCount * 4);
                }
                byte[] rec = _rom.ReadBytesAt(entity.SourceAddress, recSize);
                int posOff = entity.PositionAddress >= entity.SourceAddress && entity.PositionAddress + 4 <= entity.SourceAddress + recSize
                    ? entity.PositionAddress - entity.SourceAddress
                    : -1;
                _copiedEntity = new CopiedEntity(entity.Kind, label, entity, RawRecord: rec, PositionOffset: posOff);
                statusLabel.Text = $"Copied {label} -- right-click any map (or press Ctrl+V) to paste.";
                return;
            }

            if (entity.Kind == EntityKind.Decoration && entity.SourceAddress != 0)
            {
                var tpl = entity with { SourceAddress = 0, Handler = entity.SourceAddress, StatIndex = _currentMapOffset, CollectionMsg = 0 };
                _copiedEntity = new CopiedEntity(entity.Kind, label, tpl);
                statusLabel.Text = $"Copied {label} -- right-click any map (or press Ctrl+V) to paste.";
                return;
            }

            if (entity.Kind == EntityKind.LevelGate && entity.SourceAddress != 0 && _currentEntry != null)
            {
                var bundle = LevelGates.Read(_rom, _currentEntry, entity.SourceAddress);
                if (bundle == null) return;
                int baseAt = BitConverter.ToInt32(_rom.ReadBytesAt(_currentMapOffset + 0x28, 4)) & 0x01FFFFFF;
                int rockRecord = baseAt > 0 ? baseAt + bundle.GraphicId * 24 : 0;
                if (rockRecord <= 0) return;
                var tpl = new Entity(EntityKind.LevelGate, entity.X, entity.Y, bundle.Level, SourceAddress: 0,
                    Handler: rockRecord, Variant: bundle.Character, StatIndex: _currentMapOffset);
                _copiedEntity = new CopiedEntity(entity.Kind, label, tpl);
                statusLabel.Text = $"Copied {label} -- right-click any map (or press Ctrl+V) to paste.";
                return;
            }

            // Object or pending (SourceAddress == 0) Character/Enemy/Decoration/LevelGate
            _copiedEntity = new CopiedEntity(entity.Kind, label, entity with { SourceAddress = 0 });
            statusLabel.Text = $"Copied {label} -- right-click any map (or press Ctrl+V) to paste.";
        }

        private void PasteCopiedEntityAt(int pasteX, int pasteY)
        {
            if (_rom == null || _currentEntry == null || _copiedEntity == null) return;
            var copied = _copiedEntity;

            if (copied.Kind == EntityKind.Trigger && copied.TriggerData != null)
            {
                int? mapEntryAddress = CurrentMapEntryAddress();
                if (mapEntryAddress == null) return;

                byte[] cloneBytes = (byte[])copied.TriggerData.Clone();
                int w = Math.Max(8, copied.TemplateEntity.Width);
                int h = Math.Max(8, copied.TemplateEntity.Height);
                BitConverter.GetBytes((short)pasteX).CopyTo(cloneBytes, 8);
                BitConverter.GetBytes((short)pasteY).CopyTo(cloneBytes, 10);
                BitConverter.GetBytes((short)(pasteX + w)).CopyTo(cloneBytes, 12);
                BitConverter.GetBytes((short)(pasteY + h)).CopyTo(cloneBytes, 14);

                int newDataPtrFileOffset = _rom.AllocateFreeSpace(cloneBytes.Length);
                _rom.WriteBytesAt(newDataPtrFileOffset, cloneBytes);
                int newDataPtrFull = 0x08000000 | newDataPtrFileOffset;

                int oldCount = _currentEntry.TriggerCount;
                byte[] existingArray = oldCount > 0 ? _rom.ReadBytesAt(_currentEntry.MapTriggers, oldCount * 8) : Array.Empty<byte>();
                byte[] newArray = new byte[existingArray.Length + 8];
                Buffer.BlockCopy(existingArray, 0, newArray, 0, existingArray.Length);
                BitConverter.GetBytes(copied.TriggerVTable).CopyTo(newArray, existingArray.Length);
                BitConverter.GetBytes(newDataPtrFull).CopyTo(newArray, existingArray.Length + 4);

                int newArrayFileOffset = _rom.AllocateFreeSpace(newArray.Length);
                _rom.WriteBytesAt(newArrayFileOffset, newArray);
                _rom.PatchInt32(mapEntryAddress.Value + 0x10, 0x08000000 | newArrayFileOffset);
                _rom.PatchByte(mapEntryAddress.Value + 3, (byte)Math.Min(255, oldCount + 1));

                _currentEntry.MapTriggers = newArrayFileOffset;
                _currentEntry.TriggerCount = (byte)Math.Min(255, oldCount + 1);
                _dirty = true;
                RescanQuestsAndFlags();

                int newTriggerSlot = newArrayFileOffset + existingArray.Length;
                RefreshMapKeepingPending();
                _selectedIndex = _currentEntities.FindIndex(e => e.Kind == EntityKind.Trigger && e.SourceAddress == newTriggerSlot);
                UpdateStatusLabel();
                UpdatePropertiesPanel();
                mapPictureBox.Invalidate();
                statusLabel.Text = $"Pasted {copied.Label} at ({pasteX}, {pasteY}).";
                return;
            }

            if (copied.Kind is EntityKind.Character or EntityKind.Enemy or EntityKind.SpawnScript && copied.RawRecord != null)
            {
                int? mapEntryAddress = CurrentMapEntryAddress();
                if (mapEntryAddress == null) return;

                byte[] rec = (byte[])copied.RawRecord.Clone();
                int newRecordAddr = _rom.AllocateFreeSpace(rec.Length);
                _rom.WriteBytesAt(newRecordAddr, rec);

                if (copied.Kind == EntityKind.Enemy)
                {
                    // Clone any waypoint structs so moving the pasted enemy never moves the original's waypoints.
                    int bCount = BitConverter.ToInt32(_rom.ReadBytesAt(newRecordAddr + EnemyRecords.BehaviorCountOffset, 4));
                    if (bCount is > 0 and <= 64)
                    {
                        for (int i = 0; i < bCount; i++)
                        {
                            int ptrField = newRecordAddr + EnemyRecords.BehaviorListOffset + i * 4;
                            uint rawPtr = BitConverter.ToUInt32(_rom.ReadBytesAt(ptrField, 4));
                            int wp = (int)(rawPtr & 0x01FFFFFF);
                            if (rawPtr is >= 0x08000000 and < 0x0A000000 && wp + 8 <= _rom.Length &&
                                BitConverter.ToInt32(_rom.ReadBytesAt(wp, 4)) == EnemyRecords.WaypointHandler)
                            {
                                byte[] wpBytes = _rom.ReadBytesAt(wp, 8);
                                int newWp = _rom.AllocateFreeSpace(8);
                                _rom.WriteBytesAt(newWp, wpBytes);
                                _rom.PatchInt32(ptrField, 0x08000000 | newWp);
                            }
                        }
                    }
                    EnemyRecords.Move(_rom, newRecordAddr, pasteX, pasteY);
                }
                else if (copied.PositionOffset >= 0 && copied.PositionOffset + 4 <= rec.Length)
                {
                    _rom.PatchInt16(newRecordAddr + copied.PositionOffset, (short)pasteX);
                    _rom.PatchInt16(newRecordAddr + copied.PositionOffset + 2, (short)pasteY);
                }

                int oldCount = _currentEntry.ScriptCount;
                byte[] existingArray = oldCount > 0 && _currentEntry.MapScripts != 0
                    ? _rom.ReadBytesAt(_currentEntry.MapScripts, oldCount * 4)
                    : Array.Empty<byte>();
                byte[] newArray = new byte[existingArray.Length + 4];
                Buffer.BlockCopy(existingArray, 0, newArray, 0, existingArray.Length);
                BitConverter.GetBytes(0x08000000 | newRecordAddr).CopyTo(newArray, existingArray.Length);

                int newArrayFileOffset = _rom.AllocateFreeSpace(newArray.Length);
                _rom.WriteBytesAt(newArrayFileOffset, newArray);
                _rom.PatchInt32(mapEntryAddress.Value + 0x14, 0x08000000 | newArrayFileOffset);
                _rom.PatchByte(mapEntryAddress.Value + 4, (byte)Math.Min(255, oldCount + 1));

                _currentEntry.MapScripts = newArrayFileOffset;
                _currentEntry.ScriptCount = (byte)Math.Min(255, oldCount + 1);
                _dirty = true;
                RescanQuestsAndFlags();

                RefreshMapKeepingPending();
                _selectedIndex = _currentEntities.FindIndex(e => e.SourceAddress == newRecordAddr);
                UpdateStatusLabel();
                UpdatePropertiesPanel();
                mapPictureBox.Invalidate();
                statusLabel.Text = $"Pasted {copied.Label} at ({pasteX}, {pasteY}).";
                return;
            }

            // Object, Decoration, LevelGate, or pending Character/Enemy
            var pasted = copied.TemplateEntity with { X = pasteX, Y = pasteY, SourceAddress = 0 };
            _currentEntities.Add(pasted);
            _selectedIndex = _currentEntities.Count - 1;
            _dirty = true;
            UpdateStatusLabel();
            UpdatePropertiesPanel();
            mapPictureBox.Invalidate();
            statusLabel.Text = $"Pasted {copied.Label} at ({pasteX}, {pasteY}) -- Save ROM to write it.";
        }

        private static string KindName(EntityKind kind) => kind switch
        {
            EntityKind.Character => "NPC",
            EntityKind.Enemy => "Enemy",
            EntityKind.LevelGate => "Level Gate",
            EntityKind.SpawnScript => "Spawn Script",
            _ => kind.ToString()
        };

        private void SelectEntity(int index)
        {
            _selectedIndex = index;
            UpdateStatusLabel();
            UpdatePropertiesPanel();
            mapPictureBox.Invalidate();
        }

        /// <summary>
        /// Removes one entity from the current map. Not-yet-saved placements just leave the
        /// list; saved triggers/objects/NPCs/level gates are removed from their array in the
        /// ROM (rebuilt one slot shorter in free space, count decremented -- the removed record
        /// and old array become unreachable bytes, same no-reclaim approach as everywhere else
        /// here). Kinds without a known array format (items, decorations) are refused with a
        /// message rather than half-deleted. There's no undo: the in-memory ROM changes at once,
        /// but nothing reaches disk until Save ROM As.
        /// </summary>
        private void DeleteEntityAt(int index)
        {
            if (_rom == null || index < 0 || index >= _currentEntities.Count) return;
            var entity = _currentEntities[index];
            string what = DescribeEntityAt(index);

            if (entity.SourceAddress == 0)
            {
                _currentEntities.RemoveAt(index);
                _selectedIndex = -1;
                _dirty = true;
                UpdateStatusLabel();
                UpdatePropertiesPanel();
                mapPictureBox.Invalidate();
                statusLabel.Text = $"Deleted {what} (it hadn't been saved yet).";
                return;
            }

            int? mapEntryAddressOrNull = CurrentMapEntryAddress();
            if (mapEntryAddressOrNull == null || _currentEntry == null) return;
            int mapEntryAddress = mapEntryAddressOrNull.Value;
            var entry = _currentEntry;

            if (entity.Kind == EntityKind.LevelGate)
            {
                // The whole gate: number, barrier item, and the rock (scripted away on every load, the way the game
                // keeps a broken rock gone -- decorations can't be removed outright, see LevelGates.Delete).
                string gateNote = LevelGates.Delete(_rom, entry, mapEntryAddress, MapLayouts(entry), entity.SourceAddress);
                _selectedIndex = -1;
                ReloadKeepingSelection(-1);
                statusLabel.Text = $"Deleted {what}: its number, barrier and collision are gone, and the rock is removed whenever the map loads. {gateNote}".Trim();
                return;
            }

            if (entity.Kind == EntityKind.Decoration)
            {
                MessageBox.Show("A saved decoration can't be deleted: items and level gates find decorations by their position in the layout's list, " +
                    "so removing one would shift the rest. Move it out of the way instead, or delete the level gate it belongs to.",
                    "Delete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // (array pointer field, count field, element stride, slot in that array) per kind.
            int ptrField, countField, stride, arrayBase, count, slot = -1;
            switch (entity.Kind)
            {
                case EntityKind.Trigger:
                    ptrField = 0x10; countField = 0x03; stride = 8; arrayBase = entry.MapTriggers; count = entry.TriggerCount;
                    slot = (entity.SourceAddress - arrayBase) / stride;
                    break;
                case EntityKind.Object:
                    ptrField = 0x1C; countField = 0x06; stride = 4; arrayBase = entry.MapObjects; count = entry.ObjectCount;
                    slot = (entity.SourceAddress - arrayBase) / stride; // SourceAddress is the array slot itself
                    break;
                case EntityKind.LevelGate:
                    ptrField = 0x20; countField = 0x07; stride = 8; arrayBase = entry.NpcArray; count = entry.NpcCount;
                    slot = (entity.SourceAddress - arrayBase) / stride;
                    break;
                case EntityKind.Character:
                case EntityKind.Enemy:
                case EntityKind.SpawnScript:
                    // mapScripts[] is a pointer array; the entity's SourceAddress is the RECORD the
                    // pointer refers to, so find the slot whose pointer matches it.
                    ptrField = 0x14; countField = 0x04; stride = 4; arrayBase = entry.MapScripts; count = entry.ScriptCount;
                    for (int i = 0; i < count; i++)
                    {
                        _rom.PushPosition(arrayBase + i * 4);
                        int recordAddress = _rom.ReadPointer();
                        _rom.PopPosition();
                        if (recordAddress == entity.SourceAddress) { slot = i; break; }
                    }
                    break;
                default:
                    MessageBox.Show($"Deleting a {entity.Kind} isn't supported yet.", "Delete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
            }

            if (arrayBase <= 0 || slot < 0 || slot >= count)
            {
                MessageBox.Show($"{what} isn't in this map's own array (it may come from the map's variation data), so it can't be deleted from here yet.",
                    "Delete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            byte[] oldArray = _rom.ReadBytesAt(arrayBase, count * stride);
            byte[] newArray = new byte[oldArray.Length - stride];
            Buffer.BlockCopy(oldArray, 0, newArray, 0, slot * stride);
            Buffer.BlockCopy(oldArray, (slot + 1) * stride, newArray, slot * stride, newArray.Length - slot * stride);

            // Emptied array: leave the pointer alone -- every reader checks the count first and
            // never dereferences it when it's 0.
            if (newArray.Length > 0)
            {
                int newOffset = _rom.AllocateFreeSpace(newArray.Length);
                _rom.WriteBytesAt(newOffset, newArray);
                _rom.PatchInt32(mapEntryAddress + ptrField, 0x08000000 | newOffset);
            }
            _rom.PatchByte(mapEntryAddress + countField, (byte)(count - 1));
            entry.RefreshFrom(_rom, mapEntryAddress); // keep the in-memory entry in step with the bytes just patched

            // Reload from the ROM, but carry over anything placed this session that hasn't been
            // saved yet (SourceAddress 0) -- a plain reload would silently drop those.
            var pending = _currentEntities.Where(e => e.SourceAddress == 0).ToList();
            _dirty = true;
            RescanQuestsAndFlags(); // a deleted trigger/object may have been what set a quest flag
            toolStrip_RefreshMap_Click(this, EventArgs.Empty);
            _currentEntities.AddRange(pending);
            _selectedIndex = -1;
            UpdateStatusLabel();
            UpdatePropertiesPanel();
            mapPictureBox.Invalidate();
            statusLabel.Text = $"Deleted {what}.";
        }

        private void mapPictureBox_MouseDown(object? sender, MouseEventArgs e)
        {
            if (_currentMapBitmap == null) return;

            if (e.Button == MouseButtons.Right)
            {
                ShowEntityContextMenu(e.Location);
                return;
            }

            if (_pickCoordsButton.Checked && e.Button == MouseButtons.Left)
            {
                _pickedMapPoint = e.Location;
                UpdatePickedCoordsMenu();
                statusLabel.Text = $"Picked location: X={e.X}, Y={e.Y} (use Point menu to copy X, Y or script lines).";
                mapPictureBox.Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Left && IsOnViewportEdge(e.Location))
            {
                _draggingViewport = true;
                _viewportGrabOffset = new Point(e.X - _viewportPos.X, e.Y - _viewportPos.Y);
                mapPictureBox.Capture = true;
                return;
            }

            // Double-click a warp (door, or a trigger whose script changes map): open where it goes.
            // A single click still selects/drags it, so warps stay movable and editable.
            if (e.Button == MouseButtons.Left && e.Clicks == 2 && !_paintTilesButton.Checked && !_paintCollisionButton.Checked)
            {
                foreach (int idx in HitTestAll(e.Location))
                {
                    var warps = FindWarps(_currentEntities[idx]);
                    if (warps.Count == 0) continue;
                    _dragging = false;
                    GoToWarp(warps[0]);
                    return;
                }
            }

            if (_copyingTileStamp && e.Button == MouseButtons.Left)
            {
                _stampDragStart = e.Location;
                _stampDragCurrent = e.Location;
                mapPictureBox.Capture = true;
                mapPictureBox.Invalidate();
                return;
            }

            if (_pasteTileStampCheck.Checked && _copiedTileStamp != null && e.Button == MouseButtons.Left)
            {
                PasteTileStampAt(e.Location);
                return;
            }

            // Paint mode: click and HOLD paints (see PaintStrokeTo); nothing gets selected/dragged.
            if ((_paintTilesButton.Checked || _paintCollisionButton.Checked || (_moveBgBrushCheck != null && _moveBgBrushCheck.Checked)) && e.Button == MouseButtons.Left)
            {
                _highlightedTileId = null; // highlight boxes vanish while brushing
                mapPictureBox.Capture = true; // keep getting moves if the cursor leaves the map mid-stroke
                _currentStroke = new();       // a fresh undo step
                _painting = true;
                _lastPaintPoint = null;
                PaintStrokeTo(e.Location);
                return;
            }

            if (_placingNewTrigger)
            {
                _placingTriggerStart = e.Location;
                _placingTriggerCurrent = e.Location;
                mapPictureBox.Invalidate();
                return;
            }

            if (_placingDecoration is { } decorKind && _rom != null)
            {
                byte[] box = _rom.ReadBytesAt(decorKind.Template, 16);
                int w = BitConverter.ToInt32(box, 8) - BitConverter.ToInt32(box, 0), h = BitConverter.ToInt32(box, 12) - BitConverter.ToInt32(box, 4);
                int x = e.Location.X - w / 2, y = e.Location.Y - h / 2;
                if (_snapGridCheck.Checked) { x = (int)Math.Round(x / (double)TileSize) * TileSize; y = (int)Math.Round(y / (double)TileSize) * TileSize; }
                _currentEntities.Add(new Entity(EntityKind.Decoration, x, y, 0, SourceAddress: 0, Width: w, Height: h, Handler: decorKind.Template, StatIndex: decorKind.Layout, CollectionMsg: _decorAddItemCheck.Checked ? 1 : 0));
                _selectedIndex = _currentEntities.Count - 1;
                _placingDecoration = null;
                _dirty = true;
                UpdateStatusLabel();
                UpdatePropertiesPanel();
                mapPictureBox.Invalidate();
                return;
            }

            if (_placingGate && _selectedDecorKind is { } rockKind)
            {
                int x = e.Location.X, y = e.Location.Y;
                if (_snapGridCheck.Checked) { x = (int)Math.Round(x / (double)TileSize) * TileSize; y = (int)Math.Round(y / (double)TileSize) * TileSize; }
                _currentEntities.Add(new Entity(EntityKind.LevelGate, x, y, (int)_gateLevelNud.Value, SourceAddress: 0,
                    Handler: rockKind.Template, Variant: Math.Max(0, _gateCharacterCombo.SelectedIndex), StatIndex: rockKind.Layout > 0 ? rockKind.Layout : _currentMapOffset));
                _selectedIndex = _currentEntities.Count - 1;
                _placingGate = false;
                _dirty = true;
                UpdateStatusLabel();
                UpdatePropertiesPanel();
                mapPictureBox.Invalidate();
                return;
            }

            if (_placingItemId.HasValue)
            {
                _currentEntities.Add(new Entity(EntityKind.Object, e.Location.X, e.Location.Y, _placingItemId.Value, SourceAddress: 0, OnPickup: _placingTemplate.OnPickup, CollectionMsg: _placingTemplate.CollectionMsg));
                _selectedIndex = _currentEntities.Count - 1;
                _placingItemId = null;
                _dirty = true;

                UpdateStatusLabel();
                mapPictureBox.Invalidate();

                if (_placingCustomPickup)
                {
                    _placingCustomPickup = false;
                    int placedIndex = _selectedIndex;
                    // Deferred so this mouse handler finishes (and the placed item paints) first.
                    BeginInvoke(new Action(() => BeginCustomPickupEditing(placedIndex)));
                }
                return;
            }

            if (_placingEnemy.HasValue)
            {
                var (statIndex, enemySprite) = _placingEnemy.Value;
                _currentEntities.Add(new Entity(EntityKind.Enemy, e.Location.X, e.Location.Y, enemySprite, SourceAddress: 0, StatIndex: statIndex));
                _selectedIndex = _currentEntities.Count - 1;
                _placingEnemy = null;
                _dirty = true;

                UpdateStatusLabel();
                mapPictureBox.Invalidate();
                return;
            }

            if (_placingCharacterSpriteId.HasValue)
            {
                _currentEntities.Add(new Entity(EntityKind.Character, e.Location.X, e.Location.Y, _placingCharacterSpriteId.Value, SourceAddress: 0, Variant: _placingNpcVariant));
                _selectedIndex = _currentEntities.Count - 1;
                _placingCharacterSpriteId = null;
                _dirty = true;

                UpdateStatusLabel();
                mapPictureBox.Invalidate();
                return;
            }

            // Grabbing the currently-selected trigger's border takes priority over starting
            // a fresh selection/move -- check it before HitTest replaces _selectedIndex.
            if (_selectedIndex >= 0 && _selectedIndex < _currentEntities.Count)
            {
                var selected = _currentEntities[_selectedIndex];
                if (selected.Kind == EntityKind.Trigger)
                {
                    var handle = GetResizeHandleAt(selected, e.Location);
                    if (handle != ResizeHandle.None)
                    {
                        _resizing = true;
                        _resizeHandle = handle;
                        UpdateStatusLabel();
                        mapPictureBox.Invalidate();
                        return;
                    }
                }
            }

            // Ctrl+Click passes through triggers to whatever's underneath (a rock, an item,
            // etc) -- deliberately a momentary modifier instead of a persistent "hide this
            // trigger" toggle, since a hidden trigger with no obvious way to bring it back
            // is worse than just holding a key each time you need to reach under a big one
            // (e.g. Z1A1's whole-map trigger).
            _selectedIndex = HitTest(e.Location, skipTriggers: ModifierKeys.HasFlag(Keys.Control));

            if (_selectedIndex >= 0)
            {
                var entity = _currentEntities[_selectedIndex];
                _dragGrabOffset = new Point(e.Location.X - entity.X, e.Location.Y - entity.Y);
                _dragStartPosition = new Point(entity.X, entity.Y);
                _dragging = true;
                UpdateStatusLabel();
            }
            else
            {
                _pickedMapPoint = e.Location;
                UpdatePickedCoordsMenu();
                UpdateStatusLabel();
                statusLabel.Text = $"Map location: X={e.X}, Y={e.Y} (use Point menu to copy X, Y or WarpToMap/WalkToPosition)";
            }
            mapPictureBox.Invalidate();
        }

        private void mapPictureBox_MouseMove(object? sender, MouseEventArgs e)
        {
            if (_currentMapBitmap != null && e.X >= 0 && e.Y >= 0 && e.X < _currentMapBitmap.Width && e.Y < _currentMapBitmap.Height)
                _cursorCoordsLabel.Text = $"X: {e.X}, Y: {e.Y}";
            else
                _cursorCoordsLabel.Text = "X: -, Y: -";

            if (_draggingViewport)
            {
                MoveViewportTo(new Point(e.X - _viewportGrabOffset.X, e.Y - _viewportGrabOffset.Y));
                return;
            }

            if (_painting)
            {
                PaintStrokeTo(e.Location);
                return;
            }

            if (_stampDragStart != null)
            {
                _stampDragCurrent = e.Location;
                mapPictureBox.Invalidate();
                return;
            }

            if (_pasteTileStampCheck.Checked && _copiedTileStamp != null)
            {
                _brushHover = e.Location;
                mapPictureBox.Invalidate();
                return;
            }

            if (_placingTriggerStart != null)
            {
                _placingTriggerCurrent = e.Location;
                mapPictureBox.Invalidate();
                return;
            }

            if (_resizing && _selectedIndex >= 0)
            {
                var resizingEntity = _currentEntities[_selectedIndex];
                const int minSize = TileSize;

                int left = resizingEntity.X;
                int top = resizingEntity.Y;
                int right = resizingEntity.X + resizingEntity.Width;
                int bottom = resizingEntity.Y + resizingEntity.Height;

                if (_resizeHandle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft)
                    left = Math.Min(e.Location.X, right - minSize);
                if (_resizeHandle is ResizeHandle.Right or ResizeHandle.TopRight or ResizeHandle.BottomRight)
                    right = Math.Max(e.Location.X, left + minSize);
                if (_resizeHandle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight)
                    top = Math.Min(e.Location.Y, bottom - minSize);
                if (_resizeHandle is ResizeHandle.Bottom or ResizeHandle.BottomLeft or ResizeHandle.BottomRight)
                    bottom = Math.Max(e.Location.Y, top + minSize);

                int resizedX = left, resizedY = top, newWidth = right - left, newHeight = bottom - top;
                if (resizedX == resizingEntity.X && resizedY == resizingEntity.Y && newWidth == resizingEntity.Width && newHeight == resizingEntity.Height) return;

                var resizedEntity = resizingEntity with { X = resizedX, Y = resizedY, Width = newWidth, Height = newHeight };
                _currentEntities[_selectedIndex] = resizedEntity;
                WriteEntityPositionLive(resizedEntity);
                _dirty = true;

                UpdateStatusLabelFast();
                mapPictureBox.Invalidate();
                return;
            }

            if (!_dragging)
            {
                UpdateResizeCursor(e.Location);
            if (_showBgTagsCheck != null && _showBgTagsCheck.Checked && _rom != null && _currentMapOffset > 0)
            {
                int cx = FloorDiv(e.X, TileSize) * TileSize;
                int cy = FloorDiv(e.Y, TileSize) * TileSize;
                var parts = new List<string>(4);
                for (int l = 0; l < 4; l++)
                {
                    var ed = GetTileEditor(l);
                    ushort? raw = ed?.GetTile(cx, cy);
                    int tid = raw.HasValue ? (raw.Value & 0x3FF) : 0;
                    if (tid != 0) parts.Add($"BG{l}:#{tid}");
                }
                statusLabel.Text = parts.Count > 0
                    ? $"Cell ({cx}, {cy}) -- {string.Join(" | ", parts)}"
                    : $"Cell ({cx}, {cy}) -- empty";
            }
            }

            if (!_dragging || _selectedIndex < 0) return;

            var entity = _currentEntities[_selectedIndex];
            int newX = e.Location.X - _dragGrabOffset.X;
            int newY = e.Location.Y - _dragGrabOffset.Y;
            if (_snapGridCheck.Checked) // Snap to grid: things you drag land on 8-pixel tile boundaries
            {
                newX = (int)Math.Round(newX / (double)TileSize) * TileSize;
                newY = (int)Math.Round(newY / (double)TileSize) * TileSize;
            }

            if (newX == entity.X && newY == entity.Y) return;

            var movedEntity = entity with { X = newX, Y = newY };
            _currentEntities[_selectedIndex] = movedEntity;
            WriteEntityPositionLive(movedEntity);
            _dirty = true;

            UpdateStatusLabelFast();
            mapPictureBox.Invalidate();
        }

        // FIXED 2026-09-19: dragging/resizing an entity used to only update the in-memory
        // _currentEntities list -- the ROM bytes weren't patched until "Save ROM As..."
        // explicitly ran EntityWriter.WritePosition over everything. That's a real
        // inconsistency with every other edit in this app (triggers, dialogue via Legacy)
        // which all patch _rom immediately: anything that re-reads entities fresh from
        // _rom in between -- toolStrip_AddTrigger_Click's refresh, or Dragon Radar's own
        // FileSystemWatcher reload after a Legacy save -- silently discarded whatever
        // position edit hadn't been "saved" yet, which is exactly what was reported
        // ("added a new one and it reset my size", "saved in Legacy and it all reset").
        // Now every drag/resize sample patches _rom directly, same as everything else, so
        // _rom is always the authoritative live state and nothing can wipe it out from
        // underneath an in-progress edit. Skips entities with SourceAddress == 0 (not yet
        // persisted to the ROM at all -- WritePosition would refuse those anyway; they're
        // still committed the first time via Save ROM As's PersistNewObjects/Characters).
        private void WriteEntityPositionLive(Entity entity)
        {
            if (_rom == null || entity.SourceAddress == 0) return;
            try { EntityWriter.WritePosition(_rom, entity, entity.X, entity.Y); }
            catch (NotSupportedException) { /* kind without write-back support yet -- display-only, same as before */ }
        }

        // Shows a resize cursor over the selected trigger's handle, default otherwise --
        // matches the "cursor changes on edges/corners" convention users expect from
        // resize handles in image/drawing editors.
        private void UpdateResizeCursor(Point location)
        {
            if (_pickCoordsButton.Checked || _copyingTileStamp || (_pasteTileStampCheck != null && _pasteTileStampCheck.Checked))
            {
                mapPictureBox.Cursor = Cursors.Cross;
                return;
            }
            if (_selectedIndex >= 0 && _selectedIndex < _currentEntities.Count)
            {
                var selected = _currentEntities[_selectedIndex];
                if (selected.Kind == EntityKind.Trigger)
                {
                    var handle = GetResizeHandleAt(selected, location);
                    if (handle != ResizeHandle.None)
                    {
                        mapPictureBox.Cursor = CursorFor(handle);
                        return;
                    }
                }
            }

            mapPictureBox.Cursor = Cursors.Default;
        }

        private void mapPictureBox_MouseUp(object? sender, MouseEventArgs e)
        {
            if (_draggingViewport)
            {
                _draggingViewport = false;
                mapPictureBox.Capture = false;
                return;
            }

            if (_painting)
            {
                FinishTileStroke();
                return;
            }

            if (_stampDragStart != null)
            {
                var s = _stampDragStart.Value;
                var cur = _stampDragCurrent ?? e.Location;
                int x1 = FloorDiv(Math.Min(s.X, cur.X), TileSize) * TileSize;
                int y1 = FloorDiv(Math.Min(s.Y, cur.Y), TileSize) * TileSize;
                int x2 = (FloorDiv(Math.Max(s.X, cur.X), TileSize) + 1) * TileSize;
                int y2 = (FloorDiv(Math.Max(s.Y, cur.Y), TileSize) + 1) * TileSize;
                _copyingTileStamp = false;
                _stampDragStart = null;
                _stampDragCurrent = null;
                mapPictureBox.Capture = false;
                mapPictureBox.Cursor = Cursors.Default;
                CaptureTileStamp(x1, y1, Math.Max(1, (x2 - x1) / TileSize), Math.Max(1, (y2 - y1) / TileSize));
                mapPictureBox.Invalidate();
                return;
            }

            if (_placingTriggerStart != null)
            {
                var start = _placingTriggerStart.Value;
                var end = _placingTriggerCurrent ?? e.Location;

                int left = Math.Min(start.X, end.X);
                int top = Math.Min(start.Y, end.Y);
                int width = Math.Abs(end.X - start.X);
                int height = Math.Abs(end.Y - start.Y);

                // A plain click (no real drag) falls back to the old fixed-size default,
                // anchored at the click point, instead of creating a degenerate sliver --
                // same minimum this app already uses for resize (TileSize).
                if (width < TileSize || height < TileSize)
                {
                    width = _placingSavePoint ? 48 : 16;
                    height = _placingSavePoint ? 48 : 16;
                }

                if (_placingWarp)
                    CreateNewWarp((short)left, (short)top, (short)(left + width), (short)(top + height));
                else if (_placingSavePoint)
                    CreateNewSavePoint((short)left, (short)top, (short)(left + width), (short)(top + height));
                else if (_placingScouterLog)
                    CreateNewScouterLog((short)left, (short)top, (short)(left + width), (short)(top + height));
                else
                    CreateNewTrigger((short)left, (short)top, (short)(left + width), (short)(top + height));

                _placingNewTrigger = false;
                _placingSavePoint = false;
                _placingScouterLog = false;
                _placingWarp = false;
                _placingTriggerStart = null;
                _placingTriggerCurrent = null;
                mapPictureBox.Cursor = Cursors.Default;
                mapPictureBox.Invalidate();
                return;
            }

            bool wasDraggingOrResizing = _dragging || _resizing;
            bool wasDragging = _dragging;
            _dragging = false;
            _resizing = false;
            _resizeHandle = ResizeHandle.None;

            // A saved level gate: the drag only moved its number; now move the rest of it (rock, barrier rects,
            // entry-script block, blocked tiles) by the same amount, then reload so the rock shows where it went.
            if (wasDragging && _selectedIndex >= 0 && _selectedIndex < _currentEntities.Count
                && _currentEntities[_selectedIndex] is { Kind: EntityKind.LevelGate, SourceAddress: > 0 } gate
                && (gate.X != _dragStartPosition.X || gate.Y != _dragStartPosition.Y))
            {
                MoveLevelGateBundle(gate, gate.X - _dragStartPosition.X, gate.Y - _dragStartPosition.Y);
                return;
            }

            // Full refresh (quest/dialog rescans etc, see UpdateStatusLabelFast's comment)
            // happens once here, now that the drag/resize is actually done, rather than on
            // every MouseMove sample during it.
            if (wasDraggingOrResizing)
                UpdateStatusLabel();
        }

        private Point _dragStartPosition;

        private void MoveLevelGateBundle(Entity gate, int dx, int dy)
        {
            if (_rom == null || _currentEntry == null || CurrentMapEntryAddress() is not int mapEntryAddress) return;
            string note = LevelGates.Move(_rom, _currentEntry, mapEntryAddress, MapLayouts(_currentEntry), gate.SourceAddress, dx, dy);
            ReloadKeepingSelection(gate.SourceAddress);
            statusLabel.Text = $"Moved the level gate by ({dx}, {dy}) with its rock, barrier and collision. {note}".Trim();
        }

        // Reloads the open map from _rom (after edits that rewrite arrays or scripts), keeps the in-memory ROM
        // marked as changed and reselects the entity whose record is at sourceAddress, if it's still there.
        private void ReloadKeepingSelection(int sourceAddress)
        {
            _collisionEditor = null; // gate edits may have written a fresh collision grid
            if (mapTreeView.SelectedNode != null)
                mapTreeView_AfterSelect(this, new TreeViewEventArgs(mapTreeView.SelectedNode));
            _dirty = true;
            int index = _currentEntities.FindIndex(e => e.SourceAddress == sourceAddress);
            if (index >= 0) SelectEntity(index);
            else { UpdateStatusLabel(); mapPictureBox.Invalidate(); }
        }

        private void toolStrip_ShowCollision_CheckedChanged(object sender, EventArgs e)
        {
            mapPictureBox.Invalidate();
        }

        // Cheap variant for high-frequency callers (every MouseMove sample while dragging/
        // resizing an entity) -- the full UpdateStatusLabel/UpdatePropertiesPanel path
        // re-runs ResolveTriggerScriptPayload + FindQuestsSetByScript (scans quest flags
        // against the script bytes) + DialogScanner.LooksLikeDialogSequence on EVERY call;
        // none of that changes just because the entity moved a pixel, so calling it dozens
        // of times per second while dragging was the actual cause of dragging/resizing
        // feeling glitchy/slow. This only updates the position text; the full rescan runs
        // once, in mapPictureBox_MouseUp, when the drag/resize actually finishes.
        private void UpdateStatusLabelFast()
        {
            if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
            var entity = _currentEntities[_selectedIndex];
            statusLabel.Text = $"{entity.Kind} @ ({entity.X},{entity.Y}) -- dragging... [unsaved]";
        }

        private void UpdateStatusLabel()
        {
            UpdatePropertiesPanel();

            string warning = _hasUnsupportedLayer
                ? " -- WARNING: this map uses an unrecognized layer format (0x4FCD) and is not fully rendered"
                : "";

            if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count)
            {
                statusLabel.Text = (_dirty ? "No entity selected (unsaved position edits pending)" : "No entity selected") + warning;
                return;
            }

            var entity = _currentEntities[_selectedIndex];
            string detail = entity.Kind switch
            {
                EntityKind.Object => $"item id {entity.TypeId}",
                EntityKind.Item => $"item id {entity.TypeId} (position approximate)",
                EntityKind.Character => $"spriteId {entity.TypeId} (= script charIdx {entity.TypeId})",
                EntityKind.Enemy => $"spriteId {entity.TypeId}, stat entry {entity.StatIndex}",
                EntityKind.LevelGate => $"requires level {entity.TypeId}",
                EntityKind.Trigger => $"{entity.Width}x{entity.Height} zone",
                EntityKind.Decoration => $"decoration frame {entity.TypeId} ({entity.Width}x{entity.Height})",
                _ => $"type {entity.TypeId}"
            };

            string addressLabel = entity.SourceAddress == 0 ? "new, not yet saved" : $"0x{entity.SourceAddress:X}";
            string dirtyMarker = _dirty ? " [unsaved]" : "";
            statusLabel.Text = $"{entity.Kind} @ ({entity.X},{entity.Y}) — {detail} — {addressLabel}{dirtyMarker}{warning}";
        }

        // Plain-language entity details for the Properties panel. Deliberately never shows
        // raw script/handler bytecode -- just the concrete facts already confirmed from ROM
        // data (position, size, addresses, item/sprite ids). For triggers specifically: we
        // can say a trigger zone exists here and its dispatch (vtable) address, but NOT which
        // specific sub-type it is (save point / dialog / script / warp) -- there's no
        // confirmed mapping from vtable address to sub-type yet, so this says so plainly
        // rather than guessing a friendly name it can't back up.
        private void UpdatePropertiesPanel()
        {
            RefreshEntityBrowserList();
            bool hasSelection = _selectedIndex >= 0 && _selectedIndex < _currentEntities.Count;
            propertiesGroupBox.Enabled = hasSelection;
            _selectedTriggerPayloadFileOffset = null;
            editScriptButton.Enabled = false;
            editScriptButton.Text = "Edit Script...";
            editDialogueButton.Enabled = false;
            if (_previewScriptButton != null && !_previewRunning) _previewScriptButton.Enabled = false;
            if (_setCheckFlagButton != null) { _setCheckFlagButton.Enabled = false; _setCheckFlagButton.Visible = false; }
            deleteTriggerButton.Enabled = false;
            addDialogueTriggerButton.Enabled = false;
            _levelGatePanel.Visible = false; // re-shown below for a Level Gate
            _triggerActivationPanel.Visible = false; // and this for a trigger with a ROM record
            _decorVisiblePanel.Visible = false;      // and this for a saved decoration
            _enemyStatsPanel.Visible = false; // and this for an Enemy
            _enemyBehaviourPanel.Visible = false;

            if (!hasSelection)
            {
                if (_previewCommandCombo != null && !_previewRunning)
                {
                    _previewCommandCombo.Items.Clear();
                    _previewCommandCombo.Enabled = false;
                }
                ReorderPropertiesTabPanels(isEnemy: false);
                propertiesLabel.Text = "No selection.\r\n\r\nClick an entity on the map, or right-click for a menu when more than one overlaps.";
                return;
            }

            var entity = _currentEntities[_selectedIndex];
            addDialogueTriggerButton.Enabled = (entity.Kind is EntityKind.Character or EntityKind.Enemy) && !IsTalkableNpc(entity);
            var lines = new List<string>
            {
                $"Kind: {entity.Kind}",
                $"Position: ({entity.X}, {entity.Y})"
            };
            if (entity.Kind is EntityKind.Character or EntityKind.Enemy)
                lines.Insert(1, $"Name: {ScouterName(entity) ?? "(no scouter entry)"}");

            if (entity.Width > 0 || entity.Height > 0)
                lines.Add($"Size: {entity.Width} x {entity.Height}");

            lines.Add("");

            switch (entity.Kind)
            {
                case EntityKind.Trigger:
                    lines.Add("A trigger zone -- the game runs its handler when the player activates this rectangle.");
                    bool mainList = IsMainListTrigger(entity);
                    lines.Add(mainList
                        ? $"Appears when: {DescribeTriggerCondition(entity.TypeId)}"
                        : "Appears when: always (from this map layout's own trigger list, which has no condition)");
                    int record = TriggerRecordAddress(entity);
                    if (record > 0)
                    {
                        _rom.PushPosition(record);
                        uint handler = (uint)_rom.ReadInt();
                        uint activator = (uint)_rom.ReadInt();
                        _rom.PopPosition();
                        lines.Add($"Type: {TriggerHandlerName(handler)} (handler 0x{handler:X8})");
                        var activation = DescribeTriggerActivation(activator);
                        lines.Add(activation is { } a
                            ? $"Activates: {a.Summary} (activator 0x{activator:X8})"
                            : $"Activates: unknown (activator 0x{activator:X8})");
                        ShowTriggerActivation(activator);
                        if (activation is { Once: true })
                            lines.Add("  Nothing in the script remembers it: re-entering the map shows it again unless \"Appears when\" " +
                                "is a story flag the script sets.");
                        foreach (var warp in FindWarps(entity))
                            lines.Add($"Warps to: {DescribeWarpTarget(warp)} (double-click to open)");
                    }

                    var payload = ResolveTriggerScriptPayload(entity);
                    _selectedTriggerPayloadFileOffset = payload?.PayloadFieldOffset;
                    bool savePoint = IsSavePoint(entity) && SavePointDialogField() != null;
                    bool isWarp = ReadDoorWarp(entity) != null;
                    if (isWarp) editScriptButton.Text = "Edit Warp...";
                    editScriptButton.Enabled = _selectedTriggerPayloadFileOffset != null || isWarp || (IsSavePoint(entity) && mainList);
                    editDialogueButton.Enabled = _selectedTriggerPayloadFileOffset != null || savePoint;
                    if (_setCheckFlagButton != null) { _setCheckFlagButton.Visible = true; _setCheckFlagButton.Enabled = mainList; }
                    if (savePoint)
                    {
                        lines.Add("");
                        lines.Add("Save point: touching it offers the party menu (when more than one member is active), then saves and plays the shared save dialogue. " +
                            "Edit Dialogue changes the shared save text; Edit Script edits this save point's spawn condition.");
                    }
                    // Duplicate/Delete rewrite MapEntry.mapTriggers[], so they only apply to triggers in
                    // that list -- not to the layout's own trigger list (doors/warps).
                    deleteTriggerButton.Enabled = _currentEntry != null && mainList;

                    if (payload != null)
                    {
                        lines.Add($"Script/payload address: 0x{(0x08000000 | payload.Value.ScriptAddress):X8}");

                        var questMatches = FindQuestsSetByScript(payload.Value.ScriptAddress);
                        if (questMatches.Count > 0)
                        {
                            lines.Add("");
                            lines.Add("Quest link found -- this trigger's script sets/clears a flag a quest checks:");
                            foreach (var m in questMatches) lines.Add($"  {m}");
                        }

                        bool isDialogPayload = record > 0 && (uint)BitConverter.ToInt32(_rom!.ReadBytesAt(record, 4)) != TriggerScriptHandler
                            && DrGero.Quests.DialogScanner.LooksLikeDialogSequence(_rom!, payload.Value.ScriptAddress);

                        lines.Add("");
                        lines.Add("Summary (Dialogue & Script):");
                        var summaryLines = DescribeTriggerPayloadSummary(payload.Value.ScriptAddress, isDialogPayload);
                        foreach (var sl in summaryLines)
                            lines.Add($"  {sl}");

                        if (isDialogPayload)
                        {
                            lines.Add("");
                            lines.Add("This looks like a dialog sequence, not a single flat script -- \"Edit Script\" and \"Edit Dialogue\" both open the full Legacy step editor.");
                        }
                    }
                    break;
                case EntityKind.Object:
                    lines.Add($"Item ID: {entity.TypeId} (g_ItemsInGame index)");
                    if (_rom != null && entity.SourceAddress > 0 && entity.SourceAddress + 4 <= _rom.Length)
                    {
                        int objPtr = BitConverter.ToInt32(_rom.ReadBytesAt(entity.SourceAddress, 4)) & 0x01FFFFFF;
                        if (objPtr > 0 && objPtr + 4 <= _rom.Length)
                        {
                            uint rawCond = BitConverter.ToUInt32(_rom.ReadBytesAt(objPtr, 4));
                            if ((rawCond >> 16) == 2)
                            {
                                lines.Add($"Check story flag: {rawCond & 0xFFFF} (0x{rawCond:X8})");
                            }
                            else if (rawCond is >= 0x08000000 and < 0x0A000000)
                            {
                                int condAddr = (int)(rawCond & 0x01FFFFFF);
                                if (condAddr > 0 && condAddr < _rom.Length)
                                {
                                    var condBytes = _rom.ReadBytesAt(condAddr, Math.Min(256, _rom.Length - condAddr));
                                    var condInsns = DrGero.Quests.InstructionDecoder.Decode(condBytes);
                                    var flags = new List<int>();
                                    for (int ci = 1; ci < condInsns.Count; ci++)
                                        if (condInsns[ci].Opcode == 0x02 && (condInsns[ci].StepIndex is 19 or 20) && condInsns[ci - 1].Opcode is 0x00 or 0x01 && condInsns[ci - 1].Args.Count > 0)
                                            flags.Add((int)condInsns[ci - 1].Args[0]);
                                    lines.Add(flags.Count > 0
                                        ? $"Check story flag: {string.Join(", ", flags.Distinct())} (script 0x{rawCond:X8})"
                                        : $"Spawn condition script: 0x{rawCond:X8}");
                                }
                            }
                            else
                            {
                                lines.Add("Check story flag: None (always spawns)");
                            }
                            if (_setCheckFlagButton != null) { _setCheckFlagButton.Visible = true; _setCheckFlagButton.Enabled = true; }
                        }
                    }

                    // FIXED 2026-09-19: entity.OnPickup/CollectionMsg were always 0 here --
                    // ReadObjectArray never actually populated them (see its own fix note).
                    // "Edit Script"/"Edit Dialogue" now work on an object's OnPickup the
                    // same way they already do on a trigger's payload -- the Math
                    // Book/Golden Capsule/etc "give the player an item, run a script,
                    // maybe show a message" step is genuinely the same kind of payload,
                    // just reached through an object instead of a trigger.
                    var objPayload = ResolveObjectScriptPayload(entity);
                    _selectedTriggerPayloadFileOffset = objPayload?.PayloadFieldOffset;
                    editScriptButton.Enabled = _selectedTriggerPayloadFileOffset != null;
                    editDialogueButton.Enabled = _selectedTriggerPayloadFileOffset != null;

                    if (objPayload != null)
                    {
                        lines.Add($"Pickup dialogue (collectionMsg) address: 0x{(0x08000000 | objPayload.Value.ScriptAddress):X8}");

                        var questMatches = FindQuestsSetByScript(objPayload.Value.ScriptAddress, dialogOnly: true);
                        if (questMatches.Count > 0)
                        {
                            lines.Add("");
                            lines.Add("Quest link found -- picking this up sets/clears a flag a quest checks:");
                            foreach (var m in questMatches) lines.Add($"  {m}");
                        }
                    }
                    else
                    {
                        lines.Add("No pickup dialogue on this object (e.g. a plain decorative rock).");
                    }
                    break;
                case EntityKind.Item:
                    lines.Add($"Item index: {entity.TypeId}");
                    lines.Add("Position is approximate -- derived from a decoration box, not stored directly.");
                    if (_rom != null && entity.SourceAddress > 0 && entity.SourceAddress + 16 <= _rom.Length)
                    {
                        uint hitPtr = BitConverter.ToUInt32(_rom.ReadBytesAt(entity.SourceAddress + 0xC, 4));
                        if (hitPtr is >= 0x08000000 and < 0x0A000000)
                        {
                            lines.Add($"Hit script / dialogue: 0x{hitPtr:X8}");
                            _selectedTriggerPayloadFileOffset = entity.SourceAddress + 0xC;
                            editScriptButton.Enabled = true;
                            editDialogueButton.Enabled = true;
                        }
                        if (_setCheckFlagButton != null) { _setCheckFlagButton.Visible = true; _setCheckFlagButton.Enabled = true; }
                    }
                    break;
                case EntityKind.Decoration:
                    if (entity.SourceAddress == 0)
                    {
                        lines.Add("New decoration (not saved yet) -- a copy of this layout's decoration look; Save ROM writes it.");
                        break;
                    }
                    lines.Add($"Decoration #{entity.TypeId} in this layout's list");
                    if (_rom != null)
                    {
                        bool shown = Decorations.IsVisible(_rom, entity.SourceAddress);
                        lines.Add(shown ? "Shown when the map loads." : "Starts HIDDEN: the game only draws it once a script shows it (drawn faded here).");
                        _suppressDecorVisibleEvents = true;
                        _decorVisibleCheck.Checked = shown;
                        _suppressDecorVisibleEvents = false;
                        _decorVisiblePanel.Visible = true;
                        byte[] tail = _rom.ReadBytesAt(entity.SourceAddress + 0x10, 8);
                        lines.Add($"Sprite frame: tile {BitConverter.ToUInt16(tail, 4)} of the layout's decoration sheet, depth {tail[6]}");
                        bool isRock = _currentEntities.Any(g => g.Kind == EntityKind.LevelGate && g.SourceAddress > 0 && _currentEntry != null
                            && LevelGates.Read(_rom, _currentEntry, g.SourceAddress)?.GraphicId == entity.TypeId);
                        if (isRock) lines.Add("This is a level gate's rock: move or delete the gate and the rock goes with it.");
                    }
                    break;
                case EntityKind.LevelGate when entity.SourceAddress == 0:
                    lines.Add($"New level gate (built when you Save ROM): breaks for {LevelGates.CharacterNames[Math.Clamp(entity.Variant, 0, 5)]} at level {entity.TypeId}.");
                    lines.Add("Saving adds the number, the rock, a breakable barrier, its own story flag and blocked collision under the rock.");
                    break;
                case EntityKind.LevelGate:
                    lines.Add($"Requires level: {entity.TypeId}");
                    if (_rom != null && _currentEntry != null && LevelGates.Read(_rom, _currentEntry, entity.SourceAddress) is { } bundle)
                    {
                        lines.Add($"Breaks for: {(bundle.Character < LevelGates.CharacterNames.Length ? LevelGates.CharacterNames[bundle.Character] : "anyone (shows '?')")}");
                        lines.Add($"Rock: decoration #{bundle.GraphicId}; barrier item{(bundle.Items.Count == 1 ? "" : "s")}: {bundle.Items.Count}");
                        if (bundle.Flag is int flag) lines.Add($"Story flag set when broken: {flag} (the map's entry script removes the rock once it's set)");
                        if (bundle.Rect is { } r) lines.Add($"Blocked area: ({r[0]}, {r[1]}) to ({r[2]}, {r[3]})");
                        if (bundle.Note.Length > 0) lines.Add(bundle.Note);
                        lines.Add("Drag it to move the whole gate; Delete removes the whole gate.");
                    }
                    _suppressLevelGateEvents = true;
                    _levelGateNud.Value = Math.Clamp(entity.TypeId, 0, 255);
                    _suppressLevelGateEvents = false;
                    _levelGatePanel.Visible = entity.SourceAddress != 0; // a not-yet-saved gate has no ROM record to patch
                    break;
                case EntityKind.Enemy:
                    lines.Add($"Sprite ID: {entity.TypeId}");
                    if (_rom != null && entity.SourceAddress > 0 && entity.SourceAddress + 8 <= _rom.Length)
                    {
                        int rawCond = BitConverter.ToInt32(_rom.ReadBytesAt(entity.SourceAddress + 4, 4));
                        lines.Add($"Spawn condition: {(rawCond == 0 ? "None (always spawns)" : DescribeTriggerCondition(rawCond))}");
                        if (_setCheckFlagButton != null) { _setCheckFlagButton.Visible = true; _setCheckFlagButton.Enabled = true; }
                    }
                    lines.Add($"Enemy stat entry: {entity.StatIndex} (g_ScouterStatDatabase)");
                    if (_rom != null && _game != null)
                    {
                        int ofType = EnemyStats.CountUsers(_rom, _game.MapEntries, entity.StatIndex) + (entity.SourceAddress == 0 ? 1 : 0);
                        int total = EnemyRecords.EnumerateRecords(_rom, _game.MapEntries).Count();
                        lines.Add($"Enemies of this type in the ROM: {ofType} (of {total} enemies in total)");
                    }
                    ShowEnemyStatsPanel(entity); // HP / STR / POW / END / EXP, editable for this enemy (top of the tab)
                    lines.Add("");
                    if (entity.SourceAddress == 0)
                    {
                        editScriptButton.Enabled = true;
                        editDialogueButton.Enabled = true;
                        lines.Add("Action: default (written to the ROM when you open the editor).");
                    }
                    else if (_rom != null)
                    {
                        int actionObj = EnemyRecords.ActionObject(_rom, entity.SourceAddress);
                        if (actionObj > 0 && actionObj + 8 <= _rom.Length)
                        {
                            int func = BitConverter.ToInt32(_rom.ReadBytesAt(actionObj, 4), 0);
                            lines.Add(func switch
                            {
                                EnemyRecords.RunDialogFunc => "Action: opens a dialog sequence.",
                                EnemyRecords.RunScriptFunc => "Action: runs a script.",
                                _ => $"Action: 0x{func:X8}."
                            });
                            editScriptButton.Enabled = true;
                            editDialogueButton.Enabled = true;
                        }
                    }
                    lines.Add("Dragging it also drags its patrol waypoints.");
                    lines.Add("");
                    lines.Add("Edit Script/Dialogue edits the enemy's own action (exactly when the game fires it isn't fully traced). For dialogue you can rely on, use \"Add Dialogue Trigger Here\".");
                    break;
                case EntityKind.Character:
                    lines.Add($"Sprite ID: {entity.TypeId}");
                    lines.Add("");
                    // Works before saving too: the first edit writes the pending entity into the ROM (MaterializeSelected).
                    {
                        if (_setCheckFlagButton != null) { _setCheckFlagButton.Visible = true; _setCheckFlagButton.Enabled = true; }
                        if (IsTalkableNpc(entity))
                        {
                            editDialogueButton.Enabled = true;
                            lines.Add("Talkable NPC: solid, and talking to it opens the dialogue at record+0xC. Edit Dialogue changes what it says; Edit Check Flag changes when it appears.");
                        }
                        else
                        {
                            lines.Add("Script actor: NOT solid and NOT talkable (no collision registration, no interact handler). It is driven by scripts through its sprite id. Use \"Add Dialogue Trigger Here\" to give it dialogue.");
                        }
                        lines.Add("");
                    }
                    // CONFIRMED via IDA (Entity_GetByCharIndex -> Character_GetSpriteId,
                    // 2026-09): this is the EXACT same id space Legacy/Zenkai scripts pass
                    // as charIdx to WalkToPosition/FlyToPosition/SetEntityFacing/etc, not
                    // just a display-only sprite lookup.
                    lines.Add(entity.TypeId switch
                    {
                        0 => "Script charIdx 0 = the player. Same value used by WalkToPosition/FlyToPosition in Legacy scripts.",
                        >= 1 and <= 6 => $"Script charIdx {entity.TypeId} = party roster slot {entity.TypeId} (dynamic -- depends on current save state, not a fixed sprite). Same value used by WalkToPosition/FlyToPosition.",
                        _ => $"Script charIdx {entity.TypeId} -- same value used by WalkToPosition/FlyToPosition/etc in Legacy scripts to command this NPC. Only resolves if this NPC is actually spawned on the map the script runs on."
                    });
                    {
                        var charMoves = FindMapMovesForChar(entity.TypeId);
                        if (charMoves.Count > 0)
                        {
                            lines.Add("");
                            lines.Add("Cutscene moves targeting this character on this map:");
                            foreach (var mr in charMoves)
                            {
                                string verb = mr.Step.Instant ? "Teleport" : mr.Step.Fly ? "FlyToPosition" : "WalkToPosition";
                                lines.Add($"  • {mr.SourceLabel}: {verb} -> ({mr.Step.TargetX}, {mr.Step.TargetY})");
                            }
                        }
                    }
                    break;
                case EntityKind.SpawnScript:
                    lines.Add("Spawn script entity.");
                    break;
            }

            lines.Add("");
            lines.Add(entity.SourceAddress == 0 ? "ROM address: new, not yet saved" : $"ROM address: 0x{entity.SourceAddress:X}");
            if (entity.PositionAddress != entity.SourceAddress)
                lines.Add($"Position write-back address: 0x{entity.PositionAddress:X}");

            propertiesLabel.Text = string.Join("\r\n", lines);
            ReorderPropertiesTabPanels(isEnemy: entity.Kind == EntityKind.Enemy);

            var previewSteps = GetPreviewStepsForEntity(entity);
            if (_previewCommandCombo != null && !_previewRunning)
            {
                _previewCommandCombo.BeginUpdate();
                _previewCommandCombo.Items.Clear();
                for (int i = 0; i < previewSteps.Count; i++)
                    _previewCommandCombo.Items.Add(new PreviewCommandItem(FormatPreviewStepLabel(i + 1, previewSteps[i]), previewSteps[i]));
                if (previewSteps.Count > 1)
                    _previewCommandCombo.Items.Add(new PreviewCommandItem($"All Commands ({previewSteps.Count})", null, previewSteps));
                _previewCommandCombo.Enabled = _previewCommandCombo.Items.Count > 0;
                if (_previewCommandCombo.Items.Count > 0)
                    _previewCommandCombo.SelectedIndex = 0;
                _previewCommandCombo.EndUpdate();
            }
            if (_previewCommandCombo != null)
                _previewCommandCombo.Visible = _previewCommandCombo.Items.Count > 0;
            if (_previewScriptButton != null && !_previewRunning)
                _previewScriptButton.Enabled = previewSteps.Count > 0 || editScriptButton.Enabled || editDialogueButton.Enabled;
            if (_visualScriptTabPage != null && sidebarTabControl.SelectedTab == _visualScriptTabPage)
                LoadSelectedIntoVisualScriptTab();
        }

        private void ReorderPropertiesTabPanels(bool isEnemy)
        {
            if (propertiesTabPage.Controls.Count == 0) return;
            propertiesTabPage.SuspendLayout();
            int top = propertiesTabPage.Controls.Count - 1;
            if (_triggerActivationPanel != null && _triggerActivationPanel.Parent == propertiesTabPage)
                propertiesTabPage.Controls.SetChildIndex(_triggerActivationPanel, top--);
            if (_entityBrowserGroup != null && _entityBrowserGroup.Parent == propertiesTabPage)
                propertiesTabPage.Controls.SetChildIndex(_entityBrowserGroup, top--);
            if (_actionsBox != null && _actionsBox.Parent == propertiesTabPage)
                propertiesTabPage.Controls.SetChildIndex(_actionsBox, top--);
            if (isEnemy && _enemyBehaviourPanel != null && _enemyBehaviourPanel.Parent == propertiesTabPage)
                propertiesTabPage.Controls.SetChildIndex(_enemyBehaviourPanel, top--);
            if (propertiesGroupBox.Parent == propertiesTabPage)
                propertiesTabPage.Controls.SetChildIndex(propertiesGroupBox, top--);
            if (isEnemy && _enemyStatsPanel != null && _enemyStatsPanel.Parent == propertiesTabPage)
                propertiesTabPage.Controls.SetChildIndex(_enemyStatsPanel, top);
            propertiesTabPage.ResumeLayout(true);
        }

        private void toolStrip_OpenROM_Click(object sender, EventArgs e)
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Open GBA ROM",
                Filter = "GBA ROM|*.gba"
            };

            if (dialog.ShowDialog() != DialogResult.OK)
                return;

            OpenRom(dialog.FileName);
        }

        /// <summary>Opens a ROM file (File > Open, or a path given on the command line).</summary>
        public void OpenRom(string path)
        {
            _rom = ROM.FromFile(path);
            var configs = GameLibrary.LoadAll(Path.Combine(AppContext.BaseDirectory, "games"));
            _game = GameFactory.Detect(_rom, configs);

            if (_game == null)
            {
                MessageBox.Show("ROM not supported.");
                return;
            }

            _game.Load(_rom);
            _game.DumpMapEntries("dump.txt");

            RescanQuestsAndFlags();
            PopulateQuestList();

            PopulateMapTree();
            PopulateItemList();
            PopulateNpcList();
        }

        private void PopulateQuestList()
        {
            questListView.Items.Clear();
            foreach (var quest in _quests)
            {
                var item = new ListViewItem(new[]
                {
                    quest.Index.ToString(),
                    quest.Priority.ToString(),
                    quest.Name,
                    quest.AvailableCondition,
                    quest.CompleteCondition,
                    string.Join(", ", quest.FlagIds),
                })
                { Tag = quest };
                questListView.Items.Add(item);
            }
        }

        // Whichever flag id has a "test this flag" single-flag condition is safely
        // regenerable (see QuestWriter's class doc) -- true only when the decoded text is
        // the bare "Flag(N)" shape, not something wrapped in AND/NOT that this simple
        // editor would silently destroy if it rewrote it.
        private static bool HasSingleFlagCondition(List<int> flagIds, string conditionText) =>
            flagIds.Count == 1 && conditionText == $"Flag({flagIds[0]})";

        private DrGero.Quests.QuestEntry? _selectedQuest;
        private bool _suppressQuestPanelEvents;

        private void questListView_SelectedIndexChanged(object? sender, EventArgs e)
        {
            var quest = questListView.SelectedItems.Count > 0 ? questListView.SelectedItems[0].Tag as DrGero.Quests.QuestEntry : null;
            _selectedQuest = quest;

            _suppressQuestPanelEvents = true;
            try
            {
                bool has = quest != null && _rom != null;
                questNameTextBox.Enabled = has;
                questPriorityCombo.Enabled = has;
                questFindFlagUsageButton.Enabled = has;

                questNameTextBox.Text = quest?.Name ?? "";
                questPriorityCombo.SelectedIndex = quest != null && quest.Priority is >= 0 and <= 2 ? quest.Priority : -1;

                bool availEditable = quest != null && HasSingleFlagCondition(quest.AvailableFlagIds, quest.AvailableCondition);
                questAvailableFlagCombo.Enabled = availEditable;
                questAvailableFlagCombo.Text = quest == null ? "" : availEditable ? quest.AvailableFlagIds[0].ToString() : quest.AvailableCondition;

                bool completeEditable = quest != null && HasSingleFlagCondition(quest.CompleteFlagIds, quest.CompleteCondition);
                questCompleteFlagCombo.Enabled = completeEditable;
                questCompleteFlagCombo.Text = quest == null ? "" : completeEditable ? quest.CompleteFlagIds[0].ToString() : quest.CompleteCondition;

                RepopulateKnownFlagItems();
            }
            finally
            {
                _suppressQuestPanelEvents = false;
            }
        }

        // Convenience dropdown contents for the two flag combos -- every flag id this ROM
        // is confirmed to actually use anywhere (set/cleared by a trigger, or tested by any
        // quest), sorted, so you're picking from real flags instead of guessing a number.
        private void RepopulateKnownFlagItems()
        {
            var known = _flagUsages.Select(u => u.FlagId)
                .Concat(_quests.SelectMany(q => q.FlagIds))
                .Distinct().OrderBy(f => f).Select(f => (object)f.ToString()).ToArray();

            questAvailableFlagCombo.Items.Clear();
            questAvailableFlagCombo.Items.AddRange(known);
            questCompleteFlagCombo.Items.Clear();
            questCompleteFlagCombo.Items.AddRange(known);
        }

        private void questNameTextBox_Leave(object? sender, EventArgs e)
        {
            if (_suppressQuestPanelEvents || _rom == null || _selectedQuest == null) return;
            if (questNameTextBox.Text == _selectedQuest.Name) return;

            DrGero.Quests.QuestWriter.WriteName(_rom, _selectedQuest, questNameTextBox.Text);
            _dirty = true;
            RescanQuestsAndFlags();
            RefreshQuestsAfterEdit();
        }

        private void questPriorityCombo_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (_suppressQuestPanelEvents || _rom == null || _selectedQuest == null) return;
            if (questPriorityCombo.SelectedIndex < 0 || questPriorityCombo.SelectedIndex == _selectedQuest.Priority) return;

            DrGero.Quests.QuestWriter.WritePriority(_rom, _selectedQuest, questPriorityCombo.SelectedIndex);
            _dirty = true;
            RescanQuestsAndFlags();
            RefreshQuestsAfterEdit();
        }

        private void questAvailableFlagCombo_Leave(object? sender, EventArgs e)
        {
            if (_suppressQuestPanelEvents || _rom == null || _selectedQuest == null || !questAvailableFlagCombo.Enabled) return;
            if (!int.TryParse(questAvailableFlagCombo.Text, out int flagId)) return;
            if (_selectedQuest.AvailableFlagIds.Count == 1 && _selectedQuest.AvailableFlagIds[0] == flagId) return;

            DrGero.Quests.QuestWriter.WriteAvailableFlag(_rom, _selectedQuest, flagId);
            _dirty = true;
            RescanQuestsAndFlags();
            RefreshQuestsAfterEdit();
        }

        private void questCompleteFlagCombo_Leave(object? sender, EventArgs e)
        {
            if (_suppressQuestPanelEvents || _rom == null || _selectedQuest == null || !questCompleteFlagCombo.Enabled) return;
            if (!int.TryParse(questCompleteFlagCombo.Text, out int flagId)) return;
            if (_selectedQuest.CompleteFlagIds.Count == 1 && _selectedQuest.CompleteFlagIds[0] == flagId) return;

            DrGero.Quests.QuestWriter.WriteCompleteFlag(_rom, _selectedQuest, flagId);
            _dirty = true;
            RescanQuestsAndFlags();
            RefreshQuestsAfterEdit();
        }

        // FIXED 2026-09-19 (real report: "SetStoryFlag(3) does set that flag, but Find Flag
        // Usage doesn't see it"): _quests/_flagUsages were only ever computed ONCE, when a
        // ROM is first opened -- neither was refreshed after any LATER edit (a script saved
        // through Legacy, Add/Duplicate/Delete Trigger, or a quest edit itself), so Find
        // Flag Usage kept answering from a stale scan that predated whatever you'd just
        // written. Every place that changes trigger/script/quest data now calls this
        // afterward. FlagUsageScanner walks every map's triggers fresh each time -- cheap
        // enough (a few hundred maps) to just re-run rather than try to patch the cache
        // incrementally.
        private void RescanQuestsAndFlags()
        {
            if (_rom == null || _game == null) return;
            _quests = DrGero.Quests.QuestReader.ReadAll(_rom, _game.Config);
            _flagUsages = DrGero.Quests.FlagUsageScanner.ScanAll(_rom, _game.MapEntries);
        }

        // Re-reads the quest table fresh (RecordAddress/pointers don't move on these edits,
        // but re-decoding is cheap and guarantees the list/panel show exactly what's now in
        // the ROM rather than a stale in-memory copy) and re-selects the same quest by index
        // so the edit doesn't feel like it lost your place.
        private void RefreshQuestsAfterEdit()
        {
            int? selectedIndex = _selectedQuest?.Index;
            PopulateQuestList();
            if (selectedIndex != null)
            {
                foreach (ListViewItem item in questListView.Items)
                {
                    if (item.Tag is DrGero.Quests.QuestEntry q && q.Index == selectedIndex.Value)
                    {
                        item.Selected = true;
                        item.EnsureVisible();
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// The tracking tool requested alongside the editable Name/Priority/Flags: shows
        /// every place in the whole game that sets/clears the selected quest's flag(s), plus
        /// every OTHER quest that also tests the same flag -- so "which trigger/dialogue
        /// actually advances this quest" is a lookup instead of a manual ROM search.
        /// </summary>
        private void questFindFlagUsageButton_Click(object? sender, EventArgs e)
        {
            if (_selectedQuest == null) return;
            if (_selectedQuest.FlagIds.Count == 0)
            {
                MessageBox.Show("This quest's conditions don't test any flag this scanner recognizes.", "Find Flag Usage",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var quest = _selectedQuest;
            using var form = new Form
            {
                Text = $"Flag usage for \"{quest.Name}\"",
                StartPosition = FormStartPosition.CenterParent,
                Size = new Size(820, 420),
                MinimizeBox = false,
                ShowIcon = false
            };

            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
            list.Columns.Add("Flag", 50);
            list.Columns.Add("Effect", 60);
            list.Columns.Add("Where", 130);
            list.Columns.Add("Source", 300);
            list.Columns.Add("Notes", 240);

            foreach (int flagId in quest.FlagIds)
            {
                var others = _quests.Where(q => q.Index != quest.Index && q.FlagIds.Contains(flagId)).Select(q => q.Name).ToList();
                string notes = others.Count > 0 ? $"Also tested by: {string.Join(", ", others)}" : "";

                var setters = _flagUsages.Where(u => u.FlagId == flagId).ToList();
                if (setters.Count == 0)
                {
                    list.Items.Add(new ListViewItem(new[] { flagId.ToString(), "", "", "Nothing in the ROM sets or clears this flag", notes }) { ForeColor = Color.Gray });
                    continue;
                }

                foreach (var u in setters)
                {
                    string source = u.Source == "Object"
                        ? $"Object (item {u.ItemId}) -- picking it up @0x{(0x08000000 | u.TriggerDataAddress):X8}"
                        : $"Trigger @0x{(0x08000000 | u.TriggerDataAddress):X8}";
                    list.Items.Add(new ListViewItem(new[] { flagId.ToString(), u.IsSet ? "sets" : "clears", MapLabel(u), source, notes }) { Tag = u });
                }
            }

            var goTo = new Button { Text = "Go to in Map Viewer", Dock = DockStyle.Bottom, Height = 34, Enabled = false };
            var hint = new Label { Text = "Double-click a row (or select it and press the button) to jump to it in the Map Viewer.", Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0) };

            FlagUsageScanner_FlagUsage? chosen = null;
            void Choose()
            {
                if (list.SelectedItems.Count == 0 || list.SelectedItems[0].Tag is not FlagUsageScanner_FlagUsage u) return;
                chosen = u;
                form.Close();
            }
            list.SelectedIndexChanged += (_, _) => goTo.Enabled = list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag != null;
            list.DoubleClick += (_, _) => Choose();
            goTo.Click += (_, _) => Choose();

            form.Controls.Add(list);
            form.Controls.Add(hint);
            form.Controls.Add(goTo);
            form.ShowDialog(this);

            if (chosen != null)
                GoToFlagUsage(chosen);
        }

        // "Zone 2 Area 23 -- <map name>" for a usage row.
        private string MapLabel(FlagUsageScanner_FlagUsage u)
        {
            string name = _game != null && u.MapIndex >= 0 && u.MapIndex < _game.MapEntries.Count ? _game.MapEntries[u.MapIndex].Name : "";
            return string.IsNullOrEmpty(name) ? $"Z{u.Zone} A{u.Area}" : $"Z{u.Zone} A{u.Area} {name}";
        }

        private static TreeNode? FindMapNode(TreeNodeCollection nodes, MapEntry entry)
        {
            foreach (TreeNode node in nodes)
            {
                if (ReferenceEquals(node.Tag, entry)) return node;
                var found = FindMapNode(node.Nodes, entry);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>
        /// Switches to the Map Viewer, opens the map a flag-usage hit lives in, selects the
        /// exact trigger/object that sets the flag, and scrolls it into view.
        /// </summary>
        private void GoToFlagUsage(FlagUsageScanner_FlagUsage u)
        {
            if (_game == null || u.MapIndex < 0 || u.MapIndex >= _game.MapEntries.Count) return;

            var node = FindMapNode(mapTreeView.Nodes, _game.MapEntries[u.MapIndex]);
            if (node == null)
            {
                MessageBox.Show("Couldn't find that map in the map tree.", "Go to", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            mainViewTabControl.SelectedTab = mapViewerTabPage;
            if (mapTreeView.SelectedNode == node)
                mapTreeView_AfterSelect(this, new TreeViewEventArgs(node)); // already selected: force a reload so the entity list is fresh
            else
                mapTreeView.SelectedNode = node; // AfterSelect loads the map
            node.EnsureVisible();

            var kind = u.Source == "Object" ? EntityKind.Object : EntityKind.Trigger;
            int idx = _currentEntities.FindIndex(e => e.Kind == kind && e.SourceAddress == u.EntitySlot);
            if (idx < 0) return;

            _selectedIndex = idx;
            UpdateStatusLabel();
            UpdatePropertiesPanel();
            mapPictureBox.Invalidate();

            var entity = _currentEntities[idx];
            CenterMapOn(entity.X, entity.Y);
        }

        /// <summary>
        /// Best-effort link from a script address (a trigger's action pointer, an entry/exit
        /// script, etc.) to any quest whose condition tests a flag that script SETS or
        /// CLEARS (opcode 27/28) -- see DrGero.Quests.InstructionDecoder.FindFlagWrites.
        /// Reads a generous 512-byte window since script length isn't stored anywhere; the
        /// decoder stops at END/an unknown opcode well before that in practice.
        ///
        /// A trigger's payload slot can hold either raw bytecode (Script-type triggers) or
        /// a dialog sequence[] array whose mode-0 entries embed bytecode between lines of
        /// conversation (Dialog-type triggers -- see DrGero.Quests.DialogScanner and
        /// Dialog_Format.md). Tries both interpretations rather than guessing which variant
        /// this trigger is; each interpretation only produces results if the bytes actually
        /// look like that shape, so trying both is safe.
        /// </summary>
        private List<string> FindQuestsSetByScript(int scriptAddress, bool dialogOnly = false)
        {
            var matches = new List<string>();
            // scriptAddress is a plain ROM file offset here (from ROM.ReadPointer(), which
            // already strips the 0x08 top byte) -- FIXED 2026-09-19: this used to check
            // for that top byte still being present, which is always false on a value
            // ReadPointer() already produced, so this silently returned zero matches for
            // every real trigger. See DrGero.Quests.DialogScanner's doc comment.
            if (_rom == null || scriptAddress <= 0 || scriptAddress >= _rom.Length)
                return matches;

            var writes = new List<(int FlagId, bool IsSet)>();

            if (!dialogOnly)
            {
                int readLen = Math.Min(512, _rom.Length - scriptAddress);
                byte[] bytes = _rom.ReadBytesAt(scriptAddress, readLen);
                var instructions = DrGero.Quests.InstructionDecoder.Decode(bytes);
                writes.AddRange(DrGero.Quests.InstructionDecoder.FindFlagWrites(instructions));
            }

            if (DrGero.Quests.DialogScanner.LooksLikeDialogSequence(_rom, scriptAddress))
                writes.AddRange(DrGero.Quests.DialogScanner.FindFlagWritesInDialog(_rom, scriptAddress));

            foreach (var (flagId, isSet) in writes)
            {
                foreach (var quest in _quests)
                {
                    if (quest.FlagIds.Contains(flagId))
                        matches.Add($"\"{quest.Name}\" ({(isSet ? "sets" : "clears")} flag {flagId})");
                }
            }

            return matches.Distinct().ToList();
        }

        private readonly record struct TriggerScriptPayload(int PayloadFieldOffset, int ScriptAddress);

        /// <summary>
        /// For a selected Trigger entity, resolves the file offset of its 4-byte
        /// script/payload pointer (dataPtr+0x10 -- see the corrected offset comment
        /// that used to live where FindQuestsSetByScript is now called from) and the
        /// pointer's current value. Returns null if the entity isn't a trigger or the
        /// chain doesn't resolve to a real ROM pointer. PayloadFieldOffset is what
        /// editScriptButton_Click patches with PatchInt32 after compiling a new script.
        ///
        /// FIXED 2026-09-19: dataPtr/scriptAddress are plain file offsets (ROM.ReadPointer()
        /// already strips the 0x08 top byte before returning them) -- the old
        /// "(x & 0xFF000000) == 0x08000000" validity checks here were always false on a
        /// value that already came from ReadPointer(), so this returned null for every
        /// real trigger and Edit Script/Edit Dialogue were never actually enabled.
        /// </summary>
        private TriggerScriptPayload? ResolveTriggerScriptPayload(Entity entity, MapEntry? mapEntry = null)
        {
            int dataPtr = TriggerRecordAddress(entity, mapEntry);
            if (dataPtr <= 0 || dataPtr + 0x14 > _rom!.Length)
                return null;

            // Only dialog-table and plain-script triggers keep a payload pointer at +0x10 (see Legacy.cs's
            // survey); doors/warps and the rest store other data there, which must not be read as a pointer.
            _rom.PushPosition(dataPtr);
            uint handler = (uint)_rom.ReadInt();
            _rom.PopPosition();
            if (handler != TriggerDialogHandler && handler != TriggerScriptHandler)
                return null;

            int payloadFieldFileOffset = dataPtr + 0x10;
            _rom.PushPosition(payloadFieldFileOffset);
            uint raw = (uint)_rom.ReadInt();
            _rom.PopPosition();

            int scriptAddress = (int)(raw & 0x01FFFFFF);
            if (raw is < 0x08000000 or >= 0x0A000000 || scriptAddress <= 0 || scriptAddress >= _rom.Length)
                return null;

            return new TriggerScriptPayload(payloadFieldFileOffset, scriptAddress);
        }

        private const uint TriggerDialogHandler = 0x0800D7E1; // MapTrigger_OnEnter: dialog sequence[] at +0x10
        private const uint TriggerScriptHandler = 0x0800C2C3; // one plain script at +0x10
        private const uint TriggerDoorHandler = 0x0800C233;   // MapTrigger_CreateDoorWarp
        private const uint TriggerEdgeHandler = 0x0800D9C3;   // MapTrigger_CreateEdgeWarp: seamless map-edge exit, door layout
        private const uint TriggerSaveHandler = 0x08010AC7;   // MapTrigger_CreateSavePoint: no payload of its own
        // MapTrigger_SavePoint_OnTouch plays one dialog sequence for EVERY save point (g_SavePointDialogSeq); this is the code
        // literal (0x08010AF8) holding its address, so the editor repoints that one word.
        private const int SavePointDialogLiteral = 0x10AF8;

        private bool IsSavePoint(Entity entity)
        {
            int record = TriggerRecordAddress(entity);
            if (record <= 0 || record + 4 > _rom!.Length) return false;
            return (uint)BitConverter.ToInt32(_rom.ReadBytesAt(record, 4)) == TriggerSaveHandler;
        }

        // The shared save dialog's pointer field, or null when this ROM doesn't have it where the US ROM does.
        private int? SavePointDialogField()
        {
            if (_rom == null || SavePointDialogLiteral + 4 > _rom.Length) return null;
            uint p = (uint)BitConverter.ToInt32(_rom.ReadBytesAt(SavePointDialogLiteral, 4));
            return p is >= 0x08000000 and < 0x0A000000 && (p & 0x01FFFFFF) < _rom.Length ? SavePointDialogLiteral : null;
        }

        // True for a trigger from MapEntry.mapTriggers[] ({condition, record} pairs), false for one from the
        // layout's own list (Map_VariationEntry +0x40/+0x44: bare record pointers, see ReadVariationTriggers).
        private bool IsMainListTrigger(Entity entity, MapEntry? mapEntry = null)
        {
            var entry = mapEntry ?? _currentEntry;
            return entry != null && entity.SourceAddress >= entry.MapTriggers
                && entity.SourceAddress < entry.MapTriggers + entry.TriggerCount * 8;
        }

        // File offset of the trigger's record (the struct its +0 handler / +8 rectangle / +0x10 payload live in).
        private int TriggerRecordAddress(Entity entity, MapEntry? mapEntry = null)
        {
            if (_rom == null || entity.Kind != EntityKind.Trigger || entity.SourceAddress <= 0) return 0;
            _rom.PushPosition(entity.SourceAddress + (IsMainListTrigger(entity, mapEntry) ? 4 : 0));
            uint raw = (uint)_rom.ReadInt();
            _rom.PopPosition();
            int record = (int)(raw & 0x01FFFFFF);
            return raw is >= 0x08000000 and < 0x0A000000 && record < _rom.Length ? record : 0;
        }

        // Door/warp trigger record (0x18 bytes), confirmed from MapTrigger_DoorWarp_Poll (0x0800C1AC) -> Map_Load:
        //   +0x10 low nibble = facing on arrival   +0x11 zone   +0x12 area
        //   +0x13 variation (0 = the map's own variation script picks, MapEntry_GetVariationIndex)
        //   +0x14/+0x16 = arrival X/Y (int16, world pixels; Map_Load centres the camera on it)
        // Map edge exits (MapTrigger_CreateEdgeWarp, handler 0x0800D9C3; 342 in the US ROM) use the same layout, but +0x10 is the
        // edge side (indexes byte_83ED654: 0 bottom, 2 left, 3 right, ...) and X/Y is the top-left of the destination's matching
        // edge strip: the player keeps their offset along the edge (player position + (target xy - this trigger's rect xy)).
        private readonly record struct DoorWarp(int Record, int Facing, int Zone, int Area, int Variation, int X, int Y, bool Edge = false);

        private DoorWarp? ReadDoorWarp(Entity entity, MapEntry? mapEntry = null)
        {
            int record = TriggerRecordAddress(entity, mapEntry);
            if (record <= 0 || record + 0x18 > _rom!.Length) return null;
            _rom.PushPosition(record);
            uint handler = (uint)_rom.ReadInt();
            _rom.PopPosition();
            if (handler != TriggerDoorHandler && handler != TriggerEdgeHandler) return null;
            var b = _rom.ReadBytesAt(record + 0x10, 8);
            return new DoorWarp(record, b[0] & 0xF, b[1], b[2], b[3], BitConverter.ToInt16(b, 4), BitConverter.ToInt16(b, 6), handler == TriggerEdgeHandler);
        }

        private string DescribeWarp(DoorWarp w)
        {
            var dest = _game?.MapEntries.FirstOrDefault(e => e.Zone == w.Zone && e.Area == w.Area);
            string where = dest == null ? $"Z{w.Zone} A{w.Area} (no such map!)" : MapLabelFor(dest);
            string variation = w.Variation == 0 ? "" : $", variation {w.Variation}";
            return w.Edge ? $"{where}{variation}, edge exit arriving along ({w.X}, {w.Y})" : $"{where}{variation}, arriving at ({w.X}, {w.Y})";
        }

        private void EditDoorWarp(int entityIndex)
        {
            if (_rom == null || _game == null || entityIndex < 0 || entityIndex >= _currentEntities.Count) return;
            if (ReadDoorWarp(_currentEntities[entityIndex]) is not { } w) return;

            using var form = new Form
            {
                Text = $"Edit warp -- {DescribeEntityAt(entityIndex)}", FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10)
            };
            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };

            var mapCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
            var maps = _game.MapEntries.GroupBy(e => (e.Zone, e.Area)).Select(g => g.First()).OrderBy(e => e.Zone).ThenBy(e => e.Area).ToList();
            foreach (var m in maps) mapCombo.Items.Add(MapLabelFor(m));
            int current = maps.FindIndex(m => m.Zone == w.Zone && m.Area == w.Area);
            if (current < 0) { mapCombo.Items.Add($"Z{w.Zone} A{w.Area} (no such map)"); current = mapCombo.Items.Count - 1; }
            mapCombo.SelectedIndex = current;

            NumericUpDown Num(int value, int min, int max) => new() { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Width = 90 };
            var variation = Num(w.Variation, 0, 255);
            var x = Num(w.X, short.MinValue, short.MaxValue);
            var y = Num(w.Y, short.MinValue, short.MaxValue);
            var typeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
            typeCombo.Items.AddRange(new object[]
            {
                "Door / instant fade (0x0800C233)",
                "Map edge exit / walk in-out (0x0800D9C3)"
            });
            typeCombo.SelectedIndex = w.Edge ? 1 : 0;
            var facing = Num(w.Facing, 0, 15);

            void Row(string label, Control c)
            {
                grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) });
                grid.Controls.Add(c);
            }
            Row("Warp type", typeCombo);
            Row("Destination map", mapCombo);
            Row("Variation (0 = map decides)", variation);
            Row("Arrival X", x);
            Row("Arrival Y", y);
            Row("Facing / edge (0=Down, 1=Up, 2=Left, 3=Right)", facing);

            var ok = new Button { Text = "Apply", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            grid.Controls.Add(buttons);
            grid.SetColumnSpan(buttons, 2);
            form.Controls.Add(grid);
            form.AcceptButton = ok;
            form.CancelButton = cancel;

            if (form.ShowDialog(this) != DialogResult.OK) return;

            int zone = w.Zone, area = w.Area;
            if (mapCombo.SelectedIndex < maps.Count) { zone = maps[mapCombo.SelectedIndex].Zone; area = maps[mapCombo.SelectedIndex].Area; }
            uint newHandler = typeCombo.SelectedIndex == 1 ? TriggerEdgeHandler : TriggerDoorHandler;
            _rom.PatchInt32(w.Record, unchecked((int)newHandler));
            byte flags = _rom.ReadBytesAt(w.Record + 0x10, 1)[0];
            _rom.PatchByte(w.Record + 0x10, (byte)((flags & 0xF0) | (int)facing.Value));
            _rom.PatchByte(w.Record + 0x11, (byte)zone);
            _rom.PatchByte(w.Record + 0x12, (byte)area);
            _rom.PatchByte(w.Record + 0x13, (byte)variation.Value);
            _rom.PatchInt16(w.Record + 0x14, (short)x.Value);
            _rom.PatchInt16(w.Record + 0x16, (short)y.Value);
            _dirty = true;

            if (ReadDoorWarp(_currentEntities[entityIndex]) is { } updated)
                statusLabel.Text = $"Warp now goes to {DescribeWarp(updated)}.";
            UpdatePropertiesPanel();
        }

        // Where a warp goes. Variation follows Map_Load: 0 = the map's own variation script picks, N = layout N.
        // SameMap = an in-map warp (the player is moved, the map stays): X/Y only, Zone/Area/Variation unused.
        private readonly record struct WarpTarget(int Zone, int Area, int Variation, int X, int Y, bool SameMap = false, bool Fly = false);

        private string DescribeWarpTarget(WarpTarget t) => t.SameMap
            ? $"({t.X}, {t.Y}) on this map ({(t.Fly ? "player flies there" : "player teleports there")})"
            : DescribeWarp(new DoorWarp(0, 0, t.Zone, t.Area, t.Variation, t.X, t.Y));

        // Every warp a trigger makes: a door's destination, the LoadMap/WarpToMap calls (action opcodes 35/36/38/39, each
        // popping zone, area, variation, x, y), and in-map warps -- FlyToPosition (54) or SetCharPositionInstant (62) on
        // character 0, the player (each popping character, x, y; e.g. Snowy Highlands' ice crystals) -- in its script or
        // in its dialogue's script steps.
        private List<WarpTarget> FindWarps(Entity entity)
        {
            var warps = new List<WarpTarget>();
            if (_rom == null || entity.Kind != EntityKind.Trigger) return warps;
            if (ReadDoorWarp(entity) is { } door)
            {
                warps.Add(new WarpTarget(door.Zone, door.Area, door.Variation, door.X, door.Y));
                return warps;
            }

            int record = TriggerRecordAddress(entity);
            if (record <= 0 || ResolveTriggerScriptPayload(entity) is not { } payload) return warps;
            _rom.PushPosition(record);
            uint handler = (uint)_rom.ReadInt();
            _rom.PopPosition();

            int address = payload.ScriptAddress;
            var scripts = new List<byte[]>();
            if (handler == TriggerScriptHandler)
                scripts.Add(_rom.ReadBytesAt(address, Math.Min(512, _rom.Length - address)));
            else if (DrGero.Quests.DialogTableReader.Read(_rom, address, out _) is { } table)
                scripts.AddRange(table.Where(s => s.Line is { Kind: DrGero.Quests.DialogLineKind.Script }).Select(s => s.Line!.ScriptBytes));
            else
                scripts.AddRange(DrGero.Quests.DialogReader.Read(_rom, address).Lines.Where(l => l.Kind == DrGero.Quests.DialogLineKind.Script).Select(l => l.ScriptBytes));

            foreach (var bytes in scripts)
            {
                var pushed = new List<long>(); // constants pushed since the last other instruction
                foreach (var ins in DrGero.Quests.InstructionDecoder.Decode(bytes))
                {
                    if (ins.Opcode is 0x00 or 0x01 or 0x1D) { pushed.AddRange(ins.Args); continue; }
                    // Fold constant arithmetic: warps arriving off-screen push e.g. "3,3,1,128,24" then Negate (y = -24).
                    if (ins.Opcode == 0x06 && pushed.Count >= 1) { pushed[^1] = -pushed[^1]; continue; }
                    if (ins.Opcode is 0x07 or 0x08 or 0x09 && pushed.Count >= 2)
                    {
                        long r = pushed[^1], l = pushed[^2];
                        pushed.RemoveRange(pushed.Count - 2, 2);
                        pushed.Add(ins.Opcode == 0x07 ? l + r : ins.Opcode == 0x08 ? l - r : l * r);
                        continue;
                    }
                    if (ins.Opcode == 0x02 && ins.StepIndex is 35 or 36 or 38 or 39 && pushed.Count >= 5)
                    {
                        var a = pushed.Skip(pushed.Count - 5).ToArray();
                        var target = new WarpTarget((int)a[0], (int)a[1], (int)a[2], (int)a[3], (int)a[4]);
                        if (!warps.Contains(target)) warps.Add(target);
                    }
                    else if (ins.Opcode == 0x02 && ins.StepIndex is 54 or 62 && pushed.Count >= 3 && pushed[^3] == 0)
                    {
                        var target = new WarpTarget(0, 0, 0, (int)pushed[^2], (int)pushed[^1], SameMap: true, Fly: ins.StepIndex == 54);
                        if (!warps.Contains(target)) warps.Add(target);
                    }
                    pushed.Clear();
                }
            }
            return warps;
        }

        // Opens the warp's destination map (on the layout it names) and scrolls to where the player arrives.
        private void GoToWarp(WarpTarget target)
        {
            if (_game == null) return;
            if (target.SameMap)
            {
                CenterMapOn(target.X, target.Y);
                statusLabel.Text = $"Followed in-map warp to {DescribeWarpTarget(target)}.";
                return;
            }
            var dest = _game.MapEntries.FirstOrDefault(e => e.Zone == target.Zone && e.Area == target.Area);
            var node = dest == null ? null : FindMapNode(mapTreeView.Nodes, dest);
            if (dest == null || node == null)
            {
                statusLabel.Text = $"This warp goes to Z{target.Zone} A{target.Area}, which isn't a map in this ROM.";
                return;
            }

            _variantEntry = dest; // keep the layout chosen here instead of AfterSelect's reset to the default
            _variantIndex = target.Variation > 0 ? target.Variation - 1 : 0;
            mainViewTabControl.SelectedTab = mapViewerTabPage;
            if (mapTreeView.SelectedNode == node) mapTreeView_AfterSelect(this, new TreeViewEventArgs(node));
            else mapTreeView.SelectedNode = node;
            node.EnsureVisible();

            CenterMapOn(target.X, target.Y);
            statusLabel.Text = $"Followed warp to {DescribeWarpTarget(target)}.";
        }

        private static string TriggerHandlerName(uint handler) => handler switch
        {
            TriggerDialogHandler => "dialogue / event",
            TriggerScriptHandler => "script",
            TriggerDoorHandler => "door / warp",
            TriggerEdgeHandler => "map edge exit",
            TriggerSaveHandler => "save point",
            0x080191CB => "Scouter log screen",          // MapTrigger_CreateScouterLog
            0x0801A6B3 => "world map entity check",      // polls EntityList_AnyMatch(22, +0x10); purpose unknown
            _ => "other"
        };

        // The record's second word (+4) is a getter for the trigger's ACTIVATOR: MapTrigger_InitBase calls it and keeps the
        // object it returns, and that object's Update (relative vtable slot 1) decides when the trigger fires. Traced in
        // IDA over all nine getters the US ROM uses (2026-11-27):
        //   0x0800D765 -> 0x3002094, vtbl 0x80238E4, TriggerActivator_FireOnce_Update (0x800D730): fires on touch, then
        //                 TriggerList_Remove deletes the trigger. Map_InitTriggers rebuilds the list on every map load.
        //   0x0800D839 -> 0x3002098, vtbl 0x8023E50, 0x800D818: fires while A is pressed (buttons +0x14 bit 0), stays.
        //   0x0800D87F/883/88F/889 -> 0x300209C+0/8/0x10/0x18, vtbl 0x8025188, 0x800D844: A pressed AND player byte +0x10
        //                 (Entity.direction) == 1/0/2/3, stays. Direction values 0 Down, 1 Up, 2 Left, 3 Right: from
        //                 MapTrigger_EdgeWarp_Poll, which needs the d-pad key byte_83ED654[side] held (0x80/0x40/0x20/0x10)
        //                 and then sets direction = side. Same byte BytecodeVM_SetEntityFacing writes (0x800DFFC).
        //   0x0800D8AF -> 0x30020BC, vtbl 0x80240F0, 0x800D89C: calls the trigger's Update every frame inside (doors, edges).
        //   0x0800D8EB -> allocates {vtbl 0x8024980, lastFrame}, 0x800D8B8: fires when the player steps in (not on the
        //                 frame after it was already inside), stays.
        //   0x0801087B/87F/885/88B -> 0x3002154+0/8/0x10/0x18 (masks 0x40/0x80/0x20/0x10 = Up/Down/Left/Right), vtbl
        //                 0x802498C, 0x801083C: fires while that direction is held, then removes itself like FireOnce.
        // A survey of every trigger record the US ROM's maps reference (1053, none shared between triggers) found only
        // these getters in use; 0x0800D883 and 0x0800D88F exist in code but no shipped trigger uses them.
        private sealed record TriggerActivation(uint Getter, string Label, string Summary, bool Once)
        {
            public override string ToString() => Label; // what the Activates dropdown shows
        }

        private static readonly TriggerActivation[] TriggerActivations =
        {
            new(0x0800D765, "Touch -- once per map visit", "touch it -- fires once, then is gone until the map loads again", true),
            new(0x0800D8EB, "Step in -- every time", "step into the area -- every time you walk in", false),
            new(0x0800D839, "Press A -- every time", "press A inside the area -- every time", false),
            new(0x0800D87F, "Press A facing Up -- every time", "press A while facing up -- every time", false),
            new(0x0800D883, "Press A facing Down -- every time", "press A while facing down -- every time", false),
            new(0x0800D88F, "Press A facing Left -- every time", "press A while facing left -- every time", false),
            new(0x0800D889, "Press A facing Right -- every time", "press A while facing right -- every time", false),
            new(0x0801087B, "Hold Up -- once per map visit", "walk in holding Up -- fires once, then is gone until the map loads again", true),
            new(0x0801087F, "Hold Down -- once per map visit", "walk in holding Down -- fires once, then is gone until the map loads again", true),
            new(0x08010885, "Hold Left -- once per map visit", "walk in holding Left -- fires once, then is gone until the map loads again", true),
            new(0x0801088B, "Hold Right -- once per map visit", "walk in holding Right -- fires once, then is gone until the map loads again", true),
            new(0x0800D8AF, "Every frame inside (doors / edges)", "every frame the player is inside (the handler decides, e.g. a door)", false),
        };

        private static TriggerActivation? DescribeTriggerActivation(uint getter) =>
            Array.Find(TriggerActivations, a => a.Getter == getter);

        // mapTriggers[i]'s first word, as Map_InitTriggers hands it to Condition_Evaluate (0x08003F06): the trigger is
        // only created on map load when this is true. 0 = always; high half 1/2/3 = story flag (low half) set / not set /
        // set-then-cleared; anything else is a pointer to a bytecode script whose result decides.
        private static string DescribeTriggerCondition(int value)
        {
            uint v = (uint)value;
            uint kind = v >> 16, flag = v & 0xFFFF;
            return v == 0 ? "always"
                : kind == 1 ? $"story flag {flag} is set"
                : kind == 2 ? $"story flag {flag} is NOT set"
                : kind == 3 ? $"story flag {flag} is set (and clears it, so only once)"
                : v is >= 0x08000000 and < 0x0A000000 ? $"the condition script at 0x{v:X8} returns true"
                : $"unrecognised condition 0x{v:X8}";
        }

        /// <summary>
        /// Same idea as ResolveTriggerScriptPayload, for a selected Object entity's OnPickup
        /// field instead of a trigger's payload -- the Math Book/Golden Capsule/etc "give
        /// the player the item, then run a script (set a flag) and/or show a message" step
        /// (see ReadObjectArray's fix note: objectPtr+0x10/+0x14 are OnPickup/CollectionMsg,
        /// confirmed via the existing FindPickupTemplates/PersistNewObjects code that
        /// already read/wrote them, just never surfaced to the entity list before now).
        /// entity.SourceAddress here is the mapObjects[] array SLOT itself (a flat array of
        /// pointers, unlike a trigger's {vTable,dataPtr} pair) -- see ReadObjectArray -- so
        /// this reads straight through it, no Skip(4) first.
        /// </summary>
        private TriggerScriptPayload? ResolveObjectScriptPayload(Entity entity)
        {
            if (_rom == null || entity.Kind != EntityKind.Object || entity.SourceAddress == 0)
                return null;

            _rom.PushPosition(entity.SourceAddress);
            int objectPtr = _rom.ReadPointer();
            _rom.PopPosition();

            if (objectPtr <= 0)
                return null;

            // +0x10 is onPickup, a NATIVE function pointer (confirmed via IDA); the dialogue
            // it runs -- and where flag writes live -- is +0x14 collectionMsg.
            int payloadFieldFileOffset = objectPtr + 0x14;
            _rom.PushPosition(payloadFieldFileOffset);
            int scriptAddress = _rom.ReadPointer();
            _rom.PopPosition();

            if (scriptAddress <= 0)
                return null;

            return new TriggerScriptPayload(payloadFieldFileOffset, scriptAddress);
        }

        // Both buttons now hand off to Legacy.exe instead of the embedded ScriptEditorForm/
        // DialogEditorForm dialogs above -- per explicit request, "the edit logic should
        // open Legacy" with startup params that auto-focus the right Zone/Area (and, when
        // resolvable, the exact trigger's conversation). Legacy is the real full IDE
        // (syntax highlighting, autocomplete, the whole tree of every script/dialogue in
        // the game); these two forms were always a smaller stand-in.
        //
        // Legacy runs as a SEPARATE process with its OWN in-memory ROM copy, so this isn't
        // real IPC -- there's no live sync while both are open, and editing the same
        // trigger in both at once will just have one overwrite the other on reload. What
        // this DOES guarantee: Legacy is launched against a temp snapshot of whatever's
        // currently in Dragon Radar's memory (including unsaved edits), and the moment
        // Legacy's process exits, that same temp file is read back into Dragon Radar and
        // deleted -- so nothing edited in Legacy is silently lost, and nothing accumulates
        // in %TEMP%. FIXED 2026-09-19: both were bugs in the first cut of this (temp files
        // were never cleaned up, and Legacy's edits never made it back).
        //
        // Edit Script / Edit Dialogue / right-click "Edit X code..." all open the MICRO EDITOR:
        // a small Legacy.exe window (Legacy.exe --micro-edit ...) launched as its own process
        // on a temp copy of the ROM and watched for saves exactly like the full Legacy hand-off
        // below -- each Apply in it reaches this window straight away. Legacy owns the editor UI
        // and the Zenkai tooling, so Dragon Radar doesn't need to reference it.
        private void editScriptButton_Click(object? sender, EventArgs e) => EditSelectedPayload();

        private void editDialogueButton_Click(object? sender, EventArgs e) => EditSelectedPayload(dialogue: true);

        /// <param name="focus">"quest" or "idle": the editor opens on that kind of conversation and greys out the rest.</param>
        private async void EditSelectedPayload(bool dialogue = false, string? focus = null, bool condition = false)
        {
            if (_rom == null || _selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
            // Pending placements go into the ROM first, or they'd be lost when the map reloads from Legacy's copy.
            if (!MaterializeSelected()) return;
            var entity = _currentEntities[_selectedIndex];
            string title = $"Edit {DescribeEntityAt(_selectedIndex)}";

            string kind;
            int field;
            switch (entity.Kind)
            {
                case EntityKind.Character:
                    if (entity.SourceAddress == 0)
                    {
                        MessageBox.Show("Save this NPC into the ROM first (it hasn't been written yet).", "Edit NPC code", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    if (dialogue && IsTalkableNpc(entity))
                    {
                        // record+0xC is the dialog sequence[] pointer (see MapEntity_HandleCollisionInteract).
                        kind = "dialog";
                        field = entity.SourceAddress + 0xC;
                        title += " dialogue";
                        break;
                    }
                    // Otherwise an NPC's "code" is its spawn condition: the record's flags field (+4).
                    kind = "npc";
                    field = entity.SourceAddress + 4;
                    title += " spawn condition";
                    break;

                case EntityKind.Enemy:
                    {
                        if (condition)
                        {
                            if (entity.SourceAddress <= 0) return;
                            kind = "npc";
                            field = entity.SourceAddress + 4;
                            title += " spawn condition";
                            break;
                        }
                        int actionObj = entity.SourceAddress == 0 ? 0 : EnemyRecords.ActionObject(_rom, entity.SourceAddress);
                        if (actionObj <= 0 || actionObj + 8 > _rom.Length)
                        {
                            MessageBox.Show("Save this enemy into the ROM first (it hasn't been written yet).", "Edit enemy action", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        kind = "enemy";
                        field = actionObj + 4; // the payload pointer; the micro editor also sets the func word at field-4
                        title += " action";
                        break;
                    }

                case EntityKind.Item:
                    if (entity.SourceAddress == 0) return;
                    if (condition)
                    {
                        kind = "npc";
                        field = entity.SourceAddress;
                        title += " spawn condition";
                        break;
                    }
                    // MapItem.dialogSeq (+0xC): a dialog table for most items (the tutorial rocks), plain bytecode for a
                    // few. "trigger" makes the micro editor look at what is there and open it as whichever it is.
                    kind = "trigger";
                    field = entity.SourceAddress + 0xC;
                    title += dialogue ? " dialogue" : " script";
                    break;

                case EntityKind.Trigger when condition:
                    // mapTriggers[i]'s first word: the same Condition_Evaluate value as an NPC's spawn condition,
                    // so the micro editor's "npc" mode reads and writes it unchanged.
                    if (!IsMainListTrigger(entity)) return;
                    kind = "npc";
                    field = entity.SourceAddress;
                    title += " condition";
                    break;

                case EntityKind.Trigger when IsSavePoint(entity) && !dialogue:
                    if (!IsMainListTrigger(entity)) return;
                    kind = "npc";
                    field = entity.SourceAddress;
                    title += " condition";
                    break;

                case EntityKind.Trigger when IsSavePoint(entity):
                    {
                        if (SavePointDialogField() is not { } saveField)
                        {
                            MessageBox.Show("This ROM's save point dialogue isn't where the US ROM keeps it.", "Edit save point", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        if (MessageBox.Show("Every save point plays the same dialogue (g_SavePointDialogSeq), so a change here changes all of them.\n\nEdit it?",
                                "Edit save point", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                        kind = "trigger";
                        field = saveField;
                        title = "Edit save point dialogue (shared by every save point)";
                        break;
                    }

                case EntityKind.Trigger when ReadDoorWarp(entity) != null:
                    EditDoorWarp(_selectedIndex); // a door's "code" is its destination, not a script
                    return;

                case EntityKind.Object when condition:
                    {
                        int objPtr = BitConverter.ToInt32(_rom.ReadBytesAt(entity.SourceAddress, 4)) & 0x01FFFFFF;
                        if (objPtr <= 0 || objPtr + 4 > _rom.Length) return;
                        kind = "npc";
                        field = objPtr;
                        title += " spawn condition";
                        break;
                    }

                case EntityKind.Trigger:
                case EntityKind.Object:
                    {
                        var payload = entity.Kind == EntityKind.Trigger ? ResolveTriggerScriptPayload(entity) : ResolveObjectScriptPayload(entity);
                        if (payload == null)
                        {
                            MessageBox.Show("This has no script or dialogue to edit (or it hasn't been saved into the ROM yet).",
                                "Edit script/dialogue", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        kind = entity.Kind == EntityKind.Trigger ? "trigger" : "object";
                        field = payload.Value.PayloadFieldOffset;
                        break;
                    }

                default:
                    return;
            }

            string condArg = (entity.Kind == EntityKind.Trigger && !condition && IsMainListTrigger(entity) && entity.SourceAddress > 0)
                ? $" --cond-field=0x{entity.SourceAddress:X}"
                : "";
            if (focus != null) title += focus == "quest" ? " -- Quest Dialogue" : " -- Idle Dialogue";
            await LaunchLegacyForSelectedEntity($"--kind={kind} --field=0x{field:X} --title=\"{title.Replace('"', '\'')}\"" + condArg + (dialogue && kind == "enemy" ? " --dialogue" : "") + (focus != null ? $" --focus={focus}" : ""));
        }

        // Generalized 2026-09-19 (was LaunchLegacyForSelectedTrigger, Trigger-only) to also
        // cover EntityKind.Object -- per explicit request: the Math Book/Golden Capsule/etc
        // "OnPickup" payload is the same kind of thing as a trigger's payload (a script
        // that can set/clear a flag, optionally shaped as dialogue), just reached through
        // an object instead of a trigger, and there's no good reason to build a second,
        // separate editor in Dragon Radar for it when Legacy already IS the shared script/
        // dialogue editor for triggers.
        // microArgs != null launches Legacy's micro editor (--micro-edit) instead of the full IDE.
        private TabPage? _embeddedLegacyTab;

        private void PopulateLegacyToolbarMenu(ToolStripDropDownButton menuBtn)
        {
            menuBtn.DropDownItems.Clear();
            bool open = _rom != null && _currentEntry != null;
            var selScript = new ToolStripMenuItem("Edit Selected Script...", null, (_, _) => editScriptButton_Click(this, EventArgs.Empty)) { Enabled = open && editScriptButton.Enabled };
            var selDlg = new ToolStripMenuItem("Edit Selected Dialogue...", null, (_, _) => editDialogueButton_Click(this, EventArgs.Empty)) { Enabled = open && editDialogueButton.Enabled };
            menuBtn.DropDownItems.Add(selScript);
            menuBtn.DropDownItems.Add(selDlg);
            menuBtn.DropDownItems.Add(new ToolStripSeparator());
            menuBtn.DropDownItems.Add(new ToolStripMenuItem("Map Name Script...", null, (_, _) => EditMapScript(MapNameScriptOffset)) { Enabled = open });
            menuBtn.DropDownItems.Add(new ToolStripMenuItem("Music Script...", null, (_, _) => EditMapScript(MusicScriptOffset)) { Enabled = open });
            menuBtn.DropDownItems.Add(new ToolStripMenuItem("Variation Script...", null, (_, _) => EditMapScript(VariationScriptOffset)) { Enabled = open });
            menuBtn.DropDownItems.Add(new ToolStripMenuItem("Entry Map Script...", null, (_, _) => EditMapScript(EnterScriptOffset)) { Enabled = open });
            menuBtn.DropDownItems.Add(new ToolStripMenuItem("Leaving Map Script...", null, (_, _) => EditMapScript(LeaveScriptOffset)) { Enabled = open });
        }

        private void OpenEmbeddedLegacyEditor(string microArgs)
        {
            if (_rom == null) return;

            static string? ParseArg(string src, string name)
            {
                var m = System.Text.RegularExpressions.Regex.Match(src, $@"(?:^|\s){System.Text.RegularExpressions.Regex.Escape(name)}=(""[^""]*""|\S+)");
                return m.Success ? m.Groups[1].Value.Trim('"') : null;
            }

            string? kind = ParseArg(microArgs, "--kind");
            string? fieldText = ParseArg(microArgs, "--field");
            string title = ParseArg(microArgs, "--title") ?? "Legacy Script";
            if (kind == null || fieldText == null
                || !int.TryParse(fieldText.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out int field))
            {
                return;
            }

            int condFieldVal = 0;
            int? condField = ParseArg(microArgs, "--cond-field") is { } cf
                && int.TryParse(cf.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out condFieldVal)
                && condFieldVal > 0 ? condFieldVal : null;
            bool forceDialogue = System.Text.RegularExpressions.Regex.IsMatch(microArgs, @"(?:^|\s)--dialogue(?:\s|$)");
            string? focus = ParseArg(microArgs, "--focus");

            try
            {
                var form = Legacy.MicroEditor.CreateEditorForm(
                    _rom,
                    kind,
                    field,
                    title,
                    _currentMapOffset,
                    condField,
                    forceDialogue,
                    focus,
                    onCommitted: () =>
                    {
                        _dirty = true;
                        RescanQuestsAndFlags();
                        RefreshMapKeepingPending();
                        statusLabel.Text = $"Saved Legacy script changes at {DateTime.Now:T} (unsaved ROM).";
                    });
                if (form == null) return;

                if (_embeddedLegacyTab != null)
                {
                    while (_embeddedLegacyTab.Controls.Count > 0)
                        _embeddedLegacyTab.Controls[0].Dispose();
                }
                else
                {
                    _embeddedLegacyTab = new TabPage("Legacy Script") { Padding = new Padding(0) };
                }

                string tabLabel = title.Length > 28 ? title[..25] + "..." : title;
                _embeddedLegacyTab.Text = $"Legacy: {tabLabel}";
                form.TopLevel = false;
                form.FormBorderStyle = FormBorderStyle.None;
                form.MinimumSize = Size.Empty;
                form.Dock = DockStyle.Fill;
                form.FormClosed += (_, _) =>
                {
                    BeginInvoke(() =>
                    {
                        if (_embeddedLegacyTab != null && mainViewTabControl.TabPages.Contains(_embeddedLegacyTab))
                            mainViewTabControl.TabPages.Remove(_embeddedLegacyTab);
                        mainViewTabControl.SelectedTab = mapViewerTabPage;
                    });
                };

                _embeddedLegacyTab.Controls.Add(form);
                if (!mainViewTabControl.TabPages.Contains(_embeddedLegacyTab))
                    mainViewTabControl.TabPages.Add(_embeddedLegacyTab);
                mainViewTabControl.SelectedTab = _embeddedLegacyTab;
                form.Show();
                statusLabel.Text = $"Opened '{title}' inside Dragon Radar.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open Legacy Script editor:\r\n{ex.Message}\r\n\r\n{ex.StackTrace}",
                    "Legacy Script Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async Task LaunchLegacyForSelectedEntity(string? microArgs = null)
        {
            if (_rom == null || _currentEntry == null) return;
            if (microArgs != null)
            {
                OpenEmbeddedLegacyEditor(microArgs);
                return;
            }
            // The micro editor can work on the map itself (its enter/leave scripts), so only the full IDE needs a selection.
            if (microArgs == null)
            {
                if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
                var entity = _currentEntities[_selectedIndex];
                if (entity.Kind != EntityKind.Trigger && entity.Kind != EntityKind.Object) return;
            }

            uint? focusAddr = null;
            if (_selectedTriggerPayloadFileOffset != null)
            {
                _rom.PushPosition(_selectedTriggerPayloadFileOffset.Value);
                int scriptAddr = _rom.ReadPointer();
                _rom.PopPosition();
                if (scriptAddr > 0) focusAddr = 0x08000000 | (uint)scriptAddr;
            }

            // Explicit flush before Legacy gets a copy of this ROM -- drag/resize already
            // writes to _rom live (see WriteEntityPositionLive), so in practice this is a
            // no-op safety net, but it's here deliberately per the same request that fixed
            // the live-write gap: whatever's on screen should be what Legacy actually opens.
            foreach (var e2 in _currentEntities)
                WriteEntityPositionLive(e2);

            string tempRomPath = Path.Combine(Path.GetTempPath(), $"dragonradar_legacy_{Guid.NewGuid():N}.gba");
            File.WriteAllBytes(tempRomPath, _rom.ToArray());

            string legacyExePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Legacy.exe");
            if (!File.Exists(legacyExePath))
            {
                MessageBox.Show($"Couldn't find Legacy.exe next to Dragon Radar (looked at: {legacyExePath}).",
                    "Legacy not found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                File.Delete(tempRomPath);
                return;
            }

            var args = microArgs != null
                ? $"--micro-edit --rom=\"{tempRomPath}\" {microArgs}" + (_currentMapOffset > 0 ? $" --layout=0x{_currentMapOffset:X}" : "")
                : $"--rom=\"{tempRomPath}\" --zone={_currentEntry.Zone} --area={_currentEntry.Area}";
            if (microArgs == null && focusAddr != null) args += $" --focus=0x{focusAddr.Value:X8}";

            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = legacyExePath,
                Arguments = args,
                UseShellExecute = false
            });
            if (process == null)
            {
                File.Delete(tempRomPath);
                return;
            }

            statusLabel.Text = "Editing in Legacy -- changes appear here automatically each time you save there.";

            // The "IPC" here is deliberately just a filesystem watch on the shared temp
            // ROM, not a socket/pipe -- Legacy's own Save already writes straight to this
            // exact path with no dialog (its _saveTargetPath was set from --rom= on
            // startup), so watching that one file for writes is a genuine live notification
            // without needing either process to know anything about talking to the other.
            //
            // FIXED 2026-09-19 (this used to only reload when Legacy's whole PROCESS
            // exited, per explicit request that a Save in Legacy should reach Dragon Radar
            // immediately without needing to close Legacy first).
            var reloadGate = new object();
            DateTime lastReload = DateTime.MinValue;

            byte[]? TryReadTempRom()
            {
                // Legacy may still have the file open/mid-write the instant Changed fires --
                // a short retry loop is simpler and more robust here than trying to coordinate
                // exact write-completion between two independent processes.
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    try { return File.ReadAllBytes(tempRomPath); }
                    catch (IOException) { System.Threading.Thread.Sleep(100); }
                }
                return null;
            }

            void ApplyReload(byte[] bytes)
            {
                _rom = ROM.FromBytes(bytes);
                _dirty = true;
                RescanQuestsAndFlags(); // a Legacy save can change/add a flag set/clear -- Find Flag Usage must see it
                RefreshMapKeepingPending();
                statusLabel.Text = $"Reloaded -- Legacy saved changes at {DateTime.Now:T}.";
            }

            using var watcher = new FileSystemWatcher(Path.GetTempPath(), Path.GetFileName(tempRomPath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };
            watcher.Changed += (s, e) =>
            {
                // A single Save can raise more than one Changed event (e.g. size then
                // write-time) -- coalesce bursts within 300ms into one reload.
                lock (reloadGate)
                {
                    if ((DateTime.UtcNow - lastReload).TotalMilliseconds < 300) return;
                    lastReload = DateTime.UtcNow;
                }
                byte[]? bytes = TryReadTempRom();
                if (bytes != null) BeginInvoke((MethodInvoker)(() => ApplyReload(bytes)));
            };

            // Doesn't block the UI thread -- Dragon Radar stays fully usable, and picks up
            // every Save via the watcher above, while Legacy is open. Resumes here (back on
            // the UI thread, courtesy of WinForms' SynchronizationContext) once Legacy's
            // process actually exits.
            await process.WaitForExitAsync();
            watcher.EnableRaisingEvents = false;

            // One last read in case Legacy's final Save (or the only Save, if it only saved
            // once right before closing) raced its own process exit.
            try
            {
                byte[]? finalBytes = TryReadTempRom();
                if (finalBytes != null) ApplyReload(finalBytes);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Legacy closed, but its changes couldn't be read back: {ex.Message}",
                    "Reload from Legacy failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                try { File.Delete(tempRomPath); } catch { /* best-effort cleanup -- a leftover temp file isn't worth surfacing an error for */ }
            }

            UpdateStatusLabel();
        }

        /// <summary>
        /// Resolves the current map's own ROM address the same way toolStrip_SaveROM_Click
        /// already does for placing new objects/characters (_game.MapEntries[i] matched by
        /// reference against _currentEntry, address = MapEntriesOffset + i*RecordSize) --
        /// reused here so trigger create/delete can patch the MapEntry's own TriggerCount/
        /// MapTriggers fields directly.
        /// </summary>
        private int? CurrentMapEntryAddress()
        {
            if (_currentEntry == null || _game == null) return null;
            for (int i = 0; i < _game.MapEntries.Count; i++)
            {
                if (ReferenceEquals(_game.MapEntries[i], _currentEntry))
                    return _game.Config.MapEntriesOffset + (i * MapEntry.RecordSize);
            }
            return null;
        }

        // FIXED 2026-09-19 (real black-screen crash report): this used to "harvest" the
        // vTable field from the FIRST trigger found anywhere in the ROM with a nonzero
        // vTable, on the theory that -- like condition/function -- it'd be a universal,
        // freely-reusable constant. A byte-level diff of a saved ROM against the original
        // proved that theory wrong: a scan of every real dialog/script trigger in the
        // shipped game (condition/function == DialogHandlerA/B) found vTable is 0 for 18 of
        // them (confirmed on Z1A1/Z1A2/Z1A4/Z1A5, the very first maps in the game) and a
        // small, clustered-looking nonzero value (0x10000-0x30000 range) for 58 others,
        // concentrated on LATER maps (Z2A1 onward) -- i.e. it's NOT a fixed constant like
        // condition/function, it's per-trigger/per-map data, and the harvest was grabbing
        // an unrelated map's value and writing it into a trigger on a completely different
        // map. That mismatch is the most likely cause of the reported black screen: e.g.
        // MapTrigger_InitBase/call_ctor-style init code may read/dispatch through vTable at
        // map-load time (not lazily on interaction), so a wrong value there can break a map
        // immediately on load, not just when the player walks into the new trigger.
        //
        // 0 is the correct default: it's the exact value 18 real, currently-shipped,
        // definitely-working triggers already use, so it's the only value here that's
        // actually confirmed safe rather than borrowed from an unrelated context.
        private const int NewTriggerVTable = 0;

        // FIXED 2026-09-19 (explicit request: "It should probably let me draw a box where
        // I want it" instead of always dropping a fixed 16x16 box at the map origin).
        // Clicking the toolbar button now just ARMS placement mode -- the actual trigger
        // isn't created until the user drags out a rectangle on the map, same interaction
        // shape as _placingItemId/_placingCharacterSpriteId already use for point entities,
        // just with a drag instead of a single click since a trigger needs a rectangle.
        // See mapPictureBox_MouseDown/_MouseMove/_MouseUp for the drag capture, and
        // mapPictureBox_Paint for the live preview rectangle.
        private bool _placingNewTrigger;
        private bool _placingSavePoint;
        private bool _placingScouterLog;
        private bool _placingWarp;
        private Point? _placingTriggerStart;
        private Point? _placingTriggerCurrent;

        private void toolStrip_AddTrigger_Click(object? sender, EventArgs e)
        {
            if (_rom == null || _currentEntry == null) return;

            _placingNewTrigger = true;
            _placingSavePoint = false;
            _placingScouterLog = false;
            _placingWarp = false;
            mapPictureBox.Cursor = Cursors.Cross;
            statusLabel.Text = "Click and drag on the map to place the new trigger's zone (click without dragging for a default 16x16 box).";
        }

        private void toolStrip_AddWarp_Click(object? sender, EventArgs e)
        {
            if (_rom == null || _currentEntry == null) return;

            _placingNewTrigger = true;
            _placingSavePoint = false;
            _placingScouterLog = false;
            _placingWarp = true;
            mapPictureBox.Cursor = Cursors.Cross;
            statusLabel.Text = "Click and drag on the map to place a new door/warp trigger (click without dragging for a 16x16 zone).";
        }

        private void toolStrip_AddSavePoint_Click(object? sender, EventArgs e)
        {
            if (_rom == null || _currentEntry == null) return;

            _placingNewTrigger = true;
            _placingSavePoint = true;
            _placingScouterLog = false;
            _placingWarp = false;
            mapPictureBox.Cursor = Cursors.Cross;
            statusLabel.Text = "Click and drag on the map to place a new save point trigger (click without dragging for a 48x48 zone).";
        }

        private void toolStrip_AddScouterLog_Click(object? sender, EventArgs e)
        {
            if (_rom == null || _currentEntry == null) return;

            _placingNewTrigger = true;
            _placingSavePoint = false;
            _placingScouterLog = true;
            _placingWarp = false;
            mapPictureBox.Cursor = Cursors.Cross;
            statusLabel.Text = "Click and drag on the map to place a new Scouter log screen trigger (click without dragging for a 16x16 zone).";
        }

        private void CreateNewWarp(short x1, short y1, short x2, short y2)
        {
            if (_rom == null || _currentEntry == null) return;
            int? mapEntryAddress = CurrentMapEntryAddress();
            if (mapEntryAddress == null) return;

            const int EveryFrameInside = unchecked((int)0x0800D8AF);

            byte[] dataBytes = new byte[24];
            BitConverter.GetBytes(unchecked((int)TriggerDoorHandler)).CopyTo(dataBytes, 0);
            BitConverter.GetBytes(EveryFrameInside).CopyTo(dataBytes, 4);
            BitConverter.GetBytes(x1).CopyTo(dataBytes, 8);
            BitConverter.GetBytes(y1).CopyTo(dataBytes, 10);
            BitConverter.GetBytes(x2).CopyTo(dataBytes, 12);
            BitConverter.GetBytes(y2).CopyTo(dataBytes, 14);
            dataBytes[16] = 0; // facing: down
            dataBytes[17] = (byte)_currentEntry.Zone;
            dataBytes[18] = (byte)_currentEntry.Area;
            dataBytes[19] = 0; // variation: 0 = map decides
            BitConverter.GetBytes(x1).CopyTo(dataBytes, 20);
            BitConverter.GetBytes(y1).CopyTo(dataBytes, 22);

            int newDataFileOffset = _rom.AllocateFreeSpace(dataBytes.Length);
            _rom.WriteBytesAt(newDataFileOffset, dataBytes);
            int newDataPtrFull = 0x08000000 | newDataFileOffset;

            int oldCount = _currentEntry.TriggerCount;
            byte[] existingArray = oldCount > 0
                ? _rom.ReadBytesAt(_currentEntry.MapTriggers, oldCount * 8)
                : Array.Empty<byte>();

            byte[] newArray = new byte[existingArray.Length + 8];
            Buffer.BlockCopy(existingArray, 0, newArray, 0, existingArray.Length);
            BitConverter.GetBytes(NewTriggerVTable).CopyTo(newArray, existingArray.Length);
            BitConverter.GetBytes(newDataPtrFull).CopyTo(newArray, existingArray.Length + 4);

            int newArrayFileOffset = _rom.AllocateFreeSpace(newArray.Length);
            _rom.WriteBytesAt(newArrayFileOffset, newArray);

            _rom.PatchInt32(mapEntryAddress.Value + 0x10, 0x08000000 | newArrayFileOffset);
            _rom.PatchByte(mapEntryAddress.Value + 3, (byte)(oldCount + 1));

            _currentEntry.MapTriggers = newArrayFileOffset;
            _currentEntry.TriggerCount = (byte)(oldCount + 1);

            _dirty = true;
            RescanQuestsAndFlags();
            int newTriggerFileOffset = newArrayFileOffset + existingArray.Length;
            RefreshMapKeepingPending();

            int found = -1;
            for (int i = 0; i < _currentEntities.Count; i++)
            {
                if (_currentEntities[i].Kind == EntityKind.Trigger && _currentEntities[i].SourceAddress == newTriggerFileOffset)
                {
                    _selectedIndex = found = i;
                    break;
                }
            }
            UpdateStatusLabel();
            mapPictureBox.Invalidate();
            if (found >= 0) EditDoorWarp(found);
        }

        private void CreateNewSavePoint(short x1, short y1, short x2, short y2)
        {
            if (_rom == null || _currentEntry == null) return;
            int? mapEntryAddress = CurrentMapEntryAddress();
            if (mapEntryAddress == null) return;

            const int SaveHandler = unchecked((int)0x08010AC7); // MapTrigger_CreateSavePoint
            const int PressAEveryTime = unchecked((int)0x0800D839); // Press A inside the area -- every time

            byte[] dataBytes = new byte[16];
            BitConverter.GetBytes(SaveHandler).CopyTo(dataBytes, 0);
            BitConverter.GetBytes(PressAEveryTime).CopyTo(dataBytes, 4);
            BitConverter.GetBytes(x1).CopyTo(dataBytes, 8);
            BitConverter.GetBytes(y1).CopyTo(dataBytes, 10);
            BitConverter.GetBytes(x2).CopyTo(dataBytes, 12);
            BitConverter.GetBytes(y2).CopyTo(dataBytes, 14);

            int newDataFileOffset = _rom.AllocateFreeSpace(dataBytes.Length);
            _rom.WriteBytesAt(newDataFileOffset, dataBytes);
            int newDataPtrFull = 0x08000000 | newDataFileOffset;

            int oldCount = _currentEntry.TriggerCount;
            byte[] existingArray = oldCount > 0
                ? _rom.ReadBytesAt(_currentEntry.MapTriggers, oldCount * 8)
                : Array.Empty<byte>();

            byte[] newArray = new byte[existingArray.Length + 8];
            Buffer.BlockCopy(existingArray, 0, newArray, 0, existingArray.Length);
            BitConverter.GetBytes(NewTriggerVTable).CopyTo(newArray, existingArray.Length);
            BitConverter.GetBytes(newDataPtrFull).CopyTo(newArray, existingArray.Length + 4);

            int newArrayFileOffset = _rom.AllocateFreeSpace(newArray.Length);
            _rom.WriteBytesAt(newArrayFileOffset, newArray);

            _rom.PatchInt32(mapEntryAddress.Value + 0x10, 0x08000000 | newArrayFileOffset);
            _rom.PatchByte(mapEntryAddress.Value + 3, (byte)(oldCount + 1));

            _currentEntry.MapTriggers = newArrayFileOffset;
            _currentEntry.TriggerCount = (byte)(oldCount + 1);

            _dirty = true;
            RescanQuestsAndFlags();
            int newTriggerFileOffset = newArrayFileOffset + existingArray.Length;
            RefreshMapKeepingPending();

            for (int i = 0; i < _currentEntities.Count; i++)
            {
                if (_currentEntities[i].Kind == EntityKind.Trigger && _currentEntities[i].SourceAddress == newTriggerFileOffset)
                {
                    _selectedIndex = i;
                    break;
                }
            }
            UpdateStatusLabel();
            mapPictureBox.Invalidate();
        }

        private void CreateNewScouterLog(short x1, short y1, short x2, short y2)
        {
            if (_rom == null || _currentEntry == null) return;
            int? mapEntryAddress = CurrentMapEntryAddress();
            if (mapEntryAddress == null) return;

            const int ScouterLogHandler = unchecked((int)0x080191CB); // MapTrigger_CreateScouterLog
            const int PressAFacingUp = unchecked((int)0x0800D87F);    // Press A facing Up -- every time

            byte[] dataBytes = new byte[16];
            BitConverter.GetBytes(ScouterLogHandler).CopyTo(dataBytes, 0);
            BitConverter.GetBytes(PressAFacingUp).CopyTo(dataBytes, 4);
            BitConverter.GetBytes(x1).CopyTo(dataBytes, 8);
            BitConverter.GetBytes(y1).CopyTo(dataBytes, 10);
            BitConverter.GetBytes(x2).CopyTo(dataBytes, 12);
            BitConverter.GetBytes(y2).CopyTo(dataBytes, 14);

            int newDataFileOffset = _rom.AllocateFreeSpace(dataBytes.Length);
            _rom.WriteBytesAt(newDataFileOffset, dataBytes);
            int newDataPtrFull = 0x08000000 | newDataFileOffset;

            int oldCount = _currentEntry.TriggerCount;
            byte[] existingArray = oldCount > 0
                ? _rom.ReadBytesAt(_currentEntry.MapTriggers, oldCount * 8)
                : Array.Empty<byte>();

            byte[] newArray = new byte[existingArray.Length + 8];
            Buffer.BlockCopy(existingArray, 0, newArray, 0, existingArray.Length);
            BitConverter.GetBytes(NewTriggerVTable).CopyTo(newArray, existingArray.Length);
            BitConverter.GetBytes(newDataPtrFull).CopyTo(newArray, existingArray.Length + 4);

            int newArrayFileOffset = _rom.AllocateFreeSpace(newArray.Length);
            _rom.WriteBytesAt(newArrayFileOffset, newArray);

            _rom.PatchInt32(mapEntryAddress.Value + 0x10, 0x08000000 | newArrayFileOffset);
            _rom.PatchByte(mapEntryAddress.Value + 3, (byte)(oldCount + 1));

            _currentEntry.MapTriggers = newArrayFileOffset;
            _currentEntry.TriggerCount = (byte)(oldCount + 1);

            _dirty = true;
            RescanQuestsAndFlags();
            int newTriggerFileOffset = newArrayFileOffset + existingArray.Length;
            RefreshMapKeepingPending();

            for (int i = 0; i < _currentEntities.Count; i++)
            {
                if (_currentEntities[i].Kind == EntityKind.Trigger && _currentEntities[i].SourceAddress == newTriggerFileOffset)
                {
                    _selectedIndex = i;
                    break;
                }
            }
            UpdateStatusLabel();
            mapPictureBox.Invalidate();
        }

        /// <summary>
        /// CREATE, genuinely from scratch -- unlike Duplicate, needs no existing trigger
        /// selected (works even when the current map has zero triggers). Builds a brand
        /// new MapTriggerScript-shaped record using condition = 0x0800D7E1 and
        /// function = 0x0800D765.
        ///
        /// CONFIRMED, not guessed: Legacy.cs (the separate Legacy IDE app) independently
        /// hardcodes these exact same two values --
        /// "const uint DialogHandlerA = 0x0800D7E1; // MapTrigger_OnEnter+1" and
        /// "const uint DialogHandlerB = 0x0800D765; // sub_800D764+1" -- and uses them as
        /// a strict filter (skip any trigger whose condition/function don't match) when
        /// scanning ALL 327 maps for dialog/script-capable triggers. Every such trigger in
        /// the entire game shares this exact pair, so it's a universal type-tag, not a
        /// per-trigger customized value -- which is exactly why a from-scratch trigger can
        /// use it directly instead of needing a template to clone.
        ///
        /// vTable is always 0 -- CONFIRMED 2026-09-19 by scanning every real dialog/script
        /// trigger already shipped in the game: 18 of them use exactly 0 (including the
        /// very first maps in the game), the rest use small per-map values that are NOT a
        /// reusable constant (an earlier version of this method "harvested" one of those
        /// from a random other map and it caused a real black-screen crash, most likely
        /// from map-load-time init code dispatching through the wrong value). 0 is the only
        /// value here that's actually confirmed safe.
        ///
        /// The payload defaults to a single-byte 0x11 (END) script -- an empty, valid
        /// script -- via the same +0x10 "scriptEntry" pointer field Edit Script already
        /// writes through (see ResolveTriggerScriptPayload/editScriptButton_Click).
        /// </summary>
        private void CreateNewTrigger(short x1, short y1, short x2, short y2)
        {
            if (_rom == null || _currentEntry == null) return;

            int? mapEntryAddress = CurrentMapEntryAddress();
            if (mapEntryAddress == null) return;

            const int ConditionPtr = unchecked((int)0x0800D7E1); // DialogHandlerA, confirmed universal (see summary above)
            const int FunctionPtr = unchecked((int)0x0800D765);  // DialogHandlerB, confirmed universal

            // Written as a genuine one-entry DIALOG_SCRIPT sequence (via the same
            // DialogWriter every real conversation edit already goes through), NOT a bare
            // script pointer -- Legacy's own PopulateDialogTree (WalkDialogArray) only
            // creates a tree node for a payload that LOOKS like a dialog table (its first
            // pointer must decode to a plausible mode-0..5 entry); a raw script address
            // fails that check and would leave a freshly-created trigger with nothing to
            // select in Legacy. A one-entry script sequence satisfies that check AND still
            // runs exactly the given opcode (here: nothing -- just END) with no text box,
            // same as any other DIALOG_SCRIPT step -- so Edit Script/Edit Dialogue in
            // Dragon Radar and Legacy's own tree both work on it immediately.
            var stubLine = DrGero.Quests.DialogLine.Script(new byte[] { 0x11 }); // END
            int scriptPtrFull = DrGero.Quests.DialogWriter.WriteSequence(_rom, new[] { stubLine });

            byte[] dataBytes = new byte[20];
            BitConverter.GetBytes(ConditionPtr).CopyTo(dataBytes, 0);
            BitConverter.GetBytes(FunctionPtr).CopyTo(dataBytes, 4);
            BitConverter.GetBytes(x1).CopyTo(dataBytes, 8);
            BitConverter.GetBytes(y1).CopyTo(dataBytes, 10);
            BitConverter.GetBytes(x2).CopyTo(dataBytes, 12);
            BitConverter.GetBytes(y2).CopyTo(dataBytes, 14);
            BitConverter.GetBytes(scriptPtrFull).CopyTo(dataBytes, 16);

            int newDataFileOffset = _rom.AllocateFreeSpace(dataBytes.Length);
            _rom.WriteBytesAt(newDataFileOffset, dataBytes);
            int newDataPtrFull = 0x08000000 | newDataFileOffset;

            int oldCount = _currentEntry.TriggerCount;
            byte[] existingArray = oldCount > 0
                ? _rom.ReadBytesAt(_currentEntry.MapTriggers, oldCount * 8)
                : Array.Empty<byte>();

            byte[] newArray = new byte[existingArray.Length + 8];
            Buffer.BlockCopy(existingArray, 0, newArray, 0, existingArray.Length);
            BitConverter.GetBytes(NewTriggerVTable).CopyTo(newArray, existingArray.Length);
            BitConverter.GetBytes(newDataPtrFull).CopyTo(newArray, existingArray.Length + 4);

            int newArrayFileOffset = _rom.AllocateFreeSpace(newArray.Length);
            _rom.WriteBytesAt(newArrayFileOffset, newArray);

            _rom.PatchInt32(mapEntryAddress.Value + 0x10, 0x08000000 | newArrayFileOffset);
            _rom.PatchByte(mapEntryAddress.Value + 3, (byte)(oldCount + 1));

            _currentEntry.MapTriggers = newArrayFileOffset;
            _currentEntry.TriggerCount = (byte)(oldCount + 1);

            _dirty = true;
            RescanQuestsAndFlags();
            int newTriggerFileOffset = newArrayFileOffset + existingArray.Length;
            RefreshMapKeepingPending();

            for (int i = 0; i < _currentEntities.Count; i++)
            {
                if (_currentEntities[i].Kind == EntityKind.Trigger && _currentEntities[i].SourceAddress == newTriggerFileOffset)
                {
                    _selectedIndex = i;
                    break;
                }
            }
            UpdateStatusLabel();
            mapPictureBox.Invalidate();
        }


        /// <summary>
        /// DELETE. Removes the selected trigger's slot from the current map's trigger
        /// array (rebuilt one slot shorter in free space; the removed slot's own record
        /// bytes and the old array are simply left as unreachable bytes -- no reclaim,
        /// same as everywhere else in this codebase).
        /// </summary>
        private void deleteTriggerButton_Click(object? sender, EventArgs e)
        {
            if (_rom == null) return;
            if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;
            var entity = _currentEntities[_selectedIndex];
            if (entity.Kind != EntityKind.Trigger || entity.SourceAddress == 0) return;

            int? mapEntryAddress = CurrentMapEntryAddress();
            if (mapEntryAddress == null || _currentEntry == null) return;

            // arrayBase/entity.SourceAddress are both plain file offsets (see the fix
            // note on duplicateTriggerButton_Click) -- the & mask here is a harmless
            // no-op on values that are already stripped, kept only for clarity.
            int oldCount = _currentEntry.TriggerCount;
            int arrayBase = _currentEntry.MapTriggers & 0x00FFFFFF;
            int slotIndex = (entity.SourceAddress - arrayBase) / 8;
            if (slotIndex < 0 || slotIndex >= oldCount) return; // not actually in this map's array -- refuse rather than guess

            byte[] existingArray = _rom.ReadBytesAt(arrayBase, oldCount * 8);
            byte[] newArray = new byte[existingArray.Length - 8];
            Buffer.BlockCopy(existingArray, 0, newArray, 0, slotIndex * 8);
            Buffer.BlockCopy(existingArray, (slotIndex + 1) * 8, newArray, slotIndex * 8, newArray.Length - slotIndex * 8);

            int newCount = oldCount - 1;
            if (newCount > 0)
            {
                int newArrayFileOffset = _rom.AllocateFreeSpace(newArray.Length);
                _rom.WriteBytesAt(newArrayFileOffset, newArray);
                _rom.PatchInt32(mapEntryAddress.Value + 0x10, 0x08000000 | newArrayFileOffset);
                // Plain offset stored here, NOT the 0x08-prefixed value just patched into
                // the ROM -- see duplicateTriggerButton_Click's fix note; MapEntry.MapTriggers
                // is conventionally a plain offset throughout this codebase.
                _currentEntry.MapTriggers = newArrayFileOffset;
            }
            // newCount == 0: leave MapTriggers pointing wherever it already does -- every
            // reader (EntityReader.ReadMapTriggers, Map_LoadInternal's real engine
            // equivalent) checks TriggerCount == 0 first and never dereferences the
            // pointer in that case, so there's nothing to patch.

            _rom.PatchByte(mapEntryAddress.Value + 3, (byte)newCount);
            _currentEntry.TriggerCount = (byte)newCount;

            _dirty = true;
            RescanQuestsAndFlags(); // the deleted trigger may have been the one setting/clearing a flag
            RefreshMapKeepingPending();
        }

        // Live previews decoded straight from the ROM (see CharacterIconReader) rather than
        // a pre-extracted asset folder -- an earlier version used a "Character IDs" folder
        // of separately-extracted portrait art, but that turned out to be dialog-box
        // portraits, a completely different asset from the overworld sprite
        // MapScript_CreateCharacter actually spawns, so it wasn't a valid preview for
        // placement anyway. Requires a ROM to be loaded; called from toolStrip_OpenROM_Click.
        //
        // CharacterIconReader's native output is 16x32 (2x4 tiles) -- upscaled 2x to 32x64
        // here (nearest-neighbor, so it stays pixel-exact) purely for the thumbnail list.
        // Character frames are NOT all the same size (CONFIRMED via IDA -- see
        // CharacterIconReader's class doc: frames range from 8x8 up to 64x64, plus at least
        // one non-square 32x16 case), so this scales each icon to FIT inside a fixed square
        // box while preserving its real aspect ratio (centered), rather than force-stretching
        // every icon to one fixed size -- which is what made bigger characters (Cell, robots,
        // T-Rex) look squashed/distorted in the list.
        private const int NpcThumbnailBox = 64;

        private void PopulateNpcList()
        {
            npcListView.Items.Clear();
            _npcThumbnails.Images.Clear();
            _npcThumbnails.ImageSize = new Size(NpcThumbnailBox, NpcThumbnailBox);
            npcListView.LargeImageList = _npcThumbnails;
            npcListView.View = View.LargeIcon;

            if (_rom == null || _game == null) return;

            var images = new List<Image>();
            var items = new List<ListViewItem>();

            // Enemies mode lists the (stat, sprite) pairs the game ships, most common first;
            // NPC mode lists every drawable sprite id. Tag is the Template (enemy) or the id (NPC).
            var palette = new List<(int SpriteId, string Label, object Tag)>();
            if (npcPlaceModeCombo.SelectedIndex == 3)
            {
                _enemyTemplates ??= EnemyRecords.FindTemplates(_rom, _game.MapEntries);
                palette.AddRange(_enemyTemplates.Select(t => (t.SpriteId,
                    ScouterNames.ForEnemy(_rom, _game.Config, t.StatIndex, t.SpriteId) is { } name ? $"{name} (Enemy {t.StatIndex})" : $"Enemy {t.StatIndex}",
                    (object)t)));
            }
            else
            {
                palette.AddRange(CharacterIconReader.EnumerateValidSpriteIds(_rom, _game.Config).Select(id => (id,
                    ScouterNames.ForSprite(_rom, _game.Config, id) is { } name ? $"{name} (NPC {id})" : $"NPC {id}",
                    (object)id)));
            }

            foreach (var (spriteId, label, tag) in palette)
            {
                var icon = CharacterIconReader.GetIcon(_rom, _game.Config, spriteId);
                if (icon == null) continue;

                float scale = Math.Min((float)NpcThumbnailBox / icon.Width, (float)NpcThumbnailBox / icon.Height);
                int drawWidth = Math.Max(1, (int)Math.Round(icon.Width * scale));
                int drawHeight = Math.Max(1, (int)Math.Round(icon.Height * scale));
                int drawX = (NpcThumbnailBox - drawWidth) / 2;
                int drawY = (NpcThumbnailBox - drawHeight) / 2;

                var thumbnail = new Bitmap(NpcThumbnailBox, NpcThumbnailBox);
                using (var g = Graphics.FromImage(thumbnail))
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(icon, drawX, drawY, drawWidth, drawHeight);
                }

                images.Add(thumbnail);
                items.Add(new ListViewItem(label, images.Count - 1) { Tag = tag });
            }

            _npcThumbnails.Images.AddRange(images.ToArray());

            npcListView.BeginUpdate();
            npcListView.Items.AddRange(items.ToArray());
            npcListView.EndUpdate();
        }

        private void npcPlaceModeCombo_SelectedIndexChanged(object? sender, EventArgs e)
        {
            _placingEnemy = null;
            _placingCharacterSpriteId = null;
            PopulateNpcList();
        }

        /// <summary>
        /// Links an NPC or enemy to dialogue the only way the ROM supports (IDA 2026-09-19: no
        /// character entity's interact path reaches a conversation): a Dialog trigger zone
        /// covering it. Builds the zone around the selected NPC/enemy's sprite, then opens the
        /// new trigger's dialogue editor -- the same flow as Add Trigger, then Edit Dialogue.
        /// </summary>
        private void addDialogueTriggerButton_Click(object? sender, EventArgs e) => AddDialogueTriggerForSelected();

        private void AddDialogueTriggerForSelected()
        {
            if (_rom == null || _game == null || _currentEntry == null) return;
            if (_selectedIndex < 0 || _selectedIndex >= _currentEntities.Count) return;

            var entity = _currentEntities[_selectedIndex];
            if (entity.Kind is not (EntityKind.Character or EntityKind.Enemy)) return;
            if (entity.SourceAddress == 0)
            {
                if (!MaterializeSelected()) return;
                entity = _currentEntities[_selectedIndex];
            }

            var icon = CharacterIconReader.GetIcon(_rom, _game.Config, entity.TypeId);
            int w = icon?.Width ?? 16, h = icon?.Height ?? 32;
            const int pad = 16; // reach a little past the sprite so the player triggers it standing next to it

            CreateNewTrigger(
                (short)Math.Max(0, entity.X - (w / 2) - pad), (short)Math.Max(0, entity.Y - (h / 2) - pad),
                (short)(entity.X + (w / 2) + pad), (short)(entity.Y + (h / 2) + pad));

            EditSelectedPayload(); // CreateNewTrigger leaves the new trigger selected
        }

        private void npcListView_MouseDown(object? sender, MouseEventArgs e)
        {
            var item = npcListView.GetItemAt(e.X, e.Y);
            if (item?.Tag is EnemyRecords.Template enemy)
            {
                _placingEnemy = (enemy.StatIndex, enemy.SpriteId);
                _placingCharacterSpriteId = null;
                statusLabel.Text = $"Placing enemy (stat {enemy.StatIndex}, sprite {enemy.SpriteId}) — click the map to place it, Esc to cancel";
                return;
            }
            if (item?.Tag is not int spriteId) return;
            _placingEnemy = null;
            _placingNpcVariant = Math.Clamp(npcPlaceModeCombo.SelectedIndex, 0, 2);

            _placingCharacterSpriteId = spriteId;
            statusLabel.Text = $"Placing NPC (sprite {spriteId}) — click the map to place it, Esc to cancel";
        }

        // Writes every entity's current (possibly edited) position back into a copy
        // of the ROM and saves it under a new filename. Moving existing entities
        // patches their bytes in place. Newly-placed items (EntityKind.Item,
        // SourceAddress == 0) are persisted by growing mapItems/graphicObjects:
        // the combined (old + new) array contents are appended at the end of the
        // file, the old array storage is zeroed out, and the owning MapEntry /
        // Map_VariationEntry fields are repointed at the new location (see
        // EntityWriter.PersistNewItems for the full rationale/caveats).
        // The file the last save went to. Once a ROM has been saved, Ctrl+S overwrites that same file with no
        // dialog; "Save ROM As..." (Ctrl+Shift+S) always asks and changes the target.
        private string? _savedRomPath;

        private void ExportCurrentMapToTiled()
        {
            if (_rom == null || _game == null || _currentEntry == null || _currentMapBitmap == null)
            {
                MessageBox.Show("Open a ROM and select a map first.", "Export to Tiled");
                return;
            }

            string rawName = string.IsNullOrWhiteSpace(_currentEntry.Name) ? "Map" : _currentEntry.Name;
            foreach (char c in Path.GetInvalidFileNameChars())
                rawName = rawName.Replace(c, '_');
            rawName = rawName.Replace(' ', '_');

            using var dlg = new SaveFileDialog
            {
                Title = "Export Map to Tiled (.tmx + .png + tileset)",
                Filter = "Tiled Map (*.tmx)|*.tmx",
                FileName = $"Z{_currentEntry.Zone}_A{_currentEntry.Area}_v{_currentEntry.Variation}_{rawName}.tmx",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var res = TiledMapIO.ExportToTiled(
                    dlg.FileName,
                    _rom,
                    _game.Config,
                    _currentMapOffset,
                    _currentEntry,
                    _currentMapBitmap,
                    _collisionGrid,
                    layer => GetTileEditor(layer));

                statusLabel.Text = $"Exported Tiled map ({res.TileWidth}x{res.TileHeight} tiles, {res.LayerCount} BG layers) to {Path.GetFileName(res.TmxPath)}.";
                MessageBox.Show(
                    $"Exported to:\n" +
                    $"- TMX: {Path.GetFileName(res.TmxPath)}\n" +
                    $"- Map PNG: {Path.GetFileName(res.MapPngPath)}\n" +
                    $"- Tileset PNG: {Path.GetFileName(res.TilesetPngPath)}\n\n" +
                    $"Dimensions: {res.TileWidth}x{res.TileHeight} tiles ({res.LayerCount} BG layers + Collision).",
                    "Export to Tiled Complete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to export map to Tiled:\n" + ex.Message, "Export Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ImportCurrentMapFromTiled()
        {
            if (_rom == null || _game == null || _currentEntry == null)
            {
                MessageBox.Show("Open a ROM and select a map first.", "Import from Tiled");
                return;
            }

            using var dlg = new OpenFileDialog
            {
                Title = "Import Map from Tiled (.tmx)",
                Filter = "Tiled Map (*.tmx)|*.tmx",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var meta = TiledMapIO.ReadTmxMapMetadata(dlg.FileName);
                if (meta.MapOffset is int tmxOff && tmxOff > 0 && tmxOff != _currentMapOffset)
                {
                    var ans = MessageBox.Show(
                        $"This .tmx was exported from Z{meta.Zone}_A{meta.Area}_v{meta.Variation}, which does not match the currently open map.\n\nImport it into the currently open map anyway?",
                        "Different Map Warning",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);
                    if (ans != DialogResult.Yes) return;
                }

                var res = TiledMapIO.ImportFromTiled(
                    dlg.FileName,
                    _rom,
                    _game.Config,
                    _currentMapOffset,
                    _game.MapEntries,
                    MapLayouts,
                    layer => GetTileEditor(layer),
                    (wx, wy, allowed) => SetCollisionAtWorld(wx, wy, allowed, record: false));

                _dirty = true;
                RerenderMapView();
                statusLabel.Text = $"Imported Tiled map: {res.UpdatedLayers} BG layer(s), {res.UpdatedTiles} tile cell(s) updated (unsaved ROM).";
                string notes = res.Notes.Count > 0 ? "\n\nNotes:\n- " + string.Join("\n- ", res.Notes) : "";
                MessageBox.Show(
                    $"Imported {res.UpdatedLayers} BG layer(s) ({res.UpdatedTiles} tile cells, {res.CollisionCellsUpdated} collision cells).{notes}\n\nRemember to save the ROM when ready.",
                    "Import from Tiled Complete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to import Tiled map:\n" + ex.Message, "Import Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OpenSmartPngImporter()
        {
            if (_rom == null || _game == null || _currentEntry == null || _currentMapOffset <= 0)
            {
                MessageBox.Show("Open a ROM and select a map first.", "Smart PNG to BG Layers");
                return;
            }

            using var dlg = new OpenFileDialog
            {
                Title = "Select PNG Image to Import into BG0–BG3",
                Filter = "PNG Image (*.png)|*.png",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                using var initialBmp = new Bitmap(dlg.FileName);
                using var form = new SmartPngImporterForm(initialBmp, _rom, _game.Config, _currentMapOffset);
                if (form.ShowDialog(this) != DialogResult.OK) return;

                var res = TilesetTable.ImportSmartPngLayers(
                    _rom,
                    _game.Config,
                    _currentMapOffset,
                    form.ImportedBitmap,
                    form.LayerAssignments,
                    form.ClearUnassignedOnTouchedLayers,
                    form.ReplaceOldTileset,
                    form.ClearOtherEditableLayers);

                if (form.ResizeMapToPng)
                {
                    int targetW = Math.Clamp(form.ImportedBitmap.Width, MapResizer.ScreenWidth, MapResizer.MaxSize);
                    int targetH = Math.Clamp(form.ImportedBitmap.Height, MapResizer.ScreenHeight, MapResizer.MaxSize);
                    string? resizeErr = MapResizer.Resize(_rom, _currentMapOffset, targetW, targetH, growLayers: true, out _);
                    if (resizeErr != null)
                        res.Notes.Add("Map resize note: " + resizeErr);
                }

                _tileEditors.Clear();
                _dirty = true;
                _tileSourceMap = -1;
                SyncTileSourceBox();
                RerenderMapView();
                _currentUsedTilesets = new HashSet<Range>(_currentTilesets.Keys);
                RefreshTilePaletteForLayer();

                string notes = res.Notes.Count > 0 ? "\n\nNotes:\n- " + string.Join("\n- ", res.Notes) : "";
                statusLabel.Text = $"Smart PNG import: {res.UpdatedLayers} BG layer(s), {res.UpdatedCells} cell(s), {res.TilesAdded} custom tile(s) (unsaved ROM).";
                MessageBox.Show(
                    $"Applied Smart PNG import to {res.UpdatedLayers} BG layer(s) ({res.UpdatedCells} cells, {res.TilesAdded} unique custom tile(s)).{notes}\n\nRemember to save the ROM when ready.",
                    "Smart PNG Import Complete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to import Smart PNG:\n" + ex.Message, "Smart PNG Import Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string BuildJascPal(ROM rom, int paletteOffset)
        {
            var sb = new System.Text.StringBuilder("JASC-PAL\r\n0100\r\n256\r\n");
            rom.PushPosition(paletteOffset);
            try
            {
                for (int i = 0; i < 256; i++)
                {
                    int c = rom.ReadShort();
                    int r = ((c & 0x1F) * 0x21) >> 2;
                    int g = (((c >> 5) & 0x1F) * 0x21) >> 2;
                    int b = (((c >> 10) & 0x1F) * 0x21) >> 2;
                    sb.Append($"{r} {g} {b}\r\n");
                }
            }
            finally
            {
                rom.PopPosition();
            }
            return sb.ToString();
        }

        private void ExportPalettePal(bool isObj)
        {
            if (_rom == null || _game == null)
            {
                MessageBox.Show("Open a ROM first.", "Export Palette (.pal)");
                return;
            }
            int offset = isObj ? _game.Config.OBJPaletteOffset : _game.Config.BGPaletteOffset;
            string kind = isObj ? "OBJ" : "BG";
            if (offset <= 0)
            {
                MessageBox.Show($"{kind} palette offset is not configured for this ROM.", "Export Palette (.pal)");
                return;
            }
            using var dlg = new SaveFileDialog
            {
                Title = $"Export {kind} Palette (.pal)",
                Filter = "JASC Palette (*.pal)|*.pal",
                FileName = isObj ? "obj_palette.pal" : "bg_palette.pal",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                File.WriteAllText(dlg.FileName, BuildJascPal(_rom, offset));
                statusLabel.Text = $"Exported {kind} palette to {Path.GetFileName(dlg.FileName)}.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to export {kind} palette:\n" + ex.Message, "Export Palette Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExportBothPalettesPal()
        {
            if (_rom == null || _game == null)
            {
                MessageBox.Show("Open a ROM first.", "Export Palettes (.pal)");
                return;
            }
            if (_game.Config.BGPaletteOffset <= 0 || _game.Config.OBJPaletteOffset <= 0)
            {
                MessageBox.Show("BG or OBJ palette offset is not configured for this ROM.", "Export Palettes (.pal)");
                return;
            }
            using var dlg = new FolderBrowserDialog
            {
                Description = "Select folder to export bg_palette.pal and obj_palette.pal",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                string bgPath = Path.Combine(dlg.SelectedPath, "bg_palette.pal");
                string objPath = Path.Combine(dlg.SelectedPath, "obj_palette.pal");
                File.WriteAllText(bgPath, BuildJascPal(_rom, _game.Config.BGPaletteOffset));
                File.WriteAllText(objPath, BuildJascPal(_rom, _game.Config.OBJPaletteOffset));
                statusLabel.Text = $"Exported bg_palette.pal and obj_palette.pal to {dlg.SelectedPath}.";
                MessageBox.Show($"Exported:\n- {bgPath}\n- {objPath}", "Export Palettes Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to export palettes:\n" + ex.Message, "Export Palettes Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ImportCustomTilesetPng()
        {
            if (_rom == null || _game == null || _currentEntry == null || _currentMapOffset <= 0)
            {
                MessageBox.Show("Open a ROM and select a map first.", "Import Custom Tileset");
                return;
            }

            using var dlg = new OpenFileDialog
            {
                Title = "Import Custom Tileset PNG (8x8 grid)",
                Filter = "PNG Image (*.png)|*.png",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                using var bmp = new Bitmap(dlg.FileName);
                var (added, map) = TilesetTable.AppendCustomTiles(_rom, _game.Config, _currentMapOffset, bmp);
                _dirty = true;
                _tileSourceMap = -1;
                SyncTileSourceBox();
                RerenderMapView();
                _currentUsedTilesets = new HashSet<Range>(_currentTilesets.Keys);
                RefreshTilePaletteForLayer();

                int minSlot = map.Values.Min();
                int maxSlot = map.Values.Max();
                statusLabel.Text = $"Imported {added} custom tile(s) into VRAM slots {minSlot}–{maxSlot} (unsaved ROM).";
                MessageBox.Show(
                    $"Imported {added} custom 8x8 tile(s) into VRAM slots {minSlot}–{maxSlot}.\n\nThey are now at the bottom of the Tiles palette (and will also be included if you export to Tiled).\nRemember to save the ROM when ready.",
                    "Import Custom Tileset Complete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to import custom tileset:\n" + ex.Message, "Import Custom Tileset Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExportCurrentMapBgLayers()
        {
            if (_rom == null || _game == null || _currentEntry == null || _currentMapBitmap == null)
            {
                MessageBox.Show("Open a ROM and select a map first.", "Export BG Layers");
                return;
            }

            using var dlg = new FolderBrowserDialog
            {
                Description = "Select a folder to save Map.png and BG0.png - BG3.png",
                UseDescriptionForTitle = true,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                string rawName = string.IsNullOrWhiteSpace(_currentEntry.Name) ? "Map" : _currentEntry.Name;
                foreach (char c in Path.GetInvalidFileNameChars())
                    rawName = rawName.Replace(c, '_');
                rawName = rawName.Replace(' ', '_');
                string prefix = $"Z{_currentEntry.Zone}_A{_currentEntry.Area}_v{_currentEntry.Variation}_{rawName}_";

                int count = TiledMapIO.ExportBgLayersAsPngs(dlg.SelectedPath, prefix, _rom, _game.Config, _currentMapOffset, _currentMapBitmap);
                statusLabel.Text = $"Exported {count} PNG(s) (Map + BG0-BG3) to {dlg.SelectedPath}.";
                MessageBox.Show($"Exported {count} PNG files (Map + BG0-BG3) to:\n{dlg.SelectedPath}", "Export BG Layers Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to export BG layers:\n" + ex.Message, "Export Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExportAllAreasBgLayers()
        {
            if (_rom == null || _game == null)
            {
                MessageBox.Show("Open a ROM first.", "Export All Areas");
                return;
            }

            using var dlg = new FolderBrowserDialog
            {
                Description = "Select root output folder for all areas (each area gets a subfolder with Map.png & BG0-BG3.png)",
                UseDescriptionForTitle = true,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            var prevCursor = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                var res = TiledMapIO.ExportAllAreasBgLayers(
                    dlg.SelectedPath,
                    _rom,
                    _game.Config,
                    _game.MapEntries,
                    MapLayouts,
                    (cur, total, label) =>
                    {
                        statusLabel.Text = $"Exporting {cur}/{total}: {label}...";
                        Application.DoEvents();
                    });

                RerenderMapView();
                statusLabel.Text = $"Batch export complete: {res.ExportedMaps} map(s), {res.TotalPngs} PNG(s).";
                string errText = res.Errors.Count > 0
                    ? $"\n\nSkipped/Errors ({res.Errors.Count}):\n- " + string.Join("\n- ", res.Errors.Take(10)) + (res.Errors.Count > 10 ? "\n- ..." : "")
                    : "";
                MessageBox.Show(
                    $"Exported {res.ExportedMaps} map(s) ({res.TotalPngs} PNG files) to:\n{dlg.SelectedPath}{errText}",
                    "Batch Export Complete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Batch export failed:\n" + ex.Message, "Batch Export Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = prevCursor;
            }
        }

        private void toolStrip_SaveROM_Click(object sender, EventArgs e) => SaveRom(promptForPath: _savedRomPath == null);

        private void toolStrip_SaveROMAs_Click(object sender, EventArgs e) => SaveRom(promptForPath: true);

        private void SaveRom(bool promptForPath)
        {
            if (_rom == null)
            {
                MessageBox.Show("No ROM loaded.");
                return;
            }

            string savePath;
            if (promptForPath)
            {
                using var dialog = new SaveFileDialog
                {
                    Title = "Save edited ROM As",
                    Filter = "GBA ROM|*.gba"
                };

                if (dialog.ShowDialog() != DialogResult.OK)
                    return;

                savePath = dialog.FileName;
            }
            else
            {
                savePath = _savedRomPath!;
            }

            var editedRom = ROM.FromBytes(_rom.ToArray());

            int written = 0;
            foreach (var entity in _currentEntities)
            {
                // New, not-yet-saved entities (SourceAddress == 0) have no real
                // PositionAddress yet -- it defaults to 0 (see Entity), which
                // would patch bytes at absolute file offset 0, i.e. the ROM
                // header. CONFIRMED via a real corrupted save: this clobbered
                // the boot instruction at offset 0 with the new item's x/y,
                // producing exactly the "unrecognized format" load failure
                // reported. New entities are persisted separately below
                // (PersistNewObjects), not through WritePosition.
                if (entity.SourceAddress == 0)
                    continue;

                try
                {
                    EntityWriter.WritePosition(editedRom, entity, entity.X, entity.Y);
                    written++;
                }
                catch (NotSupportedException)
                {
                    // Kind without a known write-back format yet (e.g. SpawnScript) — skipped.
                }
                catch (InvalidOperationException ex)
                {
                    // WritePosition's address-0 guard tripped -- shouldn't happen given the
                    // SourceAddress check above, but surface it loudly instead of corrupting
                    // the ROM silently if it ever does.
                    MessageBox.Show(ex.Message, "Refused an unsafe write", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }

            int placed = 0;
            string? placeError = null;

            if (_currentEntry != null && _game != null)
            {
                int entryIndex = -1;
                for (int i = 0; i < _game.MapEntries.Count; i++)
                {
                    if (ReferenceEquals(_game.MapEntries[i], _currentEntry)) { entryIndex = i; break; }
                }

                if (entryIndex >= 0)
                {
                    int mapEntryAddress = _game.Config.MapEntriesOffset + (entryIndex * MapEntry.RecordSize);
                    try
                    {
                        placed = EntityWriter.PersistNewObjects(editedRom, _currentEntry, mapEntryAddress, _currentEntities);
                        placed += EntityWriter.PersistNewCharacters(editedRom, _currentEntry, mapEntryAddress, _currentEntities);
                        placed += EnemyRecords.PersistNewEnemies(editedRom, _game.MapEntries, _currentEntry, mapEntryAddress, _currentEntities);
                        placed += LevelGates.PersistNewDecorations(editedRom, _currentEntry, mapEntryAddress, _currentMapOffset, _currentEntities);
                        placed += LevelGates.PersistNewGates(editedRom, _currentEntry, mapEntryAddress, MapLayouts(_currentEntry), _currentEntities);

                        // The persist calls patch the ROM bytes of this map entry (new array
                        // pointer + count); re-read them into the in-memory entry or the reload
                        // below walks the OLD array and the newly-saved object "disappears".
                        _currentEntry.RefreshFrom(editedRom, mapEntryAddress);
                    }
                    catch (InvalidOperationException ex)
                    {
                        placeError = ex.Message;
                    }
                }
            }

            // editedRom may have grown (PersistNewObjects can allocate free space
            // within it), so pull the final bytes from it rather than an earlier snapshot.
            File.WriteAllBytes(savePath, editedRom.ToArray());
            _savedRomPath = savePath;

            if (placeError != null)
                MessageBox.Show(placeError, "Couldn't place new item(s)", MessageBoxButtons.OK, MessageBoxIcon.Warning);

            // Make the just-saved ROM the live one, then reload the current map through
            // the exact same path selecting it in the tree already uses -- re-reads every
            // entity fresh, so newly-placed items/characters pick up their real ROM
            // SourceAddress/PositionAddress and can keep being edited immediately, no
            // reopen required (previously required re-opening the saved file for this).
            _rom = editedRom;
            if (mapTreeView.SelectedNode != null)
                mapTreeView_AfterSelect(this, new TreeViewEventArgs(mapTreeView.SelectedNode));

            // Set after the reload above -- mapTreeView_AfterSelect ends by calling
            // UpdateStatusLabel() itself, which would otherwise overwrite this immediately.
            statusLabel.Text = $"Saved {written} entity position(s) and {placed} newly-placed item(s) to {Path.GetFileName(savePath)}.";
        }
    }
}
