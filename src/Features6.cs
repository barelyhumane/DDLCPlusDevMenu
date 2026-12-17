using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using RenpyParser;
using RenPyParser.VGPrompter.DataHolders;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    internal sealed class UndoRecord
    {
        public object Target;
        public FieldInfo Field;
        public object Old;
    }

    // Batch 6: script remix. The script lines are live objects in memory, so this rewrites which girl a
    // show/hide refers to, who speaks a line, and shuffles dialogue. Every change is recorded and can be
    // restored; restarting the game also discards all of it (nothing is written to disk).
    internal sealed partial class DDLCPlusRuntime
    {
        private static readonly string[] Girls = { "sayori", "natsuki", "yuri", "monika" };
        private static readonly string[] GirlTags = { "s", "n", "y", "m" };
        private static readonly string[] GirlNames = { "Sayori", "Natsuki", "Yuri", "Monika" };

        private readonly List<UndoRecord> remixUndo = new List<UndoRecord>();
        private string remixStatus = "Nothing applied.";
        private string remixScope = "";
        private bool remixSpeakers = true;
        private int remixA = 0;
        private int remixB = 3;
        private int remixFallbacks;
        private string curDeveloper = "?";
        private bool remixCharActive;
        private string remixLastActiveLabel = "";

        private void TickRemix()
        {
            try
            {
                if (main == null) { curDeveloper = "?"; return; }
                string type;
                string v = StripType(ReadFullVariable("config.developer", out type));
                curDeveloper = v == null ? "?" : v;

                // Keep permanent character assets registered whenever the active label changes
                // during a character remix so substituted girls never fail asset bundle lookup.
                if (remixCharActive && Renpy.IsInitialized() && Renpy.Resources != null)
                {
                    string active = Renpy.Resources.ActiveLabel ?? "";
                    if (active != remixLastActiveLabel)
                    {
                        remixLastActiveLabel = active;
                        EnsurePermanentCharacterAssets();
                    }
                }
            }
            catch (Exception) { curDeveloper = "?"; }
        }

        private Lines GetLinesTable()
        {
            if (main != null && main.Lines != null) return main.Lines;
            try
            {
                if (Renpy.IsInitialized()) return Renpy.Text as Lines;
            }
            catch (Exception) { }
            return null;
        }

        private string LookupDialogueText(object line)
        {
            Lines table = GetLinesTable();
            if (table == null || line == null) return "";
            string parentLabel = BackingText(line, "ParentLabel");
            object idObj = GetMember(line, "<TextID>k__BackingField");
            if (string.IsNullOrEmpty(parentLabel) || parentLabel == "?" || !(idObj is int)) return "";
            string text = table.LineAtInnerKey(parentLabel, (int)idObj);
            return text ?? "";
        }

        // ------------------------------------------------------------ patch helpers

        private Regex ScopeRegex()
        {
            string text = (remixScope ?? "").Trim();
            return text.Length == 0 ? null : new Regex(text, RegexOptions.IgnoreCase);
        }

        private void ForEachScriptLine(Regex scope, Action<string, object> action)
        {
            IDictionary blocks = BlocksMap();
            if (blocks == null) return;
            foreach (DictionaryEntry e in blocks)
            {
                if (e.Value == null) continue;
                string label = Convert.ToString(e.Key, CultureInfo.InvariantCulture);
                if (scope != null && !scope.IsMatch(label)) continue;
                IList contents = BlockContents(e.Value);
                if (contents == null) continue;
                for (int i = 0; i < contents.Count; i++)
                    if (contents[i] != null) action(label, contents[i]);
            }
        }

        private static string BackingText(object o, string property)
        {
            return MemberText(o, "<" + property + ">k__BackingField");
        }

        // Sets a field directly on the object and remembers the old value.
        private void PatchDirect(object target, string fieldName, object value)
        {
            FieldInfo f = FindField(target.GetType(), fieldName);
            if (f == null) return;
            remixUndo.Add(new UndoRecord { Target = target, Field = f, Old = f.GetValue(target) });
            f.SetValue(target, value);
        }

        // Sets fields on an object stored in line.<holderName>, working for classes and for structs
        // (a boxed struct is a copy, so it has to be written back).
        private bool PatchHolder(object line, string holderName, Dictionary<string, object> newValues)
        {
            FieldInfo holder = FindField(line.GetType(), holderName);
            if (holder == null) return false;
            object inner = holder.GetValue(line);
            if (inner == null) return false;
            bool isStruct = holder.FieldType.IsValueType;
            if (isStruct)
                remixUndo.Add(new UndoRecord { Target = line, Field = holder, Old = holder.GetValue(line) });
            foreach (KeyValuePair<string, object> pair in newValues)
            {
                FieldInfo f = FindField(inner.GetType(), pair.Key);
                if (f == null) continue;
                if (!isStruct)
                    remixUndo.Add(new UndoRecord { Target = inner, Field = f, Old = f.GetValue(inner) });
                f.SetValue(inner, pair.Value);
            }
            if (isStruct) holder.SetValue(line, inner);
            return true;
        }

        public void RestoreRemix()
        {
            Run("restore remix", delegate
            {
                int count = remixUndo.Count;
                for (int i = remixUndo.Count - 1; i >= 0; i--)
                {
                    try { remixUndo[i].Field.SetValue(remixUndo[i].Target, remixUndo[i].Old); }
                    catch (Exception) { }
                }
                remixUndo.Clear();
                remixCharActive = false;
                remixLastActiveLabel = "";
                remixStatus = "Restored " + count + " change(s). The script is back to normal.";
                consoleOutput = remixStatus;
                EventLog.Add("remix", remixStatus);
            });
        }

        // ------------------------------------------------------------ character remix

        private string ResolveVariant(string target, string variant, HashSet<string> keys)
        {
            if (variant.Length == 0 || keys.Contains(target + " " + variant)) return variant;
            remixFallbacks++;
            for (int cut = variant.Length - 1; cut >= 1; cut--)
            {
                string shorter = variant.Substring(0, cut);
                if (keys.Contains(target + " " + shorter)) return shorter;
            }
            if (keys.Contains(target + " 1a")) return "1a";
            if (keys.Contains(target + " 1")) return "1";
            return variant;
        }

        private void RemixCharacters(Dictionary<string, string> map, string title)
        {
            Run(title, delegate
            {
                if (!EnsureMain()) return;
                if (labels.Count == 0) RefreshLabels();
                var keys = new HashSet<string>(labels, StringComparer.Ordinal);
                Regex scope = ScopeRegex();

                var tagMap = new Dictionary<string, string>();
                var tagToGirl = new Dictionary<string, string>();
                for (int i = 0; i < Girls.Length; i++)
                {
                    tagToGirl[GirlTags[i]] = Girls[i];
                    string to;
                    if (!map.TryGetValue(Girls[i], out to)) continue;
                    int index = Array.IndexOf(Girls, to);
                    if (index >= 0) tagMap[GirlTags[i]] = GirlTags[index];
                }

                EnsurePermanentCharacterAssets();

                int shows = 0, hides = 0, says = 0;
                remixFallbacks = 0;
                ForEachScriptLine(scope, delegate (string label, object line)
                {
                    string type = line.GetType().Name;
                    if (type == "RenpyShow")
                    {
                        object show = GetMember(line, "show");
                        if (show == null) return;
                        string target;
                        if (!map.TryGetValue(MemberText(show, "ImageName"), out target)) return;
                        if (target == MemberText(show, "ImageName")) return;
                        string variant = MemberText(show, "Variant");
                        if (variant == "?") variant = "";
                        var values = new Dictionary<string, object>();
                        values["ImageName"] = target;
                        values["Variant"] = ResolveVariant(target, variant, keys);
                        if (PatchHolder(line, "show", values)) shows++;
                    }
                    else if (type == "RenpyHide")
                    {
                        object hide = GetMember(line, "hide");
                        if (hide == null) return;
                        string target;
                        if (!map.TryGetValue(MemberText(hide, "Name"), out target)) return;
                        if (target == MemberText(hide, "Name")) return;
                        var values = new Dictionary<string, object>();
                        values["Name"] = target;
                        if (PatchHolder(line, "hide", values)) hides++;
                    }
                    else if (remixSpeakers && type == "RenpyDialogueLine")
                    {
                        string tag = BackingText(line, "Tag");
                        string newTag;
                        if (!tagMap.TryGetValue(tag, out newTag) || newTag == tag) return;
                        PatchDirect(line, "<Tag>k__BackingField", newTag);
                        var values = new Dictionary<string, object>();
                        values["<Tag>k__BackingField"] = newTag;

                        // Inline dialogue sprite expressions (e.g. `y 1u "..."`) call ResolveLabel(image + " " + variant),
                        // which throws if the variant does not exist for the replacement girl.
                        string inlineVariant = BackingText(line, "Variant");
                        if (!string.IsNullOrEmpty(inlineVariant) && inlineVariant != "?")
                        {
                            string newGirl;
                            if (tagToGirl.TryGetValue(newTag, out newGirl))
                            {
                                string resolved = ResolveVariant(newGirl, inlineVariant, keys);
                                if (resolved != inlineVariant)
                                {
                                    PatchDirect(line, "<Variant>k__BackingField", resolved);
                                    values["<Variant>k__BackingField"] = resolved;
                                }
                            }
                        }

                        PatchHolder(line, "m_DialogueLine", values);
                        says++;
                    }
                });

                if (shows > 0 || hides > 0 || says > 0)
                {
                    remixCharActive = true;
                    remixLastActiveLabel = (Renpy.IsInitialized() && Renpy.Resources != null) ? (Renpy.Resources.ActiveLabel ?? "") : "";
                }

                remixStatus = title + ": " + shows + " show, " + hides + " hide, " + says + " dialogue line(s) changed" +
                    (remixFallbacks > 0 ? "; " + remixFallbacks + " sprite variant(s) substituted" : "") +
                    (scope == null ? " (whole game)." : " (labels matching '" + remixScope + "').") + " Takes effect the next time those lines run.";
                consoleOutput = remixStatus;
                EventLog.Add("remix", remixStatus);
            });
        }

        public void ReplaceCharacter(int from, int to)
        {
            if (from == to) { consoleOutput = "Pick two different characters."; return; }
            var map = new Dictionary<string, string>();
            map[Girls[from]] = Girls[to];
            RemixCharacters(map, "Replace " + GirlNames[from] + " with " + GirlNames[to]);
        }

        public void SwapCharacters(int a, int b)
        {
            if (a == b) { consoleOutput = "Pick two different characters."; return; }
            var map = new Dictionary<string, string>();
            map[Girls[a]] = Girls[b];
            map[Girls[b]] = Girls[a];
            RemixCharacters(map, "Swap " + GirlNames[a] + " and " + GirlNames[b]);
        }

        public void ShuffleCharacters()
        {
            int[] perm = { 0, 1, 2, 3 };
            for (int attempt = 0; attempt < 60; attempt++)
            {
                for (int i = perm.Length - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    int t = perm[i]; perm[i] = perm[j]; perm[j] = t;
                }
                bool fixedPoint = false;
                for (int i = 0; i < perm.Length; i++) if (perm[i] == i) fixedPoint = true;
                if (!fixedPoint) break;
            }
            var map = new Dictionary<string, string>();
            var parts = new List<string>();
            for (int i = 0; i < Girls.Length; i++)
            {
                map[Girls[i]] = Girls[perm[i]];
                parts.Add(GirlNames[i] + " -> " + GirlNames[perm[i]]);
            }
            RemixCharacters(map, "Shuffle (" + string.Join(", ", parts.ToArray()) + ")");
        }

        // ------------------------------------------------------------ dialogue remix

        public void ShuffleDialogue(bool sameSpeaker)
        {
            Run("shuffle dialogue", delegate
            {
                if (!EnsureMain()) return;
                Regex scope = ScopeRegex();

                if (GetLinesTable() == null)
                {
                    consoleOutput = "Localization table (Lines) is not loaded yet.";
                    return;
                }

                var eligible = new List<object>();
                ForEachScriptLine(scope, delegate (string label, object line)
                {
                    if (line.GetType().Name != "RenpyDialogueLine") return;
                    if (BackingText(line, "DeveloperCommentary") == "True") return;
                    if (BackingText(line, "HasCps") == "True") return;
                    object inner = GetMember(line, "m_DialogueLine");
                    if (inner == null) return;
                    // Dialogue text lives in main.Lines[ParentLabel][TextID]; m_DialogueLine.Text is empty until run.
                    string text = LookupDialogueText(line);
                    if (string.IsNullOrEmpty(text) || text == "!MISSING" || text.IndexOf('{') >= 0) return;
                    eligible.Add(line);
                });

                var groups = new Dictionary<string, List<object>>();
                for (int i = 0; i < eligible.Count; i++)
                {
                    string key = sameSpeaker ? BackingText(eligible[i], "Tag") : "*";
                    List<object> bucket;
                    if (!groups.TryGetValue(key, out bucket)) { bucket = new List<object>(); groups[key] = bucket; }
                    bucket.Add(eligible[i]);
                }

                int changed = 0;
                foreach (KeyValuePair<string, List<object>> group in groups)
                {
                    List<object> lines = group.Value;
                    if (lines.Count < 2) continue;

                    // Snapshot every donor's text-coupled fields first, including ParentLabel (required by Lines.GetValue).
                    var parentLabels = new List<object>();
                    var ids = new List<object>();
                    var ends = new List<object>();
                    var interps = new List<object>();
                    var immediates = new List<object>();
                    var waits = new List<object>();
                    for (int i = 0; i < lines.Count; i++)
                    {
                        parentLabels.Add(GetMember(lines[i], "<ParentLabel>k__BackingField"));
                        ids.Add(GetMember(lines[i], "<TextID>k__BackingField"));
                        ends.Add(GetMember(lines[i], "<CpsEndIndex>k__BackingField"));
                        interps.Add(GetMember(lines[i], "<ToInterpolate>k__BackingField"));
                        immediates.Add(GetMember(lines[i], "<ImmediateUntil>k__BackingField"));
                        waits.Add(GetMember(lines[i], "<WaitIndicesAndTimes>k__BackingField"));
                    }

                    int[] order = new int[lines.Count];
                    for (int i = 0; i < order.Length; i++) order[i] = i;
                    for (int i = order.Length - 1; i > 0; i--)
                    {
                        int j = UnityEngine.Random.Range(0, i + 1);
                        int t = order[i]; order[i] = order[j]; order[j] = t;
                    }

                    for (int i = 0; i < lines.Count; i++)
                    {
                        int donor = order[i];
                        if (donor == i) continue;
                        PatchDirect(lines[i], "<ParentLabel>k__BackingField", parentLabels[donor]);
                        PatchDirect(lines[i], "<TextID>k__BackingField", ids[donor]);
                        PatchDirect(lines[i], "<CpsEndIndex>k__BackingField", ends[donor]);
                        PatchDirect(lines[i], "<ToInterpolate>k__BackingField", interps[donor]);
                        PatchDirect(lines[i], "<ImmediateUntil>k__BackingField", immediates[donor]);
                        PatchDirect(lines[i], "<WaitIndicesAndTimes>k__BackingField", waits[donor]);
                        var values = new Dictionary<string, object>();
                        values["<Label>k__BackingField"] = parentLabels[donor];
                        values["<TextID>k__BackingField"] = ids[donor];
                        values["<CpsEndIndex>k__BackingField"] = ends[donor];
                        values["<ImmediateUntil>k__BackingField"] = immediates[donor];
                        values["<WaitIndicesAndTimes>k__BackingField"] = waits[donor];
                        if (PatchHolder(lines[i], "m_DialogueLine", values)) changed++;
                    }
                }

                remixStatus = "Shuffled " + changed + " of " + eligible.Count + " dialogue lines (" + (sameSpeaker ? "within each speaker" : "across all speakers") + "). Takes effect when those lines run.";
                consoleOutput = remixStatus;
                EventLog.Add("remix", remixStatus);
            });
        }

        // ------------------------------------------------------------ developer mode, overview, scene tools

        public void ToggleDeveloperMode()
        {
            Run("developer mode", delegate
            {
                if (!EnsureMain()) return;
                string type;
                string current = StripType(ReadFullVariable("config.developer", out type));
                if (current == null) { consoleOutput = "config.developer was not found."; return; }
                float curVal = type == "Float" ? ReadFloatVariable("config.developer", 0f) : 0f;
                float next = Mathf.Approximately(curVal, 0f) ? 1f : 0f;
                main.GetExecutionContext().SetVariableFloat("config.developer", next);
                curDeveloper = next.ToString("0", CultureInfo.InvariantCulture);
                consoleOutput = "config.developer = " + curDeveloper + ". Script lines that test it (developer commentary, skipped waits) now follow the game's own developer rules.";
                EventLog.Add("variable", consoleOutput);
            });
        }

        public void ExportDialogueOverview()
        {
            Run("dialogue overview", delegate
            {
                if (!EnsureMain()) return;
                var tagCounts = new Dictionary<string, int>();
                var hidden = new List<string>();
                int total = 0;
                ForEachScriptLine(null, delegate (string label, object line)
                {
                    if (line.GetType().Name != "RenpyDialogueLine") return;
                    total++;
                    string tag = BackingText(line, "Tag");
                    int n;
                    tagCounts.TryGetValue(tag, out n);
                    tagCounts[tag] = n + 1;
                    if (BackingText(line, "DeveloperCommentary") == "True" && hidden.Count < 400)
                    {
                        string text = LookupDialogueText(line);
                        hidden.Add(label + " | " + tag + " | " + text);
                    }
                });
                var sb = new StringBuilder();
                sb.AppendLine("== dialogue lines: " + total);
                foreach (KeyValuePair<string, int> pair in tagCounts) sb.AppendLine(pair.Value + "  speaker tag '" + pair.Key + "'");
                sb.AppendLine("== developer-commentary lines (hidden in normal play), first " + hidden.Count);
                for (int i = 0; i < hidden.Count; i++) sb.AppendLine(hidden[i]);
                WriteDump("dialogue_overview.txt", sb.ToString());
            });
        }

        public void ShowAllGirls(bool show)
        {
            Run(show ? "show all girls" : "hide all girls", delegate
            {
                if (!EnsureMain()) return;
                if (labels.Count == 0) RefreshLabels();
                var keys = new HashSet<string>(labels, StringComparer.Ordinal);

                if (show) EnsurePermanentCharacterAssets();

                string[] positions = { "t41", "t42", "t43", "t44" };
                for (int i = 0; i < Girls.Length; i++)
                {
                    if (show)
                    {
                        // Show has no parameterless constructor, and TransformCallParameters must not be null.
                        // Call main.Show() so RunShowInstruction loads the sprite and executes the t41..t44 transform.
                        var s = new Show("")
                        {
                            ImageName = Girls[i],
                            Variant = keys.Contains(Girls[i] + " 1a") ? "1a" : "1",
                            TransformName = keys.Contains(positions[i]) ? positions[i] : "",
                            TransformCallParameters = RenpyCallParameter.Empty,
                            Layer = "master",
                            ZOrder = 2,
                            HasZOrder = true
                        };
                        main.Show(s);
                    }
                    else
                    {
                        main.Hide(new Hide(Girls[i], false));
                    }
                }
                consoleOutput = show ? "Showed all four girls (positions t41-t44)." : "Hid all four girls.";
                EventLog.Add("remix", consoleOutput);
            });
        }

        // ------------------------------------------------------------ UI

        public void DrawRemixGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Script remix (in-memory, undoable)");
            MenuTheme.MutedLabel(remixStatus + "  ·  " + remixUndo.Count + " active changes");

            GUILayout.BeginHorizontal();
            GUILayout.Label("Scope regex", GUILayout.Width(84f));
            remixScope = GUILayout.TextField(remixScope, GUILayout.ExpandWidth(true));
            GUILayout.Space(8f);
            remixSpeakers = GUILayout.Toggle(remixSpeakers, "Also swap speakers", GUILayout.Width(148f));
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("A", GUILayout.Width(20f));
            for (int i = 0; i < GirlNames.Length; i++)
                if (MenuTheme.ChipButton(GirlNames[i], remixA == i)) remixA = i;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("B", GUILayout.Width(20f));
            for (int i = 0; i < GirlNames.Length; i++)
                if (MenuTheme.ChipButton(GirlNames[i], remixB == i)) remixB = i;
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Replace A -> B", GUILayout.Height(28f))) ReplaceCharacter(remixA, remixB);
            if (GUILayout.Button("Swap A <-> B", GUILayout.Height(28f))) SwapCharacters(remixA, remixB);
            if (GUILayout.Button("Shuffle all 4", GUILayout.Height(28f))) ShuffleCharacters();
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Shuffle dialogue (same speaker)", GUILayout.Height(28f))) ShuffleDialogue(true);
            if (GUILayout.Button("Shuffle dialogue (anyone)", GUILayout.Height(28f))) ShuffleDialogue(false);
            if (GUILayout.Button("Undo all remix (" + remixUndo.Count + ")", GUILayout.Height(28f))) RestoreRemix();
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Toggle config.developer (now: " + curDeveloper + ")", GUILayout.Height(28f))) ToggleDeveloperMode();
            if (GUILayout.Button("Export dialogue overview", GUILayout.Width(188f), GUILayout.Height(28f))) ExportDialogueOverview();
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel("Changes apply in memory and discard on restart — use the Composer tab for live sprite staging");
            MenuTheme.EndCard();
        }
    }
}
