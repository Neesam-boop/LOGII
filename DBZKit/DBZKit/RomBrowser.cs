using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using DrGero.Catalog;
using DrGero.Config;
using DrGero.Engine;
using DrGero.IO;
using DrGero.Loader;
using DrGero.Rendering;

namespace DBZKit
{
    /// <summary>
    /// Puts every asset kind in the ROM on the main tab bar (characters, portraits, items, ability icons, maps, objects, tile atlas,
    /// text, and the resource blocks nobody has identified yet). The lists come from DrGero.Catalog.AssetCatalog, which reads the
    /// game's own tables through the game profile (games/&lt;CODE&gt;.json), so other game codes (LoG1, Buu's Fury, other regions and
    /// languages) work as soon as they have a profile; without one, only the resource scan is shown.
    ///
    /// Sound and boot screens are in the catalog too (for the ROM map) but have their own tabs (Sound, Intro, Attract Mode, Title Screen).
    ///
    /// Threads: the catalog is built and indexed off the UI thread on private ROM copies (indexing runs in parallel and is saved per
    /// ROM + profile hash, so re-opening a ROM is instant); previews run one at a time on a third copy. The EditSession's ROM is only
    /// read when loading and written by the Replace actions.
    /// </summary>
    internal sealed class RomBrowser : IDisposable
    {
        private static readonly HashSet<string> OwnTabs = ["Sound", "Boot screens"];

        private readonly EditSession _session;
        private readonly TabControl _host;
        private readonly ToolStripStatusLabel _status;
        private readonly ToolStripProgressBar _progress;
        private readonly Action<string, AssetNode?> _openEditor;
        private readonly List<CategoryPage> _pages = [];
        private readonly System.Windows.Forms.Timer _rebuildDelay = new() { Interval = 1500 };

        private AssetCatalog? _catalog;
        private readonly Dictionary<string, List<Game.AbilityIcon>> _addedAbilityIcons = [];
        private CancellationTokenSource? _cancel;
        private ROM? _viewRom;
        private Game? _viewGame;
        private readonly SemaphoreSlim _viewLock = new(1, 1);
        internal readonly WaveOutPlayer Player = new();

        /// <summary>The profile of the loaded ROM (an empty one with just the game code if there is no games/&lt;CODE&gt;.json).</summary>
        public Game? Game { get; private set; }
        public AssetCatalog? Catalog => _catalog;

        public RomBrowser(EditSession session, TabControl host, ToolStripStatusLabel status, ToolStripProgressBar progress, Action<string, AssetNode?> openEditor)
        {
            _session = session;
            _host = host;
            _status = status;
            _progress = progress;
            _openEditor = openEditor;
            _rebuildDelay.Tick += (_, _) => { _rebuildDelay.Stop(); Reload(); };
            CreatePages();
            _host.SelectedIndex = 0;
            session.Loaded += () => { _openOnFirst = true; Reload(); };
            session.Changed += source => { if (!ReferenceEquals(source, this)) { _rebuildDelay.Stop(); _rebuildDelay.Start(); } };
        }

        public void Dispose()
        {
            _cancel?.Cancel();
            Player.Dispose();
            _rebuildDelay.Dispose();
        }

        // ---- profile ------------------------------------------------------------------------------------------------------------

        public static string GameCode(byte[] rom) => rom.Length >= 0xB0 ? Encoding.ASCII.GetString(rom, 0xAC, 4) : "";

        /// <summary>The game profile for the ROM's code (header 0xAC), or an empty one so the resource scan still works.</summary>
        public static (Game Game, string? Problem) LoadProfile(byte[] rom)
        {
            string code = GameCode(rom);
            string dir = Path.Combine(AppContext.BaseDirectory, "games");
            Game? game = null;
            try { if (Directory.Exists(dir)) game = GameLibrary.FindByCode(dir, code); }
            catch (Exception ex) { return (new Game { GAME_CODE = code }, $"games/{code}.json couldn't be read: {ex.Message}"); }
            return game != null ? (game, null) : (new Game { GAME_CODE = code }, $"No games/{code}.json profile for game code \"{code}\": only the resource scan is available.");
        }

        // ---- loading ------------------------------------------------------------------------------------------------------------

        // Every asset tab, in order. They are on the tab bar from the start (empty until a ROM is read) so the bar doesn't change
        // shape while a ROM loads; a kind the game profile doesn't cover keeps its tab and says so inside.
        private static readonly string[] TabNames =
            ["Characters", "Portraits", "Items", "Ability icons", "Effects & projectiles", "Maps", "Objects", "Decorations", "Scouter", "Area maps", "Menus", "Tile atlas", "Text", AssetCatalog.Unclassified];
        private bool _openOnFirst;

        private const string NoRom = "Open a ROM (File > Open Rom) to see its assets.";

        /// <summary>
        /// The asset tabs are made once and never removed: loading a ROM only refills them. Adding or removing tab pages makes the
        /// tab control jump between tabs and redraw the whole bar, which is what made loading look like it was flicking through tabs.
        /// </summary>
        private void CreatePages()
        {
            for (int i = 0; i < TabNames.Length; i++)
            {
                var page = new CategoryPage(this, new AssetCategory(TabNames[i]) { Note = NoRom });
                _pages.Add(page);
                _host.TabPages.Insert(i, page);
            }
        }

        private void EmptyPages(string note)
        {
            foreach (var page in _pages) page.Show(new AssetCategory(page.CategoryName) { Note = note }, keepSelection: false);
        }

        private async void Reload()
        {
            _cancel?.Cancel();
            Player.Stop();
            _catalog = null;

            // A newly opened ROM starts on Characters with the old ROM's assets cleared; a rebuild after an edit leaves the tabs
            // as they are until the new tables are ready, and keeps the open tab and the selected asset.
            bool opened = _openOnFirst;
            _openOnFirst = false;
            var rom = _session.Rom;
            if (rom == null) { EmptyPages(NoRom); _status.Text = ""; _progress.Visible = false; return; }
            if (opened)
            {
                EmptyPages("Reading asset tables...");
                _host.SelectedTab = _pages[0];
            }

            var cancel = _cancel = new CancellationTokenSource();
            byte[] bytes = rom.ToArray();
            var (game, problem) = LoadProfile(bytes);
            if (_addedAbilityIcons.TryGetValue(game.GAME_CODE, out var extraIcons))
                foreach (var ic in extraIcons)
                    if (!game.AbilityIcons.Any(x => x.Ready == ic.Ready && x.Cooling == ic.Cooling))
                        game.AbilityIcons.Add(ic);
            Game = game;
            _viewRom = ROM.FromBytes((byte[])bytes.Clone());
            _viewGame = game.Clone();

            _status.Text = "Reading asset tables...";
            AssetCatalog catalog;
            try { catalog = await Task.Run(() => AssetCatalog.Build(ROM.FromBytes((byte[])bytes.Clone()), game, cancel.Token)); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _status.Text = "Couldn't read this ROM: " + ex.Message; return; }
            if (cancel.IsCancellationRequested) return;

            _catalog = catalog;
            // Every kind keeps its tab; one the profile doesn't cover yet is empty and says why.
            foreach (var page in _pages)
                page.Show(catalog.Categories.FirstOrDefault(c => c.Name == page.CategoryName) ?? new AssetCategory(page.CategoryName), keepSelection: !opened);
            _status.Text = (problem ?? $"{game.GAME_CODE}: {catalog.Blocks.Count} resource blocks.") + " Indexing which asset uses each block...";

            // Index: decode every asset once (in parallel, on private copies) so each resource block learns its owner. The result is
            // saved per ROM + profile hash: re-opening the same ROM skips it, another version or an edited ROM gets its own.
            string indexFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DBZKit", "index",
                AssetCatalog.IndexKey(bytes, game) + ".json");
            bool cached = await Task.Run(() => catalog.TryLoadIndex(indexFile));
            if (cancel.IsCancellationRequested) return;
            if (!cached)
            {
                _progress.Value = 0;
                _progress.Visible = true;
                var progress = new Progress<(int Done, int Total, string What)>(p =>
                {
                    if (cancel.IsCancellationRequested) return;
                    _progress.Maximum = Math.Max(1, p.Total);
                    _progress.Value = Math.Min(p.Done, _progress.Maximum);
                });
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    await Task.Run(() =>
                    {
                        catalog.Index(bytes, game, progress, cancel.Token);
                        try { catalog.SaveIndex(indexFile); } catch { /* no cache this time; still works */ }
                    });
                }
                catch (OperationCanceledException) { return; }
                catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException)) { return; }
                catch (Exception ex) { _status.Text = "Indexing failed: " + ex.Message; _progress.Visible = false; return; }
                if (cancel.IsCancellationRequested) return;
                problem = (problem != null ? problem + " " : "") + $"Indexed in {clock.Elapsed.TotalSeconds:0.0} s.";
            }

            _progress.Visible = false;
            int unclaimed = catalog.Blocks.Count(b => b.Owner == null);
            _status.Text = (problem != null ? problem + " " : "") +
                $"{game.GAME_CODE}: {catalog.Blocks.Count} resource blocks, {catalog.Blocks.Count - unclaimed} belong to a known asset, {unclaimed} not identified yet.";
            foreach (var page in _pages) page.Refresh(catalog);
        }

        public void ExportRomMap(IWin32Window owner)
        {
            if (_catalog == null || !_catalog.Indexed) { _status.Text = "The ROM map is ready once indexing has finished."; return; }
            using var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = $"{_catalog.Game.GAME_CODE}_rom_map.csv" };
            if (dialog.ShowDialog(owner) != DialogResult.OK) return;
            File.WriteAllText(dialog.FileName, _catalog.ToCsv());
            _status.Text = "ROM map written to " + dialog.FileName;
        }

        /// <summary>
        /// Writes every known asset into a folder (one folder per kind, PNG/TXT + unpacked and as-stored blocks + manifest.json):
        /// see DrGero.Catalog.AssetExporter. Runs off the UI thread with the status bar showing progress.
        /// </summary>
        public async void ExportAllAssets(IWin32Window owner)
        {
            if (_catalog == null || !_catalog.Indexed || _viewRom == null || _viewGame == null) { _status.Text = "Assets can be exported once indexing has finished."; return; }
            using var dialog = new FolderBrowserDialog { Description = "Choose the folder to export every asset into (one folder per kind, plus manifest.json)", UseDescriptionForTitle = true };
            if (dialog.ShowDialog(owner) != DialogResult.OK) return;
            byte[] bytes = _viewRom.ToArray();
            var catalog = _catalog;
            var game = _viewGame.Clone();
            _progress.Value = 0;
            _progress.Visible = true;
            var progress = new Progress<(int Done, int Total, string What)>(p =>
            {
                _progress.Maximum = Math.Max(1, p.Total);
                _progress.Value = Math.Min(p.Done, _progress.Maximum);
                _status.Text = $"Exporting {p.Done} / {p.Total}: {p.What}";
            });
            try
            {
                var result = await Task.Run(() => AssetExporter.Export(bytes, game, catalog, dialog.SelectedPath, null, progress));
                _status.Text = $"Exported {result.Assets} assets ({result.Blocks} resource blocks, {result.Files} files) to {dialog.SelectedPath}." +
                    (result.Problems.Count > 0 ? $" {result.Problems.Count} couldn't be drawn; see manifest.json." : "");
            }
            catch (Exception ex) { _status.Text = "Export failed: " + ex.Message; }
            finally { _progress.Visible = false; }
        }

        /// <summary>Runs a preview on the view ROM, one at a time, off the UI thread.</summary>
        internal async Task<AssetPreview> RunPreview(AssetNode node)
        {
            var rom = _viewRom ?? throw new InvalidOperationException("No ROM.");
            var game = _viewGame!;
            await _viewLock.WaitAsync();
            try { return await Task.Run(() => node.Preview!(rom, game)); }
            finally { _viewLock.Release(); }
        }

        internal Color[] Palette(string which)
        {
            if (_viewRom == null || _viewGame == null || which == "Greyscale") return Enumerable.Range(0, 256).Select(i => Color.FromArgb(i, i, i)).ToArray();
            _viewLock.Wait();
            try
            {
                return which == "Menu palette" && _viewGame.MenuPaletteOffset != 0 ? AssetCatalog.ReadPalette(_viewRom, _viewGame.MenuPaletteOffset)
                     : which == "BG palette" && _viewGame.BGPaletteOffset != 0 ? MapRenderer.ReadBGPalette(_viewRom, _viewGame)
                     : _viewGame.OBJPaletteOffset != 0 ? ItemIconReader.ReadOBJPalette(_viewRom, _viewGame)
                     : Enumerable.Range(0, 256).Select(i => Color.FromArgb(i, i, i)).ToArray();
            }
            finally { _viewLock.Release(); }
        }

        /// <summary>Switches to an editor tab, opened on this asset where the editor supports it (the Sprite editor picks the sprite).</summary>
        internal void OpenEditor(string tab, AssetNode? node) => _openEditor(tab, node);
        internal void Say(string text) => _status.Text = text;

        // ---- per-kind actions ---------------------------------------------------------------------------------------------------

        internal sealed record Action(string Text, Func<AssetNode?, bool> Visible, Action<CategoryPage, AssetNode?> Run);

        internal IEnumerable<Action> ActionsFor(string category) => category switch
        {
            "Portraits" => [new("Replace...", n => n?.Preview != null, (p, n) => ReplacePortrait(p, n!))],
            "Menus" => [new("Replace PNG...", n => n?.Kind == AssetKind.Image && n.Preview != null, (p, n) => ReplaceMenuImage(p, n!))],
            "Ability icons" => [
                new("Replace PNG...", n => n?.Preview != null, (p, n) => ReplaceAbilityIcon(p, n!)),
                new("New ability icon...", _ => _session.Rom != null && Game != null, (p, _) => NewAbilityIcon(p)),
            ],
            "Effects & projectiles" => [
                new("Replace PNG...", n => n?.Kind == AssetKind.Image && n.Children.Count == 0 && n.Address > 0, (p, n) => ReplaceEffectPng(p, n!)),
                new("Export all PNGs...", _ => _viewRom != null && _viewGame != null, (p, _) => ExportAllEffects(p)),
            ],
            "Decorations" => [
                new("Replace PNG...", n => n?.Preview != null, (p, n) => ReplaceDecorationPng(p, n!)),
                new("Add new decoration...", _ => _session.Rom != null && Game != null, (p, n) => AddNewDecoration(p, n)),
                new("Export all PNGs...", _ => _viewRom != null && _viewGame != null, (p, _) => ExportAllDecorations(p)),
            ],
            "Items" => [
                new("Import picture...", n => n?.Preview != null, (p, n) => ImportItemPicture(p, n!)),
                new("Add new item...", _ => _session.Rom is { } r && Items.IsSupported(r), (p, n) => AddItemFromBrowser(p, n)),
                new("Export all PNGs...", _ => _viewRom != null && _viewGame != null, (p, _) => ExportAllItemPictures(p)),
            ],
            "Characters" => [
                // The dump folder is the Sprite editor's import format, and that editor is still US-only (SpriteDump.DumpSprite reads the US index).
                new("Dump this sprite...", n => n?.Preview != null && SpriteEditing, (p, n) => DumpSprites(p, [SpriteIdOf(n!)])),
                new("Dump all sprites...", _ => SpriteEditing, (p, _) => DumpSprites(p, null)),
            ],
            _ => [],
        };

        internal bool SpriteEditing => Game?.HasLayout("ALFE-sprites") == true;

        private static int SpriteIdOf(AssetNode node) => node.Id;

        /// <summary>
        /// Replaces a portrait with a 64x64 PNG (matched to the OBJ palette; an indexed PNG is used as-is) or a 4096-byte BIN. Stored
        /// uncompressed (ResourceHeader mode 0 = plain copy) in free space and the portrait table entry repointed.
        /// </summary>
        private void ReplacePortrait(CategoryPage page, AssetNode node)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null || game.PortraitTableOffset == 0) return;
            int index = node.Id;

            using var open = new OpenFileDialog { Filter = "64x64 PNG or 4096-byte BIN|*.png;*.bin" };
            if (open.ShowDialog(page) != DialogResult.OK) return;
            byte[] raw;
            try
            {
                if (open.FileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) raw = File.ReadAllBytes(open.FileName);
                else
                {
                    using var bmp = new Bitmap(open.FileName);
                    if (bmp.Width != 64 || bmp.Height != 64) { Say($"A portrait must be 64x64 (that PNG is {bmp.Width}x{bmp.Height})."); return; }
                    raw = ImageImport.ToIndices(bmp, ItemIconReader.ReadOBJPalette(rom, game), transparentZero: true);
                }
                if (raw.Length != 64 * 64) { Say($"A portrait must be {64 * 64} bytes (that file is {raw.Length})."); return; }
            }
            catch (Exception ex) { Say(ex.Message); return; }

            int at = ImageImport.WriteStored(rom, raw);
            rom.PatchInt32(game.PortraitTableOffset + index * 4, (int)(0x08000000u | (uint)at));
            _session.Apply();
            _session.NotifyChanged(null);
            Say($"Portrait {index} replaced. File > Save As (Ctrl+S) to keep it.");
        }

        private void ReplaceDecorationPng(CategoryPage page, AssetNode node)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null || node.Id <= 0 || node.Address <= 0) return;

            using var open = new OpenFileDialog
            {
                Title = $"Replace decoration {node.Name}",
                Filter = "PNG (*.png)|*.png|All images|*.png;*.bmp",
            };
            if (open.ShowDialog(page) != DialogResult.OK) return;

            try
            {
                using var bmp = new Bitmap(open.FileName);
                var raw = ImageImport.ToIndices(bmp, ItemIconReader.ReadOBJPalette(rom, game), transparentZero: true);
                Decorations.ReplaceGraphic(rom, node.Id, node.Address, bmp.Width, bmp.Height, raw);
                _session.Apply();
                _session.NotifyChanged(null);
                Say($"Replaced decoration {node.Name} ({bmp.Width}x{bmp.Height}, OBJ palette). File > Save As (Ctrl+S) to keep it.");
            }
            catch (Exception ex) { Say(ex.Message); MessageBox.Show(page, ex.Message, "Replace decoration PNG", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void AddNewDecoration(CategoryPage page, AssetNode? node)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null || _catalog == null) return;
            var mapsCat = _catalog.Categories.FirstOrDefault(c => c.Name == "Maps");
            if (mapsCat == null) return;

            var layouts = mapsCat.Nodes
                .SelectMany(z => z.SelfAndDescendants())
                .Where(m => m.Address > 0 && m.Children.Count == 0)
                .Select(m => (Layout: m.Address, Label: m.Name))
                .DistinctBy(x => x.Layout)
                .ToList();
            if (layouts.Count == 0) { Say("No map layouts with decorations found."); return; }

            int defaultLayout = node != null && node.Id > 0 ? layouts.FindIndex(l => l.Layout == node.Id) : 0;
            if (defaultLayout < 0) defaultLayout = 0;

            using var dlg = new Form
            {
                Text = "Add new decoration",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ClientSize = new Size(460, 175),
            };
            var mapBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 95, Top = 14, Width = 345 };
            foreach (var l in layouts) mapBox.Items.Add(l.Label);
            mapBox.SelectedIndex = defaultLayout;

            var fileBox = new TextBox { Left = 95, Top = 48, Width = 260 };
            var browse = new Button { Text = "Browse...", Left = 362, Top = 46, Width = 78, Height = 26 };
            browse.Click += (_, _) =>
            {
                using var open = new OpenFileDialog { Filter = "PNG (*.png)|*.png|All images|*.png;*.bmp" };
                if (open.ShowDialog(dlg) == DialogResult.OK) fileBox.Text = open.FileName;
            };

            var xBox = new NumericUpDown { Left = 95, Top = 82, Width = 70, Minimum = -512, Maximum = 4096, Value = 128 };
            var yBox = new NumericUpDown { Left = 210, Top = 82, Width = 70, Minimum = -512, Maximum = 4096, Value = 128 };
            var ok = new Button { Text = "Add", DialogResult = DialogResult.OK, Left = 280, Top = 126, Width = 75, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 365, Top = 126, Width = 75, Height = 28 };
            dlg.AcceptButton = ok; dlg.CancelButton = cancel;
            dlg.Controls.AddRange([
                new Label { Text = "Map", Left = 16, Top = 18, AutoSize = true }, mapBox,
                new Label { Text = "PNG", Left = 16, Top = 52, AutoSize = true }, fileBox, browse,
                new Label { Text = "X / Y", Left = 16, Top = 86, AutoSize = true }, xBox, yBox,
                ok, cancel
            ]);

            if (dlg.ShowDialog(page) != DialogResult.OK) return;
            string path = fileBox.Text.Trim();
            if (path.Length == 0 || !File.Exists(path)) { Say("Choose a PNG file to import."); return; }

            try
            {
                using var bmp = new Bitmap(path);
                var raw = ImageImport.ToIndices(bmp, ItemIconReader.ReadOBJPalette(rom, game), transparentZero: true);
                var target = layouts[Math.Max(0, mapBox.SelectedIndex)];
                int idx = Decorations.AddNew(rom, target.Layout, bmp.Width, bmp.Height, raw, (int)xBox.Value, (int)yBox.Value);
                _session.Apply();
                _session.NotifyChanged(null);
                Say($"Added decoration #{idx} ({bmp.Width}x{bmp.Height}) to {target.Label}. File > Save As (Ctrl+S) to keep it.");
            }
            catch (Exception ex) { Say(ex.Message); MessageBox.Show(page, ex.Message, "Add new decoration", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void ReplaceEffectPng(CategoryPage page, AssetNode node)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null || node.Address <= 0) return;

            using var open = new OpenFileDialog
            {
                Title = $"Replace {node.Name}",
                Filter = "PNG (*.png)|*.png|All images|*.png;*.bmp",
            };
            if (open.ShowDialog(page) != DialogResult.OK) return;

            try
            {
                using var bmp = new Bitmap(open.FileName);
                int w = bmp.Width, h = bmp.Height;
                var oamShapeSize = (w, h) switch
                {
                    (8, 8) => (0, 0), (16, 16) => (0, 1), (32, 32) => (0, 2), (64, 64) => (0, 3),
                    (16, 8) => (1, 0), (32, 8) => (1, 1), (32, 16) => (1, 2), (64, 32) => (1, 3),
                    (8, 16) => (2, 0), (8, 32) => (2, 1), (16, 32) => (2, 2), (32, 64) => (2, 3),
                    _ => (-1, -1)
                };
                if (oamShapeSize.Item1 < 0)
                    throw new InvalidOperationException($"Image size {w}x{h} is not a valid GBA OAM sprite size (8x8..64x64).");

                var linear = ImageImport.ToIndices(bmp, ItemIconReader.ReadOBJPalette(rom, game), transparentZero: true);
                int tx = w / 8, ty = h / 8;
                var tiled = new byte[tx * ty * 64];
                for (int tileY = 0; tileY < ty; tileY++)
                    for (int tileX = 0; tileX < tx; tileX++)
                    {
                        int dst = (tileY * tx + tileX) * 64;
                        for (int py = 0; py < 8; py++)
                            for (int px = 0; px < 8; px++)
                                tiled[dst + py * 8 + px] = linear[(tileY * 8 + py) * w + (tileX * 8 + px)];
                    }

                int at = rom.AllocateFreeSpace(tiled.Length);
                rom.WriteBytesAt(at, tiled);
                rom.PatchInt32(node.Address + 8, 0x08000000 | at);

                int oldW = rom.ReadBytesAt(node.Address + 2, 1)[0];
                int oldH = rom.ReadBytesAt(node.Address + 3, 1)[0];
                if (w != oldW || h != oldH)
                {
                    rom.PatchByte(node.Address + 2, (byte)w);
                    rom.PatchByte(node.Address + 3, (byte)h);
                    ushort oam0 = BitConverter.ToUInt16(rom.ReadBytesAt(node.Address + 4, 2));
                    ushort oam1 = BitConverter.ToUInt16(rom.ReadBytesAt(node.Address + 6, 2));
                    oam0 = (ushort)((oam0 & 0x3FFF) | (oamShapeSize.Item1 << 14));
                    oam1 = (ushort)((oam1 & 0x3FFF) | (oamShapeSize.Item2 << 14));
                    rom.WriteBytesAt(node.Address + 4, BitConverter.GetBytes(oam0));
                    rom.WriteBytesAt(node.Address + 6, BitConverter.GetBytes(oam1));
                }

                _session.Apply();
                _session.NotifyChanged(null);
                Say($"Replaced {node.Name} ({w}x{h}, OBJ palette). File > Save As (Ctrl+S) to keep it.");
            }
            catch (Exception ex) { Say(ex.Message); MessageBox.Show(page, ex.Message, "Replace effect PNG", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void ExportAllEffects(CategoryPage page)
        {
            if (_viewRom == null || _viewGame == null || _catalog == null) return;
            var effCat = _catalog.Categories.FirstOrDefault(c => c.Name == "Effects & projectiles");
            if (effCat == null || effCat.Nodes.Count == 0) { Say("No effect sprites to export."); return; }

            using var folder = new FolderBrowserDialog { Description = "Choose a folder to export all effect & projectile PNGs" };
            if (folder.ShowDialog(page) != DialogResult.OK) return;

            int count = 0;
            _viewLock.Wait();
            try
            {
                foreach (var n in effCat.Nodes.SelectMany(x => x.SelfAndDescendants()).Where(x => x.Children.Count == 0))
                {
                    if (n.Preview == null) continue;
                    using var preview = n.Preview(_viewRom, _viewGame);
                    foreach (var (_, image) in preview.Images)
                    {
                        string safe = string.Concat(n.Name.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
                        image.Save(Path.Combine(folder.SelectedPath, safe[..Math.Min(safe.Length, 100)] + ".png"), ImageFormat.Png);
                        count++;
                    }
                }
            }
            finally { _viewLock.Release(); }
            Say($"Exported {count} effect PNG(s) to {folder.SelectedPath}.");
        }

        private void ExportAllDecorations(CategoryPage page)
        {
            if (_viewRom == null || _viewGame == null || _catalog == null) return;
            var decCat = _catalog.Categories.FirstOrDefault(c => c.Name == "Decorations");
            if (decCat == null || decCat.Nodes.Count == 0) { Say("No decorations to export."); return; }

            using var folder = new FolderBrowserDialog { Description = "Choose a folder to export all decoration PNGs" };
            if (folder.ShowDialog(page) != DialogResult.OK) return;

            int count = 0;
            _viewLock.Wait();
            try
            {
                foreach (var n in decCat.Nodes.SelectMany(x => x.SelfAndDescendants()))
                {
                    if (n.Preview == null) continue;
                    using var preview = n.Preview(_viewRom, _viewGame);
                    foreach (var (_, image) in preview.Images)
                    {
                        string safe = string.Concat(n.Name.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
                        image.Save(Path.Combine(folder.SelectedPath, safe[..Math.Min(safe.Length, 100)] + ".png"), ImageFormat.Png);
                        count++;
                    }
                }
            }
            finally { _viewLock.Release(); }
            Say($"Exported {count} decoration PNG(s) to {folder.SelectedPath}.");
        }

        private static byte[] EncodeAbilityIcon32x16(Bitmap bmp, Color[] objPalette, bool dimForCooling = false)
        {
            if (bmp.Width != 32 || bmp.Height != 16)
                throw new InvalidOperationException($"Ability icons must be 32x16 (that image is {bmp.Width}x{bmp.Height}).");
            using var work = new Bitmap(32, 16, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(work)) g.DrawImage(bmp, 0, 0, 32, 16);
            if (dimForCooling)
            {
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 32; x++)
                    {
                        var c = work.GetPixel(x, y);
                        if (c.A >= 128) work.SetPixel(x, y, Color.FromArgb(c.A, c.R / 2, c.G / 2, c.B / 2));
                    }
            }
            var indices = ImageImport.ToIndices(work, objPalette, transparentZero: true);
            return ImageImport.ToTiles(indices, 32, 16);
        }

        private void ReplaceAbilityIcon(CategoryPage page, AssetNode node)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null || node.Id < 0 || node.Id >= game.AbilityIcons.Count) return;
            var icon = game.AbilityIcons[node.Id];

            using var dlg = new Form
            {
                Text = $"Replace ability icon: {icon.Name}",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ClientSize = new Size(440, 145),
            };
            var stateBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 95, Top = 14, Width = 325 };
            stateBox.Items.AddRange([
                "Both (Ready + auto-dimmed Cooling)",
                "Ready only (32x16)",
                "Cooling only (32x16)",
            ]);
            stateBox.SelectedIndex = 0;

            var fileBox = new TextBox { Left = 95, Top = 48, Width = 240 };
            var browse = new Button { Text = "Browse...", Left = 342, Top = 46, Width = 78, Height = 26 };
            browse.Click += (_, _) =>
            {
                using var open = new OpenFileDialog { Filter = "32x16 PNG|*.png|All images|*.png;*.bmp" };
                if (open.ShowDialog(dlg) == DialogResult.OK) fileBox.Text = open.FileName;
            };

            var ok = new Button { Text = "Replace", DialogResult = DialogResult.OK, Left = 260, Top = 96, Width = 75, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 345, Top = 96, Width = 75, Height = 28 };
            dlg.AcceptButton = ok; dlg.CancelButton = cancel;
            dlg.Controls.AddRange([
                new Label { Text = "State", Left = 16, Top = 18, AutoSize = true }, stateBox,
                new Label { Text = "32x16 PNG", Left = 16, Top = 52, AutoSize = true }, fileBox, browse,
                ok, cancel
            ]);

            if (dlg.ShowDialog(page) != DialogResult.OK) return;
            string path = fileBox.Text.Trim();
            if (path.Length == 0 || !File.Exists(path)) { Say("Choose a 32x16 PNG file."); return; }

            try
            {
                using var bmp = new Bitmap(path);
                var pal = ItemIconReader.ReadOBJPalette(rom, game);
                int mode = stateBox.SelectedIndex;
                if (mode is 0 or 1 && icon.Ready > 0 && icon.Ready + 512 <= rom.Length)
                    rom.WriteBytesAt(icon.Ready, EncodeAbilityIcon32x16(bmp, pal, dimForCooling: false));
                if (mode is 0 or 2 && icon.Cooling > 0 && icon.Cooling + 512 <= rom.Length && (mode == 2 || icon.Cooling != icon.Ready))
                    rom.WriteBytesAt(icon.Cooling, EncodeAbilityIcon32x16(bmp, pal, dimForCooling: mode == 0));

                _session.Apply();
                _session.NotifyChanged(null);
                Say($"Replaced ability icon '{icon.Name}' (matched to OBJ palette). File > Save As (Ctrl+S) to keep it.");
            }
            catch (Exception ex) { Say(ex.Message); }
        }

        private void NewAbilityIcon(CategoryPage page)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null) return;

            using var dlg = new Form
            {
                Text = "New ability icon (32x16)",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ClientSize = new Size(460, 210),
            };
            var nameBox = new TextBox { Left = 120, Top = 14, Width = 320, Text = $"CustomIcon{game.AbilityIcons.Count + 1}" };
            var readyBox = new TextBox { Left = 120, Top = 48, Width = 235 };
            var readyBtn = new Button { Text = "Browse...", Left = 362, Top = 46, Width = 78, Height = 26 };
            readyBtn.Click += (_, _) => { using var o = new OpenFileDialog { Filter = "32x16 PNG|*.png" }; if (o.ShowDialog(dlg) == DialogResult.OK) readyBox.Text = o.FileName; };

            var coolBox = new TextBox { Left = 120, Top = 82, Width = 235, PlaceholderText = "(Optional: auto-dimmed from Ready)" };
            var coolBtn = new Button { Text = "Browse...", Left = 362, Top = 80, Width = 78, Height = 26 };
            coolBtn.Click += (_, _) => { using var o = new OpenFileDialog { Filter = "32x16 PNG|*.png" }; if (o.ShowDialog(dlg) == DialogResult.OK) coolBox.Text = o.FileName; };

            var assignBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 120, Top = 116, Width = 320 };
            assignBox.Items.Add("(Don't assign to an ability yet)");
            bool canAssign = RosterTables.IsSupportedRom(rom);
            if (canAssign)
            {
                var names = AbilityNames.ReadAll(rom, RosterTables.ReadAbilities(rom).Count);
                for (int i = 0; i < names.Count; i++) assignBox.Items.Add($"{i}: {names[i]}");
            }
            assignBox.SelectedIndex = 0;
            assignBox.Enabled = canAssign;

            var ok = new Button { Text = "Create", DialogResult = DialogResult.OK, Left = 280, Top = 162, Width = 75, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 365, Top = 162, Width = 75, Height = 28 };
            dlg.AcceptButton = ok; dlg.CancelButton = cancel;
            dlg.Controls.AddRange([
                new Label { Text = "Name", Left = 16, Top = 18, AutoSize = true }, nameBox,
                new Label { Text = "Ready PNG", Left = 16, Top = 52, AutoSize = true }, readyBox, readyBtn,
                new Label { Text = "Cooling PNG", Left = 16, Top = 86, AutoSize = true }, coolBox, coolBtn,
                new Label { Text = "Assign to", Left = 16, Top = 120, AutoSize = true }, assignBox,
                ok, cancel
            ]);

            if (dlg.ShowDialog(page) != DialogResult.OK) return;
            string readyPath = readyBox.Text.Trim();
            if (readyPath.Length == 0 || !File.Exists(readyPath)) { Say("Choose a 32x16 Ready PNG."); return; }

            try
            {
                var pal = ItemIconReader.ReadOBJPalette(rom, game);
                byte[] readyBytes, coolBytes;
                using (var rb = new Bitmap(readyPath))
                {
                    readyBytes = EncodeAbilityIcon32x16(rb, pal, dimForCooling: false);
                    string coolPath = coolBox.Text.Trim();
                    if (coolPath.Length > 0 && File.Exists(coolPath))
                    {
                        using var cb = new Bitmap(coolPath);
                        coolBytes = EncodeAbilityIcon32x16(cb, pal, dimForCooling: false);
                    }
                    else
                    {
                        coolBytes = EncodeAbilityIcon32x16(rb, pal, dimForCooling: true);
                    }
                }

                int readyAt = rom.AllocateFreeSpace(512);
                rom.WriteBytesAt(readyAt, readyBytes);
                int coolAt = rom.AllocateFreeSpace(512);
                rom.WriteBytesAt(coolAt, coolBytes);

                string iconName = nameBox.Text.Trim();
                if (iconName.Length == 0) iconName = $"CustomIcon{game.AbilityIcons.Count + 1}";
                if (RosterTables.IsSupportedRom(rom)) CustomAbilityIcons.Add(rom, iconName, readyAt, coolAt);
                var createdIcon = new Game.AbilityIcon { Name = iconName, Ready = readyAt, Cooling = coolAt };
                game.AbilityIcons.Add(createdIcon);
                if (!_addedAbilityIcons.TryGetValue(game.GAME_CODE, out var list)) _addedAbilityIcons[game.GAME_CODE] = list = [];
                list.Add(createdIcon);

                int abilityIdx = assignBox.SelectedIndex - 1;
                if (canAssign && abilityIdx >= 0)
                {
                    var abilities = RosterTables.ReadAbilities(rom);
                    if (abilityIdx < abilities.Count)
                    {
                        var a = abilities[abilityIdx];
                        a.ReadyIcon = 0x08000000u | (uint)readyAt;
                        a.CoolingIcon = 0x08000000u | (uint)coolAt;
                        RosterTables.WriteAbility(rom, abilityIdx, a);
                    }
                }

                _session.Apply();
                _session.NotifyChanged(null);
                Say($"Created ability icon '{iconName}' (Ready 0x{readyAt:X}, Cooling 0x{coolAt:X}). File > Save As (Ctrl+S) to keep it.");
            }
            catch (Exception ex) { Say(ex.Message); }
        }

        private void ReplaceMenuImage(CategoryPage page, AssetNode node)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null || node.Id < 0 || node.Id >= game.UiImages.Count) return;
            var ui = game.UiImages[node.Id];
            if (ui.Layout == "tilemap") { Say("BG tilemaps cannot be replaced as a PNG."); return; }

            int currentAddr = node.Address;
            if (currentAddr <= 0 || currentAddr + 8 > rom.Length) return;
            int expectedBytes = BitConverter.ToInt32(rom.ReadBytesAt(currentAddr + 4, 4));
            int expectedWidth = ui.Width;
            int expectedHeight = expectedWidth > 0 && expectedBytes > 0 ? (expectedBytes + expectedWidth - 1) / expectedWidth : 0;

            using var open = new OpenFileDialog
            {
                Title = $"Replace {node.Name} ({expectedWidth}x{expectedHeight})",
                Filter = "PNG (*.png)|*.png|All images|*.png;*.bmp",
            };
            if (open.ShowDialog(page) != DialogResult.OK) return;

            try
            {
                using var bmp = new Bitmap(open.FileName);
                if (expectedWidth > 0 && expectedHeight > 0 && (bmp.Width != expectedWidth || bmp.Height != expectedHeight))
                {
                    Say($"Image must be {expectedWidth}x{expectedHeight} (that PNG is {bmp.Width}x{bmp.Height}).");
                    return;
                }
                if (ui.Layout == "tiles" && (bmp.Width % 8 != 0 || bmp.Height % 8 != 0))
                {
                    Say($"Tiled menu images must have dimensions divisible by 8 (got {bmp.Width}x{bmp.Height}).");
                    return;
                }

                Color[] palette = ui.Palette switch
                {
                    "obj" => ItemIconReader.ReadOBJPalette(rom, game),
                    "bg" => MapRenderer.ReadBGPalette(rom, game),
                    _ => ItemIconReader.ReadMenuPalette(rom, game),
                };

                // For Menu palette, index 0 is transparent and index 1 is also black (0,0,0), so transparentZero preserves both transparency and black.
                byte[] indices = ImageImport.ToIndices(bmp, palette, transparentZero: true);
                byte[] raw = ui.Layout == "tiles" ? ImageImport.ToTiles(indices, bmp.Width, bmp.Height) : indices;

                int newAt = ImageImport.WriteStored(rom, raw);
                uint oldPtr = 0x08000000u | (uint)currentAddr;
                uint newPtr = 0x08000000u | (uint)newAt;
                int patched = 0;
                for (int off = 0; off + 4 <= rom.Length; off += 4)
                {
                    if (BitConverter.ToUInt32(rom.ReadBytesAt(off, 4)) == oldPtr)
                    {
                        rom.PatchInt32(off, (int)newPtr);
                        patched++;
                    }
                }
                if (patched == 0)
                {
                    Say($"Could not find a ROM pointer to 0x{oldPtr:X8}; nothing was changed.");
                    return;
                }

                // Leave a redirect marker at the stock address so AssetCatalog & future replacements follow it across saves.
                rom.WriteBytesAt(ui.Address, [0x4D, 0x45, 0x4E, 0x55]); // "MENU"
                rom.PatchInt32(ui.Address + 4, (int)newPtr);

                _session.Apply();
                _session.NotifyChanged(null);
                Say($"Replaced {node.Name} ({patched} ROM pointer(s) updated, matched to {ui.Palette switch { "obj" => "OBJ", "bg" => "BG", _ => "Menu" }} palette). File > Save As (Ctrl+S) to keep it.");
            }
            catch (Exception ex) { Say(ex.Message); }
        }

        private void ImportItemPicture(CategoryPage page, AssetNode node)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null || game.ItemTableOffset == 0) return;
            int id = node.Id;

            using var dlg = new Form
            {
                Text = $"Import picture for Item {id:D2}",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ClientSize = new Size(440, 145),
            };
            var slotChoices = new (Items.SpriteSlot Slot, string Label)[]
            {
                (Items.SpriteSlot.All, "All matching slots (map, bouncing, overlay, menu)"),
                (Items.SpriteSlot.MapSprite, "+0x14 Map sprite"),
                (Items.SpriteSlot.BouncingSprite, "+0x24 Bouncing sprite"),
                (Items.SpriteSlot.MenuOverlay, "+0x28 Menu overlay (16x16)"),
                (Items.SpriteSlot.MenuPicture, "+0x2C Menu picture (32x32)"),
            };
            var slotBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 95, Top = 14, Width = 325 };
            foreach (var (_, label) in slotChoices) slotBox.Items.Add(label);
            slotBox.SelectedIndex = 0;

            var fileBox = new TextBox { Left = 95, Top = 48, Width = 240 };
            var browse = new Button { Text = "Browse...", Left = 342, Top = 46, Width = 78, Height = 26 };
            browse.Click += (_, _) =>
            {
                using var open = new OpenFileDialog { Filter = "PNG or BIN|*.png;*.bin|PNG (*.png)|*.png|Raw 8bpp BIN (*.bin)|*.bin" };
                if (open.ShowDialog(dlg) == DialogResult.OK) fileBox.Text = open.FileName;
            };

            var ok = new Button { Text = "Import", DialogResult = DialogResult.OK, Left = 260, Top = 96, Width = 75, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 345, Top = 96, Width = 75, Height = 28 };
            dlg.AcceptButton = ok;
            dlg.CancelButton = cancel;
            dlg.Controls.AddRange([
                new Label { Text = "Slot", Left = 16, Top = 18, AutoSize = true }, slotBox,
                new Label { Text = "Picture", Left = 16, Top = 52, AutoSize = true }, fileBox, browse,
                ok, cancel
            ]);

            if (dlg.ShowDialog(page) != DialogResult.OK) return;
            string path = fileBox.Text.Trim();
            if (path.Length == 0 || !File.Exists(path)) { Say("Choose a PNG or BIN file to import."); return; }

            var slot = slotChoices[Math.Max(0, slotBox.SelectedIndex)].Slot;
            try
            {
                int w, h;
                byte[] objRaw, menuRaw;
                if (path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                {
                    objRaw = menuRaw = File.ReadAllBytes(path);
                    (w, h) = objRaw.Length switch
                    {
                        16 * 16 => (16, 16),
                        32 * 32 => (32, 32),
                        32 * 64 => (32, 64),
                        _ => throw new InvalidOperationException($"Raw item BIN must be 256 (16x16), 1024 (32x32), or 2048 (32x64) bytes (got {objRaw.Length})."),
                    };
                }
                else
                {
                    using var bmp = new Bitmap(path);
                    if (bmp.Width <= 0 || bmp.Height <= 0 || bmp.Width > 64 || bmp.Height > 64 || bmp.Width % 8 != 0 || bmp.Height % 8 != 0)
                        throw new InvalidOperationException($"Item pictures must be 8-pixel-aligned and at most 64x64 (e.g. 16x16 or 32x32; got {bmp.Width}x{bmp.Height}).");
                    w = bmp.Width;
                    h = bmp.Height;
                    objRaw = ImageImport.ToIndices(bmp, ItemIconReader.ReadOBJPalette(rom, game), transparentZero: true);
                    menuRaw = ImageImport.ToIndices(bmp, ItemIconReader.ReadMenuPalette(rom, game), transparentZero: true);
                }

                if (Items.IsSupported(rom))
                {
                    Items.SetSprite(rom, id, w, h, objRaw, slot, menuRaw);
                }
                else
                {
                    int entry = game.ItemTableOffset + id * 0x38;
                    uint objPtr = 0x08000000u | (uint)ImageImport.WriteStored(rom, objRaw);
                    uint menuPtr = 0x08000000u | (uint)ImageImport.WriteStored(rom, menuRaw);
                    if (slot is Items.SpriteSlot.All or Items.SpriteSlot.MapSprite)
                    {
                        rom.PatchInt32(entry + 0x08, w); rom.PatchInt32(entry + 0x0C, h); rom.PatchInt32(entry + 0x14, (int)objPtr);
                    }
                    if (slot is Items.SpriteSlot.All or Items.SpriteSlot.BouncingSprite)
                    {
                        rom.PatchInt32(entry + 0x18, w); rom.PatchInt32(entry + 0x1C, h); rom.PatchInt32(entry + 0x24, (int)objPtr);
                    }
                    if (slot is Items.SpriteSlot.MenuOverlay || (slot == Items.SpriteSlot.All && w == 16 && h == 16))
                    {
                        if (w != 16 || h != 16) throw new InvalidOperationException($"Menu overlay (+0x28) must be 16x16 (got {w}x{h}).");
                        rom.PatchInt32(entry + 0x28, (int)menuPtr);
                    }
                    if (slot is Items.SpriteSlot.MenuPicture || (slot == Items.SpriteSlot.All && w == 32 && h == 32))
                    {
                        if (w != 32 || h != 32) throw new InvalidOperationException($"Menu picture (+0x2C) must be 32x32 (got {w}x{h}).");
                        rom.PatchInt32(entry + 0x2C, (int)menuPtr);
                    }
                }

                ItemIconReader.ResetCache(game);
                _session.Apply();
                _session.NotifyChanged(null);
                Say($"Item {id:D2} picture updated. File > Save As (Ctrl+S) to keep it.");
            }
            catch (Exception ex) { Say(ex.Message); }
        }

        private void AddItemFromBrowser(CategoryPage page, AssetNode? node)
        {
            var rom = _session.Rom;
            var game = Game;
            if (rom == null || game == null || !Items.IsSupported(rom)) return;
            var items = Items.ReadAll(rom);
            if (items.Count >= Items.MaxCount)
            {
                Say($"The game has room for {Items.MaxCount} items (the inventory is part of the save file).");
                return;
            }

            int defaultTemplate = node != null && node.Id >= 0 && node.Id < items.Count ? node.Id : 0;
            using var dlg = new Form
            {
                Text = "Add new item",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ClientSize = new Size(440, 175),
            };
            var templateBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 110, Top = 14, Width = 310 };
            foreach (var it in items) templateBox.Items.Add($"{it.Id:D2}: {it.Name}");
            templateBox.SelectedIndex = defaultTemplate;

            var nameBox = new TextBox { Left = 110, Top = 48, Width = 310, Text = $"New Item {items.Count}" };
            var picBox = new TextBox { Left = 110, Top = 82, Width = 225, PlaceholderText = "(Optional: copy template picture)" };
            var browse = new Button { Text = "Browse...", Left = 342, Top = 80, Width = 78, Height = 26 };
            browse.Click += (_, _) =>
            {
                using var open = new OpenFileDialog { Filter = "PNG or BIN|*.png;*.bin|PNG (*.png)|*.png|Raw 8bpp BIN (*.bin)|*.bin" };
                if (open.ShowDialog(dlg) == DialogResult.OK) picBox.Text = open.FileName;
            };

            var ok = new Button { Text = "Add item", DialogResult = DialogResult.OK, Left = 260, Top = 126, Width = 75, Height = 28 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 345, Top = 126, Width = 75, Height = 28 };
            dlg.AcceptButton = ok;
            dlg.CancelButton = cancel;
            dlg.Controls.AddRange([
                new Label { Text = "Copy from", Left = 16, Top = 18, AutoSize = true }, templateBox,
                new Label { Text = "Name", Left = 16, Top = 52, AutoSize = true }, nameBox,
                new Label { Text = "Picture", Left = 16, Top = 86, AutoSize = true }, picBox, browse,
                ok, cancel
            ]);

            if (dlg.ShowDialog(page) != DialogResult.OK) return;

            try
            {
                int templateId = Math.Max(0, templateBox.SelectedIndex);
                int id = Items.Add(rom, templateId);
                var created = Items.Read(rom, id);
                string newName = nameBox.Text.Trim();
                if (newName.Length > 0 && GameText.IsSupported(rom)) GameText.Write(rom, created.NameText, newName);

                string picPath = picBox.Text.Trim();
                if (picPath.Length > 0 && File.Exists(picPath))
                {
                    int w, h;
                    byte[] objRaw, menuRaw;
                    if (picPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                    {
                        objRaw = menuRaw = File.ReadAllBytes(picPath);
                        (w, h) = objRaw.Length switch
                        {
                            16 * 16 => (16, 16),
                            32 * 32 => (32, 32),
                            32 * 64 => (32, 64),
                            _ => throw new InvalidOperationException($"Raw item BIN must be 256 (16x16), 1024 (32x32), or 2048 (32x64) bytes (got {objRaw.Length})."),
                        };
                    }
                    else
                    {
                        using var bmp = new Bitmap(picPath);
                        if (bmp.Width <= 0 || bmp.Height <= 0 || bmp.Width > 64 || bmp.Height > 64 || bmp.Width % 8 != 0 || bmp.Height % 8 != 0)
                            throw new InvalidOperationException($"Item pictures must be 8-pixel-aligned and at most 64x64 (got {bmp.Width}x{bmp.Height}).");
                        w = bmp.Width; h = bmp.Height;
                        objRaw = ImageImport.ToIndices(bmp, ItemIconReader.ReadOBJPalette(rom, game), transparentZero: true);
                        menuRaw = ImageImport.ToIndices(bmp, ItemIconReader.ReadMenuPalette(rom, game), transparentZero: true);
                    }
                    Items.SetSprite(rom, id, w, h, objRaw, Items.SpriteSlot.All, menuRaw);
                }

                ItemIconReader.ResetCache(game);
                _session.Apply();
                _session.NotifyChanged(null);
                Say($"Added Item {id:D2} ({(newName.Length > 0 ? newName : created.Name)}). File > Save As (Ctrl+S) to keep it.");
            }
            catch (Exception ex) { Say(ex.Message); }
        }

        private void ExportAllItemPictures(CategoryPage page)
        {
            if (_viewRom == null || _viewGame == null || _catalog == null) return;
            var itemsCat = _catalog.Categories.FirstOrDefault(c => c.Name == "Items");
            if (itemsCat == null || itemsCat.Nodes.Count == 0) { Say("No items to export."); return; }

            using var folder = new FolderBrowserDialog { Description = "Choose a folder to export all item pictures as PNG files" };
            if (folder.ShowDialog(page) != DialogResult.OK) return;

            int count = 0;
            _viewLock.Wait();
            try
            {
                foreach (var n in itemsCat.Nodes)
                {
                    if (n.Preview == null) continue;
                    using var preview = n.Preview(_viewRom, _viewGame);
                    foreach (var (label, image) in preview.Images)
                    {
                        string suffix = label.Replace("+", "").Replace(' ', '_');
                        string file = $"Item_{n.Id:D2}_{suffix}.png";
                        image.Save(Path.Combine(folder.SelectedPath, file), ImageFormat.Png);
                        count++;
                    }
                }
            }
            finally { _viewLock.Release(); }
            Say($"Exported {count} item picture(s) to {folder.SelectedPath}.");
        }

        private async void DumpSprites(CategoryPage page, List<int>? ids)
        {
            if (_viewRom == null) return;
            using var dialog = new FolderBrowserDialog { Description = "Choose a folder: one sprite_NNN folder (PNG + BIN + manifest) per sprite, importable in the Sprite editor tab" };
            if (dialog.ShowDialog(page) != DialogResult.OK) return;
            string root = dialog.SelectedPath;
            var rom = ROM.FromBytes(_viewRom.ToArray());
            ids ??= SpriteDump.SpriteIds(rom);
            int frames = 0;
            await Task.Run(() => { foreach (int id in ids) frames += SpriteDump.DumpSprite(rom, id, root); });
            Say($"Dumped {frames} frame(s) from {ids.Count} sprite(s) to {root}. Import them in the Sprite editor tab.");
        }

        // ---- one tab per category ---------------------------------------------------------------------------------------------

        internal sealed class CategoryPage : TabPage
        {
            private readonly RomBrowser _owner;
            private AssetCategory _category;
            private readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Search", Margin = new Padding(0, 0, 0, 6) };
            private readonly System.Windows.Forms.Timer _searchDelay = new() { Interval = 200 };

            // A clean list: no dotted lines, a full-width highlight, a little more room per row.
            private readonly TreeView _tree = new()
            {
                Dock = DockStyle.Fill, HideSelection = false, ShowLines = false, FullRowSelect = true, HotTracking = true, ItemHeight = 22,
                BorderStyle = BorderStyle.None, Indent = 14,
            };
            private static readonly Font Mono = new("Consolas", 9f);
            private readonly Label _note = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.DimGray, Visible = false };
            private readonly FlowLayoutPanel _images = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(10) };
            private readonly TextBox _text = new() { Dock = DockStyle.Bottom, Height = 220, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9f), Visible = false };

            // The details panel on the right: what the asset is, its facts, and everything you can do with it.
            private const int SideWidth = 290, SideInner = SideWidth - 48; // room for the padding and a scrollbar
            private readonly Panel _side = new() { Dock = DockStyle.Right, Width = SideWidth, Padding = new Padding(14, 12, 10, 12), AutoScroll = true };
            private readonly FlowLayoutPanel _sideFlow = new() { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            private readonly Label _title = new() { AutoSize = true, MaximumSize = new Size(SideInner, 0), Font = new Font("Segoe UI", 12f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 2) };
            private readonly Label _state = new() { AutoSize = true, MaximumSize = new Size(SideInner, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 0, 0, 8) };
            private readonly TableLayoutPanel _facts = new() { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
            private readonly Label _about = new() { AutoSize = true, MaximumSize = new Size(SideInner, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 0, 0, 10) };
            private readonly FlowLayoutPanel _buttons = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
            private readonly TableLayoutPanel _view = new() { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };

            private readonly Button _png = Btn("Export PNG..."), _bin = Btn("Export BIN..."), _wav = Btn("Export WAV..."), _play = Btn("Play"), _stop = Btn("Stop"), _open = Btn("");
            private readonly List<(Button Button, Action Action)> _extra = [];
            private readonly ComboBox _zoom = Combo(["Auto", "1x", "2x", "3x", "4x"]);
            private readonly ComboBox _depth = Combo(["8bpp", "4bpp"]), _layout = Combo(["Tiled", "Linear"]), _palette = Combo(["BG palette", "OBJ palette", "Menu palette", "Greyscale"]);
            private readonly NumericUpDown _width = new() { Minimum = 1, Maximum = 256, Value = 16, Width = 140 };
            private readonly NumericUpDown _bank = new() { Minimum = 0, Maximum = 15, Value = 0, Width = 140 };
            private readonly List<Control> _rawRows = [];
            // A map with alternate layouts: one row in the list, and this box switches which layout is shown.
            private readonly ComboBox _variant = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
            private readonly TableLayoutPanel _variantRow = new() { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 8), Visible = false };
            private bool _fillingVariants;

            private AssetNode? _node;
            private AssetNode? _shown; // _node, or the variant of it picked in _variant
            private AssetPreview? _preview;
            private int _request;
            private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 140 };
            private int _animFrame;
            private PictureBox? _animBox;
            private Label? _animLabel;

            private static Button Btn(string text) => new() { Text = text, Width = SideInner, Height = 30, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0), Margin = new Padding(0, 0, 0, 4) };
            private static ComboBox Combo(string[] items)
            {
                var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
                box.Items.AddRange(items);
                box.SelectedIndex = 0;
                return box;
            }

            public CategoryPage(RomBrowser owner, AssetCategory category) : base(category.Name)
            {
                _owner = owner;
                _category = category;
                Padding = new Padding(0);
                UseVisualStyleBackColor = true;

                var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
                // SplitterDistance only sticks once the control has its real size (a hidden tab starts out tiny).
                void SetSplit(object? s, EventArgs e)
                {
                    if (split.Width < 700) return;
                    split.SplitterDistance = 300;
                    split.SizeChanged -= SetSplit;
                }
                split.SizeChanged += SetSplit;
                split.Panel1.Controls.Add(_tree);
                split.Panel1.Controls.Add(_search);
                split.Panel1.Padding = new Padding(6, 6, 0, 0);
                _search.TextChanged += (_, _) => { _searchDelay.Stop(); _searchDelay.Start(); };
                _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); Fill(); };
                split.Panel1.Controls.Add(_note);

                // Primary action first (Edit / open the editor), then exports, then the category's own actions.
                _open.Font = new Font(_open.Font, FontStyle.Bold);
                foreach (var action in owner.ActionsFor(category.Name))
                {
                    var button = Btn(action.Text);
                    button.Click += (_, _) => action.Run(this, _node);
                    _extra.Add((button, action));
                }
                // Added one at a time, in this order: AddRange of controls that already have a parent can reorder them.
                foreach (var b in new[] { _open, _play, _stop }.Concat(_extra.Select(e => e.Button)).Concat([_png, _bin, _wav])) _buttons.Controls.Add(b);

                void Row(TableLayoutPanel table, string caption, Control control, bool raw = false)
                {
                    var label = new Label { Text = caption, AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 12, 4) };
                    control.Anchor = AnchorStyles.Left;
                    control.Margin = new Padding(0, 2, 0, 2);
                    table.Controls.Add(label);
                    table.Controls.Add(control);
                    if (raw) _rawRows.AddRange([label, control]);
                }
                Row(_view, "Zoom", _zoom);
                Row(_view, "Format", _depth, raw: true);
                Row(_view, "Layout", _layout, raw: true);
                Row(_view, "Width", _width, raw: true);
                Row(_view, "Palette", _palette, raw: true);
                Row(_view, "4bpp bank", _bank, raw: true);

                _variantRow.Controls.Add(new Label { Text = "Variation", AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 12, 4) });
                _variantRow.Controls.Add(_variant);
                _variant.SelectedIndexChanged += (_, _) =>
                {
                    if (_fillingVariants || _node == null) return;
                    int i = _variant.SelectedIndex;
                    LoadPreview(i <= 0 ? _node : _node.Variants[i - 1]);
                };

                _sideFlow.Controls.AddRange([_title, _state, _variantRow, _facts, _about, _buttons, _view]);
                _side.Controls.Add(_sideFlow);
                _side.Paint += (_, e) => e.Graphics.DrawLine(SystemPens.ControlLight, 0, 0, 0, _side.Height); // a quiet divider from the preview

                split.Panel2.Controls.Add(_images);
                split.Panel2.Controls.Add(_text);
                split.Panel2.Controls.Add(_side);
                Controls.Add(split);

                // Right-click an asset to copy its name or address.
                var menu = new ContextMenuStrip();
                menu.Items.Add("Copy name", null, (_, _) => { if (_tree.SelectedNode?.Tag is AssetNode n) Clipboard.SetText(n.Name); });
                var copyAddress = menu.Items.Add("Copy ROM address", null, (_, _) => { if (_tree.SelectedNode?.Tag is AssetNode { Address: >= 0 } n) Clipboard.SetText($"0x{0x08000000 | n.Address:X8}"); });
                menu.Opening += (_, e) => { copyAddress.Enabled = _tree.SelectedNode?.Tag is AssetNode { Address: >= 0 }; e.Cancel = _tree.SelectedNode == null; };
                _tree.ContextMenuStrip = menu;
                _tree.NodeMouseClick += (_, e) => { if (e.Button == MouseButtons.Right) _tree.SelectedNode = e.Node; };

                _tree.AfterSelect += (_, e) => Select(e.Node?.Tag as AssetNode);
                _png.Click += (_, _) => ExportPng();
                _bin.Click += (_, _) => ExportBin();
                _wav.Click += (_, _) => ExportWav();
                _play.Click += (_, _) =>
                {
                    if (_preview?.Audio != null) Play();
                    else if (_preview?.Images.Count > 1) StartAnim();
                };
                _stop.Click += (_, _) =>
                {
                    _owner.Player.Stop();
                    StopAnim();
                };
                _animTimer.Tick += (_, _) => StepAnim();
                _open.Click += (_, _) => _owner.OpenEditor((string)_open.Tag!, _node);
                _zoom.SelectedIndexChanged += (_, _) => ShowImages();
                foreach (var box in new[] { _depth, _layout, _palette }) box.SelectedIndexChanged += (_, _) => ShowImages();
                _width.ValueChanged += (_, _) => ShowImages();
                _bank.ValueChanged += (_, _) => ShowImages();
                AppSettings.Changed += Relabel;
                Disposed += (_, _) => AppSettings.Changed -= Relabel;

                Fill();
                ShowDetails(null, null);
                ShowActions();
            }

            /// <summary>The right-hand panel: title, a status line, the asset's facts, and a short note.</summary>
            private void ShowDetails(AssetNode? node, string? state)
            {
                _sideFlow.SuspendLayout();
                _title.Text = node?.Name ?? (_category.Nodes.Count > 0 ? "Pick something on the left" : _category.Name);
                _state.Text = state ?? "";
                _state.Visible = !string.IsNullOrEmpty(state);
                _facts.SuspendLayout();
                foreach (Control c in _facts.Controls) c.Dispose();
                _facts.Controls.Clear();
                var facts = new List<(string Label, string Value)>(node?.Details ?? []);
                // A short fact the preview worked out (a map's size) goes in with the rest.
                if (_preview?.Text is { Length: > 0 and < 60 } extra && node?.Kind == AssetKind.Image && !extra.Contains('\n')) facts.Add(("Size", extra));
                if (node is { Address: >= 0 } && AppSettings.Current.ShowAddresses) facts.Add(("ROM address", $"0x{0x08000000 | node.Address:X8}"));
                foreach (var (label, value) in facts)
                {
                    _facts.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 2, 12, 2) });
                    _facts.Controls.Add(new Label { Text = value, AutoSize = true, MaximumSize = new Size(SideInner - 110, 0), Margin = new Padding(0, 2, 0, 2) });
                }
                _facts.Visible = facts.Count > 0;
                _facts.ResumeLayout();
                _about.Text = node?.Info ?? "";
                _about.Visible = _about.Text.Length > 0;
                _sideFlow.ResumeLayout();
            }

            /// <summary>Redraws the list labels after "Show ROM addresses" changes, keeping the selection.</summary>
            private void Relabel()
            {
                if (IsDisposed) return;
                void Walk(TreeNodeCollection nodes)
                {
                    foreach (TreeNode t in nodes)
                    {
                        if (t.Tag is AssetNode a) t.Text = Label(a);
                        Walk(t.Nodes);
                    }
                }
                _tree.BeginUpdate();
                Walk(_tree.Nodes);
                _tree.EndUpdate();
                ShowDetails(_shown ?? _node, null);
            }

            public string CategoryName => _category.Name;

            /// <summary>Shows another catalog's version of this category (a ROM was opened or changed). The tab itself stays.</summary>
            public void Show(AssetCategory category, bool keepSelection)
            {
                string? wanted = keepSelection ? _node?.Name : null;
                _request++;
                _node = null; _shown = null; _variantRow.Visible = false;
                DisposePreview();
                _category = category;
                Fill();
                ShowDetails(null, null);
                ShowActions();
                if (wanted != null && Find(_tree.Nodes, wanted) is { } again) _tree.SelectedNode = again;

                static TreeNode? Find(TreeNodeCollection nodes, string name)
                {
                    foreach (TreeNode n in nodes)
                    {
                        if (n.Tag is AssetNode { Preview: not null } a && a.Name == name) return n;
                        if (Find(n.Nodes, name) is { } inner) return inner;
                    }
                    return null;
                }
            }

            public void Refresh(AssetCatalog catalog)
            {
                _category = catalog.Categories.First(c => c.Name == _category.Name);
                if (_category.Name == AssetCatalog.Unclassified) Fill();
                else SetTitle();
            }

            // The title only shows a count once there is one, and is only assigned when it changes: every change re-lays-out the tab bar.
            private void SetTitle()
            {
                string title = _category.Nodes.Count > 0 || _category.Count > 0 ? $"{_category.Name} ({_category.Count})" : _category.Name;
                if (Text != title) Text = title;
            }

            private void Fill()
            {
                SetTitle();
                string query = _search.Text.Trim();
                var selected = _node;
                _tree.BeginUpdate();
                _tree.Nodes.Clear();
                // Flat lists (Characters, Scouter) get no expand column; grouped ones (Maps by zone) do.
                _tree.ShowRootLines = _category.Nodes.Any(n => n.Children.Count > 0);
                foreach (var node in _category.Nodes)
                    if (Filtered(node, query) is { } tree) _tree.Nodes.Add(tree);
                if (_tree.Nodes.Count == 1 || query.Length > 0) _tree.ExpandAll();
                if (selected != null && FindNode(_tree.Nodes, selected) is { } again) _tree.SelectedNode = again;
                _tree.EndUpdate();
                _note.Text = _category.Nodes.Count == 0 ? _category.Note ?? "" : _tree.Nodes.Count == 0 ? $"Nothing matches \"{query}\"." : "";
                _note.Visible = _note.Text.Length > 0;
                _tree.Visible = !_note.Visible;
                _search.Visible = _category.Nodes.Count > 0;

                static TreeNode? FindNode(TreeNodeCollection nodes, AssetNode wanted)
                {
                    foreach (TreeNode n in nodes)
                    {
                        if (ReferenceEquals(n.Tag, wanted)) return n;
                        if (FindNode(n.Nodes, wanted) is { } inner) return inner;
                    }
                    return null;
                }
            }

            /// <summary>The node as a tree item if it or something under it matches the search (name or any detail value); null if not.</summary>
            private static TreeNode? Filtered(AssetNode node, string query)
            {
                if (query.Length == 0) return ToTree(node);
                bool self = node.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                         || node.Details.Any(d => d.Value.Equals(query, StringComparison.OrdinalIgnoreCase))
                         || (node.Address >= 0 && $"{0x08000000 | node.Address:X8}".Contains(query.TrimStart('0', 'x', 'X'), StringComparison.OrdinalIgnoreCase) && query.Length >= 4);
                if (self) return ToTree(node);
                var children = node.Children.Select(c => Filtered(c, query)).OfType<TreeNode>().ToArray();
                if (children.Length == 0) return null;
                var tree = new TreeNode(Label(node)) { Tag = node };
                tree.Nodes.AddRange(children);
                return tree;
            }

            /// <summary>A list label: the name, with the count for a group and the address only when that setting is on.</summary>
            private static string Label(AssetNode node) =>
                node.Address < 0 ? $"{node.Name}  ({node.Children.Count})"
                : AppSettings.Current.ShowAddresses ? $"{node.Name}    0x{0x08000000 | node.Address:X8}" : node.Name;

            private static TreeNode ToTree(AssetNode node)
            {
                var tree = new TreeNode(Label(node)) { Tag = node };
                foreach (var child in node.Children) tree.Nodes.Add(ToTree(child));
                return tree;
            }

            private void Select(AssetNode? node)
            {
                _node = node;
                _fillingVariants = true;
                _variant.Items.Clear();
                if (node is { Variants.Count: > 0 })
                {
                    _variant.Items.Add("1 (normal)");
                    for (int i = 0; i < node.Variants.Count; i++) _variant.Items.Add($"{i + 2}");
                    _variant.SelectedIndex = 0;
                }
                _variantRow.Visible = _variant.Items.Count > 1;
                _fillingVariants = false;
                LoadPreview(node);
            }

            private async void LoadPreview(AssetNode? node)
            {
                int request = ++_request;
                _shown = node;
                DisposePreview();
                ShowDetails(node, null);
                ShowActions();
                if (node?.Preview == null) return;

                ShowDetails(node, "Loading...");
                AssetPreview preview;
                try { preview = await _owner.RunPreview(node); }
                catch (Exception ex)
                {
                    if (request == _request) ShowDetails(node, "Couldn't show this: " + ex.Message);
                    return;
                }
                // The tabs are rebuilt (and this page disposed) when another ROM is opened or the ROM changes, possibly while the
                // preview was still loading: drop the result then.
                if (request != _request || IsDisposed || Disposing) { preview.Dispose(); return; }

                // Set before _preview so the controls' change events (which redraw) do nothing yet.
                if (node.Kind == AssetKind.Resource && preview.Raw != null) GuessRawFormat(preview.Raw);
                _preview = preview;
                ShowDetails(node, null);
                ShowActions();
                ShowImages();
            }

            private void DisposePreview()
            {
                _animTimer.Stop();
                _animBox = null;
                _animLabel = null;
                foreach (Control c in _images.Controls) c.Dispose();
                _images.Controls.Clear();
                _preview?.Dispose();
                _preview = null;
                _text.Visible = false;
            }

            private void ShowActions()
            {
                var kind = _node?.Kind;
                bool ready = _preview != null;
                // The editor for this kind of asset, opened on the selected one.
                (string Tab, string Text)? editor = _category.Name switch
                {
                    "Characters" when _owner.SpriteEditing => ("Sprite editor", "Edit frames"),
                    "Sound" => ("Sound", "Open in Sound editor"),
                    "Text" when _node?.Name == "Credits" => ("Credits", "Edit credits"),
                    _ => null,
                };
                // Worked out as values first: Control.Visible reads false for every child of a hidden panel, so it can't be read back.
                bool png = ready && (_preview!.Images.Count > 0 || kind == AssetKind.Resource);
                bool bin = ready && _preview!.Raw != null;
                bool audio = ready && _preview!.Audio != null;
                bool anim = ready && !audio && _preview!.Images.Count > 1 && _category.Name is "Effects & projectiles" or "Characters";
                bool open = _node?.Preview != null && editor != null;
                var extras = _extra.Select(e => e.Action.Visible(_node)).ToList();

                _png.Visible = png;
                _bin.Visible = bin;
                _bin.Text = ready && _preview!.RawExtension != "bin" ? $"Export {_preview.RawExtension.ToUpperInvariant()}..." : "Export BIN...";
                _wav.Visible = audio;
                _play.Visible = _stop.Visible = audio || anim;
                _play.Text = anim ? "Play animation" : "Play";
                _stop.Text = anim ? "Stop animation" : "Stop";
                _view.Visible = ready && (_preview!.Images.Count > 0 || kind == AssetKind.Resource);
                foreach (var c in _rawRows) c.Visible = kind == AssetKind.Resource;
                for (int i = 0; i < _extra.Count; i++) _extra[i].Button.Visible = extras[i];
                _open.Visible = open;
                _open.Text = editor?.Text ?? "";
                _open.Tag = editor?.Tab;
                _buttons.Visible = png || bin || audio || open || extras.Any(v => v);
                if (_buttons.Controls.GetChildIndex(_open) != 0) _buttons.Controls.SetChildIndex(_open, 0); // the main action leads
            }

            // ---- images ----

            // Auto zoom keeps a preview within 1.5x a GBA screen (360x240) so it fits a 1080p or laptop display: a full-screen image
            // is shown at 1.5x, small ones at up to 3x, and anything larger than that box (maps) at 1x.
            private const int PreviewWidth = 360, PreviewHeight = 240;

            private float Zoom(Size size, float most = 3f)
            {
                if (_zoom.SelectedIndex > 0) return _zoom.SelectedIndex;
                // Bigger than the preview area (the world map is 4096 x 3328): shrink it to fit the space there is, never below 1/8.
                int roomW = Math.Max(200, _images.ClientSize.Width - 40), roomH = Math.Max(200, _images.ClientSize.Height - 60);
                if (size.Width > roomW || size.Height > roomH)
                    return Math.Max(0.125f, Math.Min((float)roomW / size.Width, (float)roomH / size.Height));
                float fit = Math.Min((float)PreviewWidth / Math.Max(1, size.Width), (float)PreviewHeight / Math.Max(1, size.Height));
                fit = Math.Clamp(fit, 1f, most);
                return fit >= 2f ? MathF.Floor(fit) : fit >= 1.5f ? 1.5f : 1f;
            }

            private void StartAnim()
            {
                if (_preview == null || _preview.Images.Count <= 1) return;
                _animFrame = 0;
                _images.SuspendLayout();
                foreach (Control c in _images.Controls) c.Dispose();
                _images.Controls.Clear();

                var (firstLabel, firstBmp) = _preview.Images[0];
                int maxW = _preview.Images.Max(x => x.Image.Width);
                int maxH = _preview.Images.Max(x => x.Image.Height);
                float zoom = Zoom(new Size(maxW, maxH), most: 4f);
                var box = new PictureBox
                {
                    Size = new Size(Math.Max(1, (int)Math.Round(maxW * zoom)), Math.Max(1, (int)Math.Round(maxH * zoom))),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Image = firstBmp,
                    BackColor = Color.FromArgb(30, 30, 34),
                    BorderStyle = BorderStyle.FixedSingle,
                };
                var lbl = new Label { Text = $"{firstLabel}  [1/{_preview.Images.Count}]", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 6, 0, 0) };
                var card = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(6) };
                card.Controls.Add(box);
                card.Controls.Add(lbl);
                _images.Controls.Add(card);
                _images.ResumeLayout();

                _animBox = box;
                _animLabel = lbl;
                _animTimer.Start();
            }

            private void StopAnim()
            {
                _animTimer.Stop();
                _animBox = null;
                _animLabel = null;
                ShowImages();
            }

            private void StepAnim()
            {
                if (_preview == null || _preview.Images.Count == 0 || _animBox == null || _animLabel == null) { _animTimer.Stop(); return; }
                _animFrame = (_animFrame + 1) % _preview.Images.Count;
                var (lbl, bmp) = _preview.Images[_animFrame];
                _animBox.Image = bmp;
                _animLabel.Text = $"{lbl}  [{_animFrame + 1}/{_preview.Images.Count}]";
            }

            private void ShowImages()
            {
                foreach (Control c in _images.Controls) c.Dispose();
                _images.Controls.Clear();
                if (_preview == null) return;

                _images.SuspendLayout();
                if (_node?.Kind == AssetKind.Resource && _preview.Raw != null)
                {
                    using var image = RenderRaw(_preview.Raw);
                    AddCard($"{_preview.Raw.Length} bytes", image);
                    _text.Text = Hex(_preview.Raw);
                    _text.Visible = true;
                }
                else
                {
                    // A control per image is fine for a few, but a sprite has up to ~300 frames and 900 WinForms controls take seconds
                    // to create and lay out, so many images are drawn onto one contact sheet instead.
                    // A sheet is for many small frames (sprites). A map's layers, tileset and masks are different things and keep their labels.
                    if (_preview.Images.Count > SheetThreshold && _preview.Images.All(i => i.Image.Width <= 128 && i.Image.Height <= 128)) AddSheet(_preview.Images);
                    else foreach (var (label, image) in _preview.Images) AddCard(label, image);
                    _text.Text = _preview.Text?.Replace("\r\n", "\n").Replace("\n", Environment.NewLine) ?? "";
                    _text.Visible = _preview.Text != null && (_preview.Images.Count == 0 || _preview.Text.Length >= 80);
                    // Prose (Scouter descriptions, credits) wraps; hex dumps and tables keep their columns.
                    _text.WordWrap = _node?.Kind is AssetKind.Image;
                    _text.Font = _text.WordWrap ? Font : Mono;
                    _text.ScrollBars = _text.WordWrap ? ScrollBars.Vertical : ScrollBars.Both;
                    if (_node?.Kind == AssetKind.Text && _images.Parent is { } host) _text.Height = Math.Max(220, host.Height - 100);
                }
                _images.ResumeLayout();
            }

            private void AddCard(string label, Bitmap image)
            {
                float zoom = Zoom(image.Size);
                var scaled = new Bitmap(Math.Max(1, (int)(image.Width * zoom)), Math.Max(1, (int)(image.Height * zoom)));
                using (var g = Graphics.FromImage(scaled))
                {
                    // Pixel art is enlarged with hard edges; a shrunk map is smoothed so detail averages out instead of dropping.
                    g.InterpolationMode = zoom < 1 ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(image, 0, 0, scaled.Width, scaled.Height);
                }
                var card = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Margin = new Padding(6), WrapContents = false };
                string shown = zoom < 1 ? $", shown at {zoom * 100:0}%" : "";
                card.Controls.Add(new Label { Text = $"{label}  ({image.Width}x{image.Height}{shown})", AutoSize = true });
                var box = new PictureBox { Image = scaled, SizeMode = PictureBoxSizeMode.AutoSize, BackColor = Color.FromArgb(40, 40, 48) };
                box.Disposed += (_, _) => scaled.Dispose();
                card.Controls.Add(box);
                _images.Controls.Add(card);
            }

            private const int SheetThreshold = 12;

            /// <summary>All images on one bitmap: a grid of equal cells (sized to the largest image), wrapped to the panel width. No labels.</summary>
            private void AddSheet(List<(string Label, Bitmap Image)> images)
            {
                int zoom = (int)Zoom(new Size(images.Max(i => i.Image.Width), images.Max(i => i.Image.Height)), 2f);
                const int pad = 4;
                int cellW = images.Max(i => i.Image.Width) * zoom + pad, cellH = images.Max(i => i.Image.Height) * zoom + pad;
                int columns = Math.Clamp((_images.ClientSize.Width - 30) / cellW, 1, images.Count);
                int rows = (images.Count + columns - 1) / columns;
                // GDI+ bitmaps above ~16k pixels a side fail; a sprite never gets near that, but stay safe.
                rows = Math.Min(rows, 16000 / cellH);
                var sheet = new Bitmap(columns * cellW, rows * cellH);
                using (var g = Graphics.FromImage(sheet))
                {
                    g.Clear(_images.BackColor);
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    using var back = new SolidBrush(Color.FromArgb(40, 40, 48));
                    for (int i = 0; i < Math.Min(images.Count, rows * columns); i++)
                    {
                        var image = images[i].Image;
                        int x = (i % columns) * cellW, y = (i / columns) * cellH;
                        g.FillRectangle(back, x, y, image.Width * zoom, image.Height * zoom);
                        g.DrawImage(image, x, y, image.Width * zoom, image.Height * zoom);
                    }
                }
                var box = new PictureBox { Image = sheet, SizeMode = PictureBoxSizeMode.AutoSize, Margin = new Padding(0, 4, 0, 0) };
                box.Disposed += (_, _) => sheet.Dispose();
                // Label and sheet stacked in one card. A label with a flow break before the sheet made the flow panel give the label's row
                // the sheet's height, so the frames were drawn a whole sheet-height below the label.
                var card = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(6) };
                card.Controls.Add(new Label { Text = $"{images.Count} images", AutoSize = true });
                card.Controls.Add(box);
                _images.Controls.Add(card);
            }

            /// <summary>Draws an unidentified block with the chosen guess (8/4bpp, tiled/linear, width, palette).</summary>
            private Bitmap RenderRaw(byte[] data)
            {
                var palette = _owner.Palette((string)_palette.SelectedItem!);
                bool four = _depth.SelectedIndex == 1, tiled = _layout.SelectedIndex == 0;
                if (four) palette = [.. palette.Skip((int)_bank.Value * 16).Take(16)];
                int width = (int)_width.Value;
                if (tiled)
                {
                    int tileBytes = four ? 32 : 64, tiles = Math.Max(1, (data.Length + tileBytes - 1) / tileBytes);
                    int high = Math.Min(512, (tiles + width - 1) / width);
                    var padded = Pad(data, width * high * tileBytes);
                    return four ? GBA.Render4bppTiled(padded, width, high, palette) : GBA.Render8bppTiled(padded, width, high, palette);
                }
                if (width < 8) width *= 8; // a "tiles" width typed while in linear mode
                int rows = Math.Min(2048, Math.Max(1, (data.Length + width - 1) / width));
                return GBA.Render8bpp(Pad(data, width * rows), width, rows, four ? null : palette);
            }

            /// <summary>
            /// Picks a starting format for an unidentified block. Most of what is left unidentified is a flat 8bpp bitmap the game
            /// draws text and bars onto (the stat card is 208x88), so each width that divides the size evenly is tried and the one whose
            /// rows line up best (most pixels equal to the pixel above) wins. Anything that doesn't line up stays 8bpp tiles, 16 wide.
            /// </summary>
            private void GuessRawFormat(byte[] data)
            {
                int best = 0, tried = 0;
                double bestScore = 0, total = 0;
                for (int width = 8; width <= 240; width += 8)
                {
                    int rows = data.Length / width;
                    if (data.Length % width != 0 || rows < 4 || rows > 512) continue;
                    int same = 0;
                    for (int i = width; i < data.Length; i++) if (data[i] == data[i - width]) same++;
                    double score = (double)same / (data.Length - width);
                    total += score; tried++;
                    if (score > bestScore) { bestScore = score; best = width; }
                }
                // Rows only "line up" if that width clearly beats the others (a detailed picture scores low at every width,
                // but still much higher at its real one), or nearly every pixel matches the one above.
                if (tried == 0 || (bestScore < 0.6 && (bestScore < 0.2 || bestScore < 1.5 * (total / tried)))) best = 0;
                _depth.SelectedIndex = 0;
                _layout.SelectedIndex = best > 0 ? 1 : 0;
                _width.Value = best > 0 ? best : 16;
            }

            private static byte[] Pad(byte[] data, int length) => data.Length >= length ? data : [.. data, .. new byte[length - data.Length]];

            private static string Hex(byte[] data)
            {
                var sb = new StringBuilder();
                int shown = Math.Min(data.Length, 0x2000);
                for (int row = 0; row < shown; row += 16)
                {
                    sb.Append($"{row:X6}  ");
                    for (int i = 0; i < 16; i++) sb.Append(row + i < shown ? $"{data[row + i]:X2} " : "   ");
                    sb.Append(' ');
                    for (int i = 0; i < 16 && row + i < shown; i++) { byte b = data[row + i]; sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.'); }
                    sb.AppendLine();
                }
                if (shown < data.Length) sb.AppendLine($"... {data.Length - shown} more bytes (Export BIN for all of it)");
                return sb.ToString();
            }

            // ---- export / audio ----

            private string BaseName => string.Concat(((_shown ?? _node)?.Name ?? "asset").Split(Path.GetInvalidFileNameChars())).Replace(' ', '_').Replace("__", "_");

            private void ExportPng()
            {
                if (_preview == null) return;
                if (_node?.Kind == AssetKind.Resource && _preview.Raw != null)
                {
                    using var image = RenderRaw(_preview.Raw);
                    SaveOne(image, BaseName);
                    return;
                }
                if (_preview.Images.Count == 1) { SaveOne(_preview.Images[0].Image, BaseName); return; }

                using var folder = new FolderBrowserDialog { Description = $"Folder for the {_preview.Images.Count} images of {(_shown ?? _node)?.Name}" };
                if (folder.ShowDialog(this) != DialogResult.OK) return;
                int n = 0;
                foreach (var (label, image) in _preview.Images)
                {
                    string name = $"{BaseName}_{n++:D3}_{string.Concat(label.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_')}";
                    image.Save(Path.Combine(folder.SelectedPath, name[..Math.Min(name.Length, 120)] + ".png"), ImageFormat.Png);
                }
            }

            private void SaveOne(Bitmap image, string name)
            {
                using var dialog = new SaveFileDialog { Filter = "PNG (*.png)|*.png", FileName = name + ".png" };
                if (dialog.ShowDialog(this) == DialogResult.OK) image.Save(dialog.FileName, ImageFormat.Png);
            }

            private void ExportBin()
            {
                if (_preview?.Raw == null) return;
                string ext = _preview.RawExtension;
                using var dialog = new SaveFileDialog { Filter = $"{ext.ToUpperInvariant()} (*.{ext})|*.{ext}", FileName = $"{BaseName}.{ext}" };
                if (dialog.ShowDialog(this) == DialogResult.OK) File.WriteAllBytes(dialog.FileName, _preview.Raw);
            }

            private void ExportWav()
            {
                if (_preview?.Audio is not { } clip) return;
                using var dialog = new SaveFileDialog { Filter = "WAV (*.wav)|*.wav", FileName = BaseName + ".wav" };
                if (dialog.ShowDialog(this) == DialogResult.OK) File.WriteAllBytes(dialog.FileName, Wav16(clip));
            }

            private void Play()
            {
                if (_preview?.Audio is not { } clip) return;
                _owner.Player.Stop();
                _owner.Player.Load(clip.Pcm, clip.Channels, clip.Rate);
                _owner.Player.Play(0);
            }

            private static byte[] Wav16(AudioClip clip)
            {
                using var ms = new MemoryStream();
                using var w = new BinaryWriter(ms);
                int bytes = clip.Pcm.Length * 2;
                w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
                w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)clip.Channels); w.Write(clip.Rate);
                w.Write(clip.Rate * clip.Channels * 2); w.Write((short)(clip.Channels * 2)); w.Write((short)16);
                w.Write("data"u8); w.Write(bytes);
                foreach (short s in clip.Pcm) w.Write(s);
                return ms.ToArray();
            }
        }
    }
}
