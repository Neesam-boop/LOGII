using System.Media;
using System.Text.RegularExpressions;
using DrGero;
using DrGero.Engine;
using DrGero.IO;
using DrGero.Rendering;
using Legacy.Zenkai;

namespace Legacy
{
    /// <summary>
    /// A no-code visual step list for Zenkai scripts: pick actions, characters (0..6 playable
    /// and 7+ sprites), enemies, items, decorations, SFX, music, and If/Else blocks from
    /// dropdowns with zero typing, live sprite/item/decoration/enemy previews, and audio playback.
    /// </summary>
    internal sealed class VisualScriptBuilder : UserControl
    {
        public event EventHandler? CodeChanged;

        public enum ScriptReturnKind
        {
            DialogueStep,
            MusicId,
            MapNameId,
            VariationId,
            GenericValue,
        }

        public bool HasUnparsedCode { get; private set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public ScriptReturnKind ReturnKind { get; set; } = ScriptReturnKind.DialogueStep;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Func<int, string?>? DescribeDialogueStep { get; set; }

        private sealed record NamedId(int Id, string Name)
        {
            public override string ToString() => $"{Id} - {Name}";
        }

        private enum StepKind
        {
            PlayAnimation,
            SetActiveNpc,
            WalkToPosition,
            FlyToPosition,
            SetFacing,
            DespawnNpc,
            FindCharacter,
            SpawnCharacter,
            SetPositionInstant,
            SetVelocity,
            WaitTouchPlayer,
            SetFollow,
            TransformCharacter,
            SetCharHp,
            SetCharEp,
            SetSpecialAttack,
            ShowCharDamageEffect,
            FireKiBlast,
            FlashScreenColor,
            RegisterScouter,
            ShowBossHealthBar,
            HideDecoration,
            StoryFlag,
            SpawnItem,
            RemoveItem,
            PlayAudio,
            PlayAudioBlocking,
            TriggerMapEvent,
            PlaySfxChar,
            PlayMusic,
            WarpToMap,
            WaitFrames,
            PlayerVisible,
            FadeScreen,
            Camera,
            GoToStep,
            IfStart,
            ElseBlock,
            EndIf,
            CustomOpcode,
            MessageStep,
            EndStep,
            JumpStep,
            RawScriptStep,
            RawStatement,
        }

        private sealed class VisualStep
        {
            public StepKind Kind;
            public int A, B, C, D, E;
            public bool Flag;
            public string OpcodeName = "";
            public string TextArg = "";
            public int[] Args = Array.Empty<int>();
            // Unified sequence fields
            public byte MsgCharacter;
            public string MsgText = "";
            public BoxPosition MsgPosition;
            public bool MsgCenter;
            public byte[]? MsgArgScript;
            public byte[]? RawEntry;
            public int JumpTarget;
            public uint EndRaw;
            public byte[]? OriginalBytes;
            public string BaselineText = "";
            public bool ScriptReadOnly;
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
            new(27, "Anim 27 (Raise Arm / Special)"),
            new(29, "Anim 29 (Absorb / Raise Arm)"),
            new(30, "Anim 30 (NPC Kamehameha)"),
            new(34, "Anim 34 (Ki Blast)"),
            new(41, "Anim 41 (Lock Pose A)"),
            new(42, "Anim 42 (Lock Pose B)"),
            new(44, "Anim 44 (Scatter Shot)"),
            new(45, "Anim 45 (Masenko)"),
            new(46, "Anim 46 (Big Bang)"),
            new(47, "Anim 47 (Burning Attack)"),
            new(48, "Anim 48 (Kamehameha)"),
            new(49, "Anim 49 (Special Beam Cannon)"),
            new(50, "Anim 50 (Sword Blast)"),
            new(51, "Anim 51 (Spirit Bomb)"),
        ];

        private static readonly NamedId[] Directions =
        [
            new(0, "Down"),
            new(1, "Up"),
            new(2, "Left"),
            new(3, "Right"),
        ];

        private static readonly NamedId[] FallbackItems =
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
            new(37, "Item #37"),
        ];

        private static readonly (string Name, int Sprite)[] PlayableSlots =
        [
            ("Gohan (Playable)", 53),
            ("Piccolo (Playable)", 103),
            ("Vegeta (Playable)", 137),
            ("Trunks (Playable)", 128),
            ("Goku (Playable)", 60),
            ("Hercule (Playable)", 72),
            ("Unknown (Playable)", 60),
        ];

        private static readonly NamedId[] SpecialAttackTypes =
        [
            new(0, "Special Melee Attack"),
            new(1, "Special Energy Attack 1"),
            new(2, "Special Energy Attack 2"),
        ];

        private static readonly OpcodeTable.OpcodeInfo[] AllOpcodes = OpcodeTable.ByIndex
            .Where(o => !OpcodeTable.UnusedInGame.Contains(o.Index) && !o.Name.StartsWith("op_unk", StringComparison.Ordinal))
            .GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        private readonly List<NamedId> _characters = new();
        private readonly List<NamedId> _items = new(FallbackItems);
        private readonly List<NamedId> _enemies = new();
        private readonly List<NamedId> _scouters = new();
        private readonly List<VisualStep> _steps = new();
        private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly Panel _editorHost = new() { Dock = DockStyle.Bottom, Height = 126, Padding = new Padding(4), BorderStyle = BorderStyle.FixedSingle };
        private ComboBox? _cmdCombo;
        private Button? _scriptEditBtn;
        private Action<string>? _onScriptEditSelect;
        private Action<VisualScriptStepPreview?>? _onStepPreviewChanged;
        private List<(string Label, Func<VisualStep> Factory)>? _cmdFactories;
        private bool _unifiedMode;
        private byte[]? _romBytesCache;
        private readonly Dictionary<byte, (Bitmap? Image, string What)> _msgPortraits = [];
        private Bitmap? _msgFallbackIcon;
        private readonly Label _banner = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 4), ForeColor = Color.DarkGoldenrod, Visible = false };
        private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 160 };
        private readonly List<Bitmap> _animFrames = new();
        private readonly List<Bitmap> _animFrames2 = new();
        private PictureBox? _animPreviewBox;
        private PictureBox? _animPreviewBox2;
        private int _animTick;
        private SoundPlayer? _activePlayer;
        private MemoryStream? _activeAudioStream;
        private ROM? _rom;
        private int _layoutOffset;
        private bool _updatingUi;
        private bool _readOnly;

        public VisualScriptBuilder()
        {
            BuildCatalogs();
            _animTimer.Tick += (_, _) => StepAnimPreview();
            Disposed += (_, _) => { StopAnimPreview(); StopAudio(); };

            var cmdFactories = new List<(string Label, Func<VisualStep> Factory)>
            {
                ("Play Animation", () => new VisualStep { Kind = StepKind.PlayAnimation, A = 0, B = 4, Flag = true }),
                ("Set Active NPC", () => new VisualStep { Kind = StepKind.SetActiveNpc, A = 60 }),
                ("Walk To", () => new VisualStep { Kind = StepKind.WalkToPosition, A = 60, B = 112, C = 144 }),
                ("Fly To", () => new VisualStep { Kind = StepKind.FlyToPosition, A = 128, B = 88, C = 200 }),
                ("Set Facing", () => new VisualStep { Kind = StepKind.SetFacing, A = 0, B = 1 }),
                ("Disappear", () => new VisualStep { Kind = StepKind.DespawnNpc, A = 60 }),
                ("Show Decor", () => new VisualStep { Kind = StepKind.FindCharacter, A = 0 }),
                ("Spawn Char", () => new VisualStep { Kind = StepKind.SpawnCharacter, A = 44, B = 45, C = 767 }),
                ("Set Pos Instant", () => new VisualStep { Kind = StepKind.SetPositionInstant, A = 0, B = 121, C = 108 }),
                ("Set Velocity", () => new VisualStep { Kind = StepKind.SetVelocity, A = 71, B = 0, C = 0 }),
                ("Wait Touch", () => new VisualStep { Kind = StepKind.WaitTouchPlayer, A = 71 }),
                ("Follow Char", () => new VisualStep { Kind = StepKind.SetFollow, A = 121, B = 128 }),
                ("Transform Char", () => new VisualStep { Kind = StepKind.TransformCharacter, A = 0, B = 61 }),
                ("Set Char HP", () => new VisualStep { Kind = StepKind.SetCharHp, A = 0, B = 500 }),
                ("Set Char EP", () => new VisualStep { Kind = StepKind.SetCharEp, A = 1, B = 500 }),
                ("Special Attack", () => new VisualStep { Kind = StepKind.SetSpecialAttack, A = 0, B = 1 }),
                ("Damage Effect", () => new VisualStep { Kind = StepKind.ShowCharDamageEffect, A = 68 }),
                ("Fire Ki Blast", () => new VisualStep { Kind = StepKind.FireKiBlast, A = 134, B = 67, C = 100 }),
                ("Flash Color", () => new VisualStep { Kind = StepKind.FlashScreenColor, A = 74, B = 255, C = 0, D = 0, E = 10 }),
                ("Boss HP Bar", () => new VisualStep { Kind = StepKind.ShowBossHealthBar, A = 48 }),
                ("Scouter Entry", () => new VisualStep { Kind = StepKind.RegisterScouter, A = 0 }),
                ("Hide Decor", () => new VisualStep { Kind = StepKind.HideDecoration, A = 0 }),
                ("Story Flag", () => new VisualStep { Kind = StepKind.StoryFlag, A = 5, B = 0 }),
                ("Spawn Item", () => new VisualStep { Kind = StepKind.SpawnItem, A = 11 }),
                ("Remove Item", () => new VisualStep { Kind = StepKind.RemoveItem, A = 37 }),
                ("Play SFX", () => new VisualStep { Kind = StepKind.PlaySfxChar, A = 71, B = 35 }),
                ("Play Audio", () => new VisualStep { Kind = StepKind.PlayAudio, A = 47 }),
                ("Screen Shake", () => new VisualStep { Kind = StepKind.PlayAudioBlocking, A = 25, B = 80 }),
                ("Trigger Map Event", () => new VisualStep { Kind = StepKind.TriggerMapEvent, A = 1 }),
                ("Play Music", () => new VisualStep { Kind = StepKind.PlayMusic, A = 1 }),
                ("Warp Map", () => new VisualStep { Kind = StepKind.WarpToMap, A = 2, B = 25, C = 1, D = 120, E = 104, Flag = true }),
                ("Wait Frames", () => new VisualStep { Kind = StepKind.WaitFrames, A = 60 }),
                ("Cutscene", () => new VisualStep { Kind = StepKind.PlayerVisible, A = 1 }),
                ("Fade Screen", () => new VisualStep { Kind = StepKind.FadeScreen, A = 0, B = 4 }),
                ("Camera", () => new VisualStep { Kind = StepKind.Camera, A = 0, B = 0, C = 4, Flag = false }),
                ("If ...", () => new VisualStep { Kind = StepKind.IfStart, A = 0, B = 0 }),
                ("Else", () => new VisualStep { Kind = StepKind.ElseBlock }),
                ("End If", () => new VisualStep { Kind = StepKind.EndIf }),
                ("Go to Step", () => new VisualStep { Kind = StepKind.GoToStep, A = 1 }),
                ("Other Opcode", () => new VisualStep { Kind = StepKind.CustomOpcode, OpcodeName = AllOpcodes[0].Name, Args = new int[Math.Max(0, AllOpcodes[0].Arity)] }),
            };

            _cmdFactories = cmdFactories;
            var cmdCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 136, Margin = new Padding(2, 3, 3, 2) };
            _cmdCombo = cmdCombo;
            foreach (var c in cmdFactories) cmdCombo.Items.Add(c.Label);
            cmdCombo.SelectedIndex = 0;

            var addBtn = new Button { Text = "Add", Width = 44, Height = 23, Margin = new Padding(0, 2, 4, 2) };
            addBtn.Click += (_, _) =>
            {
                if (_readOnly || cmdCombo.SelectedIndex < 0) return;
                var newStep = cmdFactories[cmdCombo.SelectedIndex].Factory();
                int insertAt = _list.SelectedIndex >= 0 && _list.SelectedIndex < _steps.Count ? _list.SelectedIndex + 1 : _steps.Count;
                _steps.Insert(insertAt, newStep);
                RefreshList(insertAt);
                EmitCode();
            };

            var upBtn = new Button { Text = "▲", Width = 25, Height = 23, Margin = new Padding(0, 2, 2, 2) };
            var downBtn = new Button { Text = "▼", Width = 25, Height = 23, Margin = new Padding(0, 2, 2, 2) };
            var delBtn = new Button { Text = "×", Width = 25, Height = 23, Margin = new Padding(0, 2, 0, 2) };
            upBtn.Click += (_, _) => MoveStep(-1);
            downBtn.Click += (_, _) => MoveStep(1);
            delBtn.Click += (_, _) => RemoveStep();

            var scriptEditMenu = new ContextMenuStrip();
            scriptEditMenu.Items.Add("Check Flag Script", null, (_, _) => _onScriptEditSelect?.Invoke("checkflag"));
            scriptEditMenu.Items.Add("Entry Map Script", null, (_, _) => _onScriptEditSelect?.Invoke("enter"));
            scriptEditMenu.Items.Add("Leaving Map Script", null, (_, _) => _onScriptEditSelect?.Invoke("leave"));
            scriptEditMenu.Items.Add("Variation Script", null, (_, _) => _onScriptEditSelect?.Invoke("variation"));

            var scriptEditBtn = new Button
            {
                Text = "Script Edit ▾",
                Width = 84,
                Height = 23,
                Margin = new Padding(4, 2, 0, 2),
                Visible = false,
            };
            scriptEditBtn.Click += (_, _) => scriptEditMenu.Show(scriptEditBtn, new Point(0, scriptEditBtn.Height));
            _scriptEditBtn = scriptEditBtn;

            var topBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(2, 1, 2, 1),
            };
            topBar.Controls.AddRange(new Control[] { cmdCombo, addBtn, upBtn, downBtn, delBtn, scriptEditBtn });

            _list.SelectedIndexChanged += (_, _) => { if (!_updatingUi) { BuildStepEditor(); NotifyStepPreview(); } };

            var edSplit = new Splitter { Dock = DockStyle.Bottom, Height = 3, BackColor = SystemColors.ControlDark };
            Controls.Add(_list);
            Controls.Add(_banner);
            Controls.Add(topBar);
            Controls.Add(edSplit);
            Controls.Add(_editorHost);
        }

        public void SetStepPreviewHandler(Action<VisualScriptStepPreview?>? onStepPreviewChanged)
        {
            _onStepPreviewChanged = onStepPreviewChanged;
            NotifyStepPreview();
        }

        private void NotifyStepPreview()
        {
            if (_onStepPreviewChanged == null) return;
            int idx = _list.SelectedIndex;
            if (idx < 0 || idx >= _steps.Count)
            {
                _onStepPreviewChanged(null);
                return;
            }

            var charPos = new Dictionary<int, (float X, float Y)>();
            for (int i = 0; i < idx; i++)
            {
                var prev = _steps[i];
                switch (prev.Kind)
                {
                    case StepKind.SpawnCharacter:
                    case StepKind.SetPositionInstant:
                    case StepKind.WalkToPosition:
                    case StepKind.FlyToPosition:
                        charPos[prev.A] = (prev.B, prev.C);
                        break;
                }
            }

            var cur = _steps[idx];
            VisualScriptStepPreview? preview = cur.Kind switch
            {
                StepKind.SpawnCharacter => new VisualScriptStepPreview(
                    VisualScriptPreviewKind.SpawnCharacter, cur.A, CharName(cur.A), null, null, cur.B, cur.C),
                StepKind.WalkToPosition => charPos.TryGetValue(cur.A, out var wStart)
                    ? new VisualScriptStepPreview(VisualScriptPreviewKind.WalkTo, cur.A, CharName(cur.A), wStart.X, wStart.Y, cur.B, cur.C)
                    : new VisualScriptStepPreview(VisualScriptPreviewKind.WalkTo, cur.A, CharName(cur.A), null, null, cur.B, cur.C),
                StepKind.FlyToPosition => charPos.TryGetValue(cur.A, out var fStart)
                    ? new VisualScriptStepPreview(VisualScriptPreviewKind.FlyTo, cur.A, CharName(cur.A), fStart.X, fStart.Y, cur.B, cur.C)
                    : new VisualScriptStepPreview(VisualScriptPreviewKind.FlyTo, cur.A, CharName(cur.A), null, null, cur.B, cur.C),
                StepKind.SetPositionInstant => charPos.TryGetValue(cur.A, out var pStart)
                    ? new VisualScriptStepPreview(VisualScriptPreviewKind.SetPosition, cur.A, CharName(cur.A), pStart.X, pStart.Y, cur.B, cur.C)
                    : new VisualScriptStepPreview(VisualScriptPreviewKind.SetPosition, cur.A, CharName(cur.A), null, null, cur.B, cur.C),
                StepKind.Camera when cur.Flag => new VisualScriptStepPreview(
                    VisualScriptPreviewKind.CameraPan, -1, "Camera", null, null, cur.A, cur.B),
                StepKind.WarpToMap => new VisualScriptStepPreview(
                    VisualScriptPreviewKind.WarpToMap, -1,
                    cur.Flag ? "Warp (With Spawns)" : "Warp (No Spawns)",
                    null, null, cur.D, cur.E, cur.A, cur.B, cur.C),
                StepKind.CustomOpcode when cur.Args.Length >= 5 && cur.OpcodeName is "WarpToMapWithSpawns" or "WarpToMapNoSpawns" or "LoadMapWithSpawns" or "LoadMapNoSpawns" =>
                    new VisualScriptStepPreview(
                        VisualScriptPreviewKind.WarpToMap, -1, cur.OpcodeName,
                        null, null, cur.Args[3], cur.Args[4], cur.Args[0], cur.Args[1], cur.Args[2]),
                StepKind.CustomOpcode when cur.Args.Length >= 4 && cur.OpcodeName is "SetCollisionRect" or "AddRectToMask2" or "RemoveRectFromMask2" =>
                    new VisualScriptStepPreview(
                        VisualScriptPreviewKind.CollisionRect, -1, cur.OpcodeName,
                        cur.Args[0], cur.Args[1], cur.Args[2], cur.Args[3]),
                _ => null,
            };

            _onStepPreviewChanged(preview);
        }

        public void ConfigureScriptEditMenu(Action<string>? onSelectScript)
        {
            _onScriptEditSelect = onSelectScript;
            if (_scriptEditBtn != null)
                _scriptEditBtn.Visible = onSelectScript != null;
            if (_cmdCombo != null)
                _cmdCombo.Width = onSelectScript != null ? 112 : 136;
        }

        private static DrGero.Config.Game AlfeGame() => new()
        {
            GAME_CODE = "ALFE",
            MapEntriesOffset = 0x409368,
            MapEntryCount = 327,
            BGPaletteOffset = 0x1DA4C8,
            OBJPaletteOffset = 0x1DA6C8,
            MenuPaletteOffset = 0x1D4F50,
            CharacterSpriteIndexOffset = 0x3B4E74,
            TileAtlasOffset = 0x4DF574,
            DefaultCharStats = 0x1D9548,
            ScouterTableOffset = 0x6F8E40,
            ScouterCount = 128,
            ScouterStatsOffset = 0x6D56AC,
            ItemTableOffset = 0x6ADE24,
            ItemCount = 50,
        };

        private void BuildCatalogs()
        {
            _characters.Clear();
            for (int slot = 0; slot <= 6; slot++)
                _characters.Add(new NamedId(slot, PlayableSlots[slot].Name));
            foreach (var kv in RosterTables.OriginalFormNames.OrderBy(k => k.Key))
                _characters.Add(new NamedId(kv.Key, kv.Value));

            var game = _rom != null ? AlfeGame() : null;
            for (int id = 7; id <= 180; id++)
            {
                if (RosterTables.OriginalFormNames.ContainsKey(id)) continue;
                string? scouterName = _rom != null && game != null ? ScouterNames.ForSprite(_rom, game, id) : null;
                _characters.Add(new NamedId(id, scouterName != null ? $"{scouterName} (Sprite #{id})" : $"Character / Sprite #{id}"));
            }

            _items.Clear();
            if (_rom != null && Items.IsSupported(_rom))
            {
                foreach (var it in Items.ReadAll(_rom))
                    _items.Add(new NamedId(it.Id, string.IsNullOrWhiteSpace(it.Name) ? $"Item #{it.Id}" : it.Name));
            }
            else
            {
                _items.AddRange(FallbackItems);
            }

            _enemies.Clear();
            if (_rom != null && game != null)
            {
                for (int i = 0; i < 128; i++)
                {
                    var e = EnemyStats.Read(_rom, game, i);
                    if (e == null) break;
                    string? nm = EnemyStats.Name(_rom, game, e.Value);
                    _enemies.Add(new NamedId(i, nm ?? $"Enemy #{i}"));
                }
            }
            if (_enemies.Count == 0)
            {
                for (int i = 0; i < 110; i++) _enemies.Add(new NamedId(i, $"Enemy #{i}"));
            }

            _scouters.Clear();
            if (_rom != null && game != null)
            {
                for (int i = 0; i < game.ScouterCount; i++)
                {
                    string? nm = ScouterNames.Entry(_rom, game, i);
                    _scouters.Add(new NamedId(i, nm ?? $"Scouter #{i}"));
                }
            }
            if (_scouters.Count == 0)
            {
                for (int i = 0; i < 128; i++) _scouters.Add(new NamedId(i, $"Scouter #{i}"));
            }
        }

        private int ResolvePlayableSprite(int id)
        {
            if (id is >= 0 and <= 6)
                return PlayableSlots[id].Sprite;
            return id;
        }

        private int ResolveEnemySprite(int enemyStatId)
        {
            if (_rom == null) return -1;
            var game = AlfeGame();
            if (game.ScouterTableOffset <= 0) return -1;
            for (int i = 0; i < game.ScouterCount; i++)
            {
                int at = game.ScouterTableOffset + i * 20;
                if (at + 20 > _rom.Length) break;
                int statIdx = BitConverter.ToInt32(_rom.ReadBytesAt(at + 16, 4));
                int sprId = BitConverter.ToInt32(_rom.ReadBytesAt(at + 8, 4));
                if (statIdx == enemyStatId && sprId > 0) return sprId;
            }
            return -1;
        }

        private int ResolveScouterSprite(int scouterIndex)
        {
            if (_rom == null) return ResolvePlayableSprite(scouterIndex);
            var game = AlfeGame();
            if (scouterIndex >= 0 && scouterIndex < game.ScouterCount)
            {
                int at = game.ScouterTableOffset + scouterIndex * 20;
                if (at + 20 <= _rom.Length)
                {
                    int sprId = BitConverter.ToInt32(_rom.ReadBytesAt(at + 8, 4));
                    if (sprId > 0) return sprId;
                }
            }
            return ResolvePlayableSprite(scouterIndex);
        }

        private string CharName(int id) => _characters.FirstOrDefault(c => c.Id == id)?.Name ?? $"Sprite #{id}";
        private static string PoseName(int id) => Poses.FirstOrDefault(p => p.Id == id)?.Name ?? $"Pose #{id}";
        private static string DirName(int id) => Directions.FirstOrDefault(d => d.Id == id)?.Name ?? $"Dir #{id}";
        private string ItemName(int id) => _items.FirstOrDefault(i => i.Id == id)?.Name ?? $"Item #{id}";
        private string EnemyName(int id) => _enemies.FirstOrDefault(e => e.Id == id)?.Name ?? $"Enemy #{id}";
        private string ScouterName(int id) => _scouters.FirstOrDefault(s => s.Id == id)?.Name ?? $"Scouter #{id}";
        private string? MapNamePreview(int id) =>
            _rom != null && GameText.IsSupported(_rom) && id >= 0 && id < GameText.Count(_rom)
                ? GameText.Read(_rom, id)
                : null;

        private string Describe(VisualStep s) => s.Kind switch
        {
            StepKind.PlayAnimation => $"Play Animation: {CharName(s.A)}  ->  {PoseName(s.B)}" + (s.Flag ? "" : " (no wait)"),
            StepKind.SetActiveNpc => $"Set Active NPC: {CharName(s.A)}",
            StepKind.WalkToPosition => $"Walk To: {CharName(s.A)}  ->  ({s.B}, {s.C})",
            StepKind.FlyToPosition => $"Fly To: {CharName(s.A)}  ->  ({s.B}, {s.C})",
            StepKind.SetFacing => $"Set Facing: {CharName(s.A)}  ->  {DirName(s.B)}",
            StepKind.DespawnNpc => $"Disappear Character: {CharName(s.A)}",
            StepKind.FindCharacter => $"Show Decoration: #{s.A}",
            StepKind.SpawnCharacter => $"Spawn Character: {CharName(s.A)} at ({s.B}, {s.C})",
            StepKind.SetPositionInstant => $"Set Pos Instant: {CharName(s.A)} -> ({s.B}, {s.C})",
            StepKind.SetVelocity => $"Set Velocity: {CharName(s.A)} -> ({s.B}, {s.C})",
            StepKind.WaitTouchPlayer => $"Wait Touch Player: {CharName(s.A)}",
            StepKind.SetFollow => $"Follow: {CharName(s.A)} -> {CharName(s.B)}",
            StepKind.TransformCharacter => $"Transform: {CharName(s.A)} -> {CharName(s.B)}",
            StepKind.SetCharHp => $"Set Char HP: {CharName(s.A)} -> {s.B}",
            StepKind.SetCharEp => $"Set Char EP: {CharName(s.A)} -> {s.B}",
            StepKind.SetSpecialAttack => $"Special Attack: {CharName(s.A)} -> {(SpecialAttackTypes.FirstOrDefault(x => x.Id == s.B)?.Name ?? $"Type #{s.B}")}",
            StepKind.ShowCharDamageEffect => $"Damage Effect: {CharName(s.A)}",
            StepKind.FireKiBlast => $"Fire Ki Blast: {CharName(s.A)} -> {CharName(s.B)} (speed {s.C})",
            StepKind.FlashScreenColor => $"Flash Color: {CharName(s.A)} RGB({s.B},{s.C},{s.D}) {s.E}f",
            StepKind.RegisterScouter => $"Register Scouter: {ScouterName(s.A)}",
            StepKind.ShowBossHealthBar => s.B switch
            {
                1 => $"Boss Health Bar Range: {CharName(s.A)} ({s.C}..{s.D})",
                2 => "Hide Boss Health Bar",
                _ => $"Boss Health Bar: {CharName(s.A)}",
            },
            StepKind.HideDecoration => $"Hide Decoration: #{s.A}",
            StepKind.StoryFlag => s.B switch
            {
                0 => $"Set Story Flag {s.A}",
                1 => $"Clear Story Flag {s.A}",
                2 => $"Condition: Story Flag {s.A} is SET",
                _ => $"Condition: Story Flag {s.A} is NOT set",
            },
            StepKind.SpawnItem => $"Spawn Item: {ItemName(s.A)}",
            StepKind.RemoveItem => $"Remove Item: {ItemName(s.A)}",
            StepKind.PlayAudio => $"Play Audio: Sound #{s.A}",
            StepKind.PlayAudioBlocking => $"Screen Shake (Full Game) + SFX #43: Intensity {s.A}, {s.B}f",
            StepKind.TriggerMapEvent => $"Trigger Map Event #{s.A}",
            StepKind.PlaySfxChar => $"Play SFX: {CharName(s.A)}, Sound #{s.B}",
            StepKind.PlayMusic => $"Play Music: Track #{s.A}",
            StepKind.WarpToMap => $"Warp ({(s.Flag ? "With" : "No")} Entities): Z{s.A} A{s.B} v{s.C} at ({s.D}, {s.E})",
            StepKind.WaitFrames => $"Wait {s.A} frames (~{s.A / 60.0:0.0}s)",
            StepKind.PlayerVisible => s.A != 0 ? "Show Player" : "Hide Player",
            StepKind.FadeScreen => (s.A switch { 1 => "Fade From White", 2 => "Fade To White", 3 => "White Fade Out", _ => "Fade Out" }) + $" (speed {s.B})",
            StepKind.Camera => s.Flag ? $"Pan Camera to ({s.A}, {s.B}) speed {s.C}" : $"Center Camera on {CharName(s.A)}",
            StepKind.GoToStep => ReturnKind switch
            {
                ScriptReturnKind.MusicId => $"Return Music Track #{s.A}",
                ScriptReturnKind.MapNameId => MapNamePreview(s.A) is { Length: > 0 } mn
                    ? $"Return Map Name #{s.A}: \"{mn}\""
                    : $"Return Map Name #{s.A}",
                ScriptReturnKind.VariationId => $"Return Map Variation #{s.A}",
                ScriptReturnKind.GenericValue => $"Return Value {s.A}",
                _ => DescribeDialogueStep?.Invoke(s.A) is { Length: > 0 } ds
                    ? $"Go to Dialogue Step {s.A}: {ds.Replace("\r\n", " ").Replace("\n", " ")}"
                    : $"Go to Dialogue Step {s.A}",
            },
            StepKind.IfStart => s.B switch
            {
                0 => $"If Story Flag {s.A} is SET {{",
                1 => $"If Story Flag {s.A} is NOT set {{",
                _ => $"If ({s.TextArg}) {{",
            },
            StepKind.ElseBlock => "} Else {",
            StepKind.EndIf => "} End If",
            StepKind.CustomOpcode => $"{s.OpcodeName}({string.Join(", ", s.Args)})",
            StepKind.RawStatement => s.TextArg ?? "",
            StepKind.MessageStep => DescribeMessageStep(s),
            StepKind.EndStep => "End of conversation",
            StepKind.JumpStep => $"Jump -> 0x{0x08000000 | s.JumpTarget:X8}",
            StepKind.RawScriptStep => $"Script: {(s.TextArg ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("//")) ?? "(code)"}",
            _ => s.Kind.ToString(),
        };

        private string DescribeMessageStep(VisualStep s)
        {
            string first = (s.MsgText ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "(empty)";
            if (first.Length > 26) first = first[..26] + "…";
            return $"Message [{s.MsgCharacter}]: {first}";
        }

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
            int indent = 0;
            for (int i = 0; i < _steps.Count; i++)
            {
                var st = _steps[i];
                if (st.Kind is StepKind.ElseBlock or StepKind.EndIf)
                    indent = Math.Max(0, indent - 1);
                string pad = new(' ', indent * 4);
                _list.Items.Add($"{i + 1}. {pad}{Describe(st)}");
                if (st.Kind is StepKind.IfStart or StepKind.ElseBlock)
                    indent++;
            }
            _list.EndUpdate();
            if (selectIdx >= 0 && selectIdx < _list.Items.Count)
                _list.SelectedIndex = selectIdx;
            _updatingUi = false;
            BuildStepEditor();
        }

        private void EmitCode()
        {
            NotifyStepPreview();
            HasUnparsedCode = false;
            _banner.Visible = false;
            CodeChanged?.Invoke(this, EventArgs.Empty);
        }

        public string GenerateCode() => GenerateCodeFor(_steps);

        private string GenerateCodeFor(IEnumerable<VisualStep> steps)
        {
            var lines = new List<string>();
            int indent = 0;
            foreach (var s in steps)
            {
                if (s.Kind is StepKind.ElseBlock or StepKind.EndIf)
                    indent = Math.Max(0, indent - 1);
                string pad = new(' ', indent * 4);

                switch (s.Kind)
                {
                    case StepKind.PlayAnimation:
                        string fn = s.Flag ? "SetEntityAnimation" : "SetEntityAnimationNoWait";
                        lines.Add($"{pad}{fn}({s.A}, {s.B}); // {CharName(s.A)} - {PoseName(s.B)}");
                        break;
                    case StepKind.SetActiveNpc:
                        lines.Add($"{pad}SetActiveChar({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.WalkToPosition:
                        lines.Add($"{pad}WalkToPosition({s.A}, {s.B}, {s.C}); // {CharName(s.A)}");
                        break;
                    case StepKind.FlyToPosition:
                        lines.Add($"{pad}FlyToPosition({s.A}, {s.B}, {s.C}); // {CharName(s.A)}");
                        break;
                    case StepKind.SetFacing:
                        lines.Add($"{pad}SetCharFacing({s.A}, {s.B}); // {CharName(s.A)} - {DirName(s.B)}");
                        break;
                    case StepKind.DespawnNpc:
                        lines.Add($"{pad}DespawnCharacter({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.FindCharacter:
                        lines.Add($"{pad}ShowDecoration({s.A});");
                        break;
                    case StepKind.SpawnCharacter:
                        lines.Add($"{pad}SpawnCharacter({s.A}, {s.B}, {s.C}); // {CharName(s.A)}");
                        break;
                    case StepKind.SetPositionInstant:
                        lines.Add($"{pad}SetCharPositionInstant({s.A}, {s.B}, {s.C}); // {CharName(s.A)}");
                        break;
                    case StepKind.SetVelocity:
                        lines.Add($"{pad}SetPlayerEffect({s.A}, {s.B}, {s.C}); // {CharName(s.A)}");
                        break;
                    case StepKind.WaitTouchPlayer:
                        lines.Add($"{pad}WaitTouchChar({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.SetFollow:
                        lines.Add($"{pad}SetEntityFollow({s.A}, {s.B}); // {CharName(s.A)} -> {CharName(s.B)}");
                        break;
                    case StepKind.TransformCharacter:
                        lines.Add($"{pad}SetCharacterTransformation({s.A}, {s.B}); // {CharName(s.A)} -> {CharName(s.B)}");
                        break;
                    case StepKind.SetCharHp:
                        lines.Add($"{pad}SetCharHP({s.A}, {s.B}); // {CharName(s.A)}");
                        break;
                    case StepKind.SetCharEp:
                        lines.Add($"{pad}SetCharEP({s.A}, {s.B}); // {CharName(s.A)}");
                        break;
                    case StepKind.SetSpecialAttack:
                        lines.Add($"{pad}SetCharacterSpecialAttack({s.A}, {s.B}); // {CharName(s.A)}");
                        break;
                    case StepKind.ShowCharDamageEffect:
                        lines.Add($"{pad}ShowCharDamageEffect({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.FireKiBlast:
                        lines.Add($"{pad}FireKiBlastAtChar({s.A}, {s.B}, {s.C}); // {CharName(s.A)} -> {CharName(s.B)}");
                        break;
                    case StepKind.FlashScreenColor:
                        lines.Add($"{pad}FlashScreenColor({s.A}, {s.B}, {s.C}, {s.D}, {s.E}); // {CharName(s.A)}");
                        break;
                    case StepKind.RegisterScouter:
                        lines.Add($"{pad}RegisterScouterEntry({s.A}); // {ScouterName(s.A)}");
                        break;
                    case StepKind.ShowBossHealthBar:
                        if (s.B == 1) lines.Add($"{pad}ShowBossHealthBarRange({s.A}, {s.C}, {s.D}); // {CharName(s.A)}");
                        else if (s.B == 2) lines.Add($"{pad}HideBossHealthBar();");
                        else lines.Add($"{pad}ShowBossHealthBar({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.HideDecoration:
                        lines.Add($"{pad}HideDecoration({s.A});");
                        break;
                    case StepKind.StoryFlag:
                        if (s.B == 0) lines.Add($"{pad}SetStoryFlag({s.A});");
                        else if (s.B == 1) lines.Add($"{pad}ClearStoryFlag({s.A});");
                        else if (s.B == 2) lines.Add($"{pad}StoryFlag({s.A});");
                        else lines.Add($"{pad}StoryFlagNot({s.A});");
                        break;
                    case StepKind.SpawnItem:
                        lines.Add($"{pad}SpawnItem({s.A}); // {ItemName(s.A)}");
                        break;
                    case StepKind.RemoveItem:
                        lines.Add($"{pad}RemoveItem({s.A}); // {ItemName(s.A)}");
                        break;
                    case StepKind.PlayAudio:
                        lines.Add($"{pad}PlayAudio({s.A});");
                        break;
                    case StepKind.PlayAudioBlocking:
                        lines.Add($"{pad}PlayAudioBlocking({s.A}, {s.B}); // Full-game screen shake + SFX #43");
                        break;
                    case StepKind.TriggerMapEvent:
                        lines.Add($"{pad}TriggerMapEvent({s.A});");
                        break;
                    case StepKind.PlaySfxChar:
                        lines.Add($"{pad}PlayCharSFX({s.A}, {s.B}); // {CharName(s.A)}");
                        break;
                    case StepKind.PlayMusic:
                        lines.Add($"{pad}PlayMusic({s.A});");
                        break;
                    case StepKind.WarpToMap:
                        string warpFn = s.Flag ? "WarpToMapWithSpawns" : "WarpToMapNoSpawns";
                        lines.Add($"{pad}{warpFn}({s.A}, {s.B}, {s.C}, {s.D}, {s.E});");
                        break;
                    case StepKind.WaitFrames:
                        lines.Add($"{pad}WaitFrames({s.A});");
                        break;
                    case StepKind.PlayerVisible:
                        lines.Add($"{pad}SetCutsence({s.A});");
                        break;
                    case StepKind.FadeScreen:
                        string fadeFn = s.A switch { 1 => "FadeFromWhite", 2 => "FadeToWhite", 3 => "WhiteFadeOut", _ => "FadeOut" };
                        lines.Add($"{pad}{fadeFn}({s.B});");
                        break;
                    case StepKind.Camera:
                        if (s.Flag) lines.Add($"{pad}PanCameraToPosition({s.A}, {s.B}, {s.C});");
                        else lines.Add($"{pad}CenterCameraOnChar({s.A}); // {CharName(s.A)}");
                        break;
                    case StepKind.GoToStep:
                        lines.Add($"{pad}return {s.A};");
                        break;
                    case StepKind.IfStart:
                        string cond = s.B switch
                        {
                            0 => $"StoryFlag({s.A})",
                            1 => $"StoryFlagNot({s.A})",
                            _ => string.IsNullOrWhiteSpace(s.TextArg) ? "StoryFlag(0)" : s.TextArg,
                        };
                        lines.Add($"{pad}if ({cond}) {{");
                        indent++;
                        break;
                    case StepKind.ElseBlock:
                        lines.Add($"{pad}}} else {{");
                        indent++;
                        break;
                    case StepKind.EndIf:
                        lines.Add($"{pad}}}");
                        break;
                    case StepKind.CustomOpcode:
                        lines.Add($"{pad}{s.OpcodeName}({string.Join(", ", s.Args)});");
                        break;
                    case StepKind.RawStatement:
                        if (!string.IsNullOrWhiteSpace(s.TextArg))
                            lines.Add($"{pad}{s.TextArg}");
                        break;
                }
            }
            return string.Join("\r\n", lines);
        }

        public void LoadUnifiedSequence(List<PayloadEditorForm.Step> payloadSteps, byte[]? romBytes, int layoutOffset = 0)
        {
            _unifiedMode = true;
            _romBytesCache = romBytes;
            _editorHost.Height = 205;
            if (_cmdFactories != null && _cmdCombo != null && !_cmdFactories.Any(c => c.Label == "Message"))
            {
                _cmdFactories.Insert(0, ("Message", () => new VisualStep { Kind = StepKind.MessageStep, MsgCharacter = 1 }));
                _cmdFactories.Add(("End", () => new VisualStep { Kind = StepKind.EndStep }));
                _cmdCombo.Items.Clear();
                foreach (var c in _cmdFactories) _cmdCombo.Items.Add(c.Label);
                _cmdCombo.SelectedIndex = 0;
            }

            var parsedUnified = new List<VisualStep>();
            foreach (var st in payloadSteps)
            {
                if (st.IsEnd)
                {
                    parsedUnified.Add(new VisualStep { Kind = StepKind.EndStep, EndRaw = st.EndRaw });
                }
                else if (st.RawEntry != null)
                {
                    parsedUnified.Add(new VisualStep { Kind = StepKind.JumpStep, RawEntry = st.RawEntry, JumpTarget = st.JumpTarget });
                }
                else if (!st.IsScript)
                {
                    parsedUnified.Add(new VisualStep
                    {
                        Kind = StepKind.MessageStep,
                        MsgCharacter = st.Character,
                        MsgText = st.Text,
                        MsgPosition = st.Position,
                        MsgCenter = st.Center,
                        MsgArgScript = st.ArgScript,
                    });
                }
                else
                {
                    LoadFromCode(st.Text, romBytes, st.ScriptReadOnly, layoutOffset);
                    if (HasUnparsedCode || st.ScriptReadOnly)
                    {
                        parsedUnified.Add(new VisualStep
                        {
                            Kind = StepKind.RawScriptStep,
                            TextArg = st.Text,
                            OriginalBytes = st.OriginalBytes,
                            BaselineText = st.BaselineText,
                            ScriptReadOnly = st.ScriptReadOnly,
                        });
                    }
                    else
                    {
                        parsedUnified.AddRange(_steps.ToList());
                    }
                }
            }

            _readOnly = false;
            _banner.Visible = false;
            HasUnparsedCode = false;
            _steps.Clear();
            _steps.AddRange(parsedUnified);
            RefreshList(_steps.Count > 0 ? 0 : -1);
        }

        public List<PayloadEditorForm.Step> ExportUnifiedSteps()
        {
            var result = new List<PayloadEditorForm.Step>();
            var scriptBuf = new List<VisualStep>();

            void FlushScript()
            {
                if (scriptBuf.Count == 0) return;
                result.Add(new PayloadEditorForm.Step { IsScript = true, Text = GenerateCodeFor(scriptBuf) });
                scriptBuf.Clear();
            }

            foreach (var s in _steps)
            {
                switch (s.Kind)
                {
                    case StepKind.MessageStep:
                        FlushScript();
                        result.Add(new PayloadEditorForm.Step
                        {
                            IsScript = false,
                            Character = s.MsgCharacter,
                            Text = s.MsgText,
                            Position = s.MsgPosition,
                            Center = s.MsgCenter,
                            ArgScript = s.MsgArgScript,
                        });
                        break;
                    case StepKind.EndStep:
                        FlushScript();
                        result.Add(new PayloadEditorForm.Step { IsEnd = true, EndRaw = s.EndRaw });
                        break;
                    case StepKind.JumpStep:
                        FlushScript();
                        result.Add(new PayloadEditorForm.Step { RawEntry = s.RawEntry, JumpTarget = s.JumpTarget });
                        break;
                    case StepKind.RawScriptStep:
                        FlushScript();
                        result.Add(new PayloadEditorForm.Step
                        {
                            IsScript = true,
                            Text = s.TextArg,
                            OriginalBytes = s.OriginalBytes,
                            BaselineText = s.BaselineText,
                            ScriptReadOnly = s.ScriptReadOnly,
                        });
                        break;
                    default:
                        scriptBuf.Add(s);
                        break;
                }
            }
            FlushScript();
            return result;
        }

        private (Bitmap? Image, string What) GetMsgPortrait(byte speaker)
        {
            if (_romBytesCache == null) return (null, "No ROM");
            if (_msgPortraits.TryGetValue(speaker, out var cached)) return cached;
            var img = DialogPreview.PortraitFor(_romBytesCache, speaker, out string what);
            cached = (img, what);
            _msgPortraits[speaker] = cached;
            return cached;
        }

        private Bitmap GetMsgFallbackIcon()
        {
            if (_msgFallbackIcon != null) return _msgFallbackIcon;
            var bmp = new Bitmap(48, 48);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.FromArgb(30, 42, 62));
                using var bubble = new SolidBrush(Color.FromArgb(238, 244, 255));
                g.FillRectangle(bubble, 8, 10, 32, 22);
                g.FillPolygon(bubble, new[] { new Point(14, 32), new Point(22, 32), new Point(12, 40) });
                using var linePen = new Pen(Color.FromArgb(70, 110, 170), 2);
                g.DrawLine(linePen, 13, 17, 35, 17);
                g.DrawLine(linePen, 13, 23, 29, 23);
            }
            _msgFallbackIcon = bmp;
            return bmp;
        }

        public void LoadFromCode(string code, byte[]? romBytes, bool readOnly, int layoutOffset = 0)
        {
            _rom = romBytes != null ? ROM.FromBytes(romBytes) : null;
            _layoutOffset = layoutOffset;
            _readOnly = readOnly;
            BuildCatalogs();
            _steps.Clear();
            HasUnparsedCode = false;

            // Normalize Allman (`if (cond)\n{`), K&R (`if (cond) {`), inline (`if (cond) { stmt; }`),
            // and braceless (`if (cond)\n  stmt;`) blocks into uniform tokens for visual steps.
            var rawLines = new List<string>();
            foreach (var rawLine in (code ?? "").Split('\n'))
            {
                string line = Regex.Replace(rawLine, @"//.*$", "").Trim();
                if (line.Length == 0) continue;
                var inlineIf = Regex.Match(line, @"^(if\s*\(.+\)\s*\{)\s*(.+?)\s*(\})$");
                if (inlineIf.Success)
                {
                    rawLines.Add(inlineIf.Groups[1].Value);
                    rawLines.Add(inlineIf.Groups[2].Value);
                    rawLines.Add(inlineIf.Groups[3].Value);
                    continue;
                }
                var inlineBraceless = Regex.Match(line, @"^(if\s*\(.+\))\s+(.+;)$");
                if (inlineBraceless.Success)
                {
                    rawLines.Add(inlineBraceless.Groups[1].Value);
                    rawLines.Add(inlineBraceless.Groups[2].Value);
                    continue;
                }
                rawLines.Add(line);
            }

            var expandedLines = new List<string>();
            var autoCloseAfterNext = new Stack<bool>();
            for (int li = 0; li < rawLines.Count; li++)
            {
                string cur = rawLines[li];
                // Merge `} else {` / `}` + `else` + `{`
                if (cur == "}" && li + 1 < rawLines.Count && (rawLines[li + 1] == "else" || Regex.IsMatch(rawLines[li + 1], @"^else\s*\{$")))
                {
                    if (rawLines[li + 1] == "else" && li + 2 < rawLines.Count && rawLines[li + 2] == "{")
                    {
                        expandedLines.Add("} else {");
                        li += 2;
                    }
                    else if (Regex.IsMatch(rawLines[li + 1], @"^else\s*\{$"))
                    {
                        expandedLines.Add("} else {");
                        li += 1;
                    }
                    else
                    {
                        // `} else` followed by braceless single statement
                        expandedLines.Add("} else {");
                        autoCloseAfterNext.Push(true);
                        li += 1;
                    }
                    continue;
                }

                // Allman `if (cond)` + `{` on next line
                var bareIf = Regex.Match(cur, @"^if\s*\((.+)\)$");
                if (bareIf.Success)
                {
                    expandedLines.Add($"if ({bareIf.Groups[1].Value}) {{");
                    if (li + 1 < rawLines.Count && rawLines[li + 1] == "{")
                        li += 1;
                    else
                        autoCloseAfterNext.Push(true);
                    continue;
                }

                // Standalone `else` + `{` on next line or braceless statement
                if (cur == "else")
                {
                    if (autoCloseAfterNext.Count > 0 && autoCloseAfterNext.Peek())
                        autoCloseAfterNext.Pop();
                    expandedLines.Add("} else {");
                    if (li + 1 < rawLines.Count && rawLines[li + 1] == "{")
                        li += 1;
                    else
                        autoCloseAfterNext.Push(true);
                    continue;
                }

                if (Regex.IsMatch(cur, @"^else\s*\{$"))
                {
                    if (autoCloseAfterNext.Count > 0 && autoCloseAfterNext.Peek())
                        autoCloseAfterNext.Pop();
                    expandedLines.Add("} else {");
                    continue;
                }

                expandedLines.Add(cur);
                if (autoCloseAfterNext.Count > 0 && autoCloseAfterNext.Peek() && cur != "{" && cur != "}")
                {
                    autoCloseAfterNext.Pop();
                    // Only emit `}` if the next line isn't `else` (which merges into `} else {`)
                    bool nextIsElse = li + 1 < rawLines.Count && (rawLines[li + 1] == "else" || Regex.IsMatch(rawLines[li + 1], @"^else\s*\{$"));
                    if (!nextIsElse)
                        expandedLines.Add("}");
                }
            }

            foreach (var line in expandedLines)
            {
                if (Regex.IsMatch(line, @"^\}\s*else\s*\{$") || Regex.IsMatch(line, @"^else\s*\{$"))
                {
                    _steps.Add(new VisualStep { Kind = StepKind.ElseBlock });
                    continue;
                }
                if (line == "}")
                {
                    _steps.Add(new VisualStep { Kind = StepKind.EndIf });
                    continue;
                }
                var ifM = Regex.Match(line, @"^if\s*\((.+)\)\s*\{$");
                if (ifM.Success)
                {
                    string cond = ifM.Groups[1].Value.Trim();
                    var fSet = Regex.Match(cond, @"^(?:StoryFlag|StackTestStoryFlag)\s*\(\s*(\d+)\s*\)$");
                    var fNot = Regex.Match(cond, @"^(?:StoryFlagNot|StackTestStoryFlagNot)\s*\(\s*(\d+)\s*\)$");
                    if (fSet.Success)
                        _steps.Add(new VisualStep { Kind = StepKind.IfStart, A = int.Parse(fSet.Groups[1].Value), B = 0 });
                    else if (fNot.Success)
                        _steps.Add(new VisualStep { Kind = StepKind.IfStart, A = int.Parse(fNot.Groups[1].Value), B = 1 });
                    else
                        _steps.Add(new VisualStep { Kind = StepKind.IfStart, B = 2, TextArg = cond });
                    continue;
                }

                var retM = Regex.Match(line, @"^return\s+(\d+)\s*;$");
                if (retM.Success)
                {
                    _steps.Add(new VisualStep { Kind = StepKind.GoToStep, A = int.Parse(retM.Groups[1].Value) });
                    continue;
                }

                if (Regex.IsMatch(line, @"^[A-Za-z_][A-Za-z0-9_]*\s*:$"))
                {
                    _steps.Add(new VisualStep { Kind = StepKind.RawStatement, TextArg = line });
                    continue;
                }

                var callM = Regex.Match(line, @"^([A-Za-z_][A-Za-z0-9_]*)\s*\(([^)]*)\)\s*;$");
                if (!callM.Success)
                {
                    if (Regex.IsMatch(line, @"^[A-Za-z_][A-Za-z0-9_]*\s*\(.*\)\s*;$"))
                    {
                        _steps.Add(new VisualStep { Kind = StepKind.RawStatement, TextArg = line });
                        continue;
                    }
                    HasUnparsedCode = true;
                    continue;
                }

                string rawName = callM.Groups[1].Value;
                string name = OpcodeTable.NameMap.TryGetValue(rawName, out var canonicalOp) ? canonicalOp.Name : rawName;
                var argsRaw = callM.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                int[] args = new int[argsRaw.Length];
                bool allInts = true;
                for (int i = 0; i < argsRaw.Length; i++)
                    if (!int.TryParse(argsRaw[i], out args[i])) { allInts = false; break; }
                if (!allInts)
                {
                    _steps.Add(new VisualStep { Kind = StepKind.RawStatement, TextArg = line });
                    continue;
                }

                VisualStep? parsed = (name, args.Length) switch
                {
                    ("SetEntityAnimation", 2) => new VisualStep { Kind = StepKind.PlayAnimation, A = args[0], B = args[1], Flag = true },
                    ("SetEntityAnimationNoWait", 2) => new VisualStep { Kind = StepKind.PlayAnimation, A = args[0], B = args[1], Flag = false },
                    ("SetActiveChar", 1) => new VisualStep { Kind = StepKind.SetActiveNpc, A = args[0] },
                    ("WalkToPosition", 3) => new VisualStep { Kind = StepKind.WalkToPosition, A = args[0], B = args[1], C = args[2] },
                    ("FlyToPosition", 3) => new VisualStep { Kind = StepKind.FlyToPosition, A = args[0], B = args[1], C = args[2] },
                    ("SetCharFacing", 2) => new VisualStep { Kind = StepKind.SetFacing, A = args[0], B = args[1] },
                    ("DespawnCharacter", 1) => new VisualStep { Kind = StepKind.DespawnNpc, A = args[0] },
                    ("ShowDecoration", 1) => new VisualStep { Kind = StepKind.FindCharacter, A = args[0] },
                    ("SpawnCharacter", 3) => new VisualStep { Kind = StepKind.SpawnCharacter, A = args[0], B = args[1], C = args[2] },
                    ("SetCharPositionInstant", 3) => new VisualStep { Kind = StepKind.SetPositionInstant, A = args[0], B = args[1], C = args[2] },
                    ("SetPlayerEffect", 3) => new VisualStep { Kind = StepKind.SetVelocity, A = args[0], B = args[1], C = args[2] },
                    ("WaitTouchChar", 1) => new VisualStep { Kind = StepKind.WaitTouchPlayer, A = args[0] },
                    ("SetEntityFollow", 2) => new VisualStep { Kind = StepKind.SetFollow, A = args[0], B = args[1] },
                    ("SetCharacterTransformation", 2) => new VisualStep { Kind = StepKind.TransformCharacter, A = args[0], B = args[1] },
                    ("SetCharHP", 2) => new VisualStep { Kind = StepKind.SetCharHp, A = args[0], B = args[1] },
                    ("SetCharEP", 2) => new VisualStep { Kind = StepKind.SetCharEp, A = args[0], B = args[1] },
                    ("SetCharacterSpecialAttack", 2) => new VisualStep { Kind = StepKind.SetSpecialAttack, A = args[0], B = args[1] },
                    ("SetCharacterFlag_Dynamic", 2) => new VisualStep { Kind = StepKind.SetSpecialAttack, A = args[0], B = args[1] },
                    ("ShowCharDamageEffect", 1) => new VisualStep { Kind = StepKind.ShowCharDamageEffect, A = args[0] },
                    ("FireKiBlastAtChar", 3) => new VisualStep { Kind = StepKind.FireKiBlast, A = args[0], B = args[1], C = args[2] },
                    ("FlashScreenColor", 5) => new VisualStep { Kind = StepKind.FlashScreenColor, A = args[0], B = args[1], C = args[2], D = args[3], E = args[4] },
                    ("RegisterScouterEntry", 1) => new VisualStep { Kind = StepKind.RegisterScouter, A = args[0] },
                    ("ShowBossHealthBar", 1) => new VisualStep { Kind = StepKind.ShowBossHealthBar, A = args[0], B = 0 },
                    ("ShowBossHealthBarRange", 3) => new VisualStep { Kind = StepKind.ShowBossHealthBar, A = args[0], B = 1, C = args[1], D = args[2] },
                    ("HideBossHealthBar", 0) => new VisualStep { Kind = StepKind.ShowBossHealthBar, B = 2 },
                    ("HideDecoration", 1) => new VisualStep { Kind = StepKind.HideDecoration, A = args[0] },
                    ("SetStoryFlag", 1) => new VisualStep { Kind = StepKind.StoryFlag, A = args[0], B = 0 },
                    ("ClearStoryFlag", 1) => new VisualStep { Kind = StepKind.StoryFlag, A = args[0], B = 1 },
                    ("StoryFlag", 1) => new VisualStep { Kind = StepKind.StoryFlag, A = args[0], B = 2 },
                    ("StoryFlagNot", 1) => new VisualStep { Kind = StepKind.StoryFlag, A = args[0], B = 3 },
                    ("SpawnItem", >= 1) => new VisualStep { Kind = StepKind.SpawnItem, A = args[0] },
                    ("RemoveItem", >= 1) => new VisualStep { Kind = StepKind.RemoveItem, A = args[0] },
                    ("PlayAudio", 1) => new VisualStep { Kind = StepKind.PlayAudio, A = args[0] },
                    ("PlayAudioBlocking", 2) => new VisualStep { Kind = StepKind.PlayAudioBlocking, A = args[0], B = args[1] },
                    ("TriggerMapEvent", 1) => new VisualStep { Kind = StepKind.TriggerMapEvent, A = args[0] },
                    ("PlayCharSFX", 2) => new VisualStep { Kind = StepKind.PlaySfxChar, A = args[0], B = args[1] },
                    ("PlayMusic", 1) => new VisualStep { Kind = StepKind.PlayMusic, A = args[0] },
                    ("WarpToMapWithSpawns", 5) => new VisualStep { Kind = StepKind.WarpToMap, A = args[0], B = args[1], C = args[2], D = args[3], E = args[4], Flag = true },
                    ("LoadMapWithSpawns", 5) => new VisualStep { Kind = StepKind.WarpToMap, A = args[0], B = args[1], C = args[2], D = args[3], E = args[4], Flag = true },
                    ("WarpToMapNoSpawns", 5) => new VisualStep { Kind = StepKind.WarpToMap, A = args[0], B = args[1], C = args[2], D = args[3], E = args[4], Flag = false },
                    ("LoadMapNoSpawns", 5) => new VisualStep { Kind = StepKind.WarpToMap, A = args[0], B = args[1], C = args[2], D = args[3], E = args[4], Flag = false },
                    ("WaitFrames", 1) => new VisualStep { Kind = StepKind.WaitFrames, A = args[0] },
                    ("SetCutsence", 1) => new VisualStep { Kind = StepKind.PlayerVisible, A = args[0] },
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
                _banner.Text = "Note: This script contains labels or advanced expressions. Edit it in 'Zenkai Code', or adding steps here will replace it.";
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
            _animPreviewBox2 = null;
            foreach (var bmp in _animFrames) bmp.Dispose();
            _animFrames.Clear();
            foreach (var bmp in _animFrames2) bmp.Dispose();
            _animFrames2.Clear();
        }

        private static int AnimIdToGroup(int animId) => animId switch
        {
            27 or 29 or 41 or 42 or 51 => 19,
            30 or 48 or 49 or 50 => 18,
            34 or 44 or 45 or 46 or 47 => 5,
            _ => animId,
        };

        private List<Bitmap> LoadSpriteFrames(int charOrSpriteId, int poseId, int? dirSlot)
        {
            var list = new List<Bitmap>();
            if (_rom == null || charOrSpriteId < 0 || poseId < 0) return list;
            int spriteId = ResolvePlayableSprite(charOrSpriteId);
            if (spriteId <= 0) return list;
            try
            {
                int group = AnimIdToGroup(poseId);
                int groupOff = FrameImport.FirstGroup + group * FrameImport.GroupSize;
                if (Enumerable.Range(0, 4).All(i => FrameImport.SlotFrameCount(_rom, spriteId, groupOff + i * 4) == 0))
                    groupOff = FrameImport.FirstGroup;
                int slot = dirSlot is >= 0 and <= 3 && FrameImport.SlotFrameCount(_rom, spriteId, groupOff + dirSlot.Value * 4) > 0
                    ? dirSlot.Value
                    : Enumerable.Range(0, 4).FirstOrDefault(i => FrameImport.SlotFrameCount(_rom, spriteId, groupOff + i * 4) > 0);
                int count = FrameImport.SlotFrameCount(_rom, spriteId, groupOff + slot * 4);
                for (int f = 0; f < count; f++)
                {
                    if (FrameImport.RenderSlot(_rom, spriteId, groupOff + slot * 4, f) is { } bmp)
                        list.Add(bmp);
                }
            }
            catch { }
            return list;
        }

        private void StartAnimPreview(int charOrSpriteId, int poseId, PictureBox box, int? dirSlot = null,
            int? charOrSpriteId2 = null, int poseId2 = 0, PictureBox? box2 = null)
        {
            StopAnimPreview();
            _animFrames.AddRange(LoadSpriteFrames(charOrSpriteId, poseId, dirSlot));
            if (_animFrames.Count > 0)
            {
                _animPreviewBox = box;
                box.Image = _animFrames[0];
            }

            if (charOrSpriteId2 != null && box2 != null)
            {
                _animFrames2.AddRange(LoadSpriteFrames(charOrSpriteId2.Value, poseId2, null));
                if (_animFrames2.Count > 0)
                {
                    _animPreviewBox2 = box2;
                    box2.Image = _animFrames2[0];
                }
            }

            _animTick = 0;
            if (_animFrames.Count > 1 || _animFrames2.Count > 1) _animTimer.Start();
        }

        private void StepAnimPreview()
        {
            if (!Visible || (_animFrames.Count <= 1 && _animFrames2.Count <= 1)) { _animTimer.Stop(); return; }
            _animTick++;
            if (_animPreviewBox != null && _animFrames.Count > 1)
                _animPreviewBox.Image = _animFrames[_animTick % _animFrames.Count];
            if (_animPreviewBox2 != null && _animFrames2.Count > 1)
                _animPreviewBox2.Image = _animFrames2[_animTick % _animFrames2.Count];
        }

        private void StopAudio()
        {
            try { _activePlayer?.Stop(); } catch { }
            _activePlayer?.Dispose();
            _activePlayer = null;
            _activeAudioStream?.Dispose();
            _activeAudioStream = null;
        }

        private void PlayWavStream(MemoryStream ms)
        {
            StopAudio();
            ms.Position = 0;
            _activeAudioStream = ms;
            _activePlayer = new SoundPlayer(ms);
            _activePlayer.Play();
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

                var ms = new MemoryStream(44 + pcm.Length);
                using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    bw.Write("RIFF"u8);
                    bw.Write(36 + pcm.Length);
                    bw.Write("WAVEfmt "u8);
                    bw.Write(16);
                    bw.Write((short)1);
                    bw.Write((short)1);
                    bw.Write(s.Rate);
                    bw.Write(s.Rate);
                    bw.Write((short)1);
                    bw.Write((short)8);
                    bw.Write("data"u8);
                    bw.Write(pcm.Length);
                    for (int i = 0; i < pcm.Length; i++)
                        bw.Write((byte)((sbyte)pcm[i] + 128));
                    bw.Flush();
                }
                PlayWavStream(ms);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not play SFX #{sfxId}: {ex.Message}", "Play Audio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void PlayMusicTrack(int trackId)
        {
            if (_rom == null || !AudioTables.IsSupported(_rom))
            {
                MessageBox.Show("Music playback requires a loaded US (ALFE) ROM.", "Play Music", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (trackId < 0 || trackId >= AudioTables.MusicCount)
            {
                MessageBox.Show($"Music Track {trackId} is outside the music table (0..{AudioTables.MusicCount - 1}).", "Play Music", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                var song = AudioTables.ReadSong(_rom, trackId);
                var rendered = SongRenderer.Render(_rom, trackId, song, maxSeconds: 30);
                if (rendered.Pcm.Length == 0)
                {
                    MessageBox.Show($"Music Track #{trackId} produced no audio.", "Play Music", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                int dataBytes = rendered.Pcm.Length * 2;
                var ms = new MemoryStream(44 + dataBytes);
                using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    bw.Write("RIFF"u8);
                    bw.Write(36 + dataBytes);
                    bw.Write("WAVEfmt "u8);
                    bw.Write(16);
                    bw.Write((short)1);
                    bw.Write((short)2); // stereo
                    bw.Write(rendered.Rate);
                    bw.Write(rendered.Rate * 4);
                    bw.Write((short)4);
                    bw.Write((short)16);
                    bw.Write("data"u8);
                    bw.Write(dataBytes);
                    foreach (short sample in rendered.Pcm)
                        bw.Write(sample);
                    bw.Flush();
                }
                PlayWavStream(ms);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not play Music Track #{trackId}: {ex.Message}", "Play Music", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static PictureBox MakePreviewBox() => new()
        {
            Width = 72, Height = 72, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(30, 30, 34), SizeMode = PictureBoxSizeMode.Zoom,
            Margin = new Padding(8, 2, 2, 2),
        };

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
                r.Controls.Add(new Label { Text = label, Width = 86, Margin = new Padding(0, 5, 3, 0) });
                r.Controls.AddRange(cs);
                flow.Controls.Add(r);
            }

            ComboBox ListCombo(List<NamedId> items, int selectedId, Action<int> onChange)
            {
                var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180, Enabled = !_readOnly };
                cb.Items.AddRange(items.ToArray());
                cb.SelectedItem = items.FirstOrDefault(x => x.Id == selectedId) ?? items.FirstOrDefault();
                cb.SelectedIndexChanged += (_, _) => { if (cb.SelectedItem is NamedId n) { onChange(n.Id); RefreshList(idx); EmitCode(); } };
                return cb;
            }

            ComboBox ArrayCombo(NamedId[] items, int selectedId, Action<int> onChange)
            {
                var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180, Enabled = !_readOnly };
                cb.Items.AddRange(items);
                cb.SelectedItem = items.FirstOrDefault(x => x.Id == selectedId) ?? items[0];
                cb.SelectedIndexChanged += (_, _) => { if (cb.SelectedItem is NamedId n) { onChange(n.Id); RefreshList(idx); EmitCode(); } };
                return cb;
            }

            NumericUpDown Num(int val, int min, int max, Action<int> onChange)
            {
                var nud = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max), Width = 72, Enabled = !_readOnly };
                nud.ValueChanged += (_, _) => { onChange((int)nud.Value); RefreshList(idx); EmitCode(); };
                return nud;
            }

            void BuildWithPreview(Action<Action<string, Control>> addLeftRows, PictureBox pic1, PictureBox? pic2 = null)
            {
                var outer = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                var leftCols = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                addLeftRows((lbl, c) =>
                {
                    var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
                    r.Controls.Add(new Label { Text = lbl, Width = 80, Margin = new Padding(0, 5, 3, 0) });
                    r.Controls.Add(c);
                    leftCols.Controls.Add(r);
                });
                outer.Controls.Add(leftCols);
                outer.Controls.Add(pic1);
                if (pic2 != null) outer.Controls.Add(pic2);
                flow.Controls.Add(outer);
            }

            switch (s.Kind)
            {
                case StepKind.MessageStep:
                    {
                        var titleLbl = new Label
                        {
                            Text = $"Message – Step {idx + 1}",
                            AutoSize = true,
                            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                            ForeColor = Color.FromArgb(26, 92, 64),
                            Margin = new Padding(0, 0, 0, 3),
                        };
                        flow.Controls.Add(titleLbl);

                        var topRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 3) };
                        var iconBox = new PictureBox
                        {
                            Size = new Size(44, 44),
                            SizeMode = PictureBoxSizeMode.Zoom,
                            BorderStyle = BorderStyle.FixedSingle,
                            BackColor = Color.FromArgb(24, 32, 48),
                            Image = GetMsgPortrait(s.MsgCharacter).Image ?? GetMsgFallbackIcon(),
                            Margin = new Padding(0, 0, 6, 0),
                        };
                        var rightCol = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };

                        var spkCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, Margin = new Padding(0, 0, 0, 3) };
                        for (int sid = 0; sid <= 114; sid++)
                            spkCombo.Items.Add(DialogPreview.SpeakerLabel(_romBytesCache, (byte)sid));
                        if (s.MsgCharacter < spkCombo.Items.Count) spkCombo.SelectedIndex = s.MsgCharacter;

                        var posRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                        var posCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 132, Margin = new Padding(0, 0, 6, 0) };
                        posCombo.Items.AddRange(new object[] { "Auto (engine)", "Top (Y 40)", "Middle (Y 80)", "Bottom (Y 120)" });
                        posCombo.SelectedIndex = Math.Clamp((int)s.MsgPosition, 0, 3);
                        var centerChk = new CheckBox { Text = "Centre (^)", AutoSize = true, Checked = s.MsgCenter, Margin = new Padding(0, 3, 0, 0) };
                        posRow.Controls.Add(posCombo);
                        posRow.Controls.Add(centerChk);

                        rightCol.Controls.Add(spkCombo);
                        rightCol.Controls.Add(posRow);
                        topRow.Controls.Add(iconBox);
                        topRow.Controls.Add(rightCol);
                        flow.Controls.Add(topRow);

                        // Show preceding Audio SFX ID and Play Animation from commands directly above this Message
                        var ctxParts = new List<string>();
                        for (int k = idx - 1; k >= 0; k--)
                        {
                            var prev = _steps[k];
                            if (prev.Kind is StepKind.MessageStep or StepKind.EndStep or StepKind.JumpStep) break;
                            if (prev.Kind == StepKind.PlayAudio) ctxParts.Insert(0, $"Audio SFX ID: {prev.A}");
                            else if (prev.Kind == StepKind.PlaySfxChar) ctxParts.Insert(0, $"Char {prev.A} SFX ID: {prev.B}");
                            else if (prev.Kind == StepKind.PlayAnimation) ctxParts.Insert(0, $"Play Anim: {CharName(prev.A)} ({PoseName(prev.B)})");
                            else if (prev.Kind == StepKind.SetActiveNpc) ctxParts.Insert(0, $"Active Char: {CharName(prev.A)}");
                        }
                        string spkName = DialogPreview.SpeakerLabel(_romBytesCache, s.MsgCharacter);
                        string detailsText = ctxParts.Count > 0
                            ? $"Name: {spkName}  |  {string.Join("  ·  ", ctxParts.Take(3))}"
                            : $"Name: {spkName}  |  Pos: {s.MsgPosition}" + (s.MsgCenter ? "  ·  Centred" : "");
                        var detailsLbl = new Label
                        {
                            Text = detailsText,
                            AutoSize = true,
                            MaximumSize = new Size(340, 0),
                            ForeColor = Color.FromArgb(64, 74, 88),
                            Font = new Font("Segoe UI", 7.5f),
                            Margin = new Padding(0, 0, 0, 3),
                        };
                        flow.Controls.Add(detailsLbl);

                        var msgEdit = new TextBox
                        {
                            Multiline = true,
                            ScrollBars = ScrollBars.Vertical,
                            AcceptsReturn = true,
                            Font = new Font("Consolas", 9.5f),
                            Width = 336,
                            Height = 74,
                            Text = s.MsgText,
                        };
                        flow.Controls.Add(msgEdit);

                        spkCombo.SelectedIndexChanged += (_, _) =>
                        {
                            if (spkCombo.SelectedIndex < 0) return;
                            s.MsgCharacter = (byte)spkCombo.SelectedIndex;
                            iconBox.Image = GetMsgPortrait(s.MsgCharacter).Image ?? GetMsgFallbackIcon();
                            string newName = DialogPreview.SpeakerLabel(_romBytesCache, s.MsgCharacter);
                            detailsLbl.Text = ctxParts.Count > 0
                                ? $"Name: {newName}  |  {string.Join("  ·  ", ctxParts.Take(3))}"
                                : $"Name: {newName}  |  Pos: {s.MsgPosition}" + (s.MsgCenter ? "  ·  Centred" : "");
                            RefreshList(idx);
                            EmitCode();
                        };
                        posCombo.SelectedIndexChanged += (_, _) =>
                        {
                            if (posCombo.SelectedIndex < 0) return;
                            s.MsgPosition = (BoxPosition)posCombo.SelectedIndex;
                            EmitCode();
                        };
                        centerChk.CheckedChanged += (_, _) =>
                        {
                            s.MsgCenter = centerChk.Checked;
                            EmitCode();
                        };
                        msgEdit.TextChanged += (_, _) =>
                        {
                            s.MsgText = msgEdit.Text;
                            RefreshList(idx);
                            EmitCode();
                        };
                        break;
                    }
                case StepKind.EndStep:
                    flow.Controls.Add(new Label { Text = "End of conversation — execution stops here.", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 6, 0, 0) });
                    break;
                case StepKind.JumpStep:
                    flow.Controls.Add(new Label { Text = $"Mode 5 Jump to table 0x{0x08000000 | s.JumpTarget:X8}", AutoSize = true, ForeColor = Color.FromArgb(90, 55, 160), Margin = new Padding(0, 6, 0, 0) });
                    break;
                case StepKind.RawScriptStep:
                    {
                        var rawHdr = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 3) };
                        var rawLbl = new Label { Text = s.ScriptReadOnly ? "Raw Script (Read-Only):" : "Raw Script Code:", AutoSize = true, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(0, 4, 6, 0) };
                        var rawBox = new TextBox
                        {
                            Multiline = true,
                            ScrollBars = ScrollBars.Vertical,
                            AcceptsReturn = true,
                            Font = new Font("Consolas", 9f),
                            Width = 336,
                            Height = 140,
                            Text = s.TextArg,
                            ReadOnly = s.ScriptReadOnly,
                        };
                        rawHdr.Controls.Add(rawLbl);
                        if (s.ScriptReadOnly)
                        {
                            var unlockBtn = new Button { Text = "Unlock Editing", AutoSize = true, Height = 23 };
                            unlockBtn.Click += (_, _) =>
                            {
                                s.ScriptReadOnly = false;
                                rawBox.ReadOnly = false;
                                rawLbl.Text = "Raw Script Code:";
                                unlockBtn.Visible = false;
                            };
                            rawHdr.Controls.Add(unlockBtn);
                        }
                        flow.Controls.Add(rawHdr);
                        rawBox.TextChanged += (_, _) => { s.TextArg = rawBox.Text; RefreshList(idx); EmitCode(); };
                        flow.Controls.Add(rawBox);
                        break;
                    }
                case StepKind.PlayAnimation:
                    {
                        var pic = MakePreviewBox();
                        BuildWithPreview(add =>
                        {
                            add("Character:", ListCombo(_characters, s.A, v => s.A = v));
                            add("Pose / Anim:", ArrayCombo(Poses, s.B, v => s.B = v));
                            add("Anim ID (0-63):", Num(s.B, 0, 63, v => s.B = v));
                            var waitChk = new CheckBox { Text = "Wait for animation to finish", Checked = s.Flag, AutoSize = true, Enabled = !_readOnly };
                            waitChk.CheckedChanged += (_, _) => { s.Flag = waitChk.Checked; RefreshList(idx); EmitCode(); };
                            add("", waitChk);
                        }, pic);
                        StartAnimPreview(s.A, s.B, pic);
                        break;
                    }

                case StepKind.SetActiveNpc:
                case StepKind.DespawnNpc:
                case StepKind.WaitTouchPlayer:
                case StepKind.ShowCharDamageEffect:
                case StepKind.WalkToPosition:
                case StepKind.FlyToPosition:
                case StepKind.SpawnCharacter:
                case StepKind.SetPositionInstant:
                case StepKind.SetVelocity:
                case StepKind.SetFacing:
                    {
                        var pic = MakePreviewBox();
                        BuildWithPreview(add =>
                        {
                            add("Character:", ListCombo(_characters, s.A, v => s.A = v));
                            if (s.Kind == StepKind.SetFacing)
                                add("Direction:", ArrayCombo(Directions, s.B, v => s.B = v));
                            else if (s.Kind == StepKind.SetVelocity)
                            {
                                add("Velocity X:", Num(s.B, -32768, 32767, v => s.B = v));
                                add("Velocity Y:", Num(s.C, -32768, 32767, v => s.C = v));
                            }
                            else if (s.Kind is StepKind.WalkToPosition or StepKind.FlyToPosition or StepKind.SpawnCharacter or StepKind.SetPositionInstant)
                            {
                                add("Target X:", Num(s.B, 0, 4096, v => s.B = v));
                                add("Target Y:", Num(s.C, 0, 4096, v => s.C = v));
                            }
                        }, pic);
                        int pose = s.Kind switch
                        {
                            StepKind.WalkToPosition => 1,
                            StepKind.FlyToPosition => 12,
                            StepKind.ShowCharDamageEffect => 2,
                            _ => 0,
                        };
                        StartAnimPreview(s.A, pose, pic, s.Kind == StepKind.SetFacing ? s.B : null);
                        break;
                    }

                case StepKind.SetCharHp:
                case StepKind.SetCharEp:
                case StepKind.SetSpecialAttack:
                    {
                        var pic = MakePreviewBox();
                        BuildWithPreview(add =>
                        {
                            add("Character:", ListCombo(_characters, s.A, v => s.A = v));
                            if (s.Kind == StepKind.SetSpecialAttack)
                                add("Special Attack:", ArrayCombo(SpecialAttackTypes, s.B, v => s.B = v));
                            else
                                add(s.Kind == StepKind.SetCharHp ? "HP:" : "EP:", Num(s.B, 0, 65535, v => s.B = v));
                        }, pic);
                        StartAnimPreview(s.A, 0, pic);
                        break;
                    }

                case StepKind.SetFollow:
                case StepKind.FireKiBlast:
                case StepKind.TransformCharacter:
                    {
                        var pic1 = MakePreviewBox();
                        var pic2 = MakePreviewBox();
                        BuildWithPreview(add =>
                        {
                            add(s.Kind switch { StepKind.FireKiBlast => "Attacker:", StepKind.TransformCharacter => "Character:", _ => "Follower:" }, ListCombo(_characters, s.A, v => s.A = v));
                            add(s.Kind == StepKind.TransformCharacter ? "New Form:" : "Target:", ListCombo(_characters, s.B, v => s.B = v));
                            if (s.Kind == StepKind.FireKiBlast)
                                add("Speed:", Num(s.C, 1, 1000, v => s.C = v));
                        }, pic1, pic2);
                        StartAnimPreview(s.A, s.Kind == StepKind.FireKiBlast ? 5 : 0, pic1, null, s.B, s.Kind == StepKind.TransformCharacter ? 9 : 0, pic2);
                        break;
                    }

                case StepKind.FlashScreenColor:
                    {
                        var pic = MakePreviewBox();
                        var swatch = new Panel
                        {
                            Width = 36, Height = 24, BorderStyle = BorderStyle.FixedSingle,
                            BackColor = Color.FromArgb(Math.Clamp(s.B, 0, 255), Math.Clamp(s.C, 0, 255), Math.Clamp(s.D, 0, 255)),
                            Margin = new Padding(4, 2, 4, 2),
                        };
                        var pickBtn = new Button { Text = "Pick Color...", AutoSize = true, Enabled = !_readOnly };
                        pickBtn.Click += (_, _) =>
                        {
                            using var dlg = new ColorDialog { Color = swatch.BackColor, FullOpen = true };
                            if (dlg.ShowDialog() == DialogResult.OK)
                            {
                                s.B = dlg.Color.R; s.C = dlg.Color.G; s.D = dlg.Color.B;
                                RefreshList(idx);
                                EmitCode();
                            }
                        };
                        BuildWithPreview(add =>
                        {
                            add("Character:", ListCombo(_characters, s.A, v => s.A = v));
                            var rgbRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                            rgbRow.Controls.Add(Num(s.B, 0, 255, v => s.B = v));
                            rgbRow.Controls.Add(Num(s.C, 0, 255, v => s.C = v));
                            rgbRow.Controls.Add(Num(s.D, 0, 255, v => s.D = v));
                            rgbRow.Controls.Add(swatch);
                            rgbRow.Controls.Add(pickBtn);
                            add("R / G / B:", rgbRow);
                            add("Frames:", Num(s.E, 1, 3600, v => s.E = v));
                        }, pic);
                        StartAnimPreview(s.A, 0, pic);
                        break;
                    }

                case StepKind.ShowBossHealthBar:
                    {
                        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Enabled = !_readOnly };
                        mode.Items.AddRange(new object[] { "Show Boss HP Bar", "Show Boss HP Bar Range (Min / Max)", "Hide Boss HP Bar" });
                        mode.SelectedIndex = Math.Clamp(s.B, 0, 2);
                        mode.SelectedIndexChanged += (_, _) => { s.B = mode.SelectedIndex; RefreshList(idx); BuildStepEditor(); EmitCode(); };
                        if (s.B == 2)
                        {
                            AddRow("Mode:", mode);
                            break;
                        }
                        var pic = MakePreviewBox();
                        BuildWithPreview(add =>
                        {
                            add("Mode:", mode);
                            add("Character:", ListCombo(_characters, s.A, v => s.A = v));
                            add("Char ID:", Num(s.A, 0, 255, v => s.A = v));
                            if (s.B == 1)
                            {
                                add("Min HP:", Num(s.C, 0, 65535, v => s.C = v));
                                add("Max HP:", Num(s.D, 0, 65535, v => s.D = v));
                            }
                        }, pic);
                        StartAnimPreview(s.A, 0, pic);
                        break;
                    }

                case StepKind.RegisterScouter:
                    {
                        var pic = MakePreviewBox();
                        BuildWithPreview(add =>
                        {
                            add("Scouter Entry:", ListCombo(_scouters, s.A, v => s.A = v));
                            add("Entry ID:", Num(s.A, 0, 255, v => s.A = v));
                        }, pic);
                        int spr = ResolveScouterSprite(s.A);
                        if (spr > 0) StartAnimPreview(spr, 0, pic);
                        break;
                    }

                case StepKind.FindCharacter:
                case StepKind.HideDecoration:
                    {
                        var pic = MakePreviewBox();
                        string note = _layoutOffset <= 0 ? "Open from Dragon Radar to preview area decorations." : "";
                        if (_rom != null && _layoutOffset > 0)
                        {
                            try
                            {
                                var objs = EntityReader.ReadGraphicObjects(_rom, _layoutOffset);
                                var sprites = MapRenderer.RenderGraphicObjectSprites(_rom, AlfeGame(), _layoutOffset);
                                if (s.A >= 0 && s.A < objs.Count && sprites.TryGetValue(objs[s.A].SourceAddress, out var bmp))
                                    pic.Image = bmp;
                                else
                                    note = $"Area has {objs.Count} decoration(s) (0..{Math.Max(0, objs.Count - 1)}).";
                            }
                            catch { }
                        }
                        BuildWithPreview(add =>
                        {
                            add("Decoration #:", Num(s.A, 0, 63, v => s.A = v));
                            if (note.Length > 0) add("", new Label { Text = note, AutoSize = true, ForeColor = Color.DimGray });
                        }, pic);
                        break;
                    }

                case StepKind.SpawnItem:
                case StepKind.RemoveItem:
                    {
                        var pic = MakePreviewBox();
                        if (_rom != null)
                        {
                            try { pic.Image = ItemIconReader.GetIcon(_rom, AlfeGame(), s.A); } catch { }
                        }
                        BuildWithPreview(add =>
                        {
                            add("Item:", ListCombo(_items, s.A, v => s.A = v));
                            add("Item ID:", Num(s.A, 0, 255, v => s.A = v));
                        }, pic);
                        break;
                    }

                case StepKind.PlayAudio:
                    {
                        var playBtn = new Button { Text = "Play SFX", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
                        var stopBtn = new Button { Text = "Stop", AutoSize = true, Margin = new Padding(4, 0, 0, 0) };
                        playBtn.Click += (_, _) => PlaySfx(s.A);
                        stopBtn.Click += (_, _) => StopAudio();
                        AddRow("Audio / SFX ID:", Num(s.A, 0, AudioTables.SfxCount - 1, v => s.A = v), playBtn, stopBtn);
                        break;
                    }

                case StepKind.PlayAudioBlocking:
                    {
                        var playBtn = new Button { Text = "Play SFX #43", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
                        var stopBtn = new Button { Text = "Stop", AutoSize = true, Margin = new Padding(4, 0, 0, 0) };
                        playBtn.Click += (_, _) => PlaySfx(43);
                        stopBtn.Click += (_, _) => StopAudio();
                        AddRow("Intensity (0-255):", Num(s.A, 0, 255, v => s.A = v), playBtn, stopBtn);
                        AddRow("Duration (frames):", Num(s.B, 1, 65535, v => s.B = v));
                        break;
                    }

                case StepKind.TriggerMapEvent:
                    AddRow("Map Event ID:", Num(s.A, 0, 255, v => s.A = v));
                    break;

                case StepKind.PlaySfxChar:
                    {
                        var pic = MakePreviewBox();
                        var playBtn = new Button { Text = "Play SFX", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
                        var stopBtn = new Button { Text = "Stop", AutoSize = true, Margin = new Padding(4, 0, 0, 0) };
                        playBtn.Click += (_, _) => PlaySfx(s.B);
                        stopBtn.Click += (_, _) => StopAudio();
                        BuildWithPreview(add =>
                        {
                            add("Character:", ListCombo(_characters, s.A, v => s.A = v));
                            var sfxRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                            sfxRow.Controls.Add(Num(s.B, 0, AudioTables.SfxCount - 1, v => s.B = v));
                            sfxRow.Controls.Add(playBtn);
                            sfxRow.Controls.Add(stopBtn);
                            add("SFX ID:", sfxRow);
                        }, pic);
                        StartAnimPreview(s.A, 0, pic);
                        break;
                    }

                case StepKind.PlayMusic:
                    {
                        var playBtn = new Button { Text = "Play Music", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
                        var stopBtn = new Button { Text = "Stop", AutoSize = true, Margin = new Padding(4, 0, 0, 0) };
                        playBtn.Click += (_, _) => PlayMusicTrack(s.A);
                        stopBtn.Click += (_, _) => StopAudio();
                        AddRow("Music Track #:", Num(s.A, 0, AudioTables.MusicCount - 1, v => s.A = v), playBtn, stopBtn);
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

                case StepKind.WarpToMap:
                    var warpMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, Enabled = !_readOnly };
                    warpMode.Items.AddRange(new object[] { "WarpToMapWithSpawns", "WarpToMapNoSpawns" });
                    warpMode.SelectedIndex = s.Flag ? 0 : 1;
                    warpMode.SelectedIndexChanged += (_, _) => { s.Flag = warpMode.SelectedIndex == 0; RefreshList(idx); EmitCode(); };
                    AddRow("Warp Type:", warpMode);
                    AddRow("Zone:", Num(s.A, 0, 254, v => s.A = v));
                    AddRow("Area:", Num(s.B, 0, 255, v => s.B = v));
                    AddRow("Variation:", Num(s.C, 1, 16, v => s.C = v));
                    AddRow("Spawn X:", Num(s.D, 0, 4096, v => s.D = v));
                    AddRow("Spawn Y:", Num(s.E, 0, 4096, v => s.E = v));
                    break;

                case StepKind.WaitFrames:
                    AddRow("Frames (60=1s):", Num(s.A, 1, 3600, v => s.A = v));
                    break;

                case StepKind.PlayerVisible:
                    var visCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Enabled = !_readOnly };
                    visCombo.Items.AddRange(new object[] { "0 - Begin Cutscene", "1 - End Cutscene" });
                    visCombo.SelectedIndex = s.A != 0 ? 1 : 0;
                    visCombo.SelectedIndexChanged += (_, _) => { s.A = visCombo.SelectedIndex; RefreshList(idx); EmitCode(); };
                    AddRow("Cutscene:", visCombo);
                    break;

                case StepKind.FadeScreen:
                    var fadeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, Enabled = !_readOnly };
                    fadeCombo.Items.AddRange(new object[] { "Fade Out (Black)", "Fade From White", "Fade To White", "White Fade Out" });
                    fadeCombo.SelectedIndex = Math.Clamp(s.A, 0, 3);
                    fadeCombo.SelectedIndexChanged += (_, _) => { s.A = fadeCombo.SelectedIndex; RefreshList(idx); EmitCode(); };
                    AddRow("Effect:", fadeCombo);
                    AddRow("Speed:", Num(s.B, 0, 65535, v => s.B = v));
                    break;

                case StepKind.Camera:
                    var camMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, Enabled = !_readOnly };
                    camMode.Items.AddRange(new object[] { "Center on Character", "Pan to Position (X, Y)" });
                    camMode.SelectedIndex = s.Flag ? 1 : 0;
                    camMode.SelectedIndexChanged += (_, _) => { s.Flag = camMode.SelectedIndex == 1; RefreshList(idx); EmitCode(); };
                    AddRow("Camera Mode:", camMode);
                    if (s.Flag)
                    {
                        AddRow("Target X:", Num(s.A, 0, 4096, v => s.A = v));
                        AddRow("Target Y:", Num(s.B, 0, 4096, v => s.B = v));
                        AddRow("Speed:", Num(s.C, 0, 65535, v => s.C = v));
                    }
                    else
                    {
                        AddRow("Character:", ListCombo(_characters, s.A, v => s.A = v));
                    }
                    break;

                case StepKind.GoToStep:
                    switch (ReturnKind)
                    {
                        case ScriptReturnKind.MusicId:
                        {
                            var playBtn = new Button { Text = "Play Music", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
                            var stopBtn = new Button { Text = "Stop", AutoSize = true, Margin = new Padding(4, 0, 0, 0) };
                            playBtn.Click += (_, _) => PlayMusicTrack(s.A);
                            stopBtn.Click += (_, _) => StopAudio();
                            AddRow("Music Track #:", Num(s.A, 0, Math.Max(255, AudioTables.MusicCount - 1), v => s.A = v), playBtn, stopBtn);
                            AddRow("Meaning:", new Label
                            {
                                Text = "In a Music Script, 'return N;' selects which BGM track plays on this map.",
                                AutoSize = true,
                                ForeColor = Color.DimGray,
                                Margin = new Padding(0, 4, 0, 0),
                            });
                            break;
                        }
                        case ScriptReturnKind.MapNameId:
                        {
                            var nameBox = new TextBox
                            {
                                Width = 340,
                                ReadOnly = true,
                                Text = MapNamePreview(s.A) ?? "(no text)",
                            };
                            var num = Num(s.A, 0, 65535, v =>
                            {
                                s.A = v;
                                nameBox.Text = MapNamePreview(v) ?? "(no text)";
                            });
                            AddRow("Map Name ID:", num);
                            AddRow("Map Name Text:", nameBox);
                            break;
                        }
                        case ScriptReturnKind.VariationId:
                            AddRow("Map Variation #:", Num(s.A, 0, 255, v => s.A = v));
                            break;
                        case ScriptReturnKind.GenericValue:
                            AddRow("Return Value:", Num(s.A, 0, 65535, v => s.A = v));
                            break;
                        default:
                        {
                            var previewBox = new TextBox
                            {
                                Width = 380,
                                Height = 72,
                                Multiline = true,
                                ReadOnly = true,
                                ScrollBars = ScrollBars.Vertical,
                                Text = DescribeDialogueStep?.Invoke(s.A) ?? "(step not found in this table)",
                            };
                            var num = Num(s.A, 0, 511, v =>
                            {
                                s.A = v;
                                previewBox.Text = DescribeDialogueStep?.Invoke(v) ?? "(step not found in this table)";
                            });
                            AddRow("Dialogue Step #:", num);
                            AddRow("Step Content:", previewBox);
                            break;
                        }
                    }
                    break;

                case StepKind.IfStart:
                    var ifType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Enabled = !_readOnly };
                    ifType.Items.AddRange(new object[] { "Story Flag is SET", "Story Flag is NOT set", "Custom Condition" });
                    ifType.SelectedIndex = Math.Clamp(s.B, 0, 2);
                    ifType.SelectedIndexChanged += (_, _) => { s.B = ifType.SelectedIndex; RefreshList(idx); EmitCode(); };
                    AddRow("Condition:", ifType);
                    if (s.B < 2)
                        AddRow("Flag #:", Num(s.A, 0, 407, v => s.A = v));
                    else
                    {
                        var condBox = new TextBox { Text = s.TextArg, Width = 280, ReadOnly = _readOnly };
                        condBox.TextChanged += (_, _) => { s.TextArg = condBox.Text; EmitCode(); };
                        AddRow("Expression:", condBox);
                    }
                    break;

                case StepKind.ElseBlock:
                    AddRow("Else Block:", new Label { Text = "Runs when the matching 'If' condition is false. Place 'End If' after it.", AutoSize = true, ForeColor = Color.DimGray });
                    break;

                case StepKind.EndIf:
                    AddRow("End If:", new Label { Text = "Closes the current 'If' or 'Else' block.", AutoSize = true, ForeColor = Color.DimGray });
                    break;

                case StepKind.RawStatement:
                    var stmtBox = new TextBox { Width = 320, Text = s.TextArg ?? "", ReadOnly = _readOnly };
                    stmtBox.TextChanged += (_, _) => { s.TextArg = stmtBox.Text; RefreshList(idx); EmitCode(); };
                    AddRow("Statement:", stmtBox);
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
                    OpcodeTable.ArgHints.TryGetValue(s.OpcodeName, out var hints);
                    for (int a = 0; a < s.Args.Length; a++)
                    {
                        int argIndex = a;
                        string argLabel = hints != null && a < hints.Length ? $"{hints[a]}:" : $"Arg {a + 1}:";
                        AddRow(argLabel, Num(s.Args[a], -32768, 65535, v => s.Args[argIndex] = v));
                    }
                    break;
            }

            _editorHost.Controls.Add(flow);
        }
    }
}
