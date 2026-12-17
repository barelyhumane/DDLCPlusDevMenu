using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DDLC.Screens.PoetryGameScreen;
using RenpyParser;
using RenPyParser.VGPrompter.DataHolders;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    // Batch 4: consistent act jumps (persistent.playthrough + character files + variable reset + UI repair),
    // forced poem reactions via ShowSelectedWordResponse, script-line dumper.
    internal sealed partial class DDLCPlusRuntime
    {
        private bool syncCharacterFiles = true;
        private bool actViaStart = true;
        private bool resetVariables = true;
        private string curPlaythrough = "?";
        private string scriptLabelText = "start";

        private void TickActState()
        {
            try
            {
                if (main == null) { curPlaythrough = "?"; return; }
                string type;
                string v = ReadFullVariable("persistent.playthrough", out type);
                curPlaythrough = v == null ? "?" : v;
            }
            catch (Exception) { curPlaythrough = "?"; }
        }

        private string ActEntryLabel(int act)
        {
            string value;
            return ActMap().TryGetValue("act" + act, out value) ? value : "start";
        }

        private bool SetFloatIfExists(string fullName, float value)
        {
            string type;
            if (ReadFullVariable(fullName, out type) == null || type != "Float") return false;
            main.GetExecutionContext().SetVariableFloat(fullName, value);
            return true;
        }

        private bool SetStringIfExists(string fullName, string value)
        {
            string type;
            if (ReadFullVariable(fullName, out type) == null || type != "String") return false;
            main.GetExecutionContext().SetVariableString(fullName, value);
            return true;
        }

        private static string StripType(string text)
        {
            if (text == null) return null;
            int colon = text.IndexOf(": ", StringComparison.Ordinal);
            return colon >= 0 ? text.Substring(colon + 2) : text;
        }

        private float ReadFloatVariable(string fullName, float fallback)
        {
            string type;
            string text = StripType(ReadFullVariable(fullName, out type));
            float f;
            return text != null && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : fallback;
        }

        private void SafeCharacterCall(string function, string argument, List<string> steps)
        {
            try
            {
                string result;
                bool ok = CallRenpyFunction(function, argument == null ? new string[0] : new[] { argument }, out result);
                steps.Add((ok ? "" : "FAILED ") + function + (argument == null ? "" : "(" + argument + ")"));
            }
            catch (Exception ex)
            {
                steps.Add("FAILED " + function + ": " + ex.GetBaseException().Message);
            }
        }

        // Official DDLC+ persistent.playthrough mapping (verified in RenPyParser.Characters.Characters):
        // 0 = Act 1, 1 = Act 2 start (ch10_main), 2 = Act 2 (ch20_main), 3 = Act 3 (ch30_main), 4 = Act 4 (ch40_main).
        private static int ActToPlaythrough(int act)
        {
            if (act <= 1) return 0;
            if (act == 2) return 1;
            if (act == 3) return 3;
            return 4;
        }

        private RenpyExecutionContext GetRootExecutionContext()
        {
            if (main == null) return null;
            object exec = GetMember(main, "scriptExecution");
            var root = exec == null ? null : GetMember(exec, "_executionContext") as RenpyExecutionContext;
            return root ?? main.GetExecutionContext();
        }

        // The character files the story expects in each act (uses the game's own playthrough rules:
        // Act 1 = all 4, Act 2 = no Sayori, Act 3 = Monika only (deletable), Act 4 = no Monika only).
        private void SyncCharacters(int act, List<string> steps)
        {
            try
            {
                if (Renpy.IsInitialized() && Renpy.Characters != null)
                {
                    Renpy.Characters.RestoreAllCharacters();
                    Renpy.Characters.EnsureCharacterFileSystemState();
                    steps.Add("characters synced for Act " + act);
                    return;
                }
            }
            catch (Exception ex)
            {
                steps.Add("character sync warning: " + ex.GetBaseException().Message);
            }

            SafeCharacterCall("restore_all_characters", null, steps);
            if (act == 2)
                SafeCharacterCall("delete_character", "sayori", steps);
            else if (act == 3)
            {
                SafeCharacterCall("delete_character", "sayori", steps);
                SafeCharacterCall("delete_character", "natsuki", steps);
                SafeCharacterCall("delete_character", "yuri", steps);
            }
            else if (act == 4)
                SafeCharacterCall("delete_character", "monika", steps);
        }

        // Repairs menus, layers, and flags that previous scenes/menus leave behind so jumps work
        // cleanly even when triggered from the Main Menu, Load/Save/Settings, Choice Menu, or Poem screen.
        private void PrepareForJump(List<string> steps)
        {
            SetPhotoMode(false);
            Time.timeScale = 1f;

            RenpyScreenManager sm = main.screenManager ?? RenpyScreenManager.Instance;
            if (sm != null)
            {
                RenpyScreenID[] toClose =
                {
                    RenpyScreenID.MainMenu,
                    RenpyScreenID.NavigationScreen,
                    RenpyScreenID.PreferencesMenu,
                    RenpyScreenID.LoadScreen,
                    RenpyScreenID.SaveScreen,
                    RenpyScreenID.HistoryScreen,
                    RenpyScreenID.ConfirmScreen,
                    RenpyScreenID.DialogScreen,
                    RenpyScreenID.ChooseScreen,
                    RenpyScreenID.PoemGameScreen,
                    RenpyScreenID.NameInputScreen,
                    RenpyScreenID.PoemScreen
                };
                int closed = 0;
                for (int i = 0; i < toClose.Length; i++)
                {
                    try
                    {
                        if (sm.IsScreenShowing(toClose[i]))
                        {
                            sm.RequestHideScreen(toClose[i]);
                            closed++;
                        }
                    }
                    catch (Exception) { }
                }
                if (closed > 0) steps.Add("closed " + closed + " screen(s)");

                sm.InMainMenu = false;
                if (sm.GameUICanvas != null) sm.GameUICanvas.enabled = true;

                try
                {
                    var nav = sm.GetScreen<RenpyNavigationUI>(RenpyScreenID.NavigationScreen);
                    if (nav != null) nav.OnMenuClose();
                }
                catch (Exception) { }
            }

            if (main.windowManager != null)
            {
                try
                {
                    main.windowManager.PanelHidden = false;
                    main.windowManager.QuickMenuEnabled = true;
                    main.windowManager.EnableInput();
                }
                catch (Exception) { }
            }

            try { main.GameLoaded(); } catch (Exception) { }

            string[] floatNames = { "quick_menu", "allow_skipping", "config.allow_skipping" };
            for (int i = 0; i < floatNames.Length; i++)
                SetFloatIfExists(floatNames[i], 1f);
            string[] zeroNames = { "_dismiss_pause", "in_yuri_kill", "instant_poem_transition" };
            for (int i = 0; i < zeroNames.Length; i++)
                SetFloatIfExists(zeroNames[i], 0f);

            main.SetDismissEnabled(true);
            main.SetCTCEnabled(true);
            main.SetAutoForwardEnabled(false);
            // CustomMouseCursor is DDLC+'s Act 2 glitching Sayori cursor; false disables it and restores the normal pointer.
            ResetCustomCursor();
            ResetDialogueStyle();
            try { main.ImmediateWindowShow(); } catch (Exception) { }
            steps.Add("UI state repaired");
        }

        private void ResetStoryVariablesSync(List<string> steps)
        {
            RenpyExecutionContext ctx = GetRootExecutionContext();
            if (ctx == null || main.RenpyScript == null) return;

            float contentWarnings = ReadFloatVariable("persistent.content_warnings_enabled", 0f);
            string type;
            string keepName = StripType(ReadFullVariable("persistent.playername", out type));
            if (string.IsNullOrEmpty(keepName))
                keepName = StripType(ReadFullVariable("player", out type));

            // Synchronous equivalent of RenpyMainBase.ResetVariablesOnNewGame without the async
            // LoadPersistent() race that previously overwrote persistent.playthrough from disk.
            ctx.ClearAllVariables();
            ctx.InitializeContext(main.RenpyScript.AudioDefines, main.RenpyScript.Defaults, main.RenpyScript.Globals, main.RenpyScript.Styles);
            Renpy.ResetExecutionVariables();

            SetFloatIfExists("persistent.content_warnings_enabled", contentWarnings);
            if (!string.IsNullOrEmpty(keepName))
            {
                SetStringIfExists("persistent.playername", keepName);
                SetStringIfExists("player", keepName);
            }
            if (main.windowManager != null)
            {
                try { main.windowManager.ResetForNewGame(); } catch (Exception) { }
            }
            ResetDialogueStyle();
            steps.Add("story variables reset");
        }

        public void FixUi()
        {
            Run("fix UI", delegate
            {
                if (!EnsureMain()) return;
                var steps = new List<string>();
                PrepareForJump(steps);
                consoleOutput = "Repaired: " + string.Join(", ", steps.ToArray()) + ".";
                EventLog.Add("fix", consoleOutput);
            });
        }

        public void SetPlaythroughOnly(int value)
        {
            Run("set playthrough", delegate
            {
                if (!EnsureMain()) return;
                bool ok = SetFloatIfExists("persistent.playthrough", value);
                if (ok && Renpy.Saves != null)
                {
                    try { Renpy.Saves.SavePersistent(); } catch (Exception) { }
                }
                consoleOutput = ok ? "persistent.playthrough = " + value + "." : "persistent.playthrough was not found.";
                if (ok) EventLog.Add("variable", consoleOutput);
            });
        }

        // A real act jump: waits for optional backup save, resets story variables synchronously,
        // sets the true persistent.playthrough value, syncs character files, repairs UI, then jumps.
        public void JumpToAct(int act)
        {
            Run("act jump", delegate
            {
                if (!EnsureMain()) return;
                if (act < 1 || act > 4) return;
                if (labels.Count == 0) RefreshLabels();
                string entry = actViaStart ? "start" : ActEntryLabel(act);
                string target = entry;
                if (!CheckLabel(ref target)) return;

                SaveThenRun(delegate
                {
                    Run("act jump", delegate
                    {
                        if (!EnsureMain()) return;
                        var steps = new List<string>();
                        PrepareForJump(steps);

                        if (resetVariables)
                            ResetStoryVariablesSync(steps);

                        int playthrough = ActToPlaythrough(act);
                        steps.Add(SetFloatIfExists("persistent.playthrough", playthrough)
                            ? "playthrough=" + playthrough
                            : "persistent.playthrough NOT found");
                        SetStringIfExists("persistent.autoload", "");

                        string pType;
                        string curName = StripType(ReadFullVariable("persistent.playername", out pType));
                        if (string.IsNullOrEmpty(curName))
                        {
                            SetStringIfExists("persistent.playername", playerNameText.Length > 0 ? playerNameText : "Player");
                            SetStringIfExists("player", playerNameText.Length > 0 ? playerNameText : "Player");
                        }
                        else
                        {
                            SetStringIfExists("player", curName);
                        }

                        if (syncCharacterFiles) SyncCharacters(act, steps);

                        if (Renpy.Saves != null)
                        {
                            try { Renpy.Saves.SavePersistent(); } catch (Exception) { }
                        }

                        PrepareSpecialJumpLabel(target);
                        main.HardJump(target);
                        ResetCustomCursor();
                        NoteJump("act " + act, target);
                        consoleOutput = "Act " + act + " via '" + target + "': " + string.Join(", ", steps.ToArray()) + ".";
                        EventLog.Add("act", consoleOutput);
                    });
                });
            });
        }

        public void DrawActToolsGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Act jump (consistent playthrough & .chr files)");
            MenuTheme.MutedLabel("persistent.playthrough: " + curPlaythrough + "  (0 = Act 1, 1 = Act 2 intro, 2 = Act 2, 3 = Act 3, 4 = Act 4)");
            GUILayout.BeginHorizontal();
            actViaStart = GUILayout.Toggle(actViaStart, "Run via 'start'", GUILayout.Width(136f));
            resetVariables = GUILayout.Toggle(resetVariables, "Reset story vars", GUILayout.Width(144f));
            syncCharacterFiles = GUILayout.Toggle(syncCharacterFiles, "Sync .chr files", GUILayout.Width(132f));
            GUILayout.EndHorizontal();
            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Act 1", GUILayout.Height(32f))) JumpToAct(1);
            if (GUILayout.Button("Act 2", GUILayout.Height(32f))) JumpToAct(2);
            if (GUILayout.Button("Act 3", GUILayout.Height(32f))) JumpToAct(3);
            if (GUILayout.Button("Act 4", GUILayout.Height(32f))) JumpToAct(4);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Fix UI / state", GUILayout.Width(128f), GUILayout.Height(28f))) FixUi();
            GUILayout.FlexibleSpace();
            GUILayout.Label("Set playthrough", GUILayout.Width(104f));
            string rawPt = StripType(curPlaythrough);
            for (int i = 0; i <= 4; i++)
                if (MenuTheme.ChipButton(i.ToString(CultureInfo.InvariantCulture), rawPt == i.ToString(CultureInfo.InvariantCulture), GUILayout.Width(32f)))
                    SetPlaythroughOnly(i);
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();
        }

        // ------------------------------------------------------------ forced reactions

        public void ForceReaction(string who)
        {
            Run("force reaction", delegate
            {
                poetry = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
                if (!IsPoetryGameActive()) { consoleOutput = "Start a poem game first."; return; }
                MethodInfo show = FindMethod(poetry.GetType(), "ShowSelectedWordResponse");
                if (show == null) { consoleOutput = "ShowSelectedWordResponse not found."; return; }

                WordSelect[] wordLabels = poetry.PoetryWordLabels;
                var active = new List<WordSelect>();
                if (wordLabels != null)
                {
                    for (int i = 0; i < wordLabels.Length; i++)
                        if (wordLabels[i] != null && wordLabels[i].gameObject.activeInHierarchy)
                            active.Add(wordLabels[i]);
                }
                if (active.Count == 0) { consoleOutput = "No words on screen."; return; }
                int slot = ToInt(forceSlotText);
                if (slot < 1 || slot > active.Count) slot = 1;

                PoetryGameScreen.SelectableWord origSel = active[slot - 1].Word;
                PoetryWord fakeWord = origSel.Word;

                string pick = who;
                if (pick == "random")
                {
                    string[] girls = { "sayori", "natsuki", "yuri" };
                    pick = girls[UnityEngine.Random.Range(0, girls.Length)];
                }

                fakeWord.sayouriFavour = pick == "sayori" ? 3 : 1;
                fakeWord.natsukiFavour = pick == "natsuki" ? 3 : 1;
                fakeWord.yuriFavour = pick == "yuri" ? 3 : 1;
                var fakeSelectable = new PoetryGameScreen.SelectableWord
                {
                    Word = fakeWord,
                    GlitchWord = false
                };

                int actualPlaythrough = Mathf.RoundToInt(ReadFloatVariable("persistent.playthrough", 0f));
                int chapter = Math.Max(1, Mathf.RoundToInt(ReadFloatVariable("chapter", 1f)));
                // ShowSelectedWordResponse skips Sayori when playthrough != 0 and returns early when
                // playthrough == 3 or PoemGameGlitch == true; temporarily pass playthrough 0 if needed.
                int effectivePlaythrough = (pick == "sayori" || actualPlaythrough == 3) ? 0 : actualPlaythrough;

                bool wasGlitch = MemberText(poetry, "PoemGameGlitch") == "True";
                string used;
                if (wasGlitch) TrySetMember(poetry, new[] { "PoemGameGlitch" }, false, out used);
                try
                {
                    show.Invoke(poetry, new object[] { fakeSelectable, effectivePlaythrough, chapter });
                }
                finally
                {
                    if (wasGlitch) TrySetMember(poetry, new[] { "PoemGameGlitch" }, true, out used);
                }

                consoleOutput = pick + " reacted to '" + (fakeWord.word ?? "?") + "' (playthrough " + effectivePlaythrough + ", chapter " + chapter + ").";
                EventLog.Add("poem", consoleOutput);
            });
        }

        public void DrawReactionGUI()
        {
            GUILayout.Space(8f);
            MenuTheme.MutedLabel("Trigger a sticker reaction using the slot above");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Sayori reacts", GUILayout.Height(28f))) ForceReaction("sayori");
            if (GUILayout.Button("Natsuki reacts", GUILayout.Height(28f))) ForceReaction("natsuki");
            if (GUILayout.Button("Yuri reacts", GUILayout.Height(28f))) ForceReaction("yuri");
            if (GUILayout.Button("Random reaction", GUILayout.Height(28f))) ForceReaction("random");
            GUILayout.EndHorizontal();
        }

        // ------------------------------------------------------------ script-line dumper

        public void DumpLabelScript(string label)
        {
            Run("dump script", delegate
            {
                IDictionary blocks = BlocksMap();
                if (blocks == null) { consoleOutput = "Could not read the label table."; return; }
                string name = FindExactLabel((label ?? "").Trim()) ?? (label ?? "").Trim();
                if (!blocks.Contains(name)) { consoleOutput = "No label named '" + name + "'."; return; }

                object block = blocks[name];
                IList contents = GetMember(block, "Contents") as IList;
                if (contents == null)
                {
                    FieldInfo backing = FindField(block.GetType(), "<Contents>k__BackingField");
                    if (backing != null) contents = backing.GetValue(block) as IList;
                }
                if (contents == null) { consoleOutput = "Block has no readable Contents list."; return; }

                var sb = new StringBuilder();
                sb.AppendLine("label " + name + "  (" + contents.Count + " script lines)");
                for (int i = 0; i < contents.Count; i++)
                {
                    object line = contents[i];
                    if (line == null) { sb.AppendLine(i.ToString().PadLeft(4) + "  null"); continue; }
                    string extra = "";
                    object dialogue = GetMember(line, "m_DialogueLine");
                    if (dialogue != null) extra = "  | " + Inspect.Summary(dialogue);
                    sb.AppendLine(i.ToString().PadLeft(4) + "  " + line.GetType().Name + "  " + Inspect.Summary(line) + extra);
                }
                WriteDump("script_" + Regex.Replace(name, "[^A-Za-z0-9_]", "") + ".txt", sb.ToString());
            });
        }

        public void DrawScriptDumpGUI()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Script label", GUILayout.Width(86f));
            scriptLabelText = GUILayout.TextField(scriptLabelText, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Dump script lines", GUILayout.Width(136f), GUILayout.Height(28f))) DumpLabelScript(scriptLabelText);
            GUILayout.EndHorizontal();
        }
    }
}
