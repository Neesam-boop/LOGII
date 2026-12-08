using System.Media;
using System.Text.RegularExpressions;
using DrGero.Engine;
using DrGero.IO;
using Legacy.Zenkai;

namespace Legacy
{
    /// <summary>
    /// A no-code visual step list for Zenkai scripts: pick actions (Play Animation with live
    /// animated preview, Play Audio with Play SFX button, Set Facing, Story Flag, Spawn Item,
    /// Warp, Wait, Fade, Camera, Go to Step, or any opcode from OpcodeTable) from dropdowns
    /// with zero typing, and generate valid Zenkai code.
    /// </summary>
    internal sealed class VisualScriptBuilder : UserControl
    {
        public event EventHandler? CodeChanged;

        public bool HasUnparsedCode { get; private set; }

        private sealed record NamedId(int Id, string Name)
        {
            public override string ToString() => $"{Id} - {Name}";
        }

        private enum StepKind
        {
            PlayAnimation,
            SetActiveNpc,
            WalkToPosition,
            SetFacing,
            DespawnNpc,
            StoryFlag,
            SpawnItem,
            PlayAudio,
            WarpToMap,
            WaitFrames,
            PlayerVisible,
            FadeScreen,
            Camera,
            GoToStep,
            CustomOpcode,
        }

        private sealed class VisualStep
        {
            public StepKind Kind;
            public int A, B, C, D, E;
            public bool Flag;
            public string OpcodeName = "";
            public int[] Args = Array.Empty<int>();
        }

        private static readonly NamedId[] Poses =
        [
            new(0, "Stand"),
            new(1, "Walk"),
            new(2, "Hurt"),
            new(3, "Death"),
            new(4, "Angry pose"),
            new(5, "Fire Blast"),
            new(6, "Punch Attack Left"),
            new(7, "Punch Attack Right"),
            new(8, "Kick Attack"),
            new(9, "Transformation"),
            new(10, "Empty (10)"),
            new(11, "Pick up item"),
            new(12, "Flying Pose"),
            new(13, "Run Pose"),
            new(14, "Rest Mode"),
            new(15, "Empty (15)"),
            new(16, "Special Move Hold A"),
            new(17, "Game Over pose"),
            new(18, "Ability pose A"),
            new(19, "Ability pose B"),
            new(20, "Flying overworld Pose"),
            new(21, "Transformation off"),
        ];

        private static readonly NamedId[] Directions =
        [
            new(0, "Down"),
            new(1, "Up"),
            new(2, "Left"),
            new(3, "Right"),
        ];

        private static readonly NamedId[] CommonItems =
        [
            new(1, "Senzu Bean"),
            new(2, "+1 STR Capsule"),
            new(3, "+3 STR Capsule"),
            new(4, "+5 STR Capsule"),
            new(5, "+1 POW Capsule"),
            new(6, "+3 POW Capsule"),
            new(7, "+5 POW Capsule"),
            new(8, "+1 END Capsule"),
            new(9, "+3 END Capsule"),
            new(10, "+5 END Capsule"),
            new(11, "Small HP Capsule"),
            new(12, "Medium HP Capsule"),
            new(13, "Large HP Capsule"),
            new(14, "Small EP Capsule"),
            new(15, "Medium EP Capsule"),
            new(16, "Large EP Capsule"),
            new(21, "Herb"),
        ];

        private static readonly OpcodeTable.OpcodeInfo[] AllOpcodes = OpcodeTable.ByIndex
            .Where(o => !OpcodeTable.UnusedInGame.Contains(o.Index) && !o.Name.StartsWith("op_unk", StringComparison.Ordinal))
            .GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        private readonly List<NamedId> _characters = new();
        private readonly List<VisualStep> _steps = new();
        private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly Panel _editorHost = new() { Dock = DockStyle.Bottom, Height = 235, Padding = new Padding(8), BorderStyle = BorderStyle.FixedSingle };
        private readonly Label _banner = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 4), ForeColor = Color.DarkGoldenrod, Visible = false };
        private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 160 };
        private readonly List<Bitmap> _animFrames = new();
        private PictureBox? _animPreviewBox;
        private int _animTick;
        private ROM? _rom;
        private bool _updatingUi;
        private bool _readOnly;

        public VisualScriptBuilder()
        {
            BuildCharacterCatalog();
            _animTimer.Tick += (_, _) => StepAnimPreview();
            Disposed += (_, _) => StopAnimPreview();

            var addBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };
            void AddBtn(string text, Func<VisualStep> factory)
            {
                var btn = new Button { Text = "+ " + text, AutoSize = true, Margin = new Padding(2) };
                btn.Click += (_, _) =>
                {
                    if (_readOnly) return;
                    _steps.Add(factory());
                    RefreshList(_steps.Count - 1);
                    EmitCode();
                };
                addBar.Controls.Add(btn);
            }

            AddBtn("Play Animation", () => new VisualStep { Kind = StepKind.PlayAnimation, A = 132, B = 4, Flag = true });
            AddBtn("Set Active NPC", () => new VisualStep { Kind = StepKind.SetActiveNpc, A = 60 });
            AddBtn("Walk To", () => new VisualStep { Kind = StepKind.WalkToPosition, A = 60, B = 112, C = 144 });
            AddBtn("Set Facing", () => new VisualStep { Kind = StepKind.SetFacing, A = 0, B = 0 });
            AddBtn("Disappear", () => new VisualStep { Kind = StepKind.DespawnNpc, A = 60 });
            AddBtn("Story Flag", () => new VisualStep { Kind = StepKind.StoryFlag, A = 5, B = 0 });
            AddBtn("Spawn Item", () => new VisualStep { Kind = StepKind.SpawnItem, A = 11 });
            AddBtn("Play Audio", () => new VisualStep { Kind = StepKind.PlayAudio, A = 47 });
            AddBtn("Warp Map", () => new VisualStep { Kind = StepKind.WarpToMap, A = 2, B = 1, C = 1, D = 200, E = 160 });
            AddBtn("Wait", () => new VisualStep { Kind = StepKind.WaitFrames, A = 60 });
            AddBtn("Player Show/Hide", () => new VisualStep { Kind = StepKind.PlayerVisible, A = 1 });
            AddBtn("Fade Screen", () => new VisualStep { Kind = StepKind.FadeScreen, A = 0, B = 4 });
            AddBtn("Camera", () => new VisualStep { Kind = StepKind.Camera, A = 0, B = 0, C = 4, Flag = false });
            AddBtn("Go to Step", () => new VisualStep { Kind = StepKind.GoToStep, A = 1 });
            AddBtn("Other Opcode", () => new VisualStep { Kind = StepKind.CustomOpcode, OpcodeName = AllOpcodes[0].Name, Args = new int[Math.Max(0, AllOpcodes[0].Arity)] });

            var moveBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(4) };
            var upBtn = new Button { Text = "Move Up", AutoSize = true };
            var downBtn = new Button { Text = "Move Down", AutoSize = true };
            var delBtn = new Button { Text = "Remove Step", AutoSize = true };
            upBtn.Click += (_, _) => MoveStep(-1);
            downBtn.Click += (_, _) => MoveStep(1);
            delBtn.Click += (_, _) => RemoveStep();
            moveBar.Controls.AddRange(new Control[] { upBtn, downBtn, delBtn });

            _list.SelectedIndexChanged += (_, _) => { if (!_updatingUi) BuildStepEditor(); };

            Controls.Add(_list);
            Controls.Add(_banner);
            Controls.Add(addBar);
            Controls.Add(moveBar);
            Controls.Add(_editorHost);
        }

        private void BuildCharacterCatalog()
        {
            _characters.Add(new NamedId(0, "Active Player / Self"));
            foreach (var kv in RosterTables.OriginalFormNames.OrderBy(k => k.Key))
                _characters.Add(new NamedId(kv.Key, kv.Value));
            for (int id = 1; id <= 160; id++)
            {
                if (RosterTables.OriginalFormNames.ContainsKey(id)) continue;
                _characters.Add(new NamedId(id, $"Character / Sprite #{id}"));
            }
        }

        private string CharName(int id) => _characters.FirstOrDefault(c => c.Id == id)?.Name ?? $"Sprite #{id}";
        private static string PoseName(int id) => Poses.FirstOrDefault(p => p.Id == id)?.Name ?? $"Pose #{id}";
        private static string DirName(int id) => Directions.FirstOrDefault(d => d.Id == id)?.Name ?? $"Dir #{id}";
        private static string ItemName(int id) => CommonItems.FirstOrDefault(i => i.Id == id)?.Name ?? $"Item #{id}";

        private string Describe(VisualStep s) => s.Kind switch
        {
            StepKind.PlayAnimation => $"Play Animation: {CharName(s.A)}  ->  {PoseName(s.B)}" + (s.Flag ? "" : " (no wait)"),
            StepKind.SetActiveNpc => $"Set Active NPC: {CharName(s.A)}",
            StepKind.WalkToPosition => $"Walk To: {CharName(s.A)}  ->  ({s.B}, {s.C})",
            StepKind.SetFacing => $"Set Facing: {CharName(s.A)}  ->  {DirName(s.B)}",
            StepKind.DespawnNpc => $"Disappear Character: {CharName(s.A)}",
            StepKind.StoryFlag => s.B switch
            {
                0 => $"Set Story Flag {s.A}",
                1 => $"Clear Story Flag {s.A}",
                2 => $"Condition: Story Flag {s.A} is SET",
                _ => $"Condition: Story Flag {s.A} is NOT set",
            },
            StepKind.SpawnItem => $"Spawn Item: {ItemName(s.A)}",
            StepKind.PlayAudio => $"Play Audio: Sound #{s.A}",
            StepKind.WarpToMap => $"Warp to Zone {s.A} Area {s.B} v{s.C} at ({s.D}, {s.E})",
            StepKind.WaitFrames => $"Wait {s.A} frames (~{s.A / 60.0:0.0}s)",
            StepKind.PlayerVisible => s.A != 0 ? "Show Player" : "Hide Player",
            StepKind.FadeScreen => (s.A switch { 1 => "Fade From White", 2 => "Fade To White", 3 => "White Fade Out", _ => "Fade Out" }) + $" (speed {s.B})",
            StepKind.Camera => s.Flag ? $"Pan Camera to ({s.A}, {s.B}) speed {s.C}" : $"Center Camera on {CharName(s.A)}",
            StepKind.GoToStep => $"Go to Dialogue Step {s.A}",
            StepKind.CustomOpcode => $"{s.OpcodeName}({string.Join(", ", s.Args)})",
            _ => s.Kind.ToString(),
        };

        private void MoveStep(int delta)
        {
            if (_readOnly) return;
            int i = _list.SelectedIndex;
            int j = i + delta;
            if (i < 0 || j < 0 || j >= _steps.Count) return;
            (_steps[i], _steps[j]) = (_steps[j], _steps[i]);
            RefreshList(j);
            EmitCode();
        }

        private void RemoveStep()
        {
            if (_readOnly) return;
            int i = _list.SelectedIndex;
            if (i < 0 || i >= _steps.Count) return;
            _steps.RemoveAt(i);
            RefreshList(Math.Min(i, _steps.Count - 1));
            EmitCode();
        }

        private void RefreshList(int selectIdx)
        {
            _updatingUi = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            for (int i = 0; i < _steps.Count; i++)
                _list.Items.Add($"{i + 1}. {Describe(_steps[i])}");
            _list.EndUpdate();
            if (selectIdx >= 0 && selectIdx < _list.Items.Count)
                _list.SelectedIndex = selectIdx;
            _updatingUi = false;
            BuildStepEditor();
        }

        private void EmitCode()
        {
            HasUnparsedCode = false;
            _banner.Visible = false;
            CodeChanged?.Invoke(this, EventArgs.Empty);
        }

        public string GenerateCode()
        {
            var lines = new List<string>();
            foreach (var s in _steps)
            {
                switch (s.Kind)
                {
                    case StepKind.PlayAnimation:
                        string fn = s.Flag ? "SetEntityAnimation" : "SetEntityAnimationNoWait";
                        lines.Add($"{fn}({s.A}, {s.B}); // {CharName(s.A)} - {PoseName(s.B)}");
                        break;
                    case StepKind.SetActiveNpc:
                        lines.Add($"SetActiveEntity({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.WalkToPosition:
                        lines.Add($"WalkToPosition({s.A}, {s.B}, {s.C}); // {CharName(s.A)}");
                        break;
                    case StepKind.SetFacing:
                        lines.Add($"SetEntityFacing({s.A}, {s.B}); // {CharName(s.A)} - {DirName(s.B)}");
                        break;
                    case StepKind.DespawnNpc:
                        lines.Add($"DespawnEntity({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.StoryFlag:
                        if (s.B == 0) lines.Add($"SetStoryFlag({s.A});");
                        else if (s.B == 1) lines.Add($"ClearStoryFlag({s.A});");
                        else if (s.B == 2) lines.Add($"StackTestStoryFlag({s.A});");
                        else lines.Add($"StackTestStoryFlagNot({s.A});");
                        break;
                    case StepKind.SpawnItem:
                        lines.Add($"SpawnItem({s.A}); // {ItemName(s.A)}");
                        break;
                    case StepKind.PlayAudio:
                        lines.Add($"PlayAudio({s.A});");
                        break;
                    case StepKind.WarpToMap:
                        lines.Add($"LoadMapWithEntities({s.A}, {s.B}, {s.C}, {s.D}, {s.E});");
                        break;
                    case StepKind.WaitFrames:
                        lines.Add($"WaitFrames({s.A});");
                        break;
                    case StepKind.PlayerVisible:
                        lines.Add($"SetPlayerVisible({s.A});");
                        break;
                    case StepKind.FadeScreen:
                        string fadeFn = s.A switch { 1 => "FadeFromWhite", 2 => "FadeToWhite", 3 => "WhiteFadeOut", _ => "FadeOut" };
                        lines.Add($"{fadeFn}({s.B});");
                        break;
                    case StepKind.Camera:
                        if (s.Flag) lines.Add($"PanCameraToPosition({s.A}, {s.B}, {s.C});");
                        else lines.Add($"CenterCameraOnChar({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.GoToStep:
                        lines.Add($"return {s.A};");
                        break;
                    case StepKind.CustomOpcode:
                        lines.Add($"{s.OpcodeName}({string.Join(", ", s.Args)});");
                        break;
                }
            }
            return string.Join("\r\n", lines);
        }

        public void LoadFromCode(string code, byte[]? romBytes, bool readOnly)
        {
            _rom = romBytes != null ? ROM.FromBytes(romBytes) : null;
            _readOnly = readOnly;
            _steps.Clear();
            HasUnparsedCode = false;

            foreach (var rawLine in (code ?? "").Split('\n'))
            {
                string line = Regex.Replace(rawLine, @"//.*$", "").Trim();
                if (line.Length == 0) continue;

                var retM = Regex.Match(line, @"^return\s+(\d+)\s*;$");
                if (retM.Success)
                {
                    _steps.Add(new VisualStep { Kind = StepKind.GoToStep, A = int.Parse(retM.Groups[1].Value) });
                    continue;
                }

                var callM = Regex.Match(line, @"^([A-Za-z_][A-Za-z0-9_]*)\s*\(([^)]*)\)\s*;$");
                if (!callM.Success) { HasUnparsedCode = true; continue; }

                string name = callM.Groups[1].Value;
                var argsRaw = callM.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                int[] args = new int[argsRaw.Length];
                bool allInts = true;
                for (int i = 0; i < argsRaw.Length; i++)
                    if (!int.TryParse(argsRaw[i], out args[i])) { allInts = false; break; }
                if (!allInts) { HasUnparsedCode = true; continue; }

                VisualStep? parsed = (name, args.Length) switch
                {
                    ("SetEntityAnimation", 2) => new VisualStep { Kind = StepKind.PlayAnimation, A = args[0], B = args[1], Flag = true },
                    ("SetEntityAnimationNoWait", 2) => new VisualStep { Kind = StepKind.PlayAnimation, A = args[0], B = args[1], Flag = false },
                    ("SetActiveEntity", 1) => new VisualStep { Kind = StepKind.SetActiveNpc, A = args[0] },
                    ("WalkToPosition", 3) => new VisualStep { Kind = StepKind.WalkToPosition, A = args[0], B = args[1], C = args[2] },
                    ("SetEntityFacing", 2) => new VisualStep { Kind = StepKind.SetFacing, A = args[0], B = args[1] },
                    ("DespawnEntity", 1) => new VisualStep { Kind = StepKind.DespawnNpc, A = args[0] },
                    ("SetStoryFlag", 1) => new VisualStep { Kind = StepKind.StoryFlag, A = args[0], B = 0 },
                    ("ClearStoryFlag", 1) => new VisualStep { Kind = StepKind.StoryFlag, A = args[0], B = 1 },
                    ("StackTestStoryFlag", 1) => new VisualStep { Kind = StepKind.StoryFlag, A = args[0], B = 2 },
                    ("StackTestStoryFlagNot", 1) => new VisualStep { Kind = StepKind.StoryFlag, A = args[0], B = 3 },
                    ("SpawnItem", >= 1) => new VisualStep { Kind = StepKind.SpawnItem, A = args[0] },
                    ("PlayAudio", 1) => new VisualStep { Kind = StepKind.PlayAudio, A = args[0] },
                    ("LoadMapWithEntities", 5) => new VisualStep { Kind = StepKind.WarpToMap, A = args[0], B = args[1], C = args[2], D = args[3], E = args[4] },
                    ("WaitFrames", 1) => new VisualStep { Kind = StepKind.WaitFrames, A = args[0] },
                    ("SetPlayerVisible", 1) => new VisualStep { Kind = StepKind.PlayerVisible, A = args[0] },
                    ("FadeOut", 1) => new VisualStep { Kind = StepKind.FadeScreen, A = 0, B = args[0] },
                    ("FadeFromWhite", 1) => new VisualStep { Kind = StepKind.FadeScreen, A = 1, B = args[0] },
                    ("FadeToWhite", 1) => new VisualStep { Kind = StepKind.FadeScreen, A = 2, B = args[0] },
                    ("WhiteFadeOut", 1) => new VisualStep { Kind = StepKind.FadeScreen, A = 3, B = args[0] },
                    ("CenterCameraOnChar", 1) => new VisualStep { Kind = StepKind.Camera, A = args[0], Flag = false },
                    ("PanCameraToPosition", 3) => new VisualStep { Kind = StepKind.Camera, A = args[0], B = args[1], C = args[2], Flag = true },
                    _ => OpcodeTable.NameMap.TryGetValue(name, out var op)
                        ? new VisualStep { Kind = StepKind.CustomOpcode, OpcodeName = op.Name, Args = args }
                        : null,
                };

                if (parsed != null) _steps.Add(parsed);
                else HasUnparsedCode = true;
            }

            if (HasUnparsedCode)
            {
                _banner.Text = "Note: This script contains advanced logic (if/else or labels). Edit it in 'Zenkai Code', or adding steps here will replace it.";
                _banner.Visible = true;
            }
            else
            {
                _banner.Visible = false;
            }

            RefreshList(_steps.Count > 0 ? 0 : -1);
        }

        private void StopAnimPreview()
        {
            _animTimer.Stop();
            _animPreviewBox = null;
            foreach (var bmp in _animFrames) bmp.Dispose();
            _animFrames.Clear();
        }

        private void StartAnimPreview(int spriteId, int poseId, PictureBox box, int? dirSlot = null)
        {
            StopAnimPreview();
            if (_rom == null || spriteId <= 0 || poseId < 0) return;
            try
            {
                int groupOff = FrameImport.FirstGroup + poseId * FrameImport.GroupSize;
                int slot = dirSlot is >= 0 and <= 3 && FrameImport.SlotFrameCount(_rom, spriteId, groupOff + dirSlot.Value * 4) > 0 ? dirSlot.Value : Enumerable.Range(0, 4).FirstOrDefault(i => FrameImport.SlotFrameCount(_rom, spriteId, groupOff + i * 4) > 0);
                int count = FrameImport.SlotFrameCount(_rom, spriteId, groupOff + slot * 4);
                for (int f = 0; f < count; f++)
                {
                    if (FrameImport.RenderSlot(_rom, spriteId, groupOff + slot * 4, f) is { } bmp)
                        _animFrames.Add(bmp);
                }
            }
            catch { }

            if (_animFrames.Count == 0) return;
            _animPreviewBox = box;
            _animTick = 0;
            box.Image = _animFrames[0];
            if (_animFrames.Count > 1) _animTimer.Start();
        }

        private void StepAnimPreview()
        {
            if (_animPreviewBox == null || _animFrames.Count <= 1 || !Visible) { _animTimer.Stop(); return; }
            _animTick = (_animTick + 1) % _animFrames.Count;
            _animPreviewBox.Image = _animFrames[_animTick];
        }

        private void PlaySfx(int sfxId)
        {
            if (_rom == null || !AudioTables.IsSupported(_rom))
            {
                MessageBox.Show("SFX playback requires a loaded US (ALFE) ROM.", "Play Audio", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (sfxId < 0 || sfxId >= AudioTables.SfxCount)
            {
                MessageBox.Show($"SFX ID {sfxId} is outside the SFX table (0..{AudioTables.SfxCount - 1}).", "Play Audio", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                var s = AudioTables.ReadSfx(_rom, sfxId);
                byte[] pcm = AudioTables.ReadPcm(_rom, s.Data, s.Length);
                if (pcm.Length == 0 || s.Rate <= 0)
                {
                    MessageBox.Show($"SFX #{sfxId} has no playable PCM data.", "Play Audio", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                // Wrap signed 8-bit GBA PCM into an unsigned 8-bit WAV stream for SoundPlayer.
                using var ms = new MemoryStream(44 + pcm.Length);
                using var bw = new BinaryWriter(ms);
                bw.Write("RIFF"u8);
                bw.Write(36 + pcm.Length);
                bw.Write("WAVEfmt "u8);
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)1); // mono
                bw.Write(s.Rate);
                bw.Write(s.Rate);
                bw.Write((short)1);
                bw.Write((short)8);
                bw.Write("data"u8);
                bw.Write(pcm.Length);
                for (int i = 0; i < pcm.Length; i++)
                    bw.Write((byte)((sbyte)pcm[i] + 128));
                bw.Flush();
                ms.Position = 0;
                using var player = new SoundPlayer(ms);
                player.Play();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not play SFX #{sfxId}: {ex.Message}", "Play Audio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void BuildStepEditor()
        {
            StopAnimPreview();
            _editorHost.Controls.Clear();
            int idx = _list.SelectedIndex;
            if (idx < 0 || idx >= _steps.Count)
            {
                _editorHost.Controls.Add(new Label { Text = "Click any '+ ...' button above to add a step with dropdowns (zero typing).", Dock = DockStyle.Fill, ForeColor = Color.DimGray });
                return;
            }

            var s = _steps[idx];
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

            void AddRow(string label, params Control[] cs)
            {
                var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
                r.Controls.Add(new Label { Text = label, Width = 115, Margin = new Padding(0, 5, 4, 0) });
                r.Controls.AddRange(cs);
                flow.Controls.Add(r);
            }

            ComboBox CharCombo(int selectedId, Action<int> onChange)
            {
                var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Enabled = !_readOnly };
                cb.Items.AddRange(_characters.ToArray());
                cb.SelectedItem = _characters.FirstOrDefault(c => c.Id == selectedId) ?? _characters[0];
                cb.SelectedIndexChanged += (_, _) => { if (cb.SelectedItem is NamedId n) { onChange(n.Id); RefreshList(idx); EmitCode(); } };
                return cb;
            }

            ComboBox ListCombo(NamedId[] items, int selectedId, Action<int> onChange)
            {
                var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Enabled = !_readOnly };
                cb.Items.AddRange(items);
                cb.SelectedItem = items.FirstOrDefault(x => x.Id == selectedId) ?? items[0];
                cb.SelectedIndexChanged += (_, _) => { if (cb.SelectedItem is NamedId n) { onChange(n.Id); RefreshList(idx); EmitCode(); } };
                return cb;
            }

            NumericUpDown Num(int val, int min, int max, Action<int> onChange)
            {
                var nud = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max), Width = 90, Enabled = !_readOnly };
                nud.ValueChanged += (_, _) => { onChange((int)nud.Value); RefreshList(idx); EmitCode(); };
                return nud;
            }

            switch (s.Kind)
            {
                case StepKind.PlayAnimation:
                    var previewPic = new PictureBox
                    {
                        Width = 72, Height = 72, BorderStyle = BorderStyle.FixedSingle,
                        BackColor = Color.FromArgb(30, 30, 34), SizeMode = PictureBoxSizeMode.Zoom,
                        Margin = new Padding(8, 2, 2, 2),
                    };
                    var outer = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                    var leftCols = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };

                    void AddInnerRow(string lbl, Control c)
                    {
                        var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
                        r.Controls.Add(new Label { Text = lbl, Width = 95, Margin = new Padding(0, 5, 4, 0) });
                        r.Controls.Add(c);
                        leftCols.Controls.Add(r);
                    }
                    AddInnerRow("Character:", CharCombo(s.A, v => s.A = v));
                    AddInnerRow("Pose:", ListCombo(Poses, s.B, v => s.B = v));
                    var waitChk = new CheckBox { Text = "Wait for animation to finish", Checked = s.Flag, AutoSize = true, Enabled = !_readOnly };
                    waitChk.CheckedChanged += (_, _) => { s.Flag = waitChk.Checked; RefreshList(idx); EmitCode(); };
                    leftCols.Controls.Add(waitChk);

                    outer.Controls.Add(leftCols);
                    outer.Controls.Add(previewPic);
                    flow.Controls.Add(outer);
                    StartAnimPreview(s.A, s.B, previewPic);
                    break;

                case StepKind.SetActiveNpc:
                case StepKind.DespawnNpc:
                case StepKind.WalkToPosition:
                case StepKind.SetFacing:
                    {
                        var charPic = new PictureBox
                        {
                            Width = 72, Height = 72, BorderStyle = BorderStyle.FixedSingle,
                            BackColor = Color.FromArgb(30, 30, 34), SizeMode = PictureBoxSizeMode.Zoom,
                            Margin = new Padding(8, 2, 2, 2),
                        };
                        var outerC = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                        var leftC = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                        void AddRowC(string lbl, Control c)
                        {
                            var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
                            r.Controls.Add(new Label { Text = lbl, Width = 95, Margin = new Padding(0, 5, 4, 0) });
                            r.Controls.Add(c);
                            leftC.Controls.Add(r);
                        }
                        AddRowC("Character:", CharCombo(s.A, v => s.A = v));
                        if (s.Kind == StepKind.SetFacing)
                            AddRowC("Direction:", ListCombo(Directions, s.B, v => s.B = v));
                        else if (s.Kind == StepKind.WalkToPosition)
                        {
                            AddRowC("Target X:", Num(s.B, 0, 2048, v => s.B = v));
                            AddRowC("Target Y:", Num(s.C, 0, 2048, v => s.C = v));
                        }
                        outerC.Controls.Add(leftC);
                        outerC.Controls.Add(charPic);
                        flow.Controls.Add(outerC);
                        StartAnimPreview(s.A, s.Kind == StepKind.WalkToPosition ? 1 : 0, charPic, s.Kind == StepKind.SetFacing ? s.B : null);
                        break;
                    }

                case StepKind.StoryFlag:
                    var flagMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Enabled = !_readOnly };
                    flagMode.Items.AddRange(new object[] { "Set Story Flag", "Clear Story Flag", "Condition: Flag is SET", "Condition: Flag is NOT set" });
                    flagMode.SelectedIndex = Math.Clamp(s.B, 0, 3);
                    flagMode.SelectedIndexChanged += (_, _) => { s.B = flagMode.SelectedIndex; RefreshList(idx); EmitCode(); };
                    AddRow("Action:", flagMode);
                    AddRow("Flag #:", Num(s.A, 0, 407, v => s.A = v));
                    break;

                case StepKind.SpawnItem:
                    AddRow("Item:", ListCombo(CommonItems, s.A, v => s.A = v));
                    AddRow("Or Item ID:", Num(s.A, 0, 255, v => s.A = v));
                    break;

                case StepKind.PlayAudio:
                    var playSfxBtn = new Button { Text = "Play SFX", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
                    playSfxBtn.Click += (_, _) => PlaySfx(s.A);
                    AddRow("Audio / SFX ID:", Num(s.A, 0, 255, v => s.A = v), playSfxBtn);
                    break;

                case StepKind.WarpToMap:
                    AddRow("Zone:", Num(s.A, 0, 254, v => s.A = v));
                    AddRow("Area:", Num(s.B, 0, 255, v => s.B = v));
                    AddRow("Variation:", Num(s.C, 1, 16, v => s.C = v));
                    AddRow("Spawn X:", Num(s.D, 0, 2048, v => s.D = v));
                    AddRow("Spawn Y:", Num(s.E, 0, 2048, v => s.E = v));
                    break;

                case StepKind.WaitFrames:
                    AddRow("Frames (60=1s):", Num(s.A, 1, 3600, v => s.A = v));
                    break;

                case StepKind.PlayerVisible:
                    var visCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Enabled = !_readOnly };
                    visCombo.Items.AddRange(new object[] { "Hide Player (0)", "Show Player (1)" });
                    visCombo.SelectedIndex = s.A != 0 ? 1 : 0;
                    visCombo.SelectedIndexChanged += (_, _) => { s.A = visCombo.SelectedIndex; RefreshList(idx); EmitCode(); };
                    AddRow("Visibility:", visCombo);
                    break;

                case StepKind.FadeScreen:
                    var fadeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, Enabled = !_readOnly };
                    fadeCombo.Items.AddRange(new object[] { "Fade Out (Black)", "Fade From White", "Fade To White", "White Fade Out" });
                    fadeCombo.SelectedIndex = Math.Clamp(s.A, 0, 3);
                    fadeCombo.SelectedIndexChanged += (_, _) => { s.A = fadeCombo.SelectedIndex; RefreshList(idx); EmitCode(); };
                    AddRow("Effect:", fadeCombo);
                    AddRow("Speed:", Num(s.B, 1, 32, v => s.B = v));
                    break;

                case StepKind.Camera:
                    var camMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, Enabled = !_readOnly };
                    camMode.Items.AddRange(new object[] { "Center on Character", "Pan to Position (X, Y)" });
                    camMode.SelectedIndex = s.Flag ? 1 : 0;
                    camMode.SelectedIndexChanged += (_, _) => { s.Flag = camMode.SelectedIndex == 1; RefreshList(idx); EmitCode(); };
                    AddRow("Camera Mode:", camMode);
                    if (s.Flag)
                    {
                        AddRow("Target X:", Num(s.A, 0, 2048, v => s.A = v));
                        AddRow("Target Y:", Num(s.B, 0, 2048, v => s.B = v));
                        AddRow("Speed:", Num(s.C, 1, 32, v => s.C = v));
                    }
                    else
                    {
                        AddRow("Character:", CharCombo(s.A, v => s.A = v));
                    }
                    break;

                case StepKind.GoToStep:
                    AddRow("Dialogue Step #:", Num(s.A, 0, 255, v => s.A = v));
                    break;

                case StepKind.CustomOpcode:
                    var opCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Enabled = !_readOnly };
                    foreach (var op in AllOpcodes) opCombo.Items.Add(op.Name);
                    int opIdx = Array.FindIndex(AllOpcodes, o => string.Equals(o.Name, s.OpcodeName, StringComparison.OrdinalIgnoreCase));
                    opCombo.SelectedIndex = Math.Max(0, opIdx);
                    opCombo.SelectedIndexChanged += (_, _) =>
                    {
                        var chosen = AllOpcodes[opCombo.SelectedIndex];
                        s.OpcodeName = chosen.Name;
                        s.Args = new int[Math.Max(0, chosen.Arity)];
                        RefreshList(idx);
                        EmitCode();
                    };
                    AddRow("Opcode:", opCombo);
                    for (int a = 0; a < s.Args.Length; a++)
                    {
                        int argIndex = a;
                        AddRow($"Arg {a + 1}:", Num(s.Args[a], -32768, 65535, v => s.Args[argIndex] = v));
                    }
                    break;
            }

            _editorHost.Controls.Add(flow);
        }
    }
}
