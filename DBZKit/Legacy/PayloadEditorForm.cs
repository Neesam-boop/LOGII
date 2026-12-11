using DrGero.Quests;
using Legacy.Zenkai;
using ScintillaNET;

namespace Legacy
{
    /// <summary>
    /// The "micro Legacy": a small in-process editor for one trigger's or object's payload --
    /// either a conversation/pickup sequence (a list of message and script steps you can add,
    /// remove and reorder) or, for triggers whose payload is plain bytecode, a single script.
    /// Uses the real Zenkai editor (highlighting, autocomplete incl. variables/labels, squiggles).
    ///
    /// It only edits; the caller writes the result back (DialogWriter.WriteSequence for a
    /// sequence, raw bytes for a plain script) and repoints the payload field.
    /// </summary>
    internal sealed class PayloadEditorForm : Form
    {
        internal sealed class Step
        {
            public bool IsScript;
            public byte Character;   // messages only: who's speaking (CharacterId)
            public string Text = ""; // message text (without its position/centre prefix), or Zenkai source for a script
            public BoxPosition Position; // messages only: '!' / '@' / '#'
            public bool Center;          // messages only: '^'

            // Whole-table editing (2026-11-15): the list is every slot of the dialog table, in order.
            public bool IsEnd;             // an end marker: the conversation that runs into it stops here
            public Step? NextTalk;         // end markers: the next talk with this character starts at this step (null = the top)
            public uint EndRaw;            // end markers: the value as read, kept when it doesn't name a step
            public byte[]? RawEntry;       // a mode-5 jump to another table: shown, movable, not editable
            public int JumpTarget;
            public byte[]? ArgScript;      // messages only: the script that fills in %s / %d (kept as it is)
            public Step? Next;             // continue at this step instead of the following one (null = the following one)
            public int OriginalEntryOffset; // where this entry already is in the ROM (0 = new)
            public string OriginalKey = ""; // Key() when it was read / last applied
            // Scripts: the bytes as they are in the ROM. While the text is untouched (Text == BaselineText) these bytes
            // are what gets written, so a script nobody edited is never put through disassemble + assemble. Only its
            // "return N" step numbers are patched, in place, when steps are added, removed or moved.
            public byte[]? OriginalBytes;
            public string BaselineText = "";
            // The text shown is not a faithful copy of the script (it uses something Zenkai has no syntax for yet), so
            // typing in it would lose part of the script. Shown read-only; still movable and removable.
            public bool ScriptReadOnly;
            public bool TextUntouched => IsScript && OriginalBytes != null && Text == BaselineText;

            public bool Highlighted;     // part of the conversations asked for (quest or idle); the others are drawn grey

            public bool IsLocked => IsEnd;
            public string Key() => IsEnd ? ""
                : RawEntry != null ? $"JUMP|{JumpTarget}"
                : IsScript ? Text
                : $"{Character}|{Position}|{Center}|{Text.Replace("\r\n", "\n")}|{Convert.ToHexString(ArgScript ?? Array.Empty<byte>())}";
            public bool Unchanged => OriginalEntryOffset > 0 && (IsLocked || Key() == OriginalKey);
        }

        private readonly List<Step> _steps;
        private readonly bool _rawScript;

        private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 20 };
        private readonly Scintilla _script = new() { Dock = DockStyle.Fill };
        private readonly TabControl _scriptTabs = new() { Dock = DockStyle.Fill, Visible = false };
        private readonly VisualScriptBuilder _visualBuilder = new() { Dock = DockStyle.Fill };
        private readonly TextBox _message = new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, Font = new Font("Consolas", 10f) };
        private readonly NumericUpDown _character = new() { Minimum = 0, Maximum = 255, Width = 56 };
        private readonly ComboBox _speakerCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };
        private readonly Panel _messagePanel = new() { Dock = DockStyle.Fill, Visible = false };
        private readonly Panel _argPanel = new() { Dock = DockStyle.Bottom, Height = 64, Padding = new Padding(4) };
        private readonly TextBox _argScriptBox = new() { Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };
        private readonly Panel _jumpPanel = new() { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(16) };
        private readonly TextBox _jumpTargetBox = new() { Width = 140, Font = new Font("Consolas", 10f) };
        private readonly Button _openJumpTargetBtn = new() { Text = "Open Target Table...", AutoSize = true, Height = 26 };
        private readonly Action<int, Action<int>>? _openJumpTarget;
        private readonly Func<int, int, string?>? _saveCondition;
        private readonly ComboBox _condMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };
        private readonly NumericUpDown _condFlag = new() { Minimum = 0, Maximum = 65535, Width = 78 };
        private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };

        // Live preview of the selected message: portrait, box position and width (see DialogPreview).
        private readonly ComboBox _position = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
        private readonly CheckBox _center = new() { Text = "Centre text (^)", AutoSize = true };
        private readonly Label _speakerInfo = new() { Dock = DockStyle.Fill, Padding = new Padding(6, 2, 4, 2), ForeColor = Color.DimGray, AutoEllipsis = false };
        private readonly PictureBox _msgIconBox = new() { Size = new Size(44, 44), SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(24, 32, 48), Location = new Point(6, 4) };
        private readonly Panel _previewHolder = new() { Dock = DockStyle.Top, Height = 54, Visible = false, BackColor = Color.FromArgb(244, 247, 252) };
        private readonly byte[]? _romForPreview;
        private readonly int _layoutOffset;
        private readonly Button _unlockScriptBtn = new() { Text = "Unlock Editing", AutoSize = true, Dock = DockStyle.Left, Visible = false };
        private readonly Dictionary<byte, (Bitmap? Image, string What)> _portraits = [];
        private Bitmap? _fallbackMsgIcon;

        // Inline following-message cards shown directly underneath a selected Script step
        private readonly Panel _scriptEditorContainer = new() { Dock = DockStyle.Fill, Visible = false };
        private readonly Splitter _followingSplitter = new() { Dock = DockStyle.Bottom, Height = 5, BackColor = SystemColors.ControlDark, Visible = false };
        private readonly Panel _followingHolder = new() { Dock = DockStyle.Bottom, Height = 265, Visible = false, BorderStyle = BorderStyle.FixedSingle };
        private readonly Label _followingTitle = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(30, 58, 95) };
        private readonly Button _followingToggleBtn = new() { Text = "Collapse", AutoSize = true, Dock = DockStyle.Right, Margin = new Padding(4, 2, 0, 2) };
        private readonly Button _followingAddBtn = new() { Text = "+ Message Here", AutoSize = true, Dock = DockStyle.Right, Margin = new Padding(4, 2, 4, 2) };
        private readonly Panel _followingList = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(245, 247, 251), Padding = new Padding(8) };
        private bool _followingCollapsed;

        // Full Sequence Flow view (displays Script -> Message -> Script -> Message... together in order)
        private readonly Panel _rightModeBar = new() { Dock = DockStyle.Top, Height = 32, BackColor = Color.FromArgb(238, 242, 248), Padding = new Padding(6, 4, 6, 4) };
        private readonly Button _stepViewBtn = new() { Text = "Step Editor", AutoSize = true, Dock = DockStyle.Left };
        private readonly Button _flowViewBtn = new() { Text = "Sequence Flow (All Steps)", AutoSize = true, Dock = DockStyle.Left };
        private readonly Panel _sequenceFlowPanel = new() { Dock = DockStyle.Fill, AutoScroll = true, Visible = false, BackColor = Color.FromArgb(245, 247, 251), Padding = new Padding(10) };
        private bool _flowViewActive;
        private readonly bool _visualSequenceOnly;

        private Step? _shown;
        private int _lastSelected = -1;
        private bool _loading;

        // Called with (table slots, null) or (null, compiled plain script) each time Apply/OK
        // compiles cleanly; writes the result into the ROM and returns an error message (or null)
        // and, for a table, where each slot's entry now is (so the next Apply only rewrites what changed).
        private readonly Func<List<DialogSlot>?, byte[]?, (string? Error, int[]? EntryOffsets)> _commit;

        private readonly Label _info = new() { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(16), Font = new Font("Segoe UI", 10f) };
        private readonly CheckBox _jumpOn = new() { Text = "Then go to step:", AutoSize = true, Location = new Point(170, 7) };
        private readonly NumericUpDown _jumpTo = new() { Minimum = 0, Maximum = 511, Width = 60, Location = new Point(300, 5), Enabled = false };

        public PayloadEditorForm(string title, List<Step> steps, bool rawScript, string? warning,
            Func<List<DialogSlot>?, byte[]?, (string? Error, int[]? EntryOffsets)> commit, byte[]? romForPreview = null, int layoutOffset = 0,
            Action<int, Action<int>>? openJumpTarget = null,
            (int Mode, int FlagId, string? CustomLabel, Func<int, int, string?> Save)? conditionConfig = null,
            bool visualSequenceOnly = false)
        {
            _romForPreview = romForPreview;
            _openJumpTarget = openJumpTarget;
            _layoutOffset = layoutOffset;
            _steps = steps;
            _rawScript = rawScript;
            _commit = commit;
            _visualSequenceOnly = visualSequenceOnly;

            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(860, romForPreview != null ? 580 : 500);
            MinimumSize = new Size(640, 440);
            ShowIcon = false;

            // ---- compact top toolbar ----
            var topToolbar = new ToolStrip
            {
                Dock = DockStyle.Top,
                GripStyle = ToolStripGripStyle.Hidden,
                RenderMode = ToolStripRenderMode.System,
                Padding = new Padding(4, 2, 4, 2),
                Visible = !rawScript && !visualSequenceOnly,
            };
            var tbMessage = new ToolStripButton("Message") { ToolTipText = "Jump to next Message step (or add one if none)" };
            var tbNewMessage = new ToolStripButton("New Message") { ToolTipText = "Insert a new blank Message step" };
            var tbScript = new ToolStripButton("Script") { ToolTipText = "Insert a new Script step" };
            var tbEnd = new ToolStripButton("End") { ToolTipText = "Insert an End marker" };
            var tbRemove = new ToolStripButton("Remove") { ToolTipText = "Remove selected step" };
            var tbUp = new ToolStripButton("Move Up") { ToolTipText = "Move selected step up" };
            var tbDown = new ToolStripButton("Move Down") { ToolTipText = "Move selected step down" };
            var tbCompile = new ToolStripButton("Compile") { ToolTipText = "Check that all scripts compile" };
            topToolbar.Items.AddRange(new ToolStripItem[]
            {
                tbMessage, tbNewMessage, tbScript, tbEnd,
                new ToolStripSeparator(),
                tbRemove, tbUp, tbDown,
                new ToolStripSeparator(),
                tbCompile,
            });
            tbMessage.Click += (_, _) => FocusOrAddMessageStep();
            tbNewMessage.Click += (_, _) => AddStep(isScript: false, blankSpeaker: true);
            tbScript.Click += (_, _) => AddStep(isScript: true);
            tbEnd.Click += (_, _) => AddStep(isScript: false, isEnd: true);
            tbRemove.Click += (_, _) => RemoveSelected();
            tbUp.Click += (_, _) => MoveSelected(-1);
            tbDown.Click += (_, _) => MoveSelected(1);
            tbCompile.Click += (_, _) => TryCompileAll(showSuccess: true);

            // ---- left: compact step sequence ----
            var left = new Panel { Dock = DockStyle.Left, Width = 235 };
            left.Controls.Add(_list);
            if (rawScript) left.Visible = false; // a single plain script -- nothing to list

            // ---- right: the editor for the selected step ----
            for (int sid = 0; sid <= 114; sid++)
                _speakerCombo.Items.Add(DialogPreview.SpeakerLabel(romForPreview, (byte)sid));
            var charLabel = new Label { Text = "Speaker:", AutoSize = true, Location = new Point(6, 9) };
            _speakerCombo.Location = new Point(62, 5);
            _character.Location = new Point(278, 5);
            _jumpOn.Location = new Point(346, 7);
            _jumpTo.Location = new Point(476, 5);
            var top = new Panel { Dock = DockStyle.Top, Height = 32 };
            top.Controls.Add(charLabel);
            top.Controls.Add(_speakerCombo);
            top.Controls.Add(_character);
            if (!rawScript)
            {
                top.Controls.Add(_jumpOn);
                top.Controls.Add(_jumpTo);
            }
            _jumpOn.CheckedChanged += (_, _) => { _jumpTo.Enabled = _jumpOn.Checked; StoreJump(); };
            _jumpTo.ValueChanged += (_, _) => StoreJump();

            // Box position + centring (the leading '!' / '@' / '#' and '^' of the message, kept out of the text you edit).
            _position.Items.AddRange(new object[] { "Auto (engine decides)", "Top (Y 40)", "Middle (Y 80)", "Bottom (Y 120)" });
            _position.SelectedIndex = 0;
            var formatBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, Padding = new Padding(4, 3, 0, 0), Visible = false };
            formatBar.Controls.AddRange(new Control[] { new Label { Text = "Box position:", AutoSize = true, Margin = new Padding(0, 5, 4, 0) }, _position, _center });
            _center.Margin = new Padding(10, 4, 0, 0);
            _argPanel.Visible = false;

            var msgOptionsBtn = new Button { Text = "Options ▾", AutoSize = true, Height = 23, Location = new Point(344, 4) };
            msgOptionsBtn.Click += (_, _) =>
            {
                bool show = !formatBar.Visible;
                formatBar.Visible = show;
                _argPanel.Visible = show;
                if (!rawScript) { _jumpOn.Visible = show; _jumpTo.Visible = show; }
                msgOptionsBtn.Text = show ? "Options ▴" : "Options ▾";
            };
            top.Controls.Add(msgOptionsBtn);
            if (!rawScript)
            {
                _jumpOn.Visible = false;
                _jumpTo.Visible = false;
                _jumpOn.Location = new Point(428, 7);
                _jumpTo.Location = new Point(558, 5);
            }

            var iconWrap = new Panel { Dock = DockStyle.Left, Width = 56 };
            iconWrap.Controls.Add(_msgIconBox);
            _previewHolder.Controls.Add(_speakerInfo);
            _previewHolder.Controls.Add(iconWrap);

            var argTop = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 26, WrapContents = false, Margin = new Padding(0) };
            var argLbl = new Label { Text = "Arg Script (%s/%d):", AutoSize = true, Margin = new Padding(0, 5, 6, 0) };
            var btnUpper = new Button { Text = "+ %s Active (UPPER)", AutoSize = true };
            var btnNormal = new Button { Text = "+ %s Active", AutoSize = true };
            var btnClearArg = new Button { Text = "Clear %s", AutoSize = true };
            btnUpper.Click += (_, _) => InsertArgTemplate("PushActiveCharNameUpper();");
            btnNormal.Click += (_, _) => InsertArgTemplate("PushActiveCharName();");
            btnClearArg.Click += (_, _) =>
            {
                if (_shown == null) return;
                _shown.ArgScript = null;
                _argScriptBox.Text = "";
                UpdatePreview();
            };
            argTop.Controls.AddRange(new Control[] { argLbl, btnUpper, btnNormal, btnClearArg });
            _argScriptBox.TextChanged += (_, _) =>
            {
                if (_loading || _shown is not { IsScript: false }) return;
                string src = _argScriptBox.Text.Trim();
                if (string.IsNullOrEmpty(src))
                {
                    _shown.ArgScript = null;
                    SetStatus("", isError: false);
                    UpdatePreview();
                    return;
                }
                try
                {
                    _shown.ArgScript = ZenkaiAssembler.Assemble(src);
                    SetStatus("", isError: false);
                    UpdatePreview();
                }
                catch (Exception ex)
                {
                    SetStatus($"Arg Script error: {ex.Message}", isError: true);
                }
            };
            _argPanel.Controls.Add(_argScriptBox);
            _argPanel.Controls.Add(argTop);

            var jumpLbl = new Label { AutoSize = true, Location = new Point(16, 16), Font = new Font("Segoe UI", 10f), Text = "Mode 5 Jump — Target Dialog Table Address (0x08XXXXXX):" };
            _jumpTargetBox.Location = new Point(16, 46);
            _jumpTargetBox.TextChanged += (_, _) =>
            {
                if (_loading || _shown == null || _shown.RawEntry == null) return;
                string raw = _jumpTargetBox.Text.Trim();
                if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) raw = raw[2..];
                if (uint.TryParse(raw, System.Globalization.NumberStyles.HexNumber, null, out uint addr))
                {
                    uint romPtr = 0x08000000u | (addr & 0x00FFFFFFu);
                    _shown.JumpTarget = (int)(addr & 0x00FFFFFFu);
                    BitConverter.GetBytes(romPtr).CopyTo(_shown.RawEntry, 4);
                    RefreshListLabelsQuiet();
                }
            };
            _openJumpTargetBtn.Location = new Point(164, 44);
            _openJumpTargetBtn.Visible = _openJumpTarget != null;
            _openJumpTargetBtn.Click += (_, _) =>
            {
                if (_openJumpTarget == null || _shown == null || _shown.RawEntry == null) return;
                string raw = _jumpTargetBox.Text.Trim();
                if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) raw = raw[2..];
                if (!uint.TryParse(raw, System.Globalization.NumberStyles.HexNumber, null, out uint addr)) return;
                int targetOffset = (int)(addr & 0x00FFFFFFu);
                if (targetOffset <= 0) return;
                var activeStep = _shown;
                _openJumpTarget(targetOffset, newOffset =>
                {
                    uint romPtr = 0x08000000u | (uint)(newOffset & 0x00FFFFFF);
                    activeStep.JumpTarget = newOffset & 0x00FFFFFF;
                    if (activeStep.RawEntry != null) BitConverter.GetBytes(romPtr).CopyTo(activeStep.RawEntry, 4);
                    if (_shown == activeStep) _jumpTargetBox.Text = $"0x{romPtr:X8}";
                    RefreshListLabelsQuiet();
                });
            };
            _jumpPanel.Controls.Add(jumpLbl);
            _jumpPanel.Controls.Add(_jumpTargetBox);
            _jumpPanel.Controls.Add(_openJumpTargetBtn);

            _messagePanel.Controls.Add(_message);
            _messagePanel.Controls.Add(_argPanel);
            _messagePanel.Controls.Add(_previewHolder);
            _messagePanel.Controls.Add(formatBar);
            _messagePanel.Controls.Add(top);
            _previewHolder.Visible = romForPreview != null;

            var right = new Panel { Dock = DockStyle.Fill };
            var visualTab = new TabPage("Visual Steps (No-Code)");
            string tl = title.ToLowerInvariant();
            _visualBuilder.ReturnKind = !rawScript
                ? VisualScriptBuilder.ScriptReturnKind.DialogueStep
                : tl.Contains("music script")
                    ? VisualScriptBuilder.ScriptReturnKind.MusicId
                    : tl.Contains("map name script")
                        ? VisualScriptBuilder.ScriptReturnKind.MapNameId
                        : tl.Contains("variation script")
                            ? VisualScriptBuilder.ScriptReturnKind.VariationId
                            : VisualScriptBuilder.ScriptReturnKind.GenericValue;
            _visualBuilder.DescribeDialogueStep = FormatDialogueStepPreview;
            visualTab.Controls.Add(_visualBuilder);
            var codeTab = new TabPage("Zenkai Code");
            codeTab.Controls.Add(_script);
            _scriptTabs.TabPages.AddRange(new[] { visualTab, codeTab });
            _visualBuilder.CodeChanged += (_, _) =>
            {
                if (_loading || _shown is not { IsScript: true, IsLocked: false }) return;
                _script.ReadOnly = false;
                _script.Text = _visualBuilder.GenerateCode();
                _shown.Text = _script.Text;
                RefreshListLabelsQuiet();
            };
            _scriptTabs.SelectedIndexChanged += (_, _) =>
            {
                if (_loading || _shown is not { IsScript: true, IsLocked: false }) return;
                if (_scriptTabs.SelectedIndex == 0)
                    _visualBuilder.LoadFromCode(_script.Text, _romForPreview, _shown.ScriptReadOnly, _layoutOffset);
            };
            _scriptTabs.Visible = true; // visibility controlled by _scriptEditorContainer
            var followingHeader = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = Color.FromArgb(232, 239, 248), Padding = new Padding(8, 3, 6, 3) };
            followingHeader.Controls.Add(_followingTitle);
            followingHeader.Controls.Add(_followingAddBtn);
            followingHeader.Controls.Add(_followingToggleBtn);
            _followingHolder.Controls.Add(_followingList);
            _followingHolder.Controls.Add(followingHeader);
            _followingToggleBtn.Click += (_, _) =>
            {
                _followingCollapsed = !_followingCollapsed;
                _followingList.Visible = !_followingCollapsed;
                _followingHolder.Height = _followingCollapsed ? 32 : 265;
                _followingToggleBtn.Text = _followingCollapsed ? "Expand" : "Collapse";
            };
            _followingAddBtn.Click += (_, _) => AddMessageAfterCurrentScript();

            _scriptEditorContainer.Controls.Add(_scriptTabs);
            _scriptEditorContainer.Controls.Add(_followingSplitter);
            _scriptEditorContainer.Controls.Add(_followingHolder);

            var flowHint = new Label
            {
                Dock = DockStyle.Fill,
                Text = "View & edit every Script and its following Message steps together in order.",
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.DimGray,
                Padding = new Padding(10, 0, 0, 0),
            };
            _rightModeBar.Controls.Add(flowHint);
            _rightModeBar.Controls.Add(_flowViewBtn);
            _rightModeBar.Controls.Add(_stepViewBtn);
            _rightModeBar.Visible = false;
            _stepViewBtn.Click += (_, _) => SetFlowView(false);
            _flowViewBtn.Click += (_, _) => SetFlowView(true);
            UpdateModeButtons();

            right.Controls.Add(_scriptEditorContainer);
            right.Controls.Add(_messagePanel);
            right.Controls.Add(_jumpPanel);
            right.Controls.Add(_info);
            right.Controls.Add(_sequenceFlowPanel);
            if (visualSequenceOnly)
            {
                left.Visible = false;
                _flowViewActive = true;
                _sequenceFlowPanel.Visible = true;
                _sequenceFlowPanel.Padding = new Padding(6);
                if (!rawScript)
                {
                    var seqBar = new FlowLayoutPanel
                    {
                        Dock = DockStyle.Top,
                        AutoSize = true,
                        WrapContents = true,
                        BackColor = Color.FromArgb(236, 241, 248),
                        Padding = new Padding(4, 3, 4, 3),
                    };
                    var seqAddScript = new Button { Text = "+ Script", AutoSize = true };
                    var seqAddMsg = new Button { Text = "+ Message", AutoSize = true };
                    var seqAddEnd = new Button { Text = "+ End", AutoSize = true };
                    seqAddScript.Click += (_, _) => AppendStepAtEnd(isScript: true);
                    seqAddMsg.Click += (_, _) => AppendStepAtEnd(isScript: false);
                    seqAddEnd.Click += (_, _) => AppendStepAtEnd(isScript: false, isEnd: true);
                    seqBar.Controls.AddRange(new Control[] { seqAddScript, seqAddMsg, seqAddEnd });
                    right.Controls.Add(seqBar);
                }
            }
            else if (!rawScript)
            {
                right.Controls.Add(_rightModeBar);
            }

            // ---- bottom bar ----
            var check = new Button { Text = "Compile check", Width = 110, Dock = DockStyle.Left };
            var apply = new Button { Text = "Apply", Width = 90, Dock = DockStyle.Right };
            var ok = new Button { Text = "OK", Width = 80, Dock = DockStyle.Right };
            // Not DialogResult.Cancel: this form is run with Application.Run (not ShowDialog), where a
            // button's DialogResult alone doesn't close it -- that's why Cancel used to do nothing.
            var cancel = new Button { Text = "Cancel", Width = 90, Dock = DockStyle.Right };
            cancel.Click += (_, _) => Close();
            var bar = new Panel { Dock = DockStyle.Bottom, Height = visualSequenceOnly ? 32 : 38, Padding = new Padding(4) };
            _unlockScriptBtn.Click += (_, _) =>
            {
                if (_shown == null || !_shown.IsScript) return;
                _shown.ScriptReadOnly = false;
                _script.ReadOnly = false;
                _visualBuilder.LoadFromCode(_shown.Text, _romForPreview, false, _layoutOffset);
                _unlockScriptBtn.Visible = false;
                SetStatus("Script unlocked for editing.", isError: false);
            };
            if (visualSequenceOnly)
            {
                check.Visible = false;
                cancel.Visible = false;
                ok.Visible = false;
                apply.Text = "Save to ROM";
                apply.Width = 104;
            }
            bar.Controls.Add(_status);
            bar.Controls.Add(_unlockScriptBtn);
            bar.Controls.Add(check);
            bar.Controls.Add(cancel);
            bar.Controls.Add(apply);
            bar.Controls.Add(ok);

            var leftSplitter = new Splitter { Dock = DockStyle.Left, Width = 4, Visible = !rawScript && !visualSequenceOnly };
            Controls.Add(right);
            Controls.Add(leftSplitter);
            Controls.Add(left);
            Controls.Add(topToolbar);
            Controls.Add(bar);
            if (conditionConfig is { } cc)
            {
                _saveCondition = cc.Save;
                var condBar = new FlowLayoutPanel
                {
                    Dock = DockStyle.Top,
                    Height = 30,
                    Padding = new Padding(6, 3, 4, 2),
                    BackColor = SystemColors.ControlLight,
                    WrapContents = false,
                };
                _condMode.Items.AddRange(new object[]
                {
                    "Always (no condition)",
                    "Flag Set (type 1)",
                    "Flag Not Set (type 2)",
                    "One-Shot Flag (type 3)",
                });
                if (!string.IsNullOrEmpty(cc.CustomLabel))
                    _condMode.Items.Add(cc.CustomLabel);
                if (visualSequenceOnly) { _condMode.Width = 155; _condFlag.Width = 60; }
                _condMode.SelectedIndex = Math.Clamp(cc.Mode, 0, _condMode.Items.Count - 1);
                _condFlag.Value = Math.Clamp(cc.FlagId, 0, 65535);
                _condFlag.Enabled = _condMode.SelectedIndex is 1 or 2 or 3;
                _condMode.SelectedIndexChanged += (_, _) => _condFlag.Enabled = _condMode.SelectedIndex is 1 or 2 or 3;
                condBar.Controls.Add(new Label { Text = visualSequenceOnly ? "Flag:" : "Check Flag (Appears when):", AutoSize = true, Margin = new Padding(0, 4, 4, 0), Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) });
                condBar.Controls.Add(_condMode);
                condBar.Controls.Add(new Label { Text = visualSequenceOnly ? "ID:" : "Flag ID:", AutoSize = true, Margin = new Padding(6, 4, 3, 0) });
                condBar.Controls.Add(_condFlag);
                Controls.Add(condBar);
            }
            CancelButton = cancel;

            if (!string.IsNullOrEmpty(warning))
                SetStatus(warning, isError: true);

            // End markers can't be selected. A click on one is ignored (the selection stays where it was); arrow keys
            // step over it so the list can still be walked with the keyboard.
            _list.SelectedIndexChanged += (_, _) =>
            {
                int i = _list.SelectedIndex;
                if (!_loading && i >= 0 && i < _steps.Count && _steps[i].IsEnd)
                {
                    if (Control.MouseButtons != MouseButtons.None && _lastSelected >= 0 && _lastSelected < _steps.Count)
                    {
                        _list.SelectedIndex = _lastSelected; // the click doesn't count
                        return;
                    }
                    int dir = i >= _lastSelected ? 1 : -1;
                    int j = i;
                    while (j >= 0 && j < _steps.Count && _steps[j].IsEnd) j += dir;
                    if (j < 0 || j >= _steps.Count) { j = i; while (j >= 0 && j < _steps.Count && _steps[j].IsEnd) j -= dir; }
                    if (j >= 0 && j < _steps.Count) { _list.SelectedIndex = j; return; } // raises this event again for j
                }
                _lastSelected = i;
                ShowSelected();
            };
            // Opened for one kind of conversation (quest or idle): the other kind's steps are drawn grey.
            _list.DrawItem += (_, e) =>
            {
                if (e.Index < 0 || e.Index >= _list.Items.Count) return;
                e.DrawBackground();
                if (e.Index >= _steps.Count) return;

                var st = _steps[e.Index];
                bool selected = (e.State & DrawItemState.Selected) != 0;
                bool focused = _steps.Any(s => s.Highlighted);
                bool dim = focused && !st.Highlighted;
                var g = e.Graphics;
                var b = e.Bounds;

                // Indent Message steps that follow a Script step so Script -> Message chains group visually.
                bool isMsg = !st.IsScript && !st.IsEnd && st.RawEntry == null;
                bool underScript = false;
                if (isMsg)
                {
                    for (int k = e.Index - 1; k >= 0; k--)
                    {
                        if (_steps[k].IsEnd || _steps[k].RawEntry != null) break;
                        if (_steps[k].IsScript) { underScript = true; break; }
                    }
                }

                int x = b.Left + 3;
                if (underScript)
                {
                    using var treePen = new Pen(selected ? Color.FromArgb(180, 220, 255) : Color.LightSteelBlue, 1);
                    g.DrawLine(treePen, b.Left + 8, b.Top, b.Left + 8, b.Top + b.Height / 2);
                    g.DrawLine(treePen, b.Left + 8, b.Top + b.Height / 2, b.Left + 13, b.Top + b.Height / 2);
                    x += 10;
                }

                // Compact step index
                string idxText = $"{e.Index}";
                using var idxFont = new Font("Segoe UI", 7.5f, FontStyle.Bold);
                var idxColor = selected ? SystemColors.HighlightText : dim ? Color.Silver : Color.DimGray;
                TextRenderer.DrawText(g, idxText, idxFont, new Rectangle(x, b.Top, 18, b.Height), idxColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                x += 18;

                // Compact type badge
                string badge = st.IsEnd ? "END" : st.RawEntry != null ? "JMP" : st.IsScript ? "SCR" : "MSG";
                Color badgeBg = st.IsEnd ? Color.FromArgb(130, 140, 152)
                    : st.RawEntry != null ? Color.FromArgb(107, 70, 193)
                    : st.IsScript ? Color.FromArgb(43, 108, 176)
                    : Color.FromArgb(46, 125, 90);
                if (dim) badgeBg = Color.FromArgb(180, badgeBg);
                const int badgeW = 29;
                var badgeRect = new Rectangle(x, b.Top + (b.Height - 14) / 2, badgeW, 14);
                using (var bgBrush = new SolidBrush(badgeBg)) g.FillRectangle(bgBrush, badgeRect);
                using var badgeFont = new Font("Segoe UI", 6.5f, FontStyle.Bold);
                TextRenderer.DrawText(g, badge, badgeFont, badgeRect, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                x += badgeW + 4;

                // Mini portrait icon for Message steps
                if (isMsg)
                {
                    var iconRect = new Rectangle(x, b.Top + (b.Height - 15) / 2, 15, 15);
                    var portrait = GetPortrait(st.Character).Image ?? GetFallbackMessageIcon();
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.DrawImage(portrait, iconRect);
                    x += 18;
                }

                // Short summary text
                string summary = st.IsEnd
                    ? (st.NextTalk != null && _steps.Contains(st.NextTalk) ? $"end (-> { _steps.IndexOf(st.NextTalk)})" : "end")
                    : st.RawEntry != null
                        ? $"Jump 0x{0x08000000 | st.JumpTarget:X8}"
                        : FirstLine(st.Text);

                var textColor = selected ? SystemColors.HighlightText : dim ? Color.Silver : SystemColors.WindowText;
                TextRenderer.DrawText(g, summary, e.Font, new Rectangle(x, b.Top, Math.Max(10, b.Right - x - 2), b.Height), textColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                                e.DrawFocusRectangle();
            };

            _message.TextChanged += (_, _) => { if (!_loading) { RefreshListLabels(); UpdatePreview(); } };
            _speakerCombo.SelectedIndexChanged += (_, _) =>
            {
                if (_loading || _speakerCombo.SelectedIndex < 0) return;
                _character.Value = _speakerCombo.SelectedIndex;
            };
            _character.ValueChanged += (_, _) =>
            {
                if (_loading) return;
                int v = (int)_character.Value;
                if (v < _speakerCombo.Items.Count && _speakerCombo.SelectedIndex != v) _speakerCombo.SelectedIndex = v;
                if (_shown is { IsScript: false }) { _shown.Character = (byte)v; UpdatePreview(); }
            };
            _position.SelectedIndexChanged += (_, _) => { if (!_loading && _shown is { IsScript: false }) { _shown.Position = (BoxPosition)_position.SelectedIndex; UpdatePreview(); } };
            _center.CheckedChanged += (_, _) => { if (!_loading && _shown is { IsScript: false }) { _shown.Center = _center.Checked; UpdatePreview(); } };
            check.Click += (_, _) => TryCompileAll(showSuccess: true);
            apply.Click += (_, _) => Apply();
            ok.Click += (_, _) => { if (Apply()) { DialogResult = DialogResult.OK; Close(); } };

            // Configure after the handle exists -- native Scintilla calls silently no-op before
            // there's a real HWND (same reason Legacy_Load does this).
            Load += (_, _) =>
            {
                ZenkaiEditor.Configure(_script);
                OpcodeUsage.Attach(_script, () => _romForPreview);
                // Focused on quest or idle: open on that kind's first line of text, so the portrait preview shows straight away.
                int first = _steps.FindIndex(s => s.Highlighted && !s.IsScript && !s.IsLocked);
                if (first < 0) first = _steps.FindIndex(s => s.Highlighted);
                RebuildList(selectIndex: Math.Max(0, first));
            };
        }

        // ---- list / selection ----

        private static string FirstLine(string text)
        {
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length > 0 && !line.StartsWith("//")) return line.Length > 34 ? line[..34] + "…" : line;
            }
            return "(empty)";
        }

        // Numbered from 0, the same numbers a script's `return N;` uses.
        private string LabelFor(int i)
        {
            var s = _steps[i];
            if (s.IsEnd)
                return s.NextTalk != null && _steps.Contains(s.NextTalk)
                    ? $"{i}   ---- end (next talk starts at step {_steps.IndexOf(s.NextTalk)}) ----"
                    : $"{i}   ---- end ----";
            if (s.RawEntry != null) return $"{i}   Jump to the table at 0x{0x08000000 | s.JumpTarget:X8}";
            string then = s.Next != null && _steps.Contains(s.Next) ? $"   (then step {_steps.IndexOf(s.Next)})" : "";
            return (s.IsScript ? $"{i}   Script: {FirstLine(s.Text)}" : $"{i}   {s.Character}: {FirstLine(s.Text)}") + then;
        }

        private void StoreJump()
        {
            if (_loading || _shown is not { IsScript: false, IsLocked: false }) return;
            int target = (int)_jumpTo.Value;
            _shown.Next = _jumpOn.Checked && target < _steps.Count ? _steps[target] : null;
            RefreshListLabelsQuiet();
        }

        // After steps were added, removed or moved: every script's `return N;` keeps pointing at the step it pointed
        // at before (`before` is the list as it was). A return to a step that is gone is left as it is.
        private void RenumberReturns(List<Step> before)
        {
            int NewIndex(int old) => old < before.Count ? _steps.IndexOf(before[old]) : -1;
            string Renumber(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\breturn\s+(\d+)\s*;", m =>
            {
                int now = NewIndex(int.Parse(m.Groups[1].Value));
                return now >= 0 ? $"return {now};" : m.Value;
            });

            foreach (var s in _steps.Where(s => s.IsScript && !s.IsLocked))
            {
                s.Text = Renumber(s.Text);
                s.BaselineText = Renumber(s.BaselineText);
                if (s.OriginalBytes == null) continue;

                // The same change in the kept bytes: a "go to step N" is PushByte N right before an END.
                var code = InstructionDecoder.Decode(s.OriginalBytes);
                for (int i = 0; i + 1 < code.Count; i++)
                {
                    if (code[i].Opcode != 0x00 || code[i + 1].Opcode != 0x11) continue;
                    int now = NewIndex((int)code[i].Args[0]);
                    if (now is >= 0 and <= 255) s.OriginalBytes[code[i].Offset + 1] = (byte)now;
                }
            }
            foreach (var s in _steps)
            {
                if (s.Next != null && !_steps.Contains(s.Next)) s.Next = null;
                if (s.NextTalk != null && !_steps.Contains(s.NextTalk)) { s.NextTalk = null; s.EndRaw = 0; } // its step is gone: back to the top
            }
        }

        private void RebuildList(int selectIndex)
        {
            _loading = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            for (int i = 0; i < _steps.Count; i++) _list.Items.Add(LabelFor(i));
            _list.EndUpdate();
            _loading = false;

            if (_steps.Count == 0) { _shown = null; _scriptEditorContainer.Visible = false; _messagePanel.Visible = false; return; }
            _list.SelectedIndex = Math.Clamp(selectIndex, 0, _steps.Count - 1);
            if (_rawScript) ShowSelected(); // list is hidden but still drives selection
            if (_flowViewActive) RebuildSequenceFlowPanel();
        }

        private void RefreshListLabels()
        {
            CommitShown();
            int sel = _list.SelectedIndex;
            _loading = true;
            for (int i = 0; i < _steps.Count && i < _list.Items.Count; i++)
                _list.Items[i] = LabelFor(i);
            if (sel >= 0 && sel < _list.Items.Count) _list.SelectedIndex = sel;
            _loading = false;
        }

        private void CommitShown()
        {
            if (_shown == null || _shown.IsLocked) return;
            if (_shown.IsScript)
            {
                if (!_scriptEditorContainer.Visible) return;
                // Only a real edit counts: the editor control may hand the same text back with different line endings,
                // and "untouched" is what keeps a script's own bytes (see Step.TextUntouched).
                static string Lines(string s) => s.Replace("\r\n", "\n");
                if (!_shown.ScriptReadOnly && Lines(_script.Text) != Lines(_shown.Text)) _shown.Text = _script.Text;
                return;
            }
            if (_shown.RawEntry != null || !_messagePanel.Visible) return;
            _shown.Text = _message.Text;
            if (!_shown.IsScript)
            {
                _shown.Character = (byte)_character.Value;
                _shown.Position = (BoxPosition)Math.Max(0, _position.SelectedIndex);
                _shown.Center = _center.Checked;
                string argSrc = _argScriptBox.Text.Trim();
                if (string.IsNullOrEmpty(argSrc))
                    _shown.ArgScript = null;
                else
                {
                    try { _shown.ArgScript = ZenkaiAssembler.Assemble(argSrc); }
                    catch (Exception ex) { SetStatus($"Arg Script error: {ex.Message}", isError: true); }
                }
            }
        }

        private void ShowSelected()
        {
            if (_loading) return;
            CommitShown();

            int i = _list.SelectedIndex;
            if (i < 0 || i >= _steps.Count) { _shown = null; return; }

            _loading = true;
            _shown = _steps[i];
            bool showStepPanels = !_flowViewActive;
            bool isScript = _shown.IsScript && !_shown.IsEnd && _shown.RawEntry == null;
            if (!isScript || !showStepPanels) { _followingHolder.Visible = false; _followingSplitter.Visible = false; }
            _scriptEditorContainer.Visible = showStepPanels && isScript;
            _messagePanel.Visible = showStepPanels && !_shown.IsScript && !_shown.IsEnd && _shown.RawEntry == null;
            _jumpPanel.Visible = showStepPanels && _shown.RawEntry != null;
            _info.Visible = showStepPanels && _shown.IsEnd;
            if (_shown.IsEnd)
                _info.Text = "End of a conversation.\r\n\r\nThe steps above run down to here and stop. Steps below belong to another conversation, " +
                             "started by a script's \"return N;\" (N = the number of its first step).\r\n\r\nThe table always finishes with one of these.";
            else if (_shown.RawEntry != null)
                _jumpTargetBox.Text = $"0x{0x08000000 | _shown.JumpTarget:X8}";
            else if (_shown.IsScript)
            {
                _script.ReadOnly = false;
                _script.Text = _shown.Text;
                _script.ReadOnly = _shown.ScriptReadOnly;
                _visualBuilder.LoadFromCode(_shown.Text, _romForPreview, _shown.ScriptReadOnly, _layoutOffset);
                _scriptTabs.SelectedIndex = _visualBuilder.HasUnparsedCode ? 1 : 0;
                _unlockScriptBtn.Visible = _shown.ScriptReadOnly;
                if (_shown.ScriptReadOnly)
                    SetStatus("This script is read-only (some syntax may not round-trip). Click 'Unlock Editing' to edit anyway.", isError: true);
                // Contextual mode: keep right panel focused on the selected step only.
            }
            else
            {
                _unlockScriptBtn.Visible = false;
                _message.Text = _shown.Text;
                _character.Value = _shown.Character;
                if (_shown.Character < _speakerCombo.Items.Count) _speakerCombo.SelectedIndex = _shown.Character;
                _argScriptBox.Text = _shown.ArgScript != null ? ZenkaiDisassembler.Disassemble(_shown.ArgScript).Trim() : "";
                _position.SelectedIndex = (int)_shown.Position;
                _center.Checked = _shown.Center;
                int next = _shown.Next != null ? _steps.IndexOf(_shown.Next) : -1;
                _jumpOn.Checked = next >= 0;
                _jumpTo.Enabled = next >= 0;
                if (next >= 0) _jumpTo.Value = next;
            }
            _loading = false;
            RefreshListLabelsQuiet();
            UpdatePreview();
        }

        private (Bitmap? Image, string What) GetPortrait(byte speaker)
        {
            if (_romForPreview == null) return (null, "No ROM");
            if (_portraits.TryGetValue(speaker, out var cached)) return cached;
            var img = DialogPreview.PortraitFor(_romForPreview, speaker, out string what);
            cached = (img, what);
            _portraits[speaker] = cached;
            return cached;
        }

        private Bitmap GetFallbackMessageIcon()
        {
            if (_fallbackMsgIcon != null) return _fallbackMsgIcon;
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
            _fallbackMsgIcon = bmp;
            return bmp;
        }

        private void UpdateModeButtons()
        {
            _stepViewBtn.BackColor = !_flowViewActive ? Color.FromArgb(43, 108, 176) : SystemColors.Control;
            _stepViewBtn.ForeColor = !_flowViewActive ? Color.White : SystemColors.ControlText;
            _flowViewBtn.BackColor = _flowViewActive ? Color.FromArgb(43, 108, 176) : SystemColors.Control;
            _flowViewBtn.ForeColor = _flowViewActive ? Color.White : SystemColors.ControlText;
        }

        private void SetFlowView(bool active)
        {
            if (_rawScript || _flowViewActive == active) return;
            CommitShown();
            _flowViewActive = active;
            UpdateModeButtons();
            _sequenceFlowPanel.Visible = active;
            if (active)
            {
                _scriptEditorContainer.Visible = false;
                _messagePanel.Visible = false;
                _jumpPanel.Visible = false;
                _info.Visible = false;
                RebuildSequenceFlowPanel();
            }
            else
            {
                ShowSelected();
            }
        }

        private void AddMessageAfterCurrentScript()
        {
            int idx = _list.SelectedIndex;
            if (idx < 0 || idx >= _steps.Count || !_steps[idx].IsScript) return;
            CommitShown();
            var before = _steps.ToList();
            int insertAt = idx + 1;
            while (insertAt < _steps.Count && !_steps[insertAt].IsScript && !_steps[insertAt].IsEnd && _steps[insertAt].RawEntry == null)
                insertAt++;
            byte speaker = _steps.Take(insertAt).LastOrDefault(s => !s.IsScript && !s.IsLocked)?.Character ?? 0;
            _steps.Insert(insertAt, new Step { IsScript = false, Character = speaker, Highlighted = _steps[idx].Highlighted });
            RenumberReturns(before);
            _shown = null;
            RebuildList(idx);
        }

        private void RebuildFollowingMessagesPanel(int scriptIndex)
        {
            ClearChildControls(_followingList);
            if (_rawScript || scriptIndex < 0 || scriptIndex >= _steps.Count || !_steps[scriptIndex].IsScript)
            {
                _followingHolder.Visible = false;
                _followingSplitter.Visible = false;
                return;
            }

            var msgIndices = new List<int>();
            for (int j = scriptIndex + 1; j < _steps.Count; j++)
            {
                var s = _steps[j];
                if (s.IsScript || s.IsEnd || s.RawEntry != null) break;
                msgIndices.Add(j);
            }

            if (msgIndices.Count == 0)
            {
                _followingHolder.Visible = false;
                _followingSplitter.Visible = false;
                return;
            }

            _followingTitle.Text = $"Following Message Step{(msgIndices.Count == 1 ? "" : "s")} ({msgIndices.Count})";
            _followingList.SuspendLayout();
            for (int k = msgIndices.Count - 1; k >= 0; k--)
                _followingList.Controls.Add(BuildInlineMessageCard(msgIndices[k], _steps[msgIndices[k]], indented: false));
            _followingList.ResumeLayout();

            _followingHolder.Height = _followingCollapsed ? 32 : 265;
            _followingList.Visible = !_followingCollapsed;
            _followingSplitter.Visible = true;
            _followingHolder.Visible = true;
        }

        private void RebuildSequenceFlowPanel()
        {
            ClearChildControls(_sequenceFlowPanel);
            _sequenceFlowPanel.SuspendLayout();
            var cards = new List<Control>();
            bool underScript = false;

            for (int i = 0; i < _steps.Count; i++)
            {
                var st = _steps[i];
                if (st.IsEnd)
                {
                    underScript = false;
                    string endLbl = st.NextTalk != null && _steps.Contains(st.NextTalk)
                        ? $"Step #{i} · End of conversation (next talk starts at step {_steps.IndexOf(st.NextTalk)})"
                        : $"Step #{i} · End of conversation";
                    cards.Add(new Label
                    {
                        Dock = DockStyle.Top,
                        Height = 28,
                        Text = $"────────  {endLbl}  ────────",
                        TextAlign = ContentAlignment.MiddleCenter,
                        ForeColor = Color.DimGray,
                        Font = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                        Padding = new Padding(0, 2, 0, 6),
                    });
                }
                else if (st.RawEntry != null)
                {
                    underScript = false;
                    cards.Add(BuildJumpFlowCard(i, st));
                }
                else if (st.IsScript)
                {
                    underScript = true;
                    cards.Add(BuildScriptFlowCard(i, st));
                }
                else
                {
                    cards.Add(BuildInlineMessageCard(i, st, indented: underScript));
                }
            }

            for (int k = cards.Count - 1; k >= 0; k--)
                _sequenceFlowPanel.Controls.Add(cards[k]);
            _sequenceFlowPanel.ResumeLayout();
        }

        private void AppendStepAtEnd(bool isScript, bool isEnd = false)
        {
            CommitShown();
            var before = _steps.ToList();
            int at = _steps.Count;
            if (at > 0 && _steps[at - 1].IsEnd) at--;
            byte speaker = _steps.Take(at).LastOrDefault(s => !s.IsScript && !s.IsLocked)?.Character ?? 0;
            _steps.Insert(at, new Step { IsScript = isScript, IsEnd = isEnd, Character = speaker, Highlighted = at > 0 && _steps[at - 1].Highlighted });
            RenumberReturns(before);
            _shown = null;
            RebuildList(Math.Max(0, at));
        }

        private void MoveStepAt(int index, int delta)
        {
            int target = index + delta;
            if (index < 0 || target < 0 || target >= _steps.Count) return;
            CommitShown();
            var before = _steps.ToList();
            (_steps[index], _steps[target]) = (_steps[target], _steps[index]);
            RenumberReturns(before);
            _shown = null;
            RebuildList(target);
        }

        private void RemoveStepAt(int index)
        {
            if (index < 0 || index >= _steps.Count) return;
            CommitShown();
            var before = _steps.ToList();
            _steps.RemoveAt(index);
            RenumberReturns(before);
            _shown = null;
            RebuildList(Math.Max(0, Math.Min(index, _steps.Count - 1)));
        }

        private Control BuildScriptFlowCard(int stepIndex, Step st)
        {
            if (!_visualSequenceOnly)
            {
                var wrapper = new Panel { Dock = DockStyle.Top, Height = 94, Padding = new Padding(0, 0, 0, 6) };
                var card = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(245, 249, 255) };

                var header = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = Color.FromArgb(224, 236, 252), Padding = new Padding(8, 3, 6, 3) };
                var title = new Label
                {
                    Dock = DockStyle.Fill,
                    Text = $"Step #{stepIndex} · Script",
                    TextAlign = ContentAlignment.MiddleLeft,
                    Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    ForeColor = Color.FromArgb(28, 72, 128),
                };
                var editBtn = new Button { Text = "Edit Script", AutoSize = true, Dock = DockStyle.Right };
                editBtn.Click += (_, _) =>
                {
                    _list.SelectedIndex = stepIndex;
                    SetFlowView(false);
                };
                header.Controls.Add(title);
                header.Controls.Add(editBtn);

                var lines = st.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("//"))
                    .Take(3)
                    .ToArray();
                var preview = new Label
                {
                    Dock = DockStyle.Fill,
                    Padding = new Padding(8, 5, 8, 4),
                    Font = new Font("Consolas", 8.5f),
                    ForeColor = Color.FromArgb(40, 48, 60),
                    Text = lines.Length > 0 ? string.Join(Environment.NewLine, lines) : "(empty script)",
                };

                card.Controls.Add(preview);
                card.Controls.Add(header);
                wrapper.Controls.Add(card);
                return wrapper;
            }

            // Visual Sequence Mode: embed full interactive VisualScriptBuilder + optional Code view directly in the vertical flow
            var vsWrapper = new Panel { Dock = DockStyle.Top, Height = 280, Padding = new Padding(0, 0, 0, 6) };
            var vsCard = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(245, 249, 255) };
            var vsHeader = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = Color.FromArgb(220, 234, 252), Padding = new Padding(6, 3, 4, 3) };
            var vsTitle = new Label
            {
                Dock = DockStyle.Fill,
                Text = $"Script – Step {stepIndex}",
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(24, 68, 124),
            };

            var vsBuilder = new VisualScriptBuilder
            {
                Dock = DockStyle.Fill,
                ReturnKind = _visualBuilder.ReturnKind,
                DescribeDialogueStep = FormatDialogueStepPreview,
            };
            var codeBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                AcceptsReturn = true,
                Font = new Font("Consolas", 9f),
                Text = st.Text,
                ReadOnly = st.ScriptReadOnly,
                Visible = false,
            };

            vsBuilder.LoadFromCode(st.Text, _romForPreview, st.ScriptReadOnly, _layoutOffset);
            bool showCode = vsBuilder.HasUnparsedCode;
            codeBox.Visible = showCode;
            vsBuilder.Visible = !showCode;

            bool syncingCode = false;
            vsBuilder.CodeChanged += (_, _) =>
            {
                if (syncingCode || st.ScriptReadOnly) return;
                syncingCode = true;
                st.Text = vsBuilder.GenerateCode();
                codeBox.Text = st.Text;
                RefreshListLabelsQuiet();
                syncingCode = false;
            };
            codeBox.TextChanged += (_, _) =>
            {
                if (syncingCode || st.ScriptReadOnly) return;
                syncingCode = true;
                st.Text = codeBox.Text;
                RefreshListLabelsQuiet();
                syncingCode = false;
            };

            var toggleBtn = new Button { Text = showCode ? "Visual" : "Code", AutoSize = true, Dock = DockStyle.Right };
            toggleBtn.Click += (_, _) =>
            {
                showCode = !showCode;
                if (!showCode)
                {
                    syncingCode = true;
                    vsBuilder.LoadFromCode(st.Text, _romForPreview, st.ScriptReadOnly, _layoutOffset);
                    syncingCode = false;
                }
                codeBox.Visible = showCode;
                vsBuilder.Visible = !showCode;
                toggleBtn.Text = showCode ? "Visual" : "Code";
            };

            var btnRemove = new Button { Text = "×", Width = 26, Dock = DockStyle.Right, Enabled = !_rawScript };
            var btnDown = new Button { Text = "▼", Width = 26, Dock = DockStyle.Right, Enabled = !_rawScript && stepIndex < _steps.Count - 1 };
            var btnUp = new Button { Text = "▲", Width = 26, Dock = DockStyle.Right, Enabled = !_rawScript && stepIndex > 0 };
            btnUp.Click += (_, _) => MoveStepAt(stepIndex, -1);
            btnDown.Click += (_, _) => MoveStepAt(stepIndex, +1);
            btnRemove.Click += (_, _) => RemoveStepAt(stepIndex);

            vsHeader.Controls.Add(vsTitle);
            vsHeader.Controls.Add(toggleBtn);
            if (!_rawScript)
            {
                vsHeader.Controls.Add(btnUp);
                vsHeader.Controls.Add(btnDown);
                vsHeader.Controls.Add(btnRemove);
            }

            if (st.ScriptReadOnly)
            {
                var unlockBtn = new Button { Text = "Unlock", AutoSize = true, Dock = DockStyle.Right };
                unlockBtn.Click += (_, _) =>
                {
                    st.ScriptReadOnly = false;
                    codeBox.ReadOnly = false;
                    vsBuilder.LoadFromCode(st.Text, _romForPreview, false, _layoutOffset);
                    unlockBtn.Visible = false;
                    SetStatus("Script unlocked for editing.", isError: false);
                };
                vsHeader.Controls.Add(unlockBtn);
            }

            var vsBody = new Panel { Dock = DockStyle.Fill, Padding = new Padding(2) };
            vsBody.Controls.Add(vsBuilder);
            vsBody.Controls.Add(codeBox);

            vsCard.Controls.Add(vsBody);
            vsCard.Controls.Add(vsHeader);
            vsWrapper.Controls.Add(vsCard);
            return vsWrapper;
        }

        private Control BuildJumpFlowCard(int stepIndex, Step st)
        {
            var wrapper = new Panel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(0, 0, 0, 6) };
            var card = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(248, 245, 255), Padding = new Padding(8, 4, 6, 4) };
            var lbl = new Label
            {
                Dock = DockStyle.Fill,
                Text = $"Step #{stepIndex} · Mode 5 Jump -> 0x{0x08000000 | st.JumpTarget:X8}",
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(90, 55, 160),
            };
            var openBtn = new Button { Text = "Open Jump", AutoSize = true, Dock = DockStyle.Right };
            openBtn.Click += (_, _) =>
            {
                _list.SelectedIndex = stepIndex;
                SetFlowView(false);
            };
            card.Controls.Add(lbl);
            card.Controls.Add(openBtn);
            wrapper.Controls.Add(card);
            return wrapper;
        }

        private string DescribePrecedingScriptContext(int messageIndex)
        {
            for (int k = messageIndex - 1; k >= 0; k--)
            {
                var prev = _steps[k];
                if (prev.IsEnd || prev.RawEntry != null) break;
                if (!prev.IsScript) continue;
                var parts = new List<string>();
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(prev.Text, @"\bPlayAudio\s*\(\s*(\d+)\s*\)"))
                    parts.Add($"Audio SFX #{m.Groups[1].Value}");
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(prev.Text, @"\bPlaySfxChar\s*\(\s*(\d+)\s*,\s*(\d+)\s*\)"))
                    parts.Add($"Char {m.Groups[1].Value} SFX #{m.Groups[2].Value}");
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(prev.Text, @"\bPlayAnimation\s*\(\s*(\d+)\s*,\s*(\d+)"))
                    parts.Add($"Play Anim (Char {m.Groups[1].Value}, Pose {m.Groups[2].Value})");
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(prev.Text, @"\bSetActiveNpc\s*\(\s*(\d+)\s*\)"))
                    parts.Add($"Active Char #{m.Groups[1].Value}");
                if (parts.Count > 0) return string.Join("  ·  ", parts.Take(3));
                break;
            }
            return "";
        }

        private Control BuildInlineMessageCard(int stepIndex, Step st, bool indented)
        {
            int leftIndent = indented ? (_visualSequenceOnly ? 14 : 26) : 0;
            int cardHeight = _visualSequenceOnly ? 164 : 158;
            var wrapper = new Panel { Dock = DockStyle.Top, Height = cardHeight, Padding = new Padding(leftIndent, 0, 0, 6) };
            if (indented)
            {
                int lineX = _visualSequenceOnly ? 6 : 12;
                wrapper.Paint += (_, e) =>
                {
                    using var pen = new Pen(Color.FromArgb(165, 190, 222), 2);
                    e.Graphics.DrawLine(pen, lineX, 0, lineX, wrapper.Height - 6);
                    e.Graphics.DrawLine(pen, lineX, 14, leftIndent - 2, 14);
                };
            }

            var card = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White };
            var header = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Color.FromArgb(238, 245, 242), Padding = new Padding(6, 2, 4, 2) };

            string thenTxt = st.Next != null && _steps.Contains(st.Next) ? $"  (→ Step {_steps.IndexOf(st.Next)})" : "";
            var title = new Label
            {
                AutoSize = false,
                Width = _visualSequenceOnly ? 175 : 190,
                Dock = DockStyle.Left,
                Text = $"Message – Step {stepIndex}{thenTxt}",
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(26, 92, 64),
            };

            var speakerCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = _visualSequenceOnly ? 185 : 210,
                Dock = _visualSequenceOnly ? DockStyle.Top : DockStyle.Left,
                Margin = new Padding(2, 1, 4, 1),
            };
            foreach (var item in _speakerCombo.Items)
                speakerCombo.Items.Add(item);
            if (st.Character < speakerCombo.Items.Count)
                speakerCombo.SelectedIndex = st.Character;

            var portraitBox = new PictureBox
            {
                Size = new Size(40, 40),
                Location = new Point(4, 3),
                SizeMode = PictureBoxSizeMode.Zoom,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(24, 32, 48),
                Image = GetPortrait(st.Character).Image ?? GetFallbackMessageIcon(),
            };

            string scriptCtx = DescribePrecedingScriptContext(stepIndex);
            string FormatDetails()
            {
                string speakerName = DialogPreview.SpeakerLabel(_romForPreview, st.Character);
                string baseInfo = $"Speaker: {speakerName}  ·  Pos: {st.Position}" + (st.Center ? "  ·  Centred" : "");
                return string.IsNullOrEmpty(scriptCtx) ? baseInfo : $"{baseInfo}\r\n{scriptCtx}";
            }

            var detailsLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = string.IsNullOrEmpty(scriptCtx) ? 18 : 32,
                Font = new Font("Segoe UI", 7.5f),
                ForeColor = Color.FromArgb(72, 82, 96),
                Padding = new Padding(6, 1, 6, 1),
                Text = FormatDetails(),
                AutoEllipsis = true,
            };

            var msgBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                AcceptsReturn = true,
                Font = new Font("Consolas", 9.5f),
                Text = st.Text,
            };

            if (_visualSequenceOnly)
            {
                var btnRemove = new Button { Text = "×", Width = 24, Dock = DockStyle.Right };
                var btnDown = new Button { Text = "▼", Width = 24, Dock = DockStyle.Right, Enabled = stepIndex < _steps.Count - 1 };
                var btnUp = new Button { Text = "▲", Width = 24, Dock = DockStyle.Right, Enabled = stepIndex > 0 };
                btnUp.Click += (_, _) => MoveStepAt(stepIndex, -1);
                btnDown.Click += (_, _) => MoveStepAt(stepIndex, +1);
                btnRemove.Click += (_, _) => RemoveStepAt(stepIndex);

                header.Controls.Add(title);
                header.Controls.Add(btnUp);
                header.Controls.Add(btnDown);
                header.Controls.Add(btnRemove);

                var topMeta = new Panel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(4, 2, 4, 2) };
                var metaRight = new Panel { Dock = DockStyle.Fill, Padding = new Padding(48, 0, 0, 0) };
                var posRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 23, WrapContents = false, Margin = new Padding(0) };
                var posCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 128 };
                posCombo.Items.AddRange(new object[] { "Auto (engine)", "Top (Y 40)", "Middle (Y 80)", "Bottom (Y 120)" });
                posCombo.SelectedIndex = Math.Clamp((int)st.Position, 0, 3);
                var centerChk = new CheckBox { Text = "Centre (^)", AutoSize = true, Checked = st.Center, Margin = new Padding(6, 3, 0, 0) };
                posRow.Controls.Add(posCombo);
                posRow.Controls.Add(centerChk);

                metaRight.Controls.Add(posRow);
                metaRight.Controls.Add(speakerCombo);
                topMeta.Controls.Add(portraitBox);
                topMeta.Controls.Add(metaRight);

                var msgWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 2, 6, 4) };
                msgWrap.Controls.Add(msgBox);

                msgBox.TextChanged += (_, _) =>
                {
                    st.Text = msgBox.Text;
                    RefreshListLabelsQuiet();
                };
                speakerCombo.SelectedIndexChanged += (_, _) =>
                {
                    if (speakerCombo.SelectedIndex < 0) return;
                    st.Character = (byte)speakerCombo.SelectedIndex;
                    portraitBox.Image = GetPortrait(st.Character).Image ?? GetFallbackMessageIcon();
                    detailsLabel.Text = FormatDetails();
                    RefreshListLabelsQuiet();
                };
                posCombo.SelectedIndexChanged += (_, _) =>
                {
                    if (posCombo.SelectedIndex < 0) return;
                    st.Position = (BoxPosition)posCombo.SelectedIndex;
                    detailsLabel.Text = FormatDetails();
                };
                centerChk.CheckedChanged += (_, _) =>
                {
                    st.Center = centerChk.Checked;
                    detailsLabel.Text = FormatDetails();
                };

                card.Controls.Add(msgWrap);
                card.Controls.Add(detailsLabel);
                card.Controls.Add(topMeta);
                card.Controls.Add(header);
                wrapper.Controls.Add(card);
                return wrapper;
            }

            var fullEditBtn = new Button { Text = "Full Editor", AutoSize = true, Dock = DockStyle.Right };
            fullEditBtn.Click += (_, _) =>
            {
                _list.SelectedIndex = stepIndex;
                if (_flowViewActive) SetFlowView(false);
            };

            header.Controls.Add(speakerCombo);
            header.Controls.Add(title);
            header.Controls.Add(fullEditBtn);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };

            var iconCol = new Panel { Dock = DockStyle.Left, Width = 52 };
            portraitBox.Location = new Point(4, 2);
            iconCol.Controls.Add(portraitBox);

            msgBox.TextChanged += (_, _) =>
            {
                st.Text = msgBox.Text;
                if (_shown == st && _messagePanel.Visible)
                {
                    _loading = true;
                    _message.Text = st.Text;
                    _loading = false;
                    UpdatePreview();
                }
                RefreshListLabelsQuiet();
            };

            speakerCombo.SelectedIndexChanged += (_, _) =>
            {
                if (speakerCombo.SelectedIndex < 0) return;
                st.Character = (byte)speakerCombo.SelectedIndex;
                portraitBox.Image = GetPortrait(st.Character).Image ?? GetFallbackMessageIcon();
                detailsLabel.Text = FormatDetails();
                if (_shown == st && _messagePanel.Visible)
                {
                    _loading = true;
                    _character.Value = st.Character;
                    if (st.Character < _speakerCombo.Items.Count) _speakerCombo.SelectedIndex = st.Character;
                    _loading = false;
                    UpdatePreview();
                }
                RefreshListLabelsQuiet();
            };

            body.Controls.Add(msgBox);
            body.Controls.Add(iconCol);

            card.Controls.Add(body);
            card.Controls.Add(detailsLabel);
            card.Controls.Add(header);
            wrapper.Controls.Add(card);
            return wrapper;
        }

        private static void ClearChildControls(Control parent)
        {
            while (parent.Controls.Count > 0)
            {
                var c = parent.Controls[0];
                parent.Controls.RemoveAt(0);
                c.Dispose();
            }
        }

        private string? FormatDialogueStepPreview(int stepIndex)
        {
            if (_rawScript || stepIndex < 0 || stepIndex >= _steps.Count) return null;
            var st = _steps[stepIndex];
            if (st.IsEnd) return "[End of conversation]";
            if (st.RawEntry != null) return $"[Jump -> 0x{0x08000000 | st.JumpTarget:X8}]";
            if (st.IsScript)
            {
                string first = st.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "(empty script)";
                return $"[Script] {first}";
            }
            string speaker = DialogPreview.SpeakerLabel(_romForPreview, st.Character);
            string text = string.IsNullOrWhiteSpace(st.Text) ? "(empty message)" : st.Text.Trim();
            return $"{speaker}: {text}";
        }

        // Redraws the mock screen for the selected message. Portraits are decoded once per speaker id.
        private void UpdatePreview()
        {
            if (_romForPreview == null || _shown is not { IsScript: false }) return;

            byte speaker = (byte)_character.Value;
            if (!_portraits.TryGetValue(speaker, out var cached))
            {
                var img = DialogPreview.PortraitFor(_romForPreview, speaker, out string what);
                cached = (img, what);
                _portraits[speaker] = cached;
            }

            string previewText = DialogPreview.PreviewSubstitutedText(_message.Text, _shown.ArgScript);
            var (hasWarn, warnMsg) = DialogPreview.CheckLineWidths(speaker, previewText);
            int style = DialogPreview.BoxStyle(speaker);
            _speakerInfo.ForeColor = hasWarn ? Color.Firebrick : Color.DimGray;
            _msgIconBox.Image = cached.Image ?? GetFallbackMessageIcon();
            string speakerName = DialogPreview.SpeakerLabel(_romForPreview, speaker);
            _speakerInfo.Text = $"{speakerName}  |  {cached.What}  |  Box {DialogPreview.BoxWidth(speaker)}px, Style {style}" +
                                (hasWarn && warnMsg != null ? $"\r\n{warnMsg}" : "");
        }

        private void InsertArgTemplate(string zenkaiCode)
        {
            if (_shown == null || _shown.IsScript) return;
            if (!_message.Text.Contains("%s"))
            {
                int pos = _message.SelectionStart;
                _message.Text = _message.Text.Insert(pos, "%s");
                _message.SelectionStart = pos + 2;
            }
            _argScriptBox.Text = zenkaiCode;
            _shown.ArgScript = ZenkaiAssembler.Assemble(zenkaiCode);
            UpdatePreview();
        }

        private void RefreshListLabelsQuiet()
        {
            _loading = true;
            int sel = _list.SelectedIndex;
            for (int i = 0; i < _steps.Count && i < _list.Items.Count; i++)
                _list.Items[i] = LabelFor(i);
            if (sel >= 0 && sel < _list.Items.Count) _list.SelectedIndex = sel;
            _loading = false;
        }

        private void FocusOrAddMessageStep()
        {
            int cur = _list.SelectedIndex;
            for (int j = cur + 1; j < _steps.Count; j++)
            {
                if (!_steps[j].IsScript && !_steps[j].IsEnd && _steps[j].RawEntry == null)
                {
                    _list.SelectedIndex = j;
                    return;
                }
            }
            AddStep(isScript: false);
        }

        private void AddStep(bool isScript, bool isEnd = false, bool blankSpeaker = false)
        {
            CommitShown();
            var before = _steps.ToList();
            int at = _list.SelectedIndex + 1;
            // A new message starts with the speaker of the line above it unless blankSpeaker is requested.
            byte speaker = blankSpeaker ? (byte)0 : _steps.Take(at).LastOrDefault(s => !s.IsScript && !s.IsLocked)?.Character ?? 0;
            _steps.Insert(at, new Step { IsScript = isScript, IsEnd = isEnd, Character = speaker, Highlighted = at > 0 && _steps[at - 1].Highlighted });
            RenumberReturns(before);
            _shown = null; // the texts were just rewritten; don't write the editor's copy back over them
            RebuildList(at);
        }

        private void RemoveSelected()
        {
            int i = _list.SelectedIndex;
            if (i < 0) return;
            CommitShown();
            var before = _steps.ToList();
            _steps.RemoveAt(i);
            RenumberReturns(before);
            _shown = null;
            RebuildList(Math.Min(i, _steps.Count - 1));
        }

        private void MoveSelected(int delta)
        {
            CommitShown();
            int i = _list.SelectedIndex, j = i + delta;
            if (i < 0 || j < 0 || j >= _steps.Count) return;
            var before = _steps.ToList();
            (_steps[i], _steps[j]) = (_steps[j], _steps[i]);
            RenumberReturns(before);
            _shown = null;
            RebuildList(j);
        }

        // ---- compile / apply ----

        private void SetStatus(string message, bool isError)
        {
            _status.Text = message;
            _status.ForeColor = isError ? Color.Firebrick : Color.DarkGreen;
        }

        private List<byte[]?>? TryCompileAll(bool showSuccess)
        {
            CommitShown();
            if (_shown is { IsScript: false, IsEnd: false, RawEntry: null })
            {
                string argSrc = _argScriptBox.Text.Trim();
                if (!string.IsNullOrEmpty(argSrc))
                {
                    try { _shown.ArgScript = ZenkaiAssembler.Assemble(argSrc); }
                    catch (Exception ex)
                    {
                        SetStatus($"Arg Script error: {ex.Message}", isError: true);
                        return null;
                    }
                }
            }

            var compiled = new List<byte[]?>();
            for (int i = 0; i < _steps.Count; i++)
            {
                if (!_steps[i].IsScript || _steps[i].IsLocked) { compiled.Add(null); continue; }
                if (_steps[i].TextUntouched) { compiled.Add(_steps[i].OriginalBytes); continue; } // not edited: its own bytes, as they are
                try
                {
                    compiled.Add(ZenkaiAssembler.Assemble(_steps[i].Text));
                }
                catch (Exception ex)
                {
                    _list.SelectedIndex = i; // jump to the broken step
                    SetStatus($"Step {i}: {ex.Message}", isError: true);
                    return null;
                }
                if (_rawScript) continue;
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(_steps[i].Text, @"\breturn\s+(\d+)\s*;"))
                {
                    if (int.Parse(m.Groups[1].Value) < _steps.Count) continue;
                    _list.SelectedIndex = i;
                    SetStatus($"Step {i}: \"{m.Value}\" points past the last step ({_steps.Count - 1}).", isError: true);
                    return null;
                }
            }
            if (showSuccess) SetStatus("Everything compiles.", isError: false);
            return compiled;
        }

        // Ctrl+S = Apply (commit and keep the window open), whichever control has focus.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.S))
            {
                Apply();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Compiles everything and hands the result to the commit callback (which writes it into
        // the ROM). Returns true if it was committed. Apply keeps the window open so you can keep
        // iterating -- Dragon Radar reloads on every commit -- while OK also closes it.
        private bool Apply()
        {
            var compiled = TryCompileAll(showSuccess: false);
            if (compiled == null) return false;

            string? error;
            if (_rawScript)
            {
                error = _commit(null, compiled.FirstOrDefault(c => c != null) ?? new byte[] { 0x11 }).Error;
            }
            else
            {
                if (_steps.Count == 0 || _steps[0].IsEnd)
                {
                    SetStatus("The first step has to be a message or a script.", isError: true);
                    return false;
                }
                // The table always closes with an End; add it rather than complain.
                if (!_steps[^1].IsEnd)
                {
                    _steps.Add(new Step { IsEnd = true });
                    compiled.Add(null);
                    _shown = null;
                    RebuildList(_list.SelectedIndex);
                }

                var slots = new List<DialogSlot>();
                for (int i = 0; i < _steps.Count; i++)
                {
                    var s = _steps[i];
                    if (s.IsEnd)
                    {
                        uint endValue = s.NextTalk != null ? (uint)_steps.IndexOf(s.NextTalk) : s.EndRaw;
                        slots.Add(new DialogSlot { IsEnd = true, EndValue = endValue });
                        continue;
                    }

                    int reuse = s.Unchanged ? s.OriginalEntryOffset : 0;
                    int next = s.Next != null ? _steps.IndexOf(s.Next) : -1;
                    if (s.RawEntry != null) { slots.Add(new DialogSlot { RawEntry = s.RawEntry, ReuseEntryOffset = reuse, NextSlot = next }); continue; }

                    string text = DialogPreview.ApplyFormat(s.Text.Replace("\r\n", "\n"), s.Position, s.Center);
                    var line = s.IsScript ? DialogLine.Script(compiled[i]!)
                        : s.ArgScript != null ? DialogLine.Interpolated(s.Character, text, s.ArgScript)
                        : DialogLine.TextLine(s.Character, text);
                    slots.Add(new DialogSlot { Line = line, ReuseEntryOffset = reuse, NextSlot = next });
                }

                var (commitError, offsets) = _commit(slots, null);
                error = commitError;
                if (error == null && offsets != null)
                {
                    // What is in the ROM now is the new baseline: the next Apply only writes what changes after this.
                    for (int i = 0; i < _steps.Count && i < offsets.Length; i++)
                    {
                        _steps[i].OriginalEntryOffset = offsets[i];
                        _steps[i].OriginalKey = _steps[i].Key();
                        if (_steps[i].IsScript && compiled[i] != null)
                        {
                            _steps[i].OriginalBytes = (byte[])compiled[i]!.Clone();
                            _steps[i].BaselineText = _steps[i].Text;
                        }
                    }
                }
            }

            if (error == null && _saveCondition != null)
                error = _saveCondition(_condMode.SelectedIndex, (int)_condFlag.Value);

            if (error != null)
            {
                SetStatus(error, isError: true);
                return false;
            }

            SetStatus($"Applied at {DateTime.Now:T} -- saved to the ROM Dragon Radar is watching.", isError: false);
            return true;
        }
    }
}
