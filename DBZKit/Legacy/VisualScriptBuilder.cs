using System.Text.RegularExpressions;
using DrGero.Engine;

namespace Legacy
{
    /// <summary>
    /// A no-code visual step list for Zenkai scripts: pick actions (Play Animation,
    /// Set Facing, Story Flag, Spawn Item, Play Audio, Warp to Map, Wait, Fade, Camera,
    /// Go to Dialogue Step) from dropdowns with zero typing, and generate valid Zenkai code.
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
            SetFacing,
            StoryFlag,
            SpawnItem,
            PlayAudio,
            WarpToMap,
            WaitFrames,
            PlayerVisible,
            FadeScreen,
            Camera,
            GoToStep,
        }

        private sealed class VisualStep
        {
            public StepKind Kind;
            public int A, B, C, D, E;
            public bool Flag; // e.g. Wait for animation, or Clear vs Set, or Pan vs Center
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

        private readonly List<NamedId> _characters = new();
        private readonly List<VisualStep> _steps = new();
        private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly Panel _editorHost = new() { Dock = DockStyle.Bottom, Height = 215, Padding = new Padding(8), BorderStyle = BorderStyle.FixedSingle };
        private readonly Label _banner = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 4), ForeColor = Color.DarkGoldenrod, Visible = false };
        private bool _updatingUi;
        private bool _readOnly;

        public VisualScriptBuilder()
        {
            BuildCharacterCatalog();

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
            AddBtn("Set Facing", () => new VisualStep { Kind = StepKind.SetFacing, A = 0, B = 0 });
            AddBtn("Story Flag", () => new VisualStep { Kind = StepKind.StoryFlag, A = 5, B = 0 });
            AddBtn("Spawn Item", () => new VisualStep { Kind = StepKind.SpawnItem, A = 11 });
            AddBtn("Play Audio", () => new VisualStep { Kind = StepKind.PlayAudio, A = 47 });
            AddBtn("Warp Map", () => new VisualStep { Kind = StepKind.WarpToMap, A = 2, B = 1, C = 1, D = 200, E = 160 });
            AddBtn("Wait", () => new VisualStep { Kind = StepKind.WaitFrames, A = 60 });
            AddBtn("Player Show/Hide", () => new VisualStep { Kind = StepKind.PlayerVisible, A = 1 });
            AddBtn("Fade Screen", () => new VisualStep { Kind = StepKind.FadeScreen, A = 0, B = 4 });
            AddBtn("Camera", () => new VisualStep { Kind = StepKind.Camera, A = 0, B = 0, C = 4, Flag = false });
            AddBtn("Go to Step", () => new VisualStep { Kind = StepKind.GoToStep, A = 1 });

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
            StepKind.SetFacing => $"Set Facing: {CharName(s.A)}  ->  {DirName(s.B)}",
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
                    case StepKind.SetFacing:
                        lines.Add($"SetEntityFacing({s.A}, {s.B}); // {CharName(s.A)} - {DirName(s.B)}");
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
                }
            }
            return string.Join("\r\n", lines);
        }

        public void LoadFromCode(string code, byte[]? _rom, bool readOnly)
        {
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
                    ("SetEntityFacing", 2) => new VisualStep { Kind = StepKind.SetFacing, A = args[0], B = args[1] },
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
                    _ => null,
                };

                if (parsed != null) _steps.Add(parsed);
                else HasUnparsedCode = true;
            }

            if (HasUnparsedCode)
            {
                _banner.Text = "Note: This script contains advanced logic (if/else or extra opcodes). Edit it in the 'Zenkai Code' tab, or adding steps here will replace it.";
                _banner.Visible = true;
            }
            else
            {
                _banner.Visible = false;
            }

            RefreshList(_steps.Count > 0 ? 0 : -1);
        }

        private void BuildStepEditor()
        {
            _editorHost.Controls.Clear();
            int idx = _list.SelectedIndex;
            if (idx < 0 || idx >= _steps.Count)
            {
                _editorHost.Controls.Add(new Label { Text = "Click any '+ ...' button above to add a step with dropdowns (zero typing).", Dock = DockStyle.Fill, ForeColor = Color.DimGray });
                return;
            }

            var s = _steps[idx];
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

            void AddRow(string label, Control c)
            {
                var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
                r.Controls.Add(new Label { Text = label, Width = 115, Margin = new Padding(0, 5, 4, 0) });
                r.Controls.Add(c);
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
                    AddRow("Character:", CharCombo(s.A, v => s.A = v));
                    AddRow("Pose:", ListCombo(Poses, s.B, v => s.B = v));
                    var waitChk = new CheckBox { Text = "Wait for animation to finish", Checked = s.Flag, AutoSize = true, Enabled = !_readOnly };
                    waitChk.CheckedChanged += (_, _) => { s.Flag = waitChk.Checked; RefreshList(idx); EmitCode(); };
                    flow.Controls.Add(waitChk);
                    break;

                case StepKind.SetFacing:
                    AddRow("Character:", CharCombo(s.A, v => s.A = v));
                    AddRow("Direction:", ListCombo(Directions, s.B, v => s.B = v));
                    break;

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
                    AddRow("Audio / SFX ID:", Num(s.A, 0, 255, v => s.A = v));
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
            }

            _editorHost.Controls.Add(flow);
        }
    }
}
