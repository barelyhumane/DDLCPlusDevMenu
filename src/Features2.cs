using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DDLC.Screens.PoetryGameScreen;
using RenPyParser.VGPrompter.DataHolders;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    internal sealed class PoemWordInfo
    {
        public int Slot;
        public string Word;
        public int S;
        public int N;
        public int Y;
        public bool Glitch;
    }

    // Batch 2: poem word scores + auto-pick, variable browser/diff, per-entry unlocks, diagnostics.
    internal sealed partial class DDLCPlusRuntime
    {
        // ---- poem
        private readonly List<PoemWordInfo> poemWords = new List<PoemWordInfo>();
        private readonly HashSet<string> pickedWords = new HashSet<string>();
        private string autoPickTarget = "";
        private bool autoPickFast;
        private bool pickFaulted;
        private float nextPick;
        private float lastPickTime;
        private int lastPickProgress = -1;

        // ---- variables
        private readonly List<string> varLines = new List<string>();
        private readonly List<string> varView = new List<string>();
        private readonly Dictionary<string, string> varValues = new Dictionary<string, string>();
        private readonly List<string> varDiff = new List<string>();
        private Dictionary<string, string> varSnapshot;
        private string varFilter = "";
        private string varViewFilter = null;
        private int varViewCount = -1;
        private string varName = "chapter";
        private string varValue = "1";
        private bool varScalarsOnly = true;
        private bool varsViewActive;
        private float nextVarScan;
        private Vector2 varScroll;
        private string nameS = "Sayori";
        private string nameN = "Natsuki";
        private string nameY = "Yuri";
        private string nameM = "Monika";

        // ---- diagnostics
        private string componentFilter = "Gallery";

        private void TickMore()
        {
            TickPoem();
            TickGallery();
            TickActState();
            TickCharacterFiles();
            TickEffectCatalog();
            TickRemix();
            TickComposer();
            if (varsViewActive)
            {
                varsViewActive = false;
                if (Time.unscaledTime >= nextVarScan)
                {
                    nextVarScan = Time.unscaledTime + 1f;
                    BuildVars();
                }
            }
        }

        // ------------------------------------------------------------ poem words and auto-pick

        private static int ToInt(string text)
        {
            int v;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private static Type FindLoadedType(string fullName)
        {
            Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < all.Length; i++)
            {
                Type t = null;
                try { t = all[i].GetType(fullName, false); } catch (Exception) { }
                if (t != null) return t;
            }
            return null;
        }

        private void TickPoem()
        {
            poemWords.Clear();
            if (!IsPoetryGameActive())
            {
                lastPickProgress = -1;
                pickedWords.Clear();
                return;
            }

            // Read the actual words displayed on the current page from PoetryWordLabels
            // (WordSelectionList is the remaining undrawn pool, NOT the current page).
            WordSelect[] wordLabels = poetry.PoetryWordLabels;
            if (wordLabels != null)
            {
                int slot = 0;
                for (int i = 0; i < wordLabels.Length; i++)
                {
                    WordSelect ws = wordLabels[i];
                    if (ws == null || !ws.gameObject.activeInHierarchy) continue;
                    slot++;
                    PoetryGameScreen.SelectableWord sel = ws.Word;
                    PoetryWord pw = sel.Word;
                    string shown = sel.GlitchWord ? "[GLITCH]" : (string.IsNullOrEmpty(pw.word) ? "?" : pw.word);
                    poemWords.Add(new PoemWordInfo
                    {
                        Slot = slot,
                        Word = shown,
                        S = pw.sayouriFavour,
                        N = pw.natsukiFavour,
                        Y = pw.yuriFavour,
                        Glitch = sel.GlitchWord
                    });
                }
            }
        }

        // Calls PoetryGameScreen.OnWordSelected directly so normal scores, sticker reactions,
        // unlocks, and page transitions run unmodified. Runs from Update() so fast mode isn't throttled.
        private void AutoPick()
        {
            if (pickFaulted || !IsPoetryGameActive()) return;
            float now = Time.unscaledTime;
            if (now < nextPick) return;

            int progress = ToInt(MemberText(poetry, "Progress"));
            if (progress < lastPickProgress) pickedWords.Clear();
            // Wait for the game to advance after a pick, but never stall for more than 1.5 s.
            if (progress == lastPickProgress && now - lastPickTime < 1.5f) return;

            try
            {
                WordSelect[] wordLabels = poetry.PoetryWordLabels;
                if (wordLabels == null || wordLabels.Length == 0)
                {
                    pickFaulted = true;
                    consoleOutput = "Auto-pick cannot find PoetryWordLabels. Debug > Dump WordSelect.";
                    return;
                }

                int playthrough = Mathf.RoundToInt(ReadFloatVariable("persistent.playthrough", 0f));
                WordSelect bestLabel = null;
                string bestWord = "";
                int bestScore = -1;
                string bestScores = "";
                for (int i = 0; i < wordLabels.Length; i++)
                {
                    WordSelect ws = wordLabels[i];
                    if (ws == null || !ws.gameObject.activeInHierarchy) continue;

                    PoetryGameScreen.SelectableWord sel = ws.Word;
                    if (sel.GlitchWord) continue;
                    PoetryWord pw = sel.Word;
                    string word = pw.word ?? "";
                    if (word.Length == 0) continue;
                    if (playthrough != 3 && pickedWords.Contains(word.ToLowerInvariant())) continue;

                    int score = autoPickTarget == "sayori" ? pw.sayouriFavour : autoPickTarget == "natsuki" ? pw.natsukiFavour : pw.yuriFavour;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestLabel = ws;
                        bestWord = word;
                        bestScores = "S" + pw.sayouriFavour + " N" + pw.natsukiFavour + " Y" + pw.yuriFavour;
                    }
                }

                if (bestLabel == null) return;
                poetry.OnWordSelected(bestLabel);
                if (playthrough != 3) pickedWords.Add(bestWord.ToLowerInvariant());
                lastPickProgress = progress;
                lastPickTime = now;
                nextPick = now + (autoPickFast ? 0.08f : 0.65f);
                EventLog.Add("poem", "auto-picked '" + bestWord + "' for " + autoPickTarget + " (" + bestScores + ")");
            }
            catch (Exception ex)
            {
                pickFaulted = true;
                consoleOutput = "Auto-pick stopped: " + ex.GetBaseException().Message + " (Debug > Dump WordSelect)";
            }
        }

        public void SetAutoPick(string who)
        {
            autoPickTarget = who;
            pickFaulted = false;
            lastPickProgress = -1;
            pickedWords.Clear();
            consoleOutput = who.Length == 0 ? "Auto-pick off." : "Auto-pick on: choosing " + who + "'s favourite words" + (autoPickFast ? " (fast)." : ".");
        }

        public void DrawPoemWordsGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Word scores & auto-pick");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Auto-pick", GUILayout.Width(72f));
            if (MenuTheme.ChipButton("Off", autoPickTarget == "", GUILayout.Width(52f))) SetAutoPick("");
            if (MenuTheme.ChipButton("Sayori", autoPickTarget == "sayori", GUILayout.Width(72f))) SetAutoPick("sayori");
            if (MenuTheme.ChipButton("Natsuki", autoPickTarget == "natsuki", GUILayout.Width(76f))) SetAutoPick("natsuki");
            if (MenuTheme.ChipButton("Yuri", autoPickTarget == "yuri", GUILayout.Width(64f))) SetAutoPick("yuri");
            GUILayout.Space(8f);
            autoPickFast = GUILayout.Toggle(autoPickFast, "Fast mode", GUILayout.Width(104f));
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel("Selects through DDLC+'s own word handler so scores, sticker reactions, and unlocks run normally");

            if (poemWords.Count == 0)
            {
                MenuTheme.MutedLabel("Start a poem game to see word scores");
                MenuTheme.EndCard();
                return;
            }

            GUILayout.Space(8f);
            MenuTheme.SectionHeader("Words on current page (S = Sayori, N = Natsuki, Y = Yuri)");
            int col = 0;
            GUILayout.BeginHorizontal();
            for (int i = 0; i < poemWords.Count; i++)
            {
                PoemWordInfo w = poemWords[i];
                GUILayout.Label(w.Slot + ". " + w.Word + "  [S" + w.S + " N" + w.N + " Y" + w.Y + "]", GUILayout.ExpandWidth(true));
                col++;
                if (col % 3 == 0 && i < poemWords.Count - 1)
                {
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                }
            }
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();
            DrawForceWordGUI();
        }

        // ------------------------------------------------------------ variables

        private IDictionary VariableMap()
        {
            if (main == null) return null;
            var context = main.GetExecutionContext();
            if (context == null) return null;
            FieldInfo f = FindField(context.GetType(), "m_ExecutionVariables");
            return f == null ? null : f.GetValue(context) as IDictionary;
        }

        private string ExistingVariableType(string name)
        {
            try
            {
                if (main == null) return "";
                var context = main.GetExecutionContext();
                if (context != null)
                {
                    SimpleExpressionEngine.DataValue dv;
                    if (context.ResolveVariable(name, out dv))
                        return MemberText(dv, "type");
                }
                IDictionary map = VariableMap();
                if (map != null && map.Contains(name)) return MemberText(map[name], "type");
            }
            catch (Exception) { }
            return "";
        }

        private static string ScalarText(object value, out bool scalar)
        {
            string type = MemberText(value, "type");
            scalar = type == "Float" || type == "String";
            if (type == "Float") return type + ": " + MemberText(value, "floatVal");
            if (type == "String") return type + ": " + MemberText(value, "stringVal");
            return "(" + type + ")";
        }

        private void BuildVars()
        {
            varLines.Clear();
            varValues.Clear();
            varViewFilter = null; // force the filtered view to rebuild
            IDictionary map = VariableMap();
            if (map == null) return;

            var names = new List<string>();
            foreach (DictionaryEntry e in map)
            {
                string name = Convert.ToString(e.Key, CultureInfo.InvariantCulture);
                bool scalar;
                string text = ScalarText(e.Value, out scalar);
                if (varScalarsOnly && !scalar) continue;
                varValues[name] = text;
                names.Add(name);
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Count; i++)
                varLines.Add(names[i] + " = " + varValues[names[i]]);
        }

        private static readonly Regex NoisyVariable = new Regex("time|pos$|offset|zoom|currentpos|yoffset|_dismiss", RegexOptions.IgnoreCase);

        private Dictionary<string, string> ScalarSnapshot()
        {
            var result = new Dictionary<string, string>();
            IDictionary map = VariableMap();
            if (map == null) return result;
            foreach (DictionaryEntry e in map)
            {
                string name = Convert.ToString(e.Key, CultureInfo.InvariantCulture);
                bool scalar;
                string text = ScalarText(e.Value, out scalar);
                if (scalar && !NoisyVariable.IsMatch(name)) result[name] = text;
            }
            return result;
        }

        public void SnapshotVars()
        {
            Run("snapshot", delegate
            {
                if (!EnsureMain()) return;
                varSnapshot = ScalarSnapshot();
                varDiff.Clear();
                consoleOutput = "Snapshot of " + varSnapshot.Count + " variables saved. Make a story choice, then press 'Show changes'.";
            });
        }

        public void DiffVars()
        {
            Run("diff", delegate
            {
                if (!EnsureMain()) return;
                if (varSnapshot == null) { consoleOutput = "Take a snapshot first."; return; }
                Dictionary<string, string> now = ScalarSnapshot();
                varDiff.Clear();
                foreach (KeyValuePair<string, string> pair in now)
                {
                    string before;
                    if (!varSnapshot.TryGetValue(pair.Key, out before))
                        varDiff.Add("+ " + pair.Key + " = " + pair.Value);
                    else if (before != pair.Value)
                        varDiff.Add(pair.Key + ":  " + before + "  ->  " + pair.Value);
                }
                foreach (KeyValuePair<string, string> pair in varSnapshot)
                    if (!now.ContainsKey(pair.Key))
                        varDiff.Add("- " + pair.Key);
                varDiff.Sort(StringComparer.OrdinalIgnoreCase);
                WriteDump("flags_diff.txt", string.Join("\r\n", varDiff.ToArray()));
                consoleOutput = varDiff.Count + " variable(s) changed since the snapshot (also written to flags_diff.txt).";
                EventLog.Add("flags diff", varDiff.Count + " changed");
            });
        }

        private string ReadVariableText(string name)
        {
            IDictionary map = VariableMap();
            if (map == null || !map.Contains(name)) return null;
            object v = map[name];
            return ExistingVariableType(name) == "String" ? MemberText(v, "stringVal") : MemberText(v, "floatVal");
        }

        private void SwapNames(string varA, string varB)
        {
            Run("swap names", delegate
            {
                if (!EnsureMain()) return;
                string a = ReadVariableText(varA);
                string b = ReadVariableText(varB);
                if (a == null || b == null) { consoleOutput = "Variables " + varA + " / " + varB + " do not exist yet."; return; }
                SetFlag(varA, b);
                SetFlag(varB, a);
                consoleOutput = "Swapped " + varA + " (" + a + ") and " + varB + " (" + b + ").";
                EventLog.Add("variable", consoleOutput);
            });
        }

        private void ApplyNames()
        {
            Run("character names", delegate
            {
                if (!EnsureMain()) return;
                SetFlag("s_name", nameS);
                SetFlag("n_name", nameN);
                SetFlag("y_name", nameY);
                SetFlag("m_name", nameM);
                consoleOutput = "Character display names set (s_name, n_name, y_name, m_name).";
                EventLog.Add("variable", consoleOutput);
            });
        }

        public void DrawVariablesGUI()
        {
            varsViewActive = true;
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Story variables");
            MenuTheme.MutedLabel("Click any scalar variable to edit; string types stay string and booleans store as 1 or 0");

            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(44f));
            varFilter = GUILayout.TextField(varFilter, GUILayout.ExpandWidth(true));
            GUILayout.Space(8f);
            bool scalars = GUILayout.Toggle(varScalarsOnly, "Scalars only", GUILayout.Width(108f));
            if (scalars != varScalarsOnly) { varScalarsOnly = scalars; BuildVars(); }
            GUILayout.EndHorizontal();

            RebuildView(varLines, varFilter, varView, ref varViewFilter, ref varViewCount);
            DrawVirtualList(varView, ref varScroll, 168f, null, delegate (string line)
            {
                int cut = line.IndexOf(" = ", StringComparison.Ordinal);
                if (cut <= 0) return;
                varName = line.Substring(0, cut);
                string text = line.Substring(cut + 3);
                int colon = text.IndexOf(": ", StringComparison.Ordinal);
                varValue = colon >= 0 ? text.Substring(colon + 2) : text;
            });

            GUILayout.BeginHorizontal();
            GUILayout.Label("Name", GUILayout.Width(44f));
            varName = GUILayout.TextField(varName, GUILayout.ExpandWidth(true));
            GUILayout.Label("Value", GUILayout.Width(44f));
            varValue = GUILayout.TextField(varValue, GUILayout.Width(140f));
            if (MenuTheme.PrimaryButton("Set", GUILayout.Width(68f), GUILayout.Height(28f))) { SetFlag(varName, varValue); BuildVars(); }
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Take snapshot", GUILayout.Width(128f), GUILayout.Height(28f))) SnapshotVars();
            if (GUILayout.Button("Show changes", GUILayout.Width(128f), GUILayout.Height(28f))) DiffVars();
            GUILayout.Space(8f);
            MenuTheme.MutedLabel("Snapshot, make a choice in story, then diff");
            GUILayout.EndHorizontal();
            for (int i = 0; i < varDiff.Count && i < 20; i++)
                GUILayout.Label(varDiff[i]);
            MenuTheme.EndCard();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Character display names");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Sayori", GUILayout.Width(52f)); nameS = GUILayout.TextField(nameS, GUILayout.ExpandWidth(true));
            GUILayout.Label("Natsuki", GUILayout.Width(56f)); nameN = GUILayout.TextField(nameN, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Yuri", GUILayout.Width(52f)); nameY = GUILayout.TextField(nameY, GUILayout.ExpandWidth(true));
            GUILayout.Label("Monika", GUILayout.Width(56f)); nameM = GUILayout.TextField(nameM, GUILayout.ExpandWidth(true));
            if (MenuTheme.PrimaryButton("Apply", GUILayout.Width(76f), GUILayout.Height(28f))) ApplyNames();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Swap S / N", GUILayout.Height(28f))) SwapNames("s_name", "n_name");
            if (GUILayout.Button("Swap N / Y", GUILayout.Height(28f))) SwapNames("n_name", "y_name");
            if (GUILayout.Button("Swap S / Y", GUILayout.Height(28f))) SwapNames("s_name", "y_name");
            if (GUILayout.Button("Swap M / S", GUILayout.Height(28f))) SwapNames("m_name", "s_name");
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            DrawFullVariableGUI();
        }

        // ------------------------------------------------------------ per-entry unlocks

        public void CompleteEntry(int group, int index)
        {
            Run("unlock entry", delegate
            {
                UnlockSystem system = UnlockSystem.Instance;
                if (system == null || group >= unlockGroups.Count || index >= unlockGroups[group].Infos.Count) return;
                UnlockGroup g = unlockGroups[group];
                string title = g.Titles[index];
                var one = new List<object> { g.Infos[index] };
                int failed;
                int ok = CompleteInfos(system, one, out failed);
                SaveLauncherProgress();
                BuildUnlockGroups();
                consoleOutput = ok > 0 ? "Unlocked " + title : "Could not unlock " + title + " (see log).";
                EventLog.Add("unlock", consoleOutput);
            });
        }

        private void RecomputeUnlockCounter(UnlockSystem system)
        {
            try
            {
                IDictionary all = UnlockMap(system);
                IDictionary progress = GetMember(system, "m_UnlockProgress") as IDictionary;
                FieldInfo counter = FindField(typeof(UnlockSystem), "m_UnlocksCompleted");
                if (all == null || progress == null || counter == null) return;
                int counted = 0;
                foreach (DictionaryEntry e in progress)
                {
                    if (!(e.Key is uint) || e.Value == null) continue;
                    UnlockSystem.UnlockProgress p = e.Value as UnlockSystem.UnlockProgress;
                    if (p == null || !p.Completed) continue;
                    object infoObj = all.Contains(e.Key) ? all[e.Key] : null;
                    if (infoObj != null && MemberText(infoObj, "IgnoreInCompletion") != "True")
                        counted++;
                }
                counter.SetValue(system, counted);
            }
            catch (Exception) { }
        }

        // Resets the unlock progress record: Completed, CompletionTime, LastProgress, and condition flags.
        private bool ResetUnlockEntry(UnlockSystem system, uint id, object info, out string why)
        {
            why = "";
            UnlockSystem.UnlockProgress record = system.GetUnlockProgress(id);
            if (record == null) { why = "no progress record"; return false; }

            record.Completed = false;
            record.CompletionTime = 0L;
            record.LastProgress = 0f;
            if (record.Progress != null)
            {
                for (int i = 0; i < record.Progress.Length; i++)
                    record.Progress[i] = false;
            }
            RecomputeUnlockCounter(system);

            if (IsUnlockDone(system, id, info))
            {
                why = "the game still reports it unlocked (state is also stored elsewhere)";
                return false;
            }
            return true;
        }

        public void ResetEntry(int group, int index)
        {
            Run("reset entry", delegate
            {
                UnlockSystem system = UnlockSystem.Instance;
                if (system == null || group >= unlockGroups.Count || index >= unlockGroups[group].Infos.Count) return;
                UnlockGroup g = unlockGroups[group];
                string why;
                bool ok = ResetUnlockEntry(system, g.Ids[index], g.Infos[index], out why);
                string title = g.Titles[index];
                SaveLauncherProgress();
                BuildUnlockGroups();
                consoleOutput = ok ? "Reset " + title + " (verified: now locked)." : "Reset " + title + " incomplete: " + why + ".";
                EventLog.Add("unlock", consoleOutput);
            });
        }

        public void ResetGroup(int group)
        {
            Run("reset category", delegate
            {
                UnlockSystem system = UnlockSystem.Instance;
                if (system == null || group >= unlockGroups.Count) return;
                UnlockGroup g = unlockGroups[group];
                int ok = 0, bad = 0;
                for (int i = 0; i < g.Infos.Count; i++)
                {
                    string why;
                    if (!IsUnlockDone(system, g.Ids[i], g.Infos[i])) continue;
                    if (ResetUnlockEntry(system, g.Ids[i], g.Infos[i], out why)) ok++; else bad++;
                }
                string name = g.Name;
                SaveLauncherProgress();
                BuildUnlockGroups();
                consoleOutput = name + ": reset " + ok + " entries" + (bad > 0 ? " (" + bad + " could not be verified)." : ".");
                EventLog.Add("unlock", consoleOutput);
            });
        }

        // ------------------------------------------------------------ extra diagnostics

        private IDictionary BlocksMap()
        {
            if (!EnsureMain() || main.Blocks == null) return null;
            FieldInfo f = FindField(main.Blocks.GetType(), "blocks");
            return f == null ? null : f.GetValue(main.Blocks) as IDictionary;
        }

        public void DumpSignatures()
        {
            Run("dump signatures", delegate
            {
                var sb = new StringBuilder();
                if (EnsureMain())
                {
                    Inspect.Signatures(typeof(RenpyMainBase), sb);
                    var context = main.GetExecutionContext();
                    if (context != null) Inspect.Signatures(context.GetType(), sb);
                    object exec = GetMember(main, "scriptExecution");
                    if (exec != null) Inspect.Signatures(exec.GetType(), sb);
                }
                Inspect.Signatures(typeof(UnlockSystem), sb);
                if (RenpyParser.VirtualFileSystem.Instance != null)
                    Inspect.Signatures(RenpyParser.VirtualFileSystem.Instance.GetType(), sb);
                var desktop = UnityEngine.Object.FindObjectOfType<RenpyLauncher.DesktopApp>();
                if (desktop != null) Inspect.Signatures(desktop.GetType(), sb);
                if (poetry != null) Inspect.Signatures(poetry.GetType(), sb);
                IDictionary blocks = BlocksMap();
                if (blocks != null)
                    foreach (DictionaryEntry e in blocks)
                    {
                        if (e.Value != null) Inspect.Signatures(e.Value.GetType(), sb);
                        break;
                    }
                WriteDump("signatures.txt", sb.ToString());
            });
        }

        public void DumpBlockSamples()
        {
            Run("dump block samples", delegate
            {
                IDictionary blocks = BlocksMap();
                if (blocks == null) { consoleOutput = "Could not read the label table."; return; }
                // A real script label, an engine label, and several that look like image/transform assets.
                string[] wanted = { "ch1_main", "start", "ch30_main", "credits", "blood", "bg bedroom", "black", "yuripupils", "ch0_kill", "s_kill" };
                var sb = new StringBuilder();
                for (int i = 0; i < wanted.Length; i++)
                {
                    sb.AppendLine("##### " + wanted[i]);
                    if (!blocks.Contains(wanted[i])) { sb.AppendLine("(not present)"); continue; }
                    Inspect.DescribeTop(blocks[wanted[i]], 3, sb);
                }
                WriteDump("block_samples.txt", sb.ToString());
            });
        }

        public void DumpWordSelect()
        {
            Run("dump WordSelect", delegate
            {
                poetry = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
                if (poetry == null) { consoleOutput = "Start a poem game first."; return; }
                IEnumerable wordLabels = GetMember(poetry, "PoetryWordLabels") as IEnumerable;
                object first = null;
                if (wordLabels != null)
                    foreach (object o in wordLabels) { if (o != null) { first = o; break; } }
                if (first == null) { consoleOutput = "No WordSelect objects found."; return; }
                var sb = new StringBuilder();
                Inspect.DescribeTop(first, 2, sb);
                Inspect.Signatures(first.GetType(), sb);
                sb.AppendLine("== PoetryWords asset (deep)");
                Inspect.DescribeTop(GetMember(poetry, "PoetryWords"), 4, sb);
                WriteDump("wordselect_fields.txt", sb.ToString());
            });
        }

        public void DumpComponentsByName(string filter)
        {
            Run("dump components", delegate
            {
                if (string.IsNullOrEmpty(filter)) { consoleOutput = "Enter part of a component type name (e.g. Gallery)."; return; }
                UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(typeof(MonoBehaviour));
                var seen = new HashSet<Type>();
                var sb = new StringBuilder();
                for (int i = 0; i < all.Length; i++)
                {
                    Type t = all[i].GetType();
                    if (t.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 || !seen.Add(t)) continue;
                    sb.AppendLine("##### " + t.FullName + "  (instance \"" + all[i].name + "\")");
                    Inspect.DescribeTop(all[i], 2, sb);
                    Inspect.Signatures(t, sb);
                }
                if (seen.Count == 0) { consoleOutput = "No loaded component type contains '" + filter + "'. Open that app first."; return; }
                WriteDump("components_" + Regex.Replace(filter, "[^A-Za-z0-9]", "") + ".txt", sb.ToString());
            });
        }

        public void DrawDiagnostics3()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Dump signatures", GUILayout.Height(28f))) DumpSignatures();
            if (GUILayout.Button("Dump block samples", GUILayout.Height(28f))) DumpBlockSamples();
            if (GUILayout.Button("Dump WordSelect", GUILayout.Height(28f))) DumpWordSelect();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Dump gallery entries", GUILayout.Height(28f))) DumpGalleryEntries();
            if (GUILayout.Button("Dump variable objects", GUILayout.Height(28f))) DumpVariableObjects();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Components", GUILayout.Width(86f));
            componentFilter = GUILayout.TextField(componentFilter, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Dump", GUILayout.Width(68f), GUILayout.Height(28f))) DumpComponentsByName(componentFilter);
            GUILayout.EndHorizontal();
            DrawScriptDumpGUI();
        }
    }
}
