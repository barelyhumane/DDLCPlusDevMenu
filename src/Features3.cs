using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DDLC.Screens.PoetryGameScreen;
using RenpyLauncher;
using RenpyParser;
using RenPyParser.VGPrompter.DataHolders;
using SimpleExpressionEngine;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    internal sealed class GallerySectionInfo
    {
        public string Name;
        public int Entries;
        public int Done;
        public readonly List<uint> Ids = new List<uint>();
    }

    // Batch 3: scene filtering by IsMainLabel, Ren'Py function calls (character deletion/restore),
    // full-name variables (persistent.*), route forcing, gallery unlocks, forced poem words.
    internal sealed partial class DDLCPlusRuntime
    {
        private readonly HashSet<string> mainLabels = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> mainLabelsList = new List<string>();
        private readonly List<GallerySectionInfo> gallerySections = new List<GallerySectionInfo>();
        private string galleryStatus = "Open the Gallery app on the virtual desktop, then press Refresh.";
        private bool galleryViewActive;
        private float nextGalleryScan;

        private string funcName = "restore_all_characters";
        private string funcArgs = "";
        private string fullVarName = "persistent.playthrough";
        private string fullVarValue = "";
        private string fullVarInfo = "";
        private string triggerName = "";
        private string forceWordText = "love";
        private string forceSlotText = "1";
        private readonly List<string> poolLines = new List<string>();
        private int poolBuiltFor = -1;

        // ------------------------------------------------------------ real scenes only

        private void BuildMainLabelSet()
        {
            mainLabels.Clear();
            mainLabelsList.Clear();
            IDictionary blocks = BlocksMap();
            if (blocks == null) return;
            foreach (DictionaryEntry e in blocks)
            {
                if (e.Key == null || e.Value == null) continue;
                if (MemberText(e.Value, "IsMainLabel") == "True")
                {
                    string key = Convert.ToString(e.Key, CultureInfo.InvariantCulture);
                    if (mainLabels.Add(key))
                        mainLabelsList.Add(key);
                }
            }
            mainLabelsList.Sort(StringComparer.OrdinalIgnoreCase);
        }

        public IList<string> GetMainLabels()
        {
            if (mainLabelsList.Count == 0 && labels.Count > 0)
                BuildMainLabelSet();
            return mainLabelsList;
        }

        // ------------------------------------------------------------ Ren'Py function calls

        private static DataValue ParseFunctionArg(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length >= 2 && ((s[0] == '"' && s[s.Length - 1] == '"') || (s[0] == '\'' && s[s.Length - 1] == '\'')))
                return new DataValue(s.Substring(1, s.Length - 2));
            bool b;
            if (bool.TryParse(s, out b))
                return new DataValue(b);
            float f;
            if (float.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                return new DataValue(f);
            return new DataValue(s);
        }

        // Calls a registered Ren'Py python function (delete_character, restore_all_characters ...)
        // through RenpyExecutionContext.CallFunction, the same path scripts use.
        private bool CallRenpyFunction(string name, string[] stringArgs, out string result, bool parseTypes = false)
        {
            result = "";
            var context = main.GetExecutionContext();
            if (context == null) { result = "no execution context"; return false; }

            var args = new DataValue[stringArgs.Length];
            for (int i = 0; i < stringArgs.Length; i++)
                args[i] = parseTypes ? ParseFunctionArg(stringArgs[i]) : new DataValue(stringArgs[i]);
            var named = new Dictionary<string, DataValue>();

            DataValue output;
            bool ok = context.CallFunction(name, args, named, out output);
            if (ok && output.GetDataType() == DataType.ObjectRef)
            {
                IEnumerator routine = output.GetObject() as IEnumerator;
                if (routine != null) main.StartCoroutine(routine);
            }
            result = Inspect.Summary(output);
            return ok;
        }

        public void CallFunction(string name, string commaArgs)
        {
            Run("call " + name, delegate
            {
                if (!EnsureMain()) return;
                string[] args = string.IsNullOrEmpty(commaArgs)
                    ? new string[0]
                    : commaArgs.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < args.Length; i++) args[i] = args[i].Trim();
                bool parseTypes = !string.Equals(name, "delete_character", StringComparison.OrdinalIgnoreCase);
                string result;
                bool ok = CallRenpyFunction(name, args, out result, parseTypes);
                consoleOutput = name + "(" + string.Join(", ", args) + ") " + (ok ? "ran" : "was not found / failed") + (result.Length > 0 ? " -> " + result : "") + ".";
                EventLog.Add("function", consoleOutput);
            });
        }

        private string CharacterFileStatus()
        {
            if (!charStatusReady) return "Character files: load DDLC story to inspect";
            return "Sayori " + (charExists[0] ? "ok" : "deleted") +
                "  ·  Natsuki " + (charExists[1] ? "ok" : "deleted") +
                "  ·  Yuri " + (charExists[2] ? "ok" : "deleted") +
                "  ·  Monika " + (charExists[3] ? "ok" : "deleted");
        }

        public void DrawCharacterToolsGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Character files (.chr) & Act 1 route");
            MenuTheme.MutedLabel(CharacterFileStatus());
            GUILayout.BeginHorizontal();
            if (ConfirmGate.Button("del-s", "Delete Sayori", GUILayout.Height(28f))) CallFunction("delete_character", "sayori");
            if (ConfirmGate.Button("del-n", "Delete Natsuki", GUILayout.Height(28f))) CallFunction("delete_character", "natsuki");
            if (ConfirmGate.Button("del-y", "Delete Yuri", GUILayout.Height(28f))) CallFunction("delete_character", "yuri");
            if (ConfirmGate.Button("del-m", "Delete Monika", GUILayout.Height(28f))) CallFunction("delete_character", "monika");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Restore all characters", GUILayout.Height(28f))) CallFunction("restore_all_characters", "");
            if (GUILayout.Button("Restore relevant for current act", GUILayout.Height(28f))) CallFunction("restore_relevant_characters", "");
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            MenuTheme.MutedLabel("Act 1 route (sets poemwinner, appeal counters, ch1_choice, ch4_scene, ch4_name)");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Force Sayori route", GUILayout.Height(28f))) ForceRoute("sayori");
            if (GUILayout.Button("Force Natsuki route", GUILayout.Height(28f))) ForceRoute("natsuki");
            if (GUILayout.Button("Force Yuri route", GUILayout.Height(28f))) ForceRoute("yuri");
            if (GUILayout.Button("Read poem winners", GUILayout.Height(28f))) ReadPoemWinners();
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();
        }

        public void DrawRenpyFunctionCallerGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Call registered Ren'Py function");
            MenuTheme.MutedLabel("Comma-separated arguments; numbers and booleans parse automatically (quote strings)");
            GUILayout.BeginHorizontal();
            funcName = GUILayout.TextField(funcName, GUILayout.ExpandWidth(true));
            funcArgs = GUILayout.TextField(funcArgs, GUILayout.Width(172f));
            if (MenuTheme.PrimaryButton("Call", GUILayout.Width(72f), GUILayout.Height(28f))) CallFunction(funcName, funcArgs);
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();
        }

        // ------------------------------------------------------------ full-name variables / routes

        private object ObjectRefOf(string fullName)
        {
            var context = main.GetExecutionContext();
            if (context == null) return null;
            MethodInfo resolve = FindMethod(context.GetType(), "ResolveVariable");
            if (resolve == null) return null;
            object[] a = { fullName, null };
            if (!Convert.ToBoolean(resolve.Invoke(context, a)) || a[1] == null) return null;
            return GetMember(a[1], "objectRef");
        }

        private string ReadFullVariable(string fullName, out string type)
        {
            type = "";
            var context = main.GetExecutionContext();
            if (context == null) return null;
            MethodInfo resolve = FindMethod(context.GetType(), "ResolveVariable");
            if (resolve == null) return null;
            object[] a = { fullName, null };
            if (!Convert.ToBoolean(resolve.Invoke(context, a)) || a[1] == null) return null;
            type = MemberText(a[1], "type");
            bool scalar;
            return ScalarText(a[1], out scalar);
        }

        public void ReadFullVar()
        {
            Run("read variable", delegate
            {
                if (!EnsureMain()) return;
                string type;
                string text = ReadFullVariable(fullVarName, out type);
                if (text == null) { fullVarInfo = fullVarName + " was not found."; consoleOutput = fullVarInfo; return; }
                fullVarInfo = fullVarName + " = " + text;
                int colon = text.IndexOf(": ", StringComparison.Ordinal);
                if (colon >= 0) fullVarValue = text.Substring(colon + 2);
                consoleOutput = fullVarInfo;
            });
        }

        public void WriteFullVar()
        {
            Run("write variable", delegate
            {
                if (!EnsureMain()) return;
                string type;
                if (ReadFullVariable(fullVarName, out type) == null)
                {
                    consoleOutput = fullVarName + " does not exist, so nothing was written (the menu never creates variables).";
                    return;
                }
                var context = main.GetExecutionContext();
                float f;
                bool b;
                if (type == "String")
                    context.SetVariableString(fullVarName, fullVarValue);
                else if (type == "Float" && bool.TryParse((fullVarValue ?? "").Trim(), out b))
                    context.SetVariableFloat(fullVarName, b ? 1f : 0f);
                else if (type == "Float" && float.TryParse((fullVarValue ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    context.SetVariableFloat(fullVarName, f);
                else if (type == "None")
                {
                    if (bool.TryParse((fullVarValue ?? "").Trim(), out b))
                        context.SetVariableFloat(fullVarName, b ? 1f : 0f);
                    else if (float.TryParse((fullVarValue ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                        context.SetVariableFloat(fullVarName, f);
                    else
                        context.SetVariableString(fullVarName, fullVarValue);
                }
                else
                {
                    consoleOutput = fullVarName + " is of type " + type + "; enter a valid Float/bool (for Float/None) or String value.";
                    return;
                }
                if (fullVarName != null && fullVarName.StartsWith("persistent.", StringComparison.Ordinal) && Renpy.Saves != null)
                {
                    try { Renpy.Saves.SavePersistent(); } catch (Exception) { }
                }
                string after;
                string updated = ReadFullVariable(fullVarName, out after);
                fullVarInfo = fullVarName + " = " + (updated ?? fullVarValue);
                consoleOutput = "Wrote " + fullVarName + " = " + fullVarValue + " (type " + (after.Length > 0 ? after : type) + ").";
                EventLog.Add("variable", consoleOutput);
            });
        }

        public void DrawFullVariableGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Full-name variable editor (reaches persistent.*)");
            GUILayout.BeginHorizontal();
            fullVarName = GUILayout.TextField(fullVarName, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Read", GUILayout.Width(64f), GUILayout.Height(28f))) ReadFullVar();
            fullVarValue = GUILayout.TextField(fullVarValue, GUILayout.Width(140f));
            if (MenuTheme.PrimaryButton("Write", GUILayout.Width(68f), GUILayout.Height(28f))) WriteFullVar();
            GUILayout.EndHorizontal();
            if (fullVarInfo.Length > 0) GUILayout.Label(fullVarInfo);
            MenuTheme.MutedLabel("Try persistent.playthrough or persistent.playername — persistent.* writes save automatically");
            MenuTheme.EndCard();
        }

        private void ReadPoemWinners()
        {
            Run("poem winners", delegate
            {
                if (!EnsureMain()) return;
                IList list = ObjectRefOf("poemwinner") as IList;
                if (list == null) { consoleOutput = "poemwinner is not a list in this game (Debug > Dump variable objects)."; return; }
                var parts = new List<string>();
                for (int i = 0; i < list.Count; i++) parts.Add(Convert.ToString(list[i], CultureInfo.InvariantCulture));
                consoleOutput = "poemwinner = [" + string.Join(", ", parts.ToArray()) + "]";
            });
        }

        private void ForceRoute(string who)
        {
            Run("force route", delegate
            {
                if (!EnsureMain()) return;
                string cap = char.ToUpperInvariant(who[0]) + who.Substring(1);
                var applied = new List<string>();

                var context = main.GetExecutionContext();
                if (context == null) { consoleOutput = "No active Ren'Py execution context."; return; }

                IList winners = ObjectRefOf("poemwinner") as IList;
                if (winners != null)
                {
                    int set = 0;
                    for (int i = 0; i < winners.Count; i++)
                    {
                        try { winners[i] = who; set++; } catch (Exception) { }
                    }
                    if (set > 0) applied.Add("poemwinner x" + set);
                }

                string[] appealVars = { "s_appeal", "n_appeal", "y_appeal" };
                string[] appealOwners = { "sayori", "natsuki", "yuri" };
                for (int i = 0; i < appealVars.Length; i++)
                {
                    if (ExistingVariableType(appealVars[i]) == "Float")
                    {
                        context.SetVariableFloat(appealVars[i], appealOwners[i] == who ? 3f : 0f);
                        applied.Add(appealVars[i]);
                    }
                }

                string[] poemAppealVars = { "s_poemappeal", "n_poemappeal", "y_poemappeal" };
                for (int i = 0; i < poemAppealVars.Length; i++)
                {
                    float[] arr = ObjectRefOf(poemAppealVars[i]) as float[];
                    if (arr != null)
                    {
                        float val = appealOwners[i] == who ? 1f : 0f;
                        for (int j = 0; j < arr.Length; j++) arr[j] = val;
                        applied.Add(poemAppealVars[i]);
                    }
                }

                if (ExistingVariableType("ch1_choice") == "String") { SetFlag("ch1_choice", who); applied.Add("ch1_choice"); }
                if (ExistingVariableType("ch4_scene") == "String") { SetFlag("ch4_scene", who); applied.Add("ch4_scene"); }
                if (ExistingVariableType("ch4_name") == "String") { SetFlag("ch4_name", cap); applied.Add("ch4_name"); }

                consoleOutput = applied.Count == 0
                    ? "No route variables found yet. Reach the story first."
                    : "Route set to " + cap + ": " + string.Join(", ", applied.ToArray()) + ". Play forward to see if the scenes follow.";
                EventLog.Add("route", consoleOutput);
            });
        }

        public void DumpVariableObjects()
        {
            Run("dump variable objects", delegate
            {
                if (!EnsureMain()) return;
                IDictionary map = VariableMap();
                if (map == null) { consoleOutput = "Could not read variables."; return; }
                var sb = new StringBuilder();
                foreach (DictionaryEntry e in map)
                {
                    if (MemberText(e.Value, "type") != "ObjectRef") continue;
                    string name = Convert.ToString(e.Key, CultureInfo.InvariantCulture);
                    object obj = GetMember(e.Value, "objectRef");
                    if (obj == null) continue;
                    bool listLike = obj is IList || obj is IDictionary;
                    if (!listLike && name != "persistent") continue;
                    sb.AppendLine("##### " + name);
                    Inspect.Describe(obj, 3, sb, "");
                }
                WriteDump("variable_objects.txt", sb.ToString());
            });
        }

        // ------------------------------------------------------------ gallery (sketches, promo, wallpapers...)

        private GalleryApp FindGalleryApp()
        {
            LauncherMain launcher = FindLauncher();
            if (launcher != null)
            {
                GalleryApp app = launcher.GetApp<GalleryApp>(LauncherAppId.Gallery);
                if (app != null) return app;
            }
            return UnityEngine.Object.FindObjectOfType<GalleryApp>();
        }

        private bool BuildGallery()
        {
            gallerySections.Clear();
            var sectionList = new List<KeyValuePair<string, List<GalleryConfiguration.GalleryEntry>>>();

            GalleryApp app = FindGalleryApp();
            GalleryConfiguration config = app != null ? app.GalleryConfiguration : null;
            if (config == null)
            {
                GalleryConfiguration[] configs = Resources.FindObjectsOfTypeAll<GalleryConfiguration>();
                if (configs != null && configs.Length > 0) config = configs[0];
            }

            if (config != null && config.GalleryEntries != null && config.GalleryEntries.Count > 0)
            {
                var bySection = new Dictionary<string, List<GalleryConfiguration.GalleryEntry>>(StringComparer.OrdinalIgnoreCase);
                var order = new List<string>();
                for (int i = 0; i < config.GalleryEntries.Count; i++)
                {
                    GalleryConfiguration.GalleryEntry entry = config.GalleryEntries[i];
                    if (entry == null) continue;
                    string sectionName = string.IsNullOrEmpty(entry.Section) ? "Other" : entry.Section;
                    List<GalleryConfiguration.GalleryEntry> bucket;
                    if (!bySection.TryGetValue(sectionName, out bucket))
                    {
                        bucket = new List<GalleryConfiguration.GalleryEntry>();
                        bySection[sectionName] = bucket;
                        order.Add(sectionName);
                    }
                    bucket.Add(entry);
                }
                for (int i = 0; i < order.Count; i++)
                    sectionList.Add(new KeyValuePair<string, List<GalleryConfiguration.GalleryEntry>>(order[i], bySection[order[i]]));
            }
            else if (app != null)
            {
                IDictionary sections = GetMember(app, "m_GallerySections") as IDictionary;
                if (sections != null && sections.Count > 0)
                {
                    foreach (DictionaryEntry sec in sections)
                    {
                        var list = sec.Value as List<GalleryConfiguration.GalleryEntry>;
                        if (list != null)
                            sectionList.Add(new KeyValuePair<string, List<GalleryConfiguration.GalleryEntry>>(Convert.ToString(sec.Key, CultureInfo.InvariantCulture), list));
                    }
                }
            }

            UnlockSystem system = UnlockSystem.Instance;
            IDictionary all = system == null ? null : UnlockMap(system);
            if (sectionList.Count == 0 || all == null)
            {
                galleryStatus = "Gallery configuration is not loaded yet. Wait for the virtual desktop to load, then press Refresh.";
                return false;
            }

            var byName = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (DictionaryEntry e in all)
            {
                if (!(e.Key is uint)) continue;
                string n = MemberText(e.Value, "Name");
                if (n.Length > 0 && n != "?") byName[n] = (uint)e.Key;
            }

            int entriesTotal = 0, mappedTotal = 0;
            for (int s = 0; s < sectionList.Count; s++)
            {
                List<GalleryConfiguration.GalleryEntry> list = sectionList[s].Value;
                var info = new GallerySectionInfo { Name = sectionList[s].Key, Entries = list.Count };
                var seen = new HashSet<uint>();
                for (int i = 0; i < list.Count; i++)
                {
                    string uid = list[i].UnlockId;
                    uint id;
                    if (!string.IsNullOrEmpty(uid) && byName.TryGetValue(uid, out id) && seen.Add(id))
                    {
                        info.Ids.Add(id);
                        if (IsUnlockDone(system, id, all[id])) info.Done++;
                    }
                }
                entriesTotal += info.Entries;
                mappedTotal += info.Ids.Count;
                gallerySections.Add(info);
            }
            galleryStatus = "Matched " + mappedTotal + " unlock entries to " + entriesTotal + " gallery entries (entries with no unlock id are always available).";
            return true;
        }

        public void UnlockGallerySection(int index)
        {
            Run("unlock gallery section", delegate
            {
                UnlockSystem system = UnlockSystem.Instance;
                if (system == null || index < 0 || index >= gallerySections.Count) return;
                if (!CanTellUnlockState()) { consoleOutput = "Cannot tell which unlocks are done; refusing."; return; }
                IDictionary all = UnlockMap(system);
                GallerySectionInfo info = gallerySections[index];
                var pending = new List<object>();
                for (int i = 0; i < info.Ids.Count; i++)
                    if (!IsUnlockDone(system, info.Ids[i], all[info.Ids[i]]))
                        pending.Add(all[info.Ids[i]]);
                int failed;
                int ok = CompleteInfos(system, pending, out failed);
                string name = info.Name;
                SaveLauncherProgress();
                BuildGallery();
                BuildUnlockGroups();
                consoleOutput = "Gallery " + name + ": unlocked " + ok + " entries" + (failed > 0 ? " (" + failed + " failed)." : ".");
                EventLog.Add("unlock", consoleOutput);
            });
        }

        public void DrawGalleryGUI()
        {
            galleryViewActive = true;
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Gallery sections & direct unlock trigger");
            MenuTheme.MutedLabel(galleryStatus);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Refresh gallery", GUILayout.Width(124f), GUILayout.Height(28f))) BuildGallery();
            GalleryApp app = FindGalleryApp();
            if (app != null)
            {
                GUILayout.Space(8f);
                bool skip = GUILayout.Toggle(app.SkipUnlockChecks, "Preview all (SkipUnlockChecks)", GUILayout.ExpandWidth(true));
                if (skip != app.SkipUnlockChecks)
                {
                    app.SkipUnlockChecks = skip;
                    consoleOutput = "GalleryApp.SkipUnlockChecks = " + skip + " (reopen Gallery to apply).";
                }
            }
            GUILayout.EndHorizontal();
            for (int g = 0; g < gallerySections.Count; g++)
            {
                GallerySectionInfo info = gallerySections[g];
                GUILayout.BeginHorizontal();
                GUILayout.Label(info.Name, GUILayout.Width(140f));
                GUILayout.Label(info.Done + " / " + info.Ids.Count + " matched (" + info.Entries + " entries)", GUILayout.ExpandWidth(true));
                if (GUILayout.Button("Unlock section", GUILayout.Width(116f), GUILayout.Height(28f))) UnlockGallerySection(g);
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Trigger unlock", GUILayout.Width(96f));
            triggerName = GUILayout.TextField(triggerName, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Trigger", GUILayout.Width(80f), GUILayout.Height(28f))) TriggerUnlockByName(triggerName);
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel("Runs UnlockSystem.Trigger(name) with live game and progress data providers");
            MenuTheme.EndCard();
        }

        private sealed class CombinedUnlockDataProvider : UnlockSystem.IUnlockDataProvider
        {
            private readonly UnlockSystem.IUnlockDataProvider first;
            private readonly UnlockSystem.IUnlockDataProvider second;

            public CombinedUnlockDataProvider(UnlockSystem.IUnlockDataProvider first, UnlockSystem.IUnlockDataProvider second)
            {
                this.first = first;
                this.second = second;
            }

            public bool GetUnlockData(string variableName, out DataValue dataValue)
            {
                if (first != null && first.GetUnlockData(variableName, out dataValue)) return true;
                if (second != null && second.GetUnlockData(variableName, out dataValue)) return true;
                dataValue = default(DataValue);
                return false;
            }
        }

        public void TriggerUnlockByName(string name)
        {
            Run("trigger unlock", delegate
            {
                UnlockSystem system = UnlockSystem.Instance;
                if (system == null || string.IsNullOrEmpty(name)) { consoleOutput = "Enter an unlock name (e.g. all_poems_sayori)."; return; }
                string trimmed = name.Trim();
                if (system.GetUnlockInfo(trimmed) == null)
                {
                    consoleOutput = "No unlock named '" + trimmed + "' exists.";
                    return;
                }

                UnlockSystem.IUnlockDataProvider progressProvider = GetMember(system, "m_UnlockProgressDataProvider") as UnlockSystem.IUnlockDataProvider;
                UnlockSystem.IUnlockDataProvider contextProvider = null;
                if (main != null)
                {
                    object renpyProv = GetMember(main, "m_RenpyContextDataProvider");
                    if (renpyProv != null)
                    {
                        MethodInfo setCtx = FindMethod(renpyProv.GetType(), "SetExectionContext");
                        var curCtx = main.GetExecutionContext();
                        if (setCtx != null && curCtx != null)
                        {
                            try { setCtx.Invoke(renpyProv, new object[] { curCtx }); } catch (Exception) { }
                        }
                        contextProvider = renpyProv as UnlockSystem.IUnlockDataProvider;
                    }
                }

                var provider = new CombinedUnlockDataProvider(contextProvider, progressProvider);
                system.Trigger(trimmed, provider);
                bool unlocked = system.HasUnlocked(trimmed);
                if (unlocked)
                {
                    SaveLauncherProgress();
                    BuildUnlockGroups();
                    BuildGallery();
                }
                consoleOutput = "Trigger('" + trimmed + "') ran. Unlocked now: " + unlocked + ".";
                EventLog.Add("unlock", consoleOutput);
            });
        }

        public void DumpGalleryEntries()
        {
            Run("dump gallery entries", delegate
            {
                object app = FindGalleryApp();
                if (app == null) { consoleOutput = "Open the Gallery app first."; return; }
                IDictionary sections = GetMember(app, "m_GallerySections") as IDictionary;
                if (sections == null) { consoleOutput = "m_GallerySections not found."; return; }
                var sb = new StringBuilder();
                foreach (DictionaryEntry sec in sections)
                {
                    IList list = sec.Value as IList;
                    sb.AppendLine("##### section " + sec.Key + " (" + (list == null ? 0 : list.Count) + " entries)");
                    for (int i = 0; list != null && i < list.Count && i < 3; i++)
                        Inspect.Describe(list[i], 3, sb, "  ");
                }
                object config = GetMember(app, "GalleryConfiguration");
                sb.AppendLine("##### GalleryConfiguration asset");
                Inspect.DescribeTop(config, 2, sb);
                WriteDump("gallery_entries.txt", sb.ToString());
            });
        }

        // ------------------------------------------------------------ forced poem words

        private IList PoemPool()
        {
            if (poetry == null) return null;
            return GetMember(GetMember(poetry, "PoetryWords"), "poetryWords") as IList;
        }

        private void RebuildPool()
        {
            IList pool = PoemPool();
            int count = pool == null ? 0 : pool.Count;
            if (count == poolBuiltFor) return;
            poolBuiltFor = count;
            poolLines.Clear();
            for (int i = 0; i < count; i++)
            {
                object w = pool[i];
                if (w == null) continue;
                poolLines.Add(MemberText(w, "word") + "   S" + MemberText(w, "sayouriFavour") + " N" + MemberText(w, "natsukiFavour") + " Y" + MemberText(w, "yuriFavour"));
            }
        }

        public void ForceWord(string word, string slotText)
        {
            Run("force word", delegate
            {
                poetry = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
                if (!IsPoetryGameActive()) { consoleOutput = "Start a poem game first."; return; }
                List<PoetryWord> pool = poetry.PoetryWords == null ? null : poetry.PoetryWords.poetryWords;
                if (pool == null) { consoleOutput = "Could not read the poem word pool."; return; }

                string wanted = (word ?? "").Trim();
                int foundIdx = -1;
                for (int i = 0; i < pool.Count; i++)
                {
                    if (string.Equals(pool[i].word, wanted, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(pool[i].untranslatedWord, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        foundIdx = i;
                        break;
                    }
                }
                if (foundIdx < 0) { consoleOutput = "'" + word + "' is not in the poem word pool."; return; }

                int slot = ToInt(slotText);
                WordSelect[] wordLabels = poetry.PoetryWordLabels;
                var active = new List<WordSelect>();
                if (wordLabels != null)
                {
                    for (int i = 0; i < wordLabels.Length; i++)
                        if (wordLabels[i] != null && wordLabels[i].gameObject.activeInHierarchy)
                            active.Add(wordLabels[i]);
                }
                if (slot < 1 || slot > active.Count) { consoleOutput = "Slot must be 1-" + active.Count + " (words currently on screen)."; return; }

                WordSelect label = active[slot - 1];
                PoetryWord pw = pool[foundIdx];
                string baseWord = string.IsNullOrEmpty(pw.untranslatedWord) ? pw.word : pw.untranslatedWord;
                pw.untranslatedWord = baseWord;
                try
                {
                    string loc = Renpy.Text.GetLocalisedString(baseWord, LocalisedStringPostProcessing.None, "poetrywords");
                    if (!string.IsNullOrEmpty(loc) && loc != "MISSING!" && loc != "!MISSING")
                        pw.word = loc;
                }
                catch (Exception) { }

                var fresh = new PoetryGameScreen.SelectableWord
                {
                    Word = pw,
                    GlitchWord = false
                };
                label.SetWord(fresh);
                consoleOutput = "Put '" + pw.word + "' on slot " + slot + " (S" + pw.sayouriFavour + " N" + pw.natsukiFavour + " Y" + pw.yuriFavour + ").";
                EventLog.Add("poem", consoleOutput);
            });
        }

        public void DrawForceWordGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Force word & sticker reaction");
            RebuildPool();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Word", GUILayout.Width(40f));
            forceWordText = GUILayout.TextField(forceWordText, GUILayout.ExpandWidth(true));
            GUILayout.Label("Slot", GUILayout.Width(32f));
            forceSlotText = GUILayout.TextField(forceSlotText, GUILayout.Width(40f));
            if (MenuTheme.PrimaryButton("Put on slot", GUILayout.Width(96f), GUILayout.Height(28f))) ForceWord(forceWordText, forceSlotText);
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel("Word pool (" + poolLines.Count + ") — click any word to pick");
            DrawVirtualList(poolLines, ref poolScroll, 120f, null, delegate (string line)
            {
                int cut = line.IndexOf("   S", StringComparison.Ordinal);
                forceWordText = cut > 0 ? line.Substring(0, cut) : line;
            });
            DrawReactionGUI();
            MenuTheme.EndCard();
        }

        private Vector2 poolScroll;

        private void TickGallery()
        {
            if (!galleryViewActive) return;
            galleryViewActive = false;
            if (Time.unscaledTime < nextGalleryScan) return;
            nextGalleryScan = Time.unscaledTime + 2f;
            BuildGallery();
        }
    }
}
