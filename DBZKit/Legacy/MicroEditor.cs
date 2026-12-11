using DrGero.IO;
using DrGero.Quests;
using Legacy.Zenkai;

namespace Legacy
{
    /// <summary>
    /// The micro editor entry point: Legacy.exe --micro-edit --rom=&lt;temp copy&gt; --kind=&lt;trigger|object|npc&gt;
    /// --field=0x&lt;file offset&gt; [--title="..."]. Launched by Dragon Radar (Edit Script, Edit Dialogue,
    /// right-click "Edit X code...", Custom pickup) instead of the full IDE.
    ///
    /// --field is the FILE OFFSET of the 4-byte field being edited:
    ///   trigger / object: the payload pointer (a trigger's dataPtr+0x10, an object's collectionMsg
    ///     +0x14). Points at a dialog sequence[] (objects always; triggers when it looks like one) or,
    ///     for some triggers, plain bytecode.
    ///   dialog: a plain pointer to a dialog sequence[] (a talkable NPC record's +0xC); same handling as object.
    ///   enemy: the payload pointer of the enemy's action object {func, payload} (field-4 is func).
    ///     func 0x080106B3 = payload is a dialog sequence[]; 0x0801069B = payload is plain bytecode.
    ///     Applying sets func to match what was authored (EnemyAction_RunDialog / _RunScript).
    ///   npc: the spawn-condition value (record+4) -- null = always spawns, 0x0001xxxx / 0x0002xxxx =
    ///     story flag xxxx set / not set, otherwise a pointer to a bytecode script (confirmed via IDA,
    ///     Condition_Evaluate @0x8003F06).
    /// Every Apply writes the new data to free space, repoints the field, and saves the ROM file --
    /// Dragon Radar watches that file and reloads, so nothing needs closing.
    /// </summary>
    public enum VisualScriptPreviewKind
    {
        None = 0,
        SpawnCharacter,
        WalkTo,
        FlyTo,
        SetPosition,
        CameraPan,
        WarpToMap,
        CollisionRect,
    }

    public sealed record VisualScriptStepPreview(
        VisualScriptPreviewKind Kind,
        int CharId,
        string Label,
        float? StartX,
        float? StartY,
        float TargetX,
        float TargetY,
        int Zone = 0,
        int Area = 0,
        int Variation = 1);

    public static class MicroEditor
    {
        public static void Run(string[] args)
        {
            string? Arg(string name) => args.FirstOrDefault(a => a.StartsWith(name + "="))?[(name.Length + 1)..].Trim('"');

            string? romPath = Arg("--rom"), kind = Arg("--kind"), fieldText = Arg("--field");
            string title = Arg("--title") ?? "Edit";
            int layoutOffset = 0;
            if (Arg("--layout") is { } lay && int.TryParse(lay.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? lay[2..] : lay, System.Globalization.NumberStyles.HexNumber, null, out int lo)) layoutOffset = lo;
            int? condField = null;
            if (Arg("--cond-field") is { } cf && int.TryParse(cf.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? cf[2..] : cf, System.Globalization.NumberStyles.HexNumber, null, out int cfo) && cfo > 0)
                condField = cfo;



            if (romPath == null || kind == null || fieldText == null || !File.Exists(romPath)
                || !int.TryParse(fieldText.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out int field))
            {
                MessageBox.Show("--micro-edit needs --rom=<existing file>, --kind=<trigger|object|npc|enemy|dialog|script> and --field=0x<offset>.", "Legacy");
                return;
            }

            var rom = ROM.FromFile(romPath);
            var form = CreateEditorForm(rom, kind, field, title, layoutOffset, condField, args.Contains("--dialogue"), Arg("--focus"), () => File.WriteAllBytes(romPath, rom.ToArray()));
            if (form != null)
                Application.Run(form);
        }

        public static Form? CreateEditorForm(ROM rom, string kind, int field, string title, int layoutOffset = 0, int? condField = null, bool forceDialogue = false, string? focus = null, Action? onCommitted = null, bool visualSequenceOnly = false, Action<string>? onScriptEditSelect = null, Action<VisualScriptStepPreview?>? onStepPreviewChanged = null)
        {

            static string MakeConditionEditable(string text)
            {
                static string StripOuterParens(string s)
                {
                    s = s.Trim();
                    while (s.Length >= 2 && s[0] == '(' && s[^1] == ')')
                    {
                        int depth = 0;
                        bool wrapsAll = true;
                        for (int i = 0; i < s.Length; i++)
                        {
                            if (s[i] == '(') depth++;
                            else if (s[i] == ')') depth--;
                            if (depth == 0 && i < s.Length - 1) { wrapsAll = false; break; }
                        }
                        if (!wrapsAll || depth != 0) break;
                        s = s[1..^1].Trim();
                    }
                    return s;
                }

                static List<string> SplitTopLevel(string s, string op)
                {
                    var parts = new List<string>();
                    int depth = 0, start = 0;
                    for (int i = 0; i <= s.Length - op.Length; i++)
                    {
                        char c = s[i];
                        if (c == '(') depth++;
                        else if (c == ')') depth--;
                        else if (depth == 0 && s.AsSpan(i, op.Length).SequenceEqual(op))
                        {
                            parts.Add(s[start..i].Trim());
                            start = i + op.Length;
                            i += op.Length - 1;
                        }
                    }
                    parts.Add(s[start..].Trim());
                    return parts;
                }

                static string FormatCond(string part)
                {
                    part = StripOuterParens(part);
                    if (part.StartsWith("NOT(", StringComparison.Ordinal) && part[^1] == ')')
                    {
                        int depth = 0;
                        bool wrapsAll = true;
                        for (int i = 3; i < part.Length; i++)
                        {
                            if (part[i] == '(') depth++;
                            else if (part[i] == ')') depth--;
                            if (depth == 0 && i < part.Length - 1) { wrapsAll = false; break; }
                        }
                        if (wrapsAll && depth == 0)
                        {
                            string inner = StripOuterParens(part[4..^1]);
                            if (!inner.Contains(' '))
                                return $"{inner} == 0";
                        }
                    }
                    return part;
                }

                const string prefix = "// script result:";
                var trimmed = text.Trim();
                if (!trimmed.StartsWith(prefix, StringComparison.Ordinal)) return text;
                string expr = trimmed[prefix.Length..].Trim();
                string clean = StripOuterParens(expr);

                // Convert `A AND B` / `A OR B` / comparisons into valid Zenkai if/return statements.
                if (clean.Contains(" AND ") && !clean.Contains(" OR "))
                {
                    var flat = new List<string>();
                    void CollectAnd(string s)
                    {
                        s = StripOuterParens(s);
                        var p = SplitTopLevel(s, " AND ");
                        if (p.Count > 1) { foreach (var sub in p) CollectAnd(sub); }
                        else flat.Add(FormatCond(s));
                    }
                    CollectAnd(clean);
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"// {expr}");
                    for (int i = 0; i < flat.Count; i++)
                        sb.AppendLine($"{new string(' ', i * 4)}if ({flat[i]}) {{");
                    sb.AppendLine($"{new string(' ', flat.Count * 4)}return 1;");
                    for (int i = flat.Count - 1; i >= 0; i--)
                        sb.AppendLine($"{new string(' ', i * 4)}}}");
                    sb.AppendLine("return 0;");
                    return sb.ToString();
                }
                if (clean.Contains(" OR ") && !clean.Contains(" AND "))
                {
                    var flat = new List<string>();
                    void CollectOr(string s)
                    {
                        s = StripOuterParens(s);
                        var p = SplitTopLevel(s, " OR ");
                        if (p.Count > 1) { foreach (var sub in p) CollectOr(sub); }
                        else flat.Add(FormatCond(s));
                    }
                    CollectOr(clean);
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"// {expr}");
                    foreach (var p in flat)
                        sb.AppendLine($"if ({p}) {{ return 1; }}");
                    sb.AppendLine("return 0;");
                    return sb.ToString();
                }
                if (!clean.Contains(" AND ") && !clean.Contains(" OR "))
                    return $"// {expr}\r\nif ({FormatCond(clean)}) {{ return 1; }}\r\nreturn 0;\r\n";
                return text;
            }

            var steps = new List<PayloadEditorForm.Step>();
            string? warning = null;
            bool rawScript;

            static string Disassemble(byte[] bytes)
            {
                try { return ZenkaiDisassembler.Disassemble(bytes); }
                catch (Exception ex) { return $"// couldn't disassemble: {ex.Message}"; }
            }

            // True when the script text says everything the bytes do: assembling it gives the same instructions in the
            // same order (jumps and ENDs aside -- `if (...) { return 3; }` assembles with an END of its own). Scripts
            // that fail this (sums of flag tests, type-handler ops: no Zenkai syntax yet) are shown read-only.
            static bool IsFaithful(byte[] bytes, string source)
            {
                if (source.Contains("// raw main-dispatch opcode", StringComparison.Ordinal)
                    || source.Contains("// arity mismatch", StringComparison.Ordinal)
                    || source.Contains("// couldn't disassemble", StringComparison.Ordinal))
                    return false;
                try
                {
                    ZenkaiAssembler.Assemble(source);
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            if (kind == "npc")
            {
                rawScript = true;
                rom.PushPosition(field);
                uint cond = (uint)rom.ReadInt();
                rom.PopPosition();

                uint type = cond >> 16;
                string text;
                if (cond == 0)
                    text = "// No condition: this always appears.\r\n// To gate it, end with a value that is true when it should appear, e.g.:\r\n//   StoryFlag(191);\r\n";
                else if (type == 1)
                    text = $"StoryFlag({cond & 0xFFFF});";
                else if (type == 2)
                    text = $"StoryFlagNot({cond & 0xFFFF});";
                else if (type == 3)
                {
                    text = "// (one-shot flag test: shows once, then clears its flag)";
                    warning = $"This uses a one-shot flag test on flag {cond & 0xFFFF}, which has no script form here. Applying replaces it.";
                }
                else if ((cond & 0xFF000000) == 0x08000000 && (int)(cond & 0x00FFFFFF) < rom.Length)
                {
                    int scriptAddress = (int)(cond & 0x00FFFFFF);
                    text = Disassemble(rom.ReadBytesAt(scriptAddress, Math.Min(512, rom.Length - scriptAddress)));
                    text = MakeConditionEditable(text);
                }
                else
                {
                    text = $"// Unrecognised spawn condition value 0x{cond:X8}.";
                    warning = "This condition value isn't a flag test or a ROM script pointer. Applying replaces it.";
                }
                steps.Add(new PayloadEditorForm.Step { IsScript = true, Text = text });
            }
            else
            {
                rom.PushPosition(field);
                uint rawPointer = (uint)rom.ReadInt();
                rom.PopPosition();
                // Only 0x08xxxxxx-0x09xxxxxx values are ROM pointers; smaller values (e.g. static MapNameIndex/MusicId) are plain IDs, not file offsets.
                int address = rawPointer is >= 0x08000000 and < 0x0A000000 ? (int)(rawPointer & 0x01FFFFFF) : 0;
                if (address >= rom.Length)
                {
                    MessageBox.Show($"The value at 0x{field:X} doesn't point inside the ROM (0x{address:X}), so there is no script or dialogue here to edit.", title);
                    return null;
                }

                int enemyFunc = 0;

                if (kind == "enemy")
                {
                    rom.PushPosition(field - 4);
                    enemyFunc = rom.ReadInt();
                    rom.PopPosition();
                    // Only the run-dialog and run-script actions carry a payload; anything else (the
                    // do-nothing action) starts as an empty script. When --dialogue is requested (from
                    // Quest/Idle Dialogue), start a fresh dialogue sequence instead of showing a drop script.
                    if (forceDialogue && enemyFunc != DrGero.EnemyRecords.RunDialogFunc)
                    {
                        if (enemyFunc == DrGero.EnemyRecords.RunScriptFunc)
                            warning = "This enemy currently runs a script (such as item drops). Applying replaces its action with this dialogue; to keep its drops and add talkable dialogue instead, use 'Add a dialogue trigger over Enemy' in Dragon Radar.";
                        address = 0;
                    }
                    else if (enemyFunc != DrGero.EnemyRecords.RunDialogFunc && enemyFunc != DrGero.EnemyRecords.RunScriptFunc)
                        address = 0;
                }

                // "script": a plain bytecode pointer that is never a dialog table (a map's enter/leave script).
                bool isSequence = kind != "script" && (kind == "object" || kind == "dialog" || address <= 0
                    || (kind == "enemy" ? enemyFunc == DrGero.EnemyRecords.RunDialogFunc : DialogScanner.LooksLikeDialogSequence(rom, address)));
                rawScript = !isSequence;

                string? tableProblem = null;
                if (address <= 0)
                {
                    string initialText = (kind == "script" && rawPointer != 0 && rawPointer < 0x08000000)
                        ? $"// Currently static ID {rawPointer} (0x{rawPointer:X}). Applying replaces it with this script.\r\nreturn {rawPointer};\r\n"
                        : string.Empty;
                    steps.Add(new PayloadEditorForm.Step { IsScript = true, Text = initialText }); // nothing yet -- start with an empty/seed script
                }
                else if (isSequence && DialogTableReader.Read(rom, address, out tableProblem) is { } table)
                {
                    // The whole table: every conversation in it, end markers included (see DialogBranches). Each step
                    // remembers where its entry is, so applying only rewrites the steps that changed or moved.
                    foreach (var slot in table)
                    {
                        if (slot.IsEnd) { steps.Add(new PayloadEditorForm.Step { IsEnd = true, EndRaw = slot.EndValue }); continue; }

                        PayloadEditorForm.Step step;
                        if (slot.RawEntry != null)
                            step = new PayloadEditorForm.Step { RawEntry = slot.RawEntry, JumpTarget = slot.JumpTarget };
                        else if (slot.Line!.Kind == DialogLineKind.Script)
                        {
                            string source = Disassemble(slot.Line.ScriptBytes);
                            step = new PayloadEditorForm.Step
                            {
                                IsScript = true, Text = source, BaselineText = source,
                                OriginalBytes = (byte[])slot.Line.ScriptBytes.Clone(),
                                ScriptReadOnly = !IsFaithful(slot.Line.ScriptBytes, source),
                            };
                        }
                        else
                        {
                            var (plain, position, center) = DialogPreview.ExtractFormat(slot.Line.Text);
                            step = new PayloadEditorForm.Step
                            {
                                Character = slot.Line.CharacterId, Text = plain.Replace("\n", "\r\n"), Position = position, Center = center,
                                ArgScript = slot.Line.Kind == DialogLineKind.Interpolated ? slot.Line.ScriptBytes : null,
                            };
                        }
                        step.OriginalEntryOffset = slot.EntryOffset;
                        step.OriginalKey = step.Key();
                        steps.Add(step);
                    }
                    // An end marker naming a step: the next talk starts there (follows it when steps move).
                    foreach (var end in steps.Where(s => s.IsEnd && s.EndRaw > 0 && s.EndRaw < steps.Count && !steps[(int)s.EndRaw].IsEnd))
                        end.NextTalk = steps[(int)end.EndRaw];
                    // An entry that does not simply run on to the next step (2 in the whole US ROM) keeps where it goes.
                    for (int i = 0; i < table.Count; i++)
                        if (!table[i].IsEnd && table[i].Index != i + 1 && table[i].Index < steps.Count)
                            steps[i].Next = steps[table[i].Index];

                    // --focus=quest|idle (Dragon Radar's Quest / Idle Dialogue): mark that kind's steps; the editor
                    // opens on the first of them and greys out the rest. One step per slot, so slot = step index.
                    if (focus is "quest" or "idle")
                    {
                        bool wantIdle = focus == "idle";
                        foreach (var branch in DialogBranches.Analyze(rom, address).Branches.Where(b => b.IsIdle == wantIdle))
                            foreach (var s in branch.Steps.Where(s => s.SequenceAddress == address && s.Slot < steps.Count))
                                steps[s.Slot].Highlighted = true;
                    }
                }
                else if (isSequence)
                {
                    // Couldn't be read as a whole table: fall back to the plain run of steps up to the first end marker.
                    var read = DialogReader.Read(rom, address);
                    bool lossy = false;
                    foreach (var line in read.Lines)
                    {
                        if (line.Kind == DialogLineKind.Script)
                            steps.Add(new PayloadEditorForm.Step { IsScript = true, Text = Disassemble(line.ScriptBytes) });
                        else if (line.Kind == DialogLineKind.Jump)
                        {
                            uint ptr = line.TargetSequenceAddress > 0 ? 0x08000000u | (uint)(line.TargetSequenceAddress & 0x00FFFFFF) : 0u;
                            var raw = new byte[8];
                            raw[2] = 5;
                            BitConverter.GetBytes(ptr).CopyTo(raw, 4);
                            steps.Add(new PayloadEditorForm.Step { RawEntry = raw, JumpTarget = line.TargetSequenceAddress & 0x00FFFFFF });
                        }
                        else
                        {
                        {
                            var (plain, position, center) = DialogPreview.ExtractFormat(line.Text);
                            steps.Add(new PayloadEditorForm.Step { Character = line.CharacterId, Text = plain, Position = position, Center = center });
                        }
                            lossy |= line.Kind == DialogLineKind.Interpolated;
                        }
                    }
                    if (!read.FullyUnderstood)
                        warning = $"{read.Note ?? "Part of this conversation can't be represented here."} Applying replaces everything from that point on.";
                    else if (lossy)
                        warning = "Some lines fill in values (%s/%d) -- they're shown as plain text and applying drops the filling.";

                    // Only the first conversation got read here; a table with more of them would lose the rest on Apply.
                    int conversations = DialogBranches.Analyze(rom, address).Branches.Count(b => b.Steps.Count > 0);
                    if (conversations > 1)
                        warning = $"This holds {conversations} separate conversations but could only be read up to the first end ({tableProblem}). "
                            + "Applying replaces ALL of them with what is shown. To change one line and keep the rest, edit it in Legacy's main tree instead."
                            + (warning == null ? "" : " " + warning);
                }
                else
                {
                    steps.Add(new PayloadEditorForm.Step { IsScript = true, Text = Disassemble(rom.ReadBytesAt(address, Math.Min(512, rom.Length - address))) });
                }
            }

            (string? Error, int[]? EntryOffsets) Commit(List<DialogSlot>? slots, byte[]? script)
            {
                try
                {
                    int[]? entryOffsets = null;
                    if (slots != null)
                    {
                        var written = DialogWriter.WriteTable(rom, slots);
                        entryOffsets = written.EntryOffsets;
                        rom.PatchInt32(field, written.TableAddress);
                        if (kind == "enemy") rom.PatchInt32(field - 4, DrGero.EnemyRecords.RunDialogFunc);
                    }
                    else if (script != null)
                    {
                        // An NPC condition that's just END means "no condition" -- clear it rather
                        // than store a script that would never evaluate true.
                        if ((kind == "npc" || kind == "script") && script.Length <= 1) // map scripts: 0 = none (Map_LoadInternal skips it)
                        {
                            rom.PatchInt32(field, 0);
                        }
                        else
                        {
                            int offset = rom.AllocateFreeSpace(script.Length);
                            rom.WriteBytesAt(offset, script);
                            rom.PatchInt32(field, 0x08000000 | offset);
                            if (kind == "enemy") rom.PatchInt32(field - 4, DrGero.EnemyRecords.RunScriptFunc);
                        }
                    }
                    onCommitted?.Invoke();
                    return (null, entryOffsets);
                }
                catch (Exception ex)
                {
                    return ($"Couldn't write to the ROM: {ex.Message}", null);
                }
            }

            void OpenJumpTarget(int targetAddr, Action<int> onTableWritten)
            {
                if (targetAddr <= 0 || targetAddr >= rom.Length) return;
                var subSteps = new List<PayloadEditorForm.Step>();
                string? subWarn = null;
                if (DialogTableReader.Read(rom, targetAddr, out string? subProb) is { } subTable)
                {
                    foreach (var slot in subTable)
                    {
                        if (slot.IsEnd) { subSteps.Add(new PayloadEditorForm.Step { IsEnd = true, EndRaw = slot.EndValue }); continue; }
                        PayloadEditorForm.Step subStep;
                        if (slot.RawEntry != null)
                            subStep = new PayloadEditorForm.Step { RawEntry = slot.RawEntry, JumpTarget = slot.JumpTarget };
                        else if (slot.Line!.Kind == DialogLineKind.Script)
                        {
                            string src = Disassemble(slot.Line.ScriptBytes);
                            subStep = new PayloadEditorForm.Step
                            {
                                IsScript = true, Text = src, BaselineText = src,
                                OriginalBytes = (byte[])slot.Line.ScriptBytes.Clone(),
                                ScriptReadOnly = !IsFaithful(slot.Line.ScriptBytes, src),
                            };
                        }
                        else
                        {
                            var (plain, pos, ctr) = DialogPreview.ExtractFormat(slot.Line.Text);
                            subStep = new PayloadEditorForm.Step
                            {
                                Character = slot.Line.CharacterId, Text = plain.Replace("\n", "\r\n"), Position = pos, Center = ctr,
                                ArgScript = slot.Line.Kind == DialogLineKind.Interpolated ? slot.Line.ScriptBytes : null,
                            };
                        }
                        subStep.OriginalEntryOffset = slot.EntryOffset;
                        subStep.OriginalKey = subStep.Key();
                        subSteps.Add(subStep);
                    }
                    foreach (var end in subSteps.Where(s => s.IsEnd && s.EndRaw > 0 && s.EndRaw < subSteps.Count && !subSteps[(int)s.EndRaw].IsEnd))
                        end.NextTalk = subSteps[(int)end.EndRaw];
                    for (int i = 0; i < subTable.Count; i++)
                        if (!subTable[i].IsEnd && subTable[i].Index != i + 1 && subTable[i].Index < subSteps.Count)
                            subSteps[i].Next = subSteps[subTable[i].Index];
                }
                else
                {
                    subWarn = subProb != null ? $"Couldn't parse target dialog table ({subProb})." : "Target address is not a valid dialog table.";
                }
                (string? Error, int[]? EntryOffsets) SubCommit(List<DialogSlot>? subSlots, byte[]? _)
                {
                    if (subSlots == null) return ("Not a dialog table.", null);
                    try
                    {
                        var written = DialogWriter.WriteTable(rom, subSlots);
                        int newOff = (int)(written.TableAddress & 0x00FFFFFF);
                        onTableWritten(newOff);
                        onCommitted?.Invoke();
                        return (null, written.EntryOffsets);
                    }
                    catch (Exception ex)
                    {
                        return ($"Couldn't write to the ROM: {ex.Message}", null);
                    }
                }
                using var subForm = new PayloadEditorForm($"Jump Target 0x{0x08000000 | targetAddr:X8}", subSteps, false, subWarn, SubCommit, rom.ToArray(), layoutOffset, OpenJumpTarget);
                subForm.ShowDialog();
            }

            (int Mode, int FlagId, string? CustomLabel, Func<int, int, string?> Save)? condConfig = null;
            if (condField is { } cfAddr && cfAddr > 0 && cfAddr + 4 <= rom.Length)
            {
                rom.PushPosition(cfAddr);
                uint rawCond = (uint)rom.ReadInt();
                rom.PopPosition();
                int initMode = rawCond == 0 ? 0 : (rawCond >> 16) switch { 1 => 1, 2 => 2, 3 => 3, _ => 4 };
                int initFlag = initMode is 1 or 2 or 3 ? (int)(rawCond & 0xFFFF) : 0;
                string? customLbl = initMode == 4 ? $"Custom Script (0x{rawCond:X8})" : null;
                condConfig = (initMode, initFlag, customLbl, (mode, flagId) =>
                {
                    try
                    {
                        if (mode == 4) return null; // preserve custom script condition
                        uint newCond = mode switch
                        {
                            1 => 0x00010000u | (uint)(flagId & 0xFFFF),
                            2 => 0x00020000u | (uint)(flagId & 0xFFFF),
                            3 => 0x00030000u | (uint)(flagId & 0xFFFF),
                            _ => 0u,
                        };
                        rom.PatchInt32(cfAddr, (int)newCond);
                        onCommitted?.Invoke();
                        return null;
                    }
                    catch (Exception ex)
                    {
                        return $"Couldn't update check flag: {ex.Message}";
                    }
                });
            }

            var form = new PayloadEditorForm(title, steps, rawScript, warning, Commit, rom.ToArray(), layoutOffset, OpenJumpTarget, condConfig, visualSequenceOnly);
            if (visualSequenceOnly && onScriptEditSelect != null)
                form.SetScriptEditHandler(onScriptEditSelect);
            if (visualSequenceOnly && onStepPreviewChanged != null)
                form.SetStepPreviewHandler(onStepPreviewChanged);
            return form;
        }
    }
}
