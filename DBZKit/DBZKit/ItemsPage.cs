using System.Drawing.Imaging;
using DrGero;
using DrGero.Engine;
using DrGero.IO;
using DrGero.Rendering;

namespace DBZKit
{
    /// <summary>
    /// Gameplay > Items: every item's name, description, how many you can carry, whether it goes into the bag, what using it does,
    /// which enemies drop it, importing/exporting item pictures, and adding/deleting items. See DrGero.Engine.Items.
    /// </summary>
    internal sealed class ItemsPage : SessionPage
    {
        private sealed record UseChoice(uint Fn, string Text) { public override string ToString() => Text; }
        private sealed record SlotChoice(Items.SpriteSlot Slot, int Offset, string Text) { public override string ToString() => Text; }

        private static readonly SlotChoice[] SlotChoices =
        [
            new(Items.SpriteSlot.All, 0, "All (main icon)"),
            new(Items.SpriteSlot.MapSprite, 0x14, "Map sprite (+0x14)"),
            new(Items.SpriteSlot.BouncingSprite, 0x24, "Bouncing sprite (+0x24)"),
            new(Items.SpriteSlot.MenuOverlay, 0x28, "Menu overlay (+0x28, 16x16)"),
            new(Items.SpriteSlot.MenuPicture, 0x2C, "Menu picture (+0x2C, 32x32)"),
        ];

        private readonly ListView _list = NewList();
        private readonly ImageList _icons = new() { ImageSize = new Size(32, 32), ColorDepth = ColorDepth.Depth32Bit };
        private readonly TextBox _name = new() { Width = 300 };
        private readonly TextBox _desc = new() { Multiline = true, AcceptsReturn = true, Width = 420, Height = 70 };
        private readonly NumericUpDown _max = Num(255, 1);
        private readonly CheckBox _stored = new() { Text = "Goes into the bag (untick: used the moment it's picked up)", AutoSize = true };
        private readonly CheckBox _holdUp = new() { Text = "Hold it up when picked up", AutoSize = true };
        private readonly ComboBox _use = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        private readonly Label _effectLabel = new() { Text = "Effect amount", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 2), Visible = false };
        private readonly NumericUpDown _effectAmount = new() { Minimum = 1, Maximum = 255, Width = 80, Visible = false };
        private readonly Label _droppedBy = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, UseMnemonic = false };
        private readonly PictureBox _pic = new() { Width = 64, Height = 64, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle };
        private readonly ComboBox _slot = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
        private readonly Button _importPic = new() { Text = "Import picture...", AutoSize = true, Enabled = false };
        private readonly Button _exportPic = new() { Text = "Export picture...", AutoSize = true, Enabled = false };
        private readonly Button _delete = new() { Text = "Delete", AutoSize = true, Enabled = false };
        private readonly Label _title = new() { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), UseMnemonic = false, Margin = new Padding(3, 6, 3, 2) };
        private List<Items.Item> _items = [];
        private Dictionary<int, List<string>> _drops = [];
        private int _id = -1;
        private bool _filling;

        public ItemsPage(EditSession session) : base(session)
        {
            Text = "Items";
            _list.Columns.Add("Item", 190); _list.Columns.Add("Carry", 50); _list.Columns.Add("When used", 210);
            _list.SmallImageList = _icons;
            _list.SelectedIndexChanged += (_, _) => { if (!_filling && _list.SelectedItems.Count == 1) { Flush(); Show((int)_list.SelectedItems[0].Tag!); } };

            var addNew = new Button { Text = "Add item...", AutoSize = true };
            addNew.Click += (_, _) => AddNewItemDialog();
            var copy = new Button { Text = "Duplicate", AutoSize = true };
            copy.Click += (_, _) => AddItem();
            _delete.Click += (_, _) => DeleteItem();
            var exportAll = new Button { Text = "Export all pictures...", AutoSize = true };
            exportAll.Click += (_, _) => ExportAllPictures();
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
            bar.Controls.AddRange([addNew, copy, _delete, exportAll]);
            var left = new Panel { Dock = DockStyle.Left, Width = 490, Padding = new Padding(6) };
            left.Controls.Add(_list); left.Controls.Add(bar);

            _slot.Items.AddRange([.. SlotChoices]);
            _slot.SelectedIndex = 0;
            _slot.SelectedIndexChanged += (_, _) => UpdatePreview();
            _importPic.Click += (_, _) => ImportPicture();
            _exportPic.Click += (_, _) => ExportPicture();

            var picControls = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 2, 0, 0) };
            picControls.Controls.AddRange([_slot, _importPic, _exportPic]);
            var titleAndPic = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            titleAndPic.Controls.AddRange([_title, picControls]);
            var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            head.Controls.AddRange([_pic, titleAndPic]);

            var form = Form2();
            Row(form, "Name", _name);
            Row(form, "Description", _desc);
            Row(form, "Most you can carry", _max);
            Row(form, "", _stored);
            Row(form, "", _holdUp);
            Row(form, "When used from the menu", _use);
            form.Controls.Add(_effectLabel, 0, form.RowCount);
            form.Controls.Add(_effectAmount, 1, form.RowCount++);
            _name.TextChanged += (_, _) => Edited("name");
            _desc.TextChanged += (_, _) => Edited("desc");
            foreach (var c in new Control[] { _max, _stored, _holdUp, _use, _effectAmount })
                switch (c)
                {
                    case NumericUpDown n: n.ValueChanged += (_, _) => Edited("fields"); break;
                    case CheckBox b: b.CheckedChanged += (_, _) => Edited("fields"); break;
                    case ComboBox x: x.SelectedIndexChanged += (_, _) => Edited("fields"); break;
                }

            var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12, 4, 6, 6) };
            right.Controls.AddRange([head, form, Heading("Dropped by"), _droppedBy,
                Note("Saved into the working ROM as you type. What an item does when used is the game's code for that item: a new item can heal fully " +
                     "like a Senzu Bean, or be a key item (can't be used); the stat and HP/EP effects only work for the items they were made for. " +
                     $"The game has room for {Items.MaxCount} items in the save file. Enemies' drops are set on the Enemies page; give items in scripts with " +
                     "Zenkai PickUpItem. Pictures use the OBJ palette (PNGs are matched automatically; 16x16 or 32x32 recommended).", 560)]);
            Body.Controls.Add(right); Body.Controls.Add(left);
        }

        protected override string? Unsupported(ROM rom) => Items.IsSupported(rom) && GameText.IsSupported(rom) ? null : "The item editor needs the US ROM (ALFE).";

        protected override void Fill()
        {
            _items = Items.ReadAll(Rom!);
            // Which enemy types drop each item (from their drop scripts).
            _drops = [];
            var maps = MapTable.ReadEntries(Rom!);
            for (int s = 0, n = EnemyStats.Count(Rom!, Profile!); s < n; s++)
            {
                if (EnemyStats.IsEmpty(Rom!, Profile!, s)) continue;
                var (rows, _, _, total) = Drops.ForType(Rom!, maps, s);
                if (rows == null || total == 0) continue;
                string who = EnemyStats.Read(Rom!, Profile!, s) is { } e ? EnemyStats.Name(Rom!, Profile!, e) ?? $"Enemy {s}" : $"Enemy {s}";
                foreach (var r in rows.Where(r => r.Item >= 0))
                {
                    if (!_drops.TryGetValue(r.Item, out var l)) _drops[r.Item] = l = [];
                    string text = $"{who} (#{s}) {r.Chance}%";
                    if (!l.Contains(text)) l.Add(text);
                }
            }
            _filling = true;
            _list.BeginUpdate();
            _list.Items.Clear(); _icons.Images.Clear();
            foreach (var it in _items)
            {
                _icons.Images.Add(Fit(ItemIconReader.GetIcon(Rom!, Profile!, it.Id), new Size(32, 32)));
                _list.Items.Add(new ListViewItem([$"{it.Id} {it.Name}", it.Max.ToString(), Items.UseText(it.OnUse)], it.Id) { Tag = it.Id, Selected = it.Id == _id });
            }
            _list.EndUpdate();
            _filling = false;
            Status.ForeColor = SystemColors.GrayText;
            Status.Text = $"{_items.Count} of {Items.MaxCount} items.";
            if (_id >= 0 && _id < _items.Count) Show(_id);
            else
            {
                _importPic.Enabled = false;
                _exportPic.Enabled = false;
                _delete.Enabled = false;
            }
        }

        private void Show(int id)
        {
            _id = id;
            var it = _items[id];
            _filling = true;
            _title.Text = $"Item {id}: {it.Name}";
            UpdatePreview();
            _name.Text = it.Name;
            _desc.Text = it.Description.Replace("\n", Environment.NewLine);
            _max.Value = Math.Clamp(it.Max, 1, 255);
            _stored.Checked = it.Stored; _holdUp.Checked = it.HoldUp;
            _use.Items.Clear();
            uint[] stockUses =
            [
                0,
                Items.SenzuUse,
                0x0800F593, // Restores some HP (items 11-13, 21)
                0x0800F639, // Restores some EP (items 14-16)
                0x0800F45B, // Raises STR (items 2-4)
                0x0800F4C3, // Raises POW (items 5-7)
                0x0800F52B, // Raises END (items 8-10)
                0x0800F73D, // Opens the world map (Golden Capsule)
                0x0800F72D, // Plays music (Album)
            ];
            var choices = stockUses.Select(fn => new UseChoice(fn, Items.UseText(fn))).ToList();
            if (!stockUses.Contains(it.OnUse))
                choices.Insert(0, new UseChoice(it.OnUse, Items.UseText(it.OnUse) + $" (0x{it.OnUse:X8})"));
            _use.Items.AddRange([.. choices]);
            _use.SelectedItem = choices.First(c => c.Fn == it.OnUse);
            var eff = Items.ReadEffectAmount(Rom, id, it.OnUse);
            _effectLabel.Visible = _effectAmount.Visible = eff != null;
            if (eff is { } ef)
            {
                _effectLabel.Text = ef.Label;
                _effectAmount.Minimum = ef.Min;
                _effectAmount.Maximum = ef.Max;
                _effectAmount.Value = Math.Clamp(ef.Value, ef.Min, ef.Max);
            }
            _importPic.Enabled = true;
            _exportPic.Enabled = true;
            _delete.Enabled = id == _items.Count - 1 && id >= Items.OriginalCount;
            _droppedBy.Text = _drops.TryGetValue(id, out var d) ? string.Join(", ", d.Take(12)) + (d.Count > 12 ? $" and {d.Count - 12} more" : "") : "No enemy drops it.";
            _filling = false;
        }

        private SlotChoice SelectedSlot => _slot.SelectedItem as SlotChoice ?? SlotChoices[0];

        private void UpdatePreview()
        {
            if (Rom == null || Profile == null || _id < 0 || _id >= _items.Count) { _pic.Image = null; return; }
            var slot = SelectedSlot;
            _pic.Image = slot.Slot == Items.SpriteSlot.All
                ? ItemIconReader.GetIcon(Rom, Profile, _id)
                : ItemIconReader.GetSlotIcon(Rom, Profile, _id, slot.Offset);
        }

        private void Edited(string what)
        {
            if (_filling || _id < 0) return;
            int id = _id;
            Later("item-" + what, () => Write(id, what));
        }

        private void Write(int id, string what)
        {
            if (Rom == null || id >= Items.Count(Rom)) return;
            var it = Items.Read(Rom, id);
            if (what == "name") GameText.Write(Rom, it.NameText, _name.Text.Trim());
            else if (what == "desc") GameText.Write(Rom, it.DescText, _desc.Text);
            else
            {
                uint onUse = (_use.SelectedItem as UseChoice)?.Fn ?? it.OnUse;
                Items.Write(Rom, it with { Max = (int)_max.Value, Stored = _stored.Checked, HoldUp = _holdUp.Checked, OnUse = onUse });
                if (_effectAmount.Visible) Items.WriteEffectAmount(Rom, id, onUse, (int)_effectAmount.Value);
            }
            _items[id] = Items.Read(Rom, id);
            foreach (ListViewItem li in _list.Items)
                if ((int)li.Tag! == id) { li.SubItems[0].Text = $"{id} {_items[id].Name}"; li.SubItems[1].Text = _items[id].Max.ToString(); li.SubItems[2].Text = Items.UseText(_items[id].OnUse); }
            _title.Text = $"Item {id}: {_items[id].Name}";
            Commit($"item {id} ({_items[id].Name}).");
        }

        private void ImportPicture()
        {
            if (Rom == null || Profile == null || _id < 0) return;
            var slot = SelectedSlot;
            using var open = new OpenFileDialog
            {
                Title = $"Import picture for item {_id} ({_items[_id].Name})",
                Filter = "PNG or BIN|*.png;*.bin|PNG (*.png)|*.png|Raw 8bpp BIN (*.bin)|*.bin",
            };
            if (open.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var (w, h, objIndexed, menuIndexed) = LoadPictureFile(open.FileName, slot.Slot);
                Items.SetSprite(Rom, _id, w, h, objIndexed, slot.Slot, menuIndexed);
                ItemIconReader.ResetCache(Profile);
                if (_id < _icons.Images.Count)
                {
                    _icons.Images[_id] = Fit(ItemIconReader.GetIcon(Rom, Profile, _id), new Size(32, 32));
                    _list.Invalidate();
                }
                UpdatePreview();
                Commit($"updated picture for item {_id} ({_items[_id].Name}).");
            }
            catch (Exception ex)
            {
                Status.ForeColor = Color.DarkRed;
                Status.Text = ex.Message;
            }
        }

        private void ExportPicture()
        {
            if (Rom == null || Profile == null || _id < 0) return;
            var slot = SelectedSlot;
            string safeName = SanitizeFileName(_items[_id].Name);
            using var save = new SaveFileDialog
            {
                Title = $"Export picture for item {_id} ({_items[_id].Name})",
                Filter = "PNG (*.png)|*.png|Raw 8bpp BIN (*.bin)|*.bin",
                FileName = $"item_{_id:D2}_{safeName}.png",
            };
            if (save.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                if (save.FileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                {
                    int off = slot.Offset != 0 ? slot.Offset : FindFirstSpriteOffset(_id);
                    var data = off != 0 ? ItemIconReader.GetSlotData(Rom, _id, off) : null;
                    if (data == null) { Status.ForeColor = Color.DarkRed; Status.Text = "This item has no picture in that slot."; return; }
                    File.WriteAllBytes(save.FileName, data.Value.Pixels);
                }
                else
                {
                    using var bmp = slot.Slot == Items.SpriteSlot.All
                        ? (ItemIconReader.GetIcon(Rom, Profile, _id) is { } icon ? new Bitmap(icon) : null)
                        : ItemIconReader.GetSlotIcon(Rom, Profile, _id, slot.Offset);
                    if (bmp == null) { Status.ForeColor = Color.DarkRed; Status.Text = "This item has no picture in that slot."; return; }
                    bmp.Save(save.FileName, ImageFormat.Png);
                }
                Status.ForeColor = SystemColors.GrayText;
                Status.Text = $"Exported picture for item {_id} ({_items[_id].Name}) to {Path.GetFileName(save.FileName)}.";
            }
            catch (Exception ex)
            {
                Status.ForeColor = Color.DarkRed;
                Status.Text = ex.Message;
            }
        }

        private void ExportAllPictures()
        {
            if (Rom == null || Profile == null || _items.Count == 0) return;
            using var folder = new FolderBrowserDialog { Description = "Choose a folder to export all item pictures as PNG files" };
            if (folder.ShowDialog(this) != DialogResult.OK) return;

            int exported = 0;
            foreach (var it in _items)
            {
                var icon = ItemIconReader.GetIcon(Rom, Profile, it.Id);
                if (icon == null) continue;
                string name = $"item_{it.Id:D2}_{SanitizeFileName(it.Name)}.png";
                icon.Save(Path.Combine(folder.SelectedPath, name), ImageFormat.Png);
                exported++;
            }
            Status.ForeColor = SystemColors.GrayText;
            Status.Text = $"Exported {exported} item picture(s) to {folder.SelectedPath}.";
        }

        private int FindFirstSpriteOffset(int id)
        {
            foreach (int off in new[] { 0x14, 0x24, 0x28, 0x2C })
                if (ItemIconReader.GetSlotData(Rom!, id, off) != null) return off;
            return 0;
        }

        private (int Width, int Height, byte[] ObjIndexed, byte[] MenuIndexed) LoadPictureFile(string path, Items.SpriteSlot slot)
        {
            if (path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                var raw = File.ReadAllBytes(path);
                var (w, h) = raw.Length switch
                {
                    16 * 16 => (16, 16),
                    32 * 32 => (32, 32),
                    32 * 64 => (32, 64),
                    _ => throw new InvalidOperationException($"Raw item BIN must be 256 (16x16), 1024 (32x32), or 2048 (32x64) bytes (got {raw.Length})."),
                };
                return (w, h, raw, raw);
            }

            using var bmp = new Bitmap(path);
            if (bmp.Width <= 0 || bmp.Height <= 0 || bmp.Width > 64 || bmp.Height > 64 || bmp.Width % 8 != 0 || bmp.Height % 8 != 0)
                throw new InvalidOperationException($"Item pictures must be 8-pixel-aligned and at most 64x64 (e.g. 16x16 or 32x32; got {bmp.Width}x{bmp.Height}).");
            if (slot == Items.SpriteSlot.MenuOverlay && (bmp.Width != 16 || bmp.Height != 16))
                throw new InvalidOperationException($"Menu overlay (+0x28) must be 16x16 (got {bmp.Width}x{bmp.Height}).");
            if (slot == Items.SpriteSlot.MenuPicture && (bmp.Width != 32 || bmp.Height != 32))
                throw new InvalidOperationException($"Menu picture (+0x2C) must be 32x32 (got {bmp.Width}x{bmp.Height}).");

            var objIndexed = ImageImport.ToIndices(bmp, ItemIconReader.ReadOBJPalette(Rom!, Profile!), transparentZero: true);
            var menuIndexed = ImageImport.ToIndices(bmp, ItemIconReader.ReadMenuPalette(Rom!, Profile!), transparentZero: true);
            return (bmp.Width, bmp.Height, objIndexed, menuIndexed);
        }

        private static string SanitizeFileName(string name)
        {
            var clean = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim().Replace(' ', '_');
            return clean.Length == 0 ? "item" : clean[..Math.Min(clean.Length, 48)];
        }

        private void AddNewItemDialog()
        {
            if (Rom == null || Profile == null) return;
            Flush();
            if (_items.Count >= Items.MaxCount)
            {
                Status.ForeColor = Color.DarkRed;
                Status.Text = $"The game has room for {Items.MaxCount} items (the inventory is part of the save file).";
                return;
            }

            int defaultTemplate = _id >= 0 && _id < _items.Count ? _id : 0;
            using var dlg = new Form
            {
                Text = "Add new item",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ClientSize = new Size(460, 390),
            };

            var templateBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290 };
            foreach (var it in _items) templateBox.Items.Add($"{it.Id}: {it.Name}");
            templateBox.SelectedIndex = defaultTemplate;

            var nameBox = new TextBox { Width = 290, Text = $"New Item {_items.Count}" };
            var descBox = new TextBox { Multiline = true, AcceptsReturn = true, Width = 290, Height = 64, Text = _items[defaultTemplate].Description.Replace("\n", Environment.NewLine) };
            var maxBox = Num(255, 1);
            maxBox.Value = Math.Clamp(_items[defaultTemplate].Max, 1, 255);
            var storedBox = new CheckBox { Text = "Goes into the bag", AutoSize = true, Checked = _items[defaultTemplate].Stored };
            var holdUpBox = new CheckBox { Text = "Hold it up when picked up", AutoSize = true, Checked = _items[defaultTemplate].HoldUp };
            var useBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290 };
            useBox.Items.AddRange([new UseChoice(0, Items.UseText(0)), new UseChoice(Items.SenzuUse, Items.UseText(Items.SenzuUse))]);
            useBox.SelectedIndex = _items[defaultTemplate].OnUse == Items.SenzuUse ? 1 : 0;

            string? chosenPicPath = null;
            var picPreview = new PictureBox { Width = 48, Height = 48, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, Image = ItemIconReader.GetIcon(Rom, Profile, defaultTemplate) };
            var picBtn = new Button { Text = "Import picture...", AutoSize = true };
            var clearPicBtn = new Button { Text = "Use template", AutoSize = true, Enabled = false };
            picBtn.Click += (_, _) =>
            {
                using var open = new OpenFileDialog { Title = "Choose item picture", Filter = "PNG or BIN|*.png;*.bin" };
                if (open.ShowDialog(dlg) != DialogResult.OK) return;
                try
                {
                    var (w, h, indexed, _) = LoadPictureFile(open.FileName, Items.SpriteSlot.All);
                    chosenPicPath = open.FileName;
                    picPreview.Image = ItemIconReader.RenderIndexed(indexed, w, h, ItemIconReader.ReadOBJPalette(Rom, Profile));
                    clearPicBtn.Enabled = true;
                }
                catch (Exception ex) { MessageBox.Show(dlg, ex.Message, "Invalid picture", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            clearPicBtn.Click += (_, _) =>
            {
                chosenPicPath = null;
                picPreview.Image = ItemIconReader.GetIcon(Rom, Profile, Math.Max(0, templateBox.SelectedIndex));
                clearPicBtn.Enabled = false;
            };
            templateBox.SelectedIndexChanged += (_, _) =>
            {
                int t = Math.Max(0, templateBox.SelectedIndex);
                if (chosenPicPath == null) picPreview.Image = ItemIconReader.GetIcon(Rom, Profile, t);
            };

            var picRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            picRow.Controls.AddRange([picPreview, picBtn, clearPicBtn]);

            var form = Form2();
            form.Dock = DockStyle.Top;
            form.Padding = new Padding(10);
            Row(form, "Copy base from", templateBox);
            Row(form, "Name", nameBox);
            Row(form, "Description", descBox);
            Row(form, "Most you can carry", maxBox);
            Row(form, "", storedBox);
            Row(form, "", holdUpBox);
            Row(form, "When used", useBox);
            Row(form, "Picture", picRow);

            var ok = new Button { Text = "Add item", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(10) };
            buttons.Controls.AddRange([cancel, ok]);

            dlg.AcceptButton = ok;
            dlg.CancelButton = cancel;
            dlg.Controls.Add(form);
            dlg.Controls.Add(buttons);

            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                int templateId = Math.Max(0, templateBox.SelectedIndex);
                int id = Items.Add(Rom, templateId);
                var it = Items.Read(Rom, id);
                string newName = nameBox.Text.Trim();
                GameText.Write(Rom, it.NameText, newName.Length > 0 ? newName : $"New Item {id}");
                GameText.Write(Rom, it.DescText, descBox.Text);
                uint onUse = (useBox.SelectedItem as UseChoice)?.Fn ?? 0;
                Items.Write(Rom, it with { Max = (int)maxBox.Value, Stored = storedBox.Checked, HoldUp = holdUpBox.Checked, OnUse = onUse });

                if (chosenPicPath != null)
                {
                    var (w, h, objIndexed, menuIndexed) = LoadPictureFile(chosenPicPath, Items.SpriteSlot.All);
                    Items.SetSprite(Rom, id, w, h, objIndexed, Items.SpriteSlot.All, menuIndexed);
                }

                ItemIconReader.ResetCache(Profile);
                _id = id;
                Fill();
                foreach (ListViewItem li in _list.Items) if ((int)li.Tag! == id) { li.Selected = true; li.EnsureVisible(); }
                Commit($"Added new item {id} ({_items[id].Name}): give it out with Zenkai PickUpItem({id}), a map pickup in Dragon Radar, or an enemy drop.");
            }
            catch (Exception ex)
            {
                Status.ForeColor = Color.DarkRed;
                Status.Text = ex.Message;
            }
        }

        private void AddItem()
        {
            if (Rom == null) return;
            int copyFrom = _id >= 0 && _id < _items.Count ? _id : 0;
            Flush();
            try
            {
                string from = _items[copyFrom].Name;
                int id = Items.Add(Rom, copyFrom);
                _id = id;
                Fill();
                foreach (ListViewItem li in _list.Items) if ((int)li.Tag! == id) { li.Selected = true; li.EnsureVisible(); }
                Commit($"New item {id}, a copy of {from}: give it out with Zenkai PickUpItem({id}), a map pickup in Dragon Radar, or an enemy drop.");
            }
            catch (InvalidOperationException ex) { Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
        }

        private void DeleteItem()
        {
            if (Rom == null || _id < 0) return;
            if (MessageBox.Show($"Delete item {_id} ({_items[_id].Name})? Scripts, pickups or drops that give it would give nothing.", "Delete item", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { Items.DeleteLast(Rom); _id--; Fill(); Commit("Deleted the last item."); }
            catch (InvalidOperationException ex) { Status.ForeColor = Color.DarkRed; Status.Text = ex.Message; }
        }
    }
}
