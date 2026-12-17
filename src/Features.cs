using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using DDLC.Screens.PoetryGameScreen;
using RenPyParser.VGPrompter.DataHolders;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    internal sealed class RefComparer : IEqualityComparer<object>
    {
        bool IEqualityComparer<object>.Equals(object x, object y) { return ReferenceEquals(x, y); }
        int IEqualityComparer<object>.GetHashCode(object obj) { return RuntimeHelpers.GetHashCode(obj); }
    }

    internal sealed class SceneGroup
    {
        public string Name;
        public Regex Pattern;
        public bool Open;
        public readonly List<string> Items = new List<string>();
    }

    internal sealed class UnlockGroup
    {
        public string Name;
        public bool Open;
        public int Done;
        public readonly List<object> Infos = new List<object>();
        public readonly List<uint> Ids = new List<uint>();
        public readonly List<string> Titles = new List<string>();
        public readonly List<bool> Ignored = new List<bool>();
        public readonly List<bool> States = new List<bool>();
    }

    // Features built on the DDLC+ names confirmed from the runtime dumps.
    internal sealed partial class DDLCPlusRuntime
    {
        private readonly UnlockEventHooks hooks = new UnlockEventHooks();
        private readonly List<SceneGroup> sceneGroups = new List<SceneGroup>();
        private readonly List<UnlockGroup> unlockGroups = new List<UnlockGroup>();
        private int scenesBuiltFor = -1;
        private int unlockTotal;
        private int unlockDone;
        private float nextLabelTry;
        private float nextUnlockScan;
        private bool unlockViewActive;
        private bool backupBeforeJump = true;
        private string backupSlot = "98";
        private string unlockPercentText = "100";
        private string playerNameText = "Player";
        private string chapterText = "1";
        private string lastJump = "";
        private bool featureFaulted;
        private MethodInfo hasUnlockedById;
        private MethodInfo hasUnlockedByInfo;
        private bool hasUnlockedResolved;

        public string LastJump { get { return lastJump; } }

        // The game only has 3 UnlockTypes (Normal/PoetryWord/PoetryWordList), so categories are
        // derived from the unlock entry names found in unlock_details.txt.
        private static readonly string[][] UnlockSpec = new string[][]
        {
            new[] { "Side stories", @"^sidestory\d+$" },
            new[] { "Test VM", @"^testvm_" },
            new[] { "Mail messages", @"^(email_\d+|email\d+_read|dan_message|final_message)$" },
            new[] { "Music (BGM)", @"^bgm_" },
            new[] { "Backgrounds / wallpapers", @"^bg_" },
            new[] { "Poems - special and extra", @"^(special\d+[a-z]?|special_all|ax_.+)$" },
            new[] { "Poems - character poems", @"^(all_poems_.+|poem_each_char|dear_sunshine|amy_likes_spiders|eagles_can_fly|ill_be_your_beach|because_you|ghost_under_the_light(_2)?|the_raccoon|beach|wheel|hole_in_wall(_2)?|save_me|the_lady_who_knows_everything|happy_end|bottles|the_best_place_in_the_world|become_the_flower|take_my_hand)$" },
            new[] { "Images / CGs", @"^((sayori|yuri|natsuki)_(exclusive\d|weekend)|monika_exclusive|(sm|sy|nm|sn|ym|ny)_(exclusive|part2)|epilogue_cg)$" },
            new[] { "Desktop secrets and hidden files", @"^(special_ghost|poemword_file_open|project_plan_open|draw_boxes|change_wallpaper|mixtape|dont_quit|poetry_slam|second_delete|candy_heartz|candy_heartz_first)$" },
            new[] { "Story progress", @"^(act_2|game_complete|epilogue)$" },
            new[] { "Achievement-style triggers", @"^(perfect_poem_.+|poem_word_.+|poem_glitch|killed_everyone|yuri_confession_yes|skip_monika|yuri_noskip|monika_quick_delete|sayori_load_fail|ask_sayori|speed_poetry|ch0_kill_scene|natsuki_bad_end|monika_topics_15|walk_with_sayori|weekend_ask_both)$" },
        };

        private static readonly string[][] SceneSpec = new string[][]
        {
            new[] { "Deaths and deletion scenes", @"kill" },
            new[] { "Act 1 - days", @"^ch[0-5]_main$" },
            new[] { "Act 1 - poem reactions and chapter endings", @"^ch[1-4]_" },
            new[] { "Act 1 - Sayori's death", @"^ch5_" },
            new[] { "Act 2 - days", @"^ch(10|20|21|22|23)_(main|main2|from_ch10)$" },
            new[] { "Act 2 - reactions and endings", @"^ch(10|20|21|22|23)_" },
            new[] { "Act 3 - Monika's room", @"^ch30_" },
            new[] { "Act 4", @"^ch40_" },
            new[] { "Credits and epilogue", @"^(credits|credits2|pluscredits|pluscredits_epilogue|epilogue|endgame|end)$" },
            new[] { "Poem scenes", @"^(poem|showpoem|poem_end|poem_pm1|poem_y[12]|poem_special_?\d+[ab]?|poemresponse_[a-z0-9]+)$" },
            new[] { "Exclusive and side scenes", @"^(s1_main|ch3_[ny]_end_special|(sayori|natsuki|yuri)_exclusive2?_\d+(_ch\d+)?|m2?_(sayori|natsuki|yuri)_\d)$" },
            new[] { "Engine entry points", @"^(start|splashscreen|before_main_menu|after_load|autoload|main_menu|renpymain|quit|reset)$" },
            new[] { "Other scenes", @".*" },
        };

        // ------------------------------------------------------------ per-scan tick

        private void TickFeatures()
        {
            try
            {
                hooks.Tick();

                if (main != null && labels.Count == 0 && Time.unscaledTime >= nextLabelTry)
                {
                    nextLabelTry = Time.unscaledTime + 2f;
                    RefreshLabels();
                }
                if (labels.Count != scenesBuiltFor)
                    BuildScenes();

                TickMore();

                if (unlockViewActive)
                {
                    unlockViewActive = false;
                    if (Time.unscaledTime >= nextUnlockScan)
                    {
                        nextUnlockScan = Time.unscaledTime + 2f;
                        BuildUnlockGroups();
                    }
                }
            }
            catch (Exception ex)
            {
                if (!featureFaulted)
                {
                    featureFaulted = true;
                    Debug.LogError("[DDLCPlusDevMenu] feature tick failed (suppressed): " + ex);
                }
            }
        }

        private void NoteJump(string kind, string target)
        {
            lastJump = target;
            EventLog.Add("jump", kind + " -> " + target);
        }

        // ------------------------------------------------------------ scenes

        private static string NaturalKey(string s)
        {
            return Regex.Replace(s, @"\d+", delegate (Match m) { return m.Value.PadLeft(6, '0'); });
        }

        private void BuildScenes()
        {
            // Only blocks the game itself marks IsMainLabel are real scenes; the rest are
            // images, transforms and other assets that must never be jumped to.
            BuildMainLabelSet();
            var open = new Dictionary<string, bool>();
            for (int i = 0; i < sceneGroups.Count; i++)
                open[sceneGroups[i].Name] = sceneGroups[i].Open;

            sceneGroups.Clear();
            for (int i = 0; i < SceneSpec.Length; i++)
            {
                var group = new SceneGroup { Name = SceneSpec[i][0], Pattern = new Regex(SceneSpec[i][1], RegexOptions.IgnoreCase) };
                bool was;
                group.Open = open.TryGetValue(group.Name, out was) && was;
                sceneGroups.Add(group);
            }

            var hash = new Regex(@"^[0-9a-f]{32}$");
            for (int l = 0; l < labels.Count; l++)
            {
                string label = labels[l];
                if (mainLabels.Count > 0 ? !mainLabels.Contains(label) : hash.IsMatch(label)) continue;
                for (int g = 0; g < sceneGroups.Count; g++)
                {
                    if (sceneGroups[g].Pattern.IsMatch(label))
                    {
                        sceneGroups[g].Items.Add(label);
                        break;
                    }
                }
            }
            for (int g = 0; g < sceneGroups.Count; g++)
                sceneGroups[g].Items.Sort(delegate (string a, string b) { return string.CompareOrdinal(NaturalKey(a), NaturalKey(b)); });
            scenesBuiltFor = labels.Count;
        }

        public void DrawScenesGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Scene browser (" + mainLabels.Count + " scenes from " + labels.Count + " loaded labels)");
            MenuTheme.MutedLabel("Pick any scene to replay via hard jump, with an optional backup save first");
            GUILayout.BeginHorizontal();
            backupBeforeJump = GUILayout.Toggle(backupBeforeJump, "Backup before jump -> slot:", GUILayout.Width(196f));
            backupSlot = GUILayout.TextField(backupSlot, GUILayout.Width(48f));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Random scene", GUILayout.Width(116f), GUILayout.Height(28f))) JumpRandomScene();
            if (GUILayout.Button("Reload labels", GUILayout.Width(112f), GUILayout.Height(28f))) { RefreshLabels(); BuildScenes(); }
            GUILayout.EndHorizontal();

            if (labels.Count == 0)
            {
                MenuTheme.MutedLabel("No labels yet — load into the DDLC story, or press Reload labels");
                MenuTheme.EndCard();
                return;
            }

            for (int g = 0; g < sceneGroups.Count; g++)
            {
                SceneGroup group = sceneGroups[g];
                if (group.Items.Count == 0) continue;
                group.Open = GUILayout.Toggle(group.Open, (group.Open ? "−  " : "+  ") + group.Name + " (" + group.Items.Count + ")", GUI.skin.button, GUILayout.Height(28f));
                if (!group.Open) continue;

                int col = 0;
                GUILayout.BeginHorizontal();
                for (int i = 0; i < group.Items.Count; i++)
                {
                    if (GUILayout.Button(group.Items[i], GUILayout.ExpandWidth(true), GUILayout.Height(28f)))
                        JumpScene(group.Items[i]);
                    col++;
                    if (col % 3 == 0 && i < group.Items.Count - 1)
                    {
                        GUILayout.EndHorizontal();
                        GUILayout.BeginHorizontal();
                    }
                }
                GUILayout.EndHorizontal();
            }
            MenuTheme.EndCard();
        }

        public void JumpScene(string label)
        {
            SaveThenRun(delegate { HardJump(label); });
        }

        public void JumpRandomScene()
        {
            var pool = new List<string>();
            for (int g = 0; g < sceneGroups.Count; g++)
            {
                string n = sceneGroups[g].Name;
                if (n.StartsWith("Act ") || n.StartsWith("Poem") || n.StartsWith("Exclusive"))
                    pool.AddRange(sceneGroups[g].Items);
            }
            if (pool.Count == 0)
            {
                consoleOutput = "No scenes loaded yet.";
                return;
            }
            JumpScene(pool[UnityEngine.Random.Range(0, pool.Count)]);
        }

        // ------------------------------------------------------------ story variables

        public void DrawStoryVarsGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Player name & chapter");
            MenuTheme.MutedLabel("Changes existing story variables in memory");

            GUILayout.BeginHorizontal();
            GUILayout.Label("Player name", GUILayout.Width(110f));
            playerNameText = GUILayout.TextField(playerNameText, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Set name", GUILayout.Width(100f), GUILayout.Height(28f)))
                SetFirstExisting("player name", new[] { "player" }, playerNameText);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Chapter / day", GUILayout.Width(110f));
            chapterText = GUILayout.TextField(chapterText, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Set chapter", GUILayout.Width(100f), GUILayout.Height(28f)))
                SetFirstExisting("chapter", new[] { "chapter" }, chapterText);
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();
        }

        private void SetFirstExisting(string title, string[] candidates, string value)
        {
            Run(title, delegate
            {
                if (!EnsureMain()) return;
                RefreshFlags();
                var applied = new List<string>();
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (flags.Contains(candidates[i]))
                    {
                        SetFlag(candidates[i], value);
                        applied.Add(candidates[i]);
                    }
                }
                consoleOutput = applied.Count == 0
                    ? "None of [" + string.Join(", ", candidates) + "] exist in the running game yet. Reach the story first, then Debug > Export flags."
                    : "Set " + string.Join(", ", applied.ToArray()) + " = " + value;
                if (applied.Count > 0) EventLog.Add("variable", consoleOutput);
            });
        }

        // ------------------------------------------------------------ poems

        private static object GetMember(object target, string name)
        {
            if (target == null) return null;
            FieldInfo f = FindField(target.GetType(), name);
            if (f != null) return f.GetValue(target);
            PropertyInfo p = target.GetType().GetProperty(name, AnyInstance);
            return p != null && p.CanRead ? p.GetValue(target, null) : null;
        }

        private static string MemberText(object target, string name)
        {
            try
            {
                object v = GetMember(target, name);
                return v == null ? "?" : Convert.ToString(v, CultureInfo.InvariantCulture);
            }
            catch (Exception) { return "?"; }
        }

        public string PoemStatus()
        {
            if (!IsPoetryGameActive()) return "Not in a poem game";
            return "Page " + MemberText(poetry, "Progress") + "/20" +
                "  ·  Sayori " + MemberText(poetry, "sayouriTotal") +
                "  ·  Natsuki " + MemberText(poetry, "natsukiTotal") +
                "  ·  Yuri " + MemberText(poetry, "yuriTotal") +
                "  ·  Glitch flag: " + MemberText(poetry, "PoemGameGlitch");
        }

        // ------------------------------------------------------------ unlocks

        private IDictionary UnlockMap(UnlockSystem system)
        {
            FieldInfo f = FindField(typeof(UnlockSystem), "m_Unlocks");
            return f == null ? null : f.GetValue(system) as IDictionary;
        }

        private void ResolveHasUnlocked()
        {
            if (hasUnlockedResolved) return;
            hasUnlockedResolved = true;
            MethodInfo[] all = typeof(UnlockSystem).GetMethods(AnyInstance | BindingFlags.DeclaredOnly);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].Name != "HasUnlocked") continue;
                ParameterInfo[] ps = all[i].GetParameters();
                if (ps.Length != 1) continue;
                if (ps[0].ParameterType == typeof(uint)) hasUnlockedById = all[i];
                else if (ps[0].ParameterType.IsAssignableFrom(typeof(UnlockInfo))) hasUnlockedByInfo = all[i];
            }
        }

        private bool CanTellUnlockState()
        {
            ResolveHasUnlocked();
            return hasUnlockedById != null || hasUnlockedByInfo != null;
        }

        private bool IsUnlockDone(UnlockSystem system, uint id, object info)
        {
            ResolveHasUnlocked();
            try
            {
                if (hasUnlockedById != null)
                    return Convert.ToBoolean(hasUnlockedById.Invoke(system, new object[] { id }));
                if (hasUnlockedByInfo != null)
                    return Convert.ToBoolean(hasUnlockedByInfo.Invoke(system, new object[] { info }));
            }
            catch (Exception) { }
            return false;
        }

        private bool BuildUnlockGroups()
        {
            var open = new Dictionary<string, bool>();
            for (int i = 0; i < unlockGroups.Count; i++)
                open[unlockGroups[i].Name] = unlockGroups[i].Open;

            unlockGroups.Clear();
            unlockTotal = 0;
            unlockDone = 0;
            UnlockSystem system = UnlockSystem.Instance;
            if (system == null) return false;
            IDictionary all = UnlockMap(system);
            if (all == null) return false;

            var patterns = new List<Regex>();
            for (int i = 0; i < UnlockSpec.Length; i++)
            {
                patterns.Add(new Regex(UnlockSpec[i][1], RegexOptions.IgnoreCase));
                unlockGroups.Add(new UnlockGroup { Name = UnlockSpec[i][0] });
            }
            var other = new UnlockGroup { Name = "Other" };
            unlockGroups.Add(other);

            foreach (DictionaryEntry e in all)
            {
                if (e.Value == null || !(e.Key is uint)) continue;
                string name = MemberText(e.Value, "Name");
                UnlockGroup target = other;
                for (int p = 0; p < patterns.Count; p++)
                {
                    if (patterns[p].IsMatch(name)) { target = unlockGroups[p]; break; }
                }
                string display = MemberText(e.Value, "DisplayName");
                target.Infos.Add(e.Value);
                target.Ids.Add((uint)e.Key);
                target.Titles.Add(display.Length == 0 || display == "?" ? name : display + "  [" + name + "]");
                target.Ignored.Add(MemberText(e.Value, "IgnoreInCompletion") == "True");
            }

            for (int g = 0; g < unlockGroups.Count; g++)
            {
                UnlockGroup group = unlockGroups[g];
                bool was;
                group.Open = open.TryGetValue(group.Name, out was) && was;
                group.Done = 0;
                group.States.Clear();
                for (int i = 0; i < group.Infos.Count; i++)
                {
                    bool done = IsUnlockDone(system, group.Ids[i], group.Infos[i]);
                    group.States.Add(done);
                    if (done) group.Done++;
                }
                unlockTotal += group.Infos.Count;
                unlockDone += group.Done;
            }
            unlockGroups.RemoveAll(delegate (UnlockGroup g) { return g.Infos.Count == 0; });
            return true;
        }

        public void DrawUnlockGUI()
        {
            unlockViewActive = true;
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader(UnlockSummary() + "  (" + unlockDone + " of " + unlockTotal + " unlocked)");

            GUILayout.BeginHorizontal();
            if (MenuTheme.PrimaryButton("Unlock everything", GUILayout.Height(32f), GUILayout.Width(164f))) UnlockAllContent();
            if (GUILayout.Button("Refresh", GUILayout.Height(32f), GUILayout.Width(88f))) { BuildUnlockGroups(); consoleOutput = "Unlock list refreshed."; }
            GUILayout.FlexibleSpace();
            GUILayout.Label("Raise to", GUILayout.Width(58f));
            unlockPercentText = GUILayout.TextField(unlockPercentText, GUILayout.Width(52f));
            GUILayout.Label("%", GUILayout.Width(16f));
            if (GUILayout.Button("Apply", GUILayout.Width(72f), GUILayout.Height(28f))) SetCompletionPercent(unlockPercentText);
            GUILayout.EndHorizontal();

            MenuTheme.MutedLabel("Changes save to launcher data automatically; * marks entries excluded from completion percentage");
            if (unlockGroups.Count == 0)
                MenuTheme.MutedLabel("No unlock data yet — wait for DDLC+ to finish loading, then press Refresh");

            for (int g = 0; g < unlockGroups.Count; g++)
            {
                UnlockGroup group = unlockGroups[g];
                GUILayout.BeginHorizontal();
                group.Open = GUILayout.Toggle(group.Open, (group.Open ? "−  " : "+  ") + group.Name, GUI.skin.button, GUILayout.ExpandWidth(true), GUILayout.Height(28f));
                GUILayout.Label(group.Done + " / " + group.Infos.Count, GUILayout.Width(58f));
                if (GUILayout.Button("Unlock all", GUILayout.Width(86f), GUILayout.Height(28f))) CompleteGroup(g);
                if (ConfirmGate.Button("ureset-" + g, "Reset all", GUILayout.Width(82f), GUILayout.Height(28f))) ResetGroup(g);
                GUILayout.EndHorizontal();

                if (!group.Open) continue;
                for (int i = 0; i < group.Infos.Count; i++)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Space(16f);
                    GUILayout.Label(group.Titles[i], GUILayout.ExpandWidth(true));
                    bool done = i < group.States.Count && group.States[i];
                    GUILayout.Label((done ? "unlocked" : "locked") + (group.Ignored[i] ? "*" : ""), GUILayout.Width(72f));
                    if (GUILayout.Button("Unlock", GUILayout.Width(68f), GUILayout.Height(24f))) CompleteEntry(g, i);
                    if (ConfirmGate.Button("ureset-" + g + "-" + i, "Reset", GUILayout.Width(64f), GUILayout.Height(24f))) ResetEntry(g, i);
                    GUILayout.EndHorizontal();
                }
            }
            MenuTheme.EndCard();
        }

        private int CompleteInfos(UnlockSystem system, List<object> infos, out int failed)
        {
            failed = 0;
            MethodInfo complete = FindMethod(typeof(UnlockSystem), "UnlockCompleted");
            if (complete == null) { failed = infos.Count; return 0; }
            int ok = 0;
            for (int i = 0; i < infos.Count; i++)
            {
                try
                {
                    complete.Invoke(system, new object[] { infos[i] });
                    ok++;
                }
                catch (Exception ex)
                {
                    failed++;
                    Debug.LogWarning("[DDLCPlusDevMenu] UnlockCompleted failed: " + ex.GetBaseException().Message);
                }
            }
            return ok;
        }

        private List<object> PendingIn(UnlockSystem system, UnlockGroup group)
        {
            var pending = new List<object>();
            for (int i = 0; i < group.Infos.Count; i++)
                if (!IsUnlockDone(system, group.Ids[i], group.Infos[i]))
                    pending.Add(group.Infos[i]);
            return pending;
        }

        private void SaveLauncherProgress()
        {
            try
            {
                RenpyLauncher.LauncherMain launcher = FindLauncher();
                if (launcher != null) launcher.TriggerLauncherSave();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DDLCPlusDevMenu] TriggerLauncherSave failed: " + ex.Message);
            }
        }

        // Replaces the old version, which re-completed entries that were already done and
        // could push the completion counter past 100%.
        public void UnlockAllContent()
        {
            Run("unlock all", delegate
            {
                UnlockSystem system = UnlockSystem.Instance;
                if (system == null) { consoleOutput = "UnlockSystem is not initialized yet."; return; }
                if (!CanTellUnlockState()) { consoleOutput = "Cannot tell which unlocks are already done (HasUnlocked not found); refusing to bulk-unlock. Use 'Dump unlock system'."; return; }
                if (!BuildUnlockGroups()) { consoleOutput = "UnlockSystem layout not recognised. Use 'Dump unlock system'."; return; }

                var pending = new List<object>();
                for (int g = 0; g < unlockGroups.Count; g++)
                    pending.AddRange(PendingIn(system, unlockGroups[g]));
                int failed;
                int ok = CompleteInfos(system, pending, out failed);
                SaveLauncherProgress();
                BuildUnlockGroups();
                consoleOutput = "Unlocked " + ok + " new entries" + (failed > 0 ? " (" + failed + " failed, see log)." : ".");
                EventLog.Add("unlock", consoleOutput);
            });
        }

        public void CompleteGroup(int index)
        {
            Run("unlock category", delegate
            {
                UnlockSystem system = UnlockSystem.Instance;
                if (system == null || index < 0 || index >= unlockGroups.Count) { consoleOutput = "Unlock list is not ready; press Refresh."; return; }
                if (!CanTellUnlockState()) { consoleOutput = "Cannot tell which unlocks are already done; refusing."; return; }
                UnlockGroup group = unlockGroups[index];
                List<object> pending = PendingIn(system, group);
                int failed;
                int ok = CompleteInfos(system, pending, out failed);
                string name = group.Name;
                SaveLauncherProgress();
                BuildUnlockGroups();
                consoleOutput = name + ": unlocked " + ok + " new entries" + (failed > 0 ? " (" + failed + " failed)." : ".");
                EventLog.Add("unlock", consoleOutput);
            });
        }

        private double CurrentPercent(UnlockSystem system)
        {
            // UnlockSystem.UnlockedPercentage is always on a 0..100 scale.
            return Convert.ToDouble(system.UnlockedPercentage);
        }

        public void SetCompletionPercent(string text)
        {
            Run("set completion", delegate
            {
                double target;
                if (!double.TryParse((text ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out target))
                {
                    consoleOutput = "Percentage must be a number.";
                    return;
                }
                target = Math.Max(0.0, Math.Min(100.0, target));

                UnlockSystem system = UnlockSystem.Instance;
                if (system == null) { consoleOutput = "UnlockSystem is not initialized yet."; return; }
                if (!CanTellUnlockState()) { consoleOutput = "Cannot tell which unlocks are done; refusing."; return; }
                if (!BuildUnlockGroups()) { consoleOutput = "UnlockSystem layout not recognised."; return; }

                // Only unlock entries that actually count toward UnlockedPercentage (!IgnoreInCompletion).
                var pending = new List<object>();
                for (int g = 0; g < unlockGroups.Count; g++)
                {
                    UnlockGroup group = unlockGroups[g];
                    for (int i = 0; i < group.Infos.Count; i++)
                    {
                        if (group.Ignored[i]) continue;
                        if (!IsUnlockDone(system, group.Ids[i], group.Infos[i]))
                            pending.Add(group.Infos[i]);
                    }
                }

                MethodInfo complete = FindMethod(typeof(UnlockSystem), "UnlockCompleted");
                if (complete == null) { consoleOutput = "UnlockCompleted not found."; return; }

                double before = CurrentPercent(system);
                int done = 0;
                for (int i = 0; i < pending.Count && CurrentPercent(system) + 0.0001 < target; i++)
                {
                    try { complete.Invoke(system, new object[] { pending[i] }); done++; }
                    catch (Exception ex) { Debug.LogWarning("[DDLCPlusDevMenu] UnlockCompleted failed: " + ex.GetBaseException().Message); }
                }
                SaveLauncherProgress();
                BuildUnlockGroups();
                consoleOutput = "Completion " + before.ToString("0.0", CultureInfo.InvariantCulture) + "% -> " +
                    CurrentPercent(system).ToString("0.0", CultureInfo.InvariantCulture) + "% (" + done + " counted entries unlocked).";
                EventLog.Add("unlock", consoleOutput);
            });
        }

        // ------------------------------------------------------------ overlay

        public string OverlayInfo()
        {
            var sb = new StringBuilder();
            sb.AppendLine("labels " + labels.Count + "   flags " + flags.Count + "   last jump: " + (lastJump.Length == 0 ? "-" : lastJump));
            if (main != null)
            {
                sb.AppendLine("startOnLabel " + MemberText(main, "startOnLabel") +
                    "   poemGameResults " + MemberText(main, "poemGameResults") +
                    "   playthroughOverride " + MemberText(main, "playthroughOverride"));
                string inPoem = "?";
                try
                {
                    MethodInfo m = FindMethod(main.GetType(), "IsInPoetryGame");
                    if (m != null && m.GetParameters().Length == 0)
                        inPoem = Convert.ToString(m.Invoke(main, null), CultureInfo.InvariantCulture);
                }
                catch (Exception) { }
                sb.AppendLine("in poem game: " + inPoem + "   " + (IsPoetryGameActive() ? PoemStatus() : ""));
            }
            else
                sb.AppendLine("RenpyMainBase not active");
            List<string> recent = EventLog.Recent(4);
            for (int i = 0; i < recent.Count; i++)
                sb.AppendLine(recent[i]);
            return sb.ToString();
        }

        // ------------------------------------------------------------ new diagnostics

        private void WriteDump(string fileName, string text)
        {
            string path = Path.Combine(DataDirectory, fileName);
            File.WriteAllText(path, text);
            consoleOutput = "Wrote " + path;
        }

        public void ExportFlags()
        {
            Run("export flags", delegate
            {
                if (!EnsureMain()) return;
                var context = main.GetExecutionContext();
                if (context == null) { consoleOutput = "No active Ren'Py execution context."; return; }
                FieldInfo f = FindField(context.GetType(), "m_ExecutionVariables");
                IDictionary map = f == null ? null : f.GetValue(context) as IDictionary;
                if (map == null) { consoleOutput = "Could not read execution variables."; return; }
                var lines = new List<string>();
                foreach (DictionaryEntry e in map)
                    lines.Add(Convert.ToString(e.Key, CultureInfo.InvariantCulture) + " = " + Inspect.Summary(e.Value));
                lines.Sort(StringComparer.OrdinalIgnoreCase);
                WriteDump("flags.txt", string.Join("\r\n", lines.ToArray()));
                consoleOutput = "Wrote " + lines.Count + " variables to " + Path.Combine(DataDirectory, "flags.txt");
            });
        }

        public void ExportMethods()
        {
            Run("export methods", delegate
            {
                if (!EnsureMain()) return;
                var sb = new StringBuilder();
                FieldInfo mf = FindField(main.GetType(), "methods");
                IEnumerable methods = mf == null ? null : mf.GetValue(main) as IEnumerable;
                sb.AppendLine("== Ren'Py python functions (RenpyMainBase.methods)");
                if (methods != null) foreach (object m in methods) sb.AppendLine(Convert.ToString(m, CultureInfo.InvariantCulture));
                FieldInfo pf = FindField(main.GetType(), "paramActions");
                IDictionary actions = pf == null ? null : pf.GetValue(main) as IDictionary;
                sb.AppendLine("== Registered events (RenpyMainBase.paramActions)");
                if (actions != null) foreach (DictionaryEntry e in actions) sb.AppendLine(Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                WriteDump("methods.txt", sb.ToString());
            });
        }

        public void DumpUnlockDetails()
        {
            Run("dump unlock details", delegate
            {
                UnlockSystem system = UnlockSystem.Instance;
                if (system == null) { consoleOutput = "UnlockSystem is not initialized yet."; return; }
                var sb = new StringBuilder();
                IDictionary all = UnlockMap(system);
                sb.AppendLine("== m_Unlocks (id -> info)");
                if (all != null)
                    foreach (DictionaryEntry e in all)
                        sb.AppendLine(Convert.ToString(e.Key, CultureInfo.InvariantCulture) + " : " + Inspect.Summary(e.Value));

                FieldInfo tf = FindField(typeof(UnlockSystem), "m_UnlocksByType");
                IDictionary byType = tf == null ? null : tf.GetValue(system) as IDictionary;
                sb.AppendLine("== UnlockType values and entry counts");
                if (byType != null)
                {
                    Type keyType = byType.GetType().GetGenericArguments()[0];
                    sb.AppendLine("enum " + keyType.FullName + ": " + string.Join(", ", Enum.GetNames(keyType)));
                    foreach (DictionaryEntry e in byType)
                    {
                        IList l = e.Value as IList;
                        sb.AppendLine(Convert.ToString(e.Key, CultureInfo.InvariantCulture) + " = " + (l == null ? 0 : l.Count));
                    }
                }

                FieldInfo cf = FindField(typeof(UnlockSystem), "m_UnlocksByContext");
                IDictionary byContext = cf == null ? null : cf.GetValue(system) as IDictionary;
                sb.AppendLine("== UnlockContext values and entry counts");
                if (byContext != null)
                    foreach (DictionaryEntry e in byContext)
                    {
                        IList l = e.Value as IList;
                        sb.AppendLine(Convert.ToString(e.Key, CultureInfo.InvariantCulture) + " = " + (l == null ? 0 : l.Count));
                    }

                sb.AppendLine("== m_UnlockProgress (first entries)");
                Inspect.Describe(GetMember(system, "m_UnlockProgress"), 3, sb, "");
                sb.AppendLine("== m_UnlockProgressDataProvider");
                Inspect.Describe(GetMember(system, "m_UnlockProgressDataProvider"), 3, sb, "");
                WriteDump("unlock_details.txt", sb.ToString());
            });
        }

        public void DumpLabelTypes()
        {
            Run("dump label types", delegate
            {
                if (!EnsureMain() || main.Blocks == null) return;
                FieldInfo f = FindField(main.Blocks.GetType(), "blocks");
                IDictionary map = f == null ? null : f.GetValue(main.Blocks) as IDictionary;
                if (map == null) { consoleOutput = "Could not read the label table."; return; }
                var counts = new Dictionary<string, int>();
                var lines = new List<string>();
                foreach (DictionaryEntry e in map)
                {
                    string type = e.Value == null ? "null" : e.Value.GetType().FullName;
                    int n;
                    counts.TryGetValue(type, out n);
                    counts[type] = n + 1;
                    lines.Add(Convert.ToString(e.Key, CultureInfo.InvariantCulture) + "\t" + type);
                }
                lines.Sort(StringComparer.OrdinalIgnoreCase);
                var sb = new StringBuilder();
                sb.AppendLine("== counts by value type");
                foreach (KeyValuePair<string, int> pair in counts) sb.AppendLine(pair.Value + "  " + pair.Key);
                sb.AppendLine("== label<TAB>type");
                sb.Append(string.Join("\r\n", lines.ToArray()));
                WriteDump("label_types.txt", sb.ToString());
            });
        }

        public void DumpPoemWords()
        {
            Run("dump poem words", delegate
            {
                poetry = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
                if (poetry == null) { consoleOutput = "Start a poem game first."; return; }
                var sb = new StringBuilder();
                sb.AppendLine("== PoetryWords");
                Inspect.Describe(GetMember(poetry, "PoetryWords"), 3, sb, "");
                sb.AppendLine("== WordSelectionList (words on the current page)");
                Inspect.Describe(GetMember(poetry, "WordSelectionList"), 3, sb, "");
                sb.AppendLine("== m_SelectedWords");
                Inspect.Describe(GetMember(poetry, "m_SelectedWords"), 2, sb, "");
                WriteDump("poem_words.txt", sb.ToString());
            });
        }
    }
}
