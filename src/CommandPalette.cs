using System;
using System.Collections.Generic;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    internal sealed class PaletteItem
    {
        public string Category;   // ACTION | TAB | SCENE | BG/CG | POSE
        public string Title;
        public string Subtitle;
        public string SearchText;
        public Action Execute;
    }

    // Global command-palette search across tabs, quick actions, loaded story scenes,
    // Composer backgrounds/CGs, and character sprite poses.
    internal sealed class CommandPalette
    {
        private static readonly string[] GirlKeys = { "sayori", "natsuki", "yuri", "monika" };
        private static readonly string[] GirlDisplay = { "Sayori", "Natsuki", "Yuri", "Monika" };

        private readonly List<PaletteItem> staticItems = new List<PaletteItem>();
        private readonly List<PaletteItem> cachedResults = new List<PaletteItem>();
        private DDLCPlusRuntime runtime;
        private string cachedQuery;
        private int cachedLabelCount = -1;
        private int cachedBgCount = -1;
        private Vector2 scroll;

        private struct ScoredItem
        {
            public int Score;
            public PaletteItem Item;
        }

        // Pure multi-token scorer: every space-separated query token must appear in title or searchText.
        // Exact > prefix > title match > keyword match. Returns 0 on non-match or empty query.
        public static int ScoreMatch(string query, string title, string searchText)
        {
            if (string.IsNullOrEmpty(query)) return 0;
            string trimmed = query.Trim();
            if (trimmed.Length == 0) return 0;

            string safeTitle = title ?? "";
            string safeExtra = searchText ?? "";
            string[] tokens = trimmed.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return 0;

            int score = 0;
            if (safeTitle.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                score += 1000;
            else if (safeTitle.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
                score += 450;
            else if (safeTitle.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
                score += 200;

            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i];
                int inTitle = safeTitle.IndexOf(tok, StringComparison.OrdinalIgnoreCase);
                int inExtra = safeExtra.IndexOf(tok, StringComparison.OrdinalIgnoreCase);
                if (inTitle < 0 && inExtra < 0) return 0;

                if (inTitle == 0) score += 160;
                else if (inTitle > 0) score += 110;
                else score += 45;
            }
            return score;
        }

        public void Configure(
            string[] tabNames,
            Action<int> selectTab,
            Action toggleTheme,
            Action reloadScene,
            Action stopAllEffects,
            DDLCPlusRuntime runtimeRef,
            ScreenEffects effects)
        {
            runtime = runtimeRef;
            staticItems.Clear();
            cachedQuery = null;

            if (tabNames != null && selectTab != null)
            {
                for (int i = 0; i < tabNames.Length; i++)
                {
                    int index = i;
                    string tabName = tabNames[i];
                    staticItems.Add(new PaletteItem
                    {
                        Category = "TAB",
                        Title = tabName,
                        Subtitle = "Open " + tabName + " tab",
                        SearchText = "tab section " + tabName,
                        Execute = delegate { selectTab(index); }
                    });
                }
            }

            if (runtime == null) return;

            AddAction("Go to Act 1", "Story jump to Act 1 (start)", "act1 story jump start sayori", delegate { runtime.JumpToStoryPart("act1"); });
            AddAction("Go to Act 2", "Story jump to Act 2 (glitches)", "act2 story jump ch10 ch20", delegate { runtime.JumpToStoryPart("act2"); });
            AddAction("Go to Act 3", "Story jump to Act 3 (Monika's room)", "act3 story jump ch30 monika room", delegate { runtime.JumpToStoryPart("act3"); });
            AddAction("Go to Act 4", "Story jump to Act 4 (epilogue)", "act4 story jump ch40", delegate { runtime.JumpToStoryPart("act4"); });
            AddAction("Jump to Credits", "Start credits sequence", "credits ending song", delegate { runtime.JumpToStoryPart("credits"); });
            AddAction("Jump to Random Scene", "Hard-jump to a random story scene", "random scene jump", delegate { runtime.JumpRandomScene(); });
            AddAction("Fix UI / State", "Repair stuck menus or hidden dialogue box", "fix ui repair softlock menu", delegate { runtime.FixUi(); });

            AddAction("Toggle Photo Mode (F7)", "Hide dialogue HUD & lock story progression", "photo mode screenshot hide hud f7 composer", delegate { runtime.TogglePhotoMode(); });
            AddAction("Toggle Skip-All Dialogue", "Rapidly advance dialogue lines", "skip all fast forward dialogue", delegate { runtime.ToggleSkipAll(); });
            AddAction("Toggle Free Camera", "Detach game camera (WASD/QE + RMB)", "free camera fly noclip", delegate { runtime.ToggleFreeCamera(); });

            AddAction("Perfect Poem: Sayori", "Win current poem for Sayori", "poem perfect sayori", delegate { runtime.PerfectPoem("sayori"); });
            AddAction("Perfect Poem: Natsuki", "Win current poem for Natsuki", "poem perfect natsuki", delegate { runtime.PerfectPoem("natsuki"); });
            AddAction("Perfect Poem: Yuri", "Win current poem for Yuri", "poem perfect yuri", delegate { runtime.PerfectPoem("yuri"); });
            AddAction("Trigger Poem Glitch Now", "Start Act 2 poem glitch transition", "poem glitch music sticker", delegate { runtime.TriggerPoemGlitchNow(); });
            AddAction("Finish Current Poem", "End poem minigame immediately", "poem finish end", delegate { runtime.EndCurrentPoem(); });

            AddAction("Show All 4 Girls", "Stage Sayori, Natsuki, Yuri, Monika (t41-t44)", "show all girls composer sprites", delegate { runtime.ShowAllGirls(true); });
            AddAction("Hide All 4 Girls", "Hide all four character sprites", "hide all girls composer sprites", delegate { runtime.ShowAllGirls(false); });
            AddAction("Clear Stage Sprites", "Remove all images on master layer", "clear stage sprites master", delegate { runtime.ClearSprites(); });

            AddAction("Native Screen Tear", "Trigger DDLC+'s native tear shader", "effect tear glitch native shader", delegate { runtime.TriggerNativeTearScreen(); });
            AddAction("Native Screen Invert", "Trigger DDLC+'s native invert shader (requires flashing)", "effect invert glitch native shader", delegate { runtime.TriggerNativeInvertScreen(effects != null && effects.AllowFlashing); });
            if (stopAllEffects != null)
                AddAction("Stop All Effects (F11)", "Clear every screen and native effect immediately", "stop effects panic f11", stopAllEffects);

            AddAction("Unlock All Collectibles", "Complete all DDLC+ unlocks & save launcher", "unlock all 100 completion collectibles gallery", delegate { runtime.UnlockAllContent(); });
            AddAction("Reveal All Desktop Files", "Unhide all virtual files & clear time locks", "desktop reveal files time lock secrets", delegate { runtime.RevealDesktopFiles(); });
            AddAction("Reset Desktop Clock", "Restore virtual desktop clock to system time", "desktop clock real time reset", delegate { runtime.ResetDesktopClock(); });
            AddAction("Default Desktop Wallpaper", "Reset virtual desktop wallpaper", "desktop wallpaper default", delegate { runtime.OpenDesktopApp("wallpaper"); });
            AddAction("Open Mail App", "Switch virtual desktop to Mail", "desktop open mail email", delegate { runtime.OpenDesktopApp("mail"); });
            AddAction("Open Files App", "Switch virtual desktop to Files", "desktop open files browser", delegate { runtime.OpenDesktopApp("files"); });
            AddAction("Open Music App", "Switch virtual desktop to Music / Jukebox", "desktop open music jukebox bgm", delegate { runtime.OpenDesktopApp("music"); });
            AddAction("Open Gallery App", "Switch virtual desktop to Gallery", "desktop open gallery cg art", delegate { runtime.OpenDesktopApp("gallery"); });
            AddAction("Open Settings App", "Switch virtual desktop to Settings", "desktop open settings", delegate { runtime.OpenDesktopApp("settings"); });
            AddAction("Open DDLC Story", "Launch DDLC from virtual desktop", "desktop open ddlc story launch", delegate { runtime.OpenDesktopApp("story"); });

            if (toggleTheme != null)
                AddAction("Switch Theme (Graphite / Paper)", "Toggle Obsidian Graphite dark and Warm Paper light themes", "theme dark light graphite paper pastel pink metaverse ui", toggleTheme);
            if (reloadScene != null)
                AddAction("Reload Current Scene (F10)", "Cleanly reload DDLC or active launcher app", "reload scene f10", reloadScene);
        }

        private void AddAction(string title, string subtitle, string keywords, Action execute)
        {
            staticItems.Add(new PaletteItem
            {
                Category = "ACTION",
                Title = title,
                Subtitle = subtitle,
                SearchText = subtitle + " " + keywords,
                Execute = execute
            });
        }

        public List<PaletteItem> Query(string query, int maxResults = 40)
        {
            string trimmed = (query ?? "").Trim();
            int labelCount = runtime != null ? runtime.LabelCount : 0;
            IList<ComposerBgEntry> bgs = runtime != null ? runtime.GetComposerBackgrounds() : null;
            int bgCount = bgs != null ? bgs.Count : 0;

            if (cachedQuery == trimmed && cachedLabelCount == labelCount && cachedBgCount == bgCount)
                return cachedResults;

            cachedQuery = trimmed;
            cachedLabelCount = labelCount;
            cachedBgCount = bgCount;
            cachedResults.Clear();
            if (trimmed.Length == 0) return cachedResults;

            var scored = new List<ScoredItem>();

            // 1. Static Tabs & Quick Actions (boosted slightly so direct actions surface first).
            for (int i = 0; i < staticItems.Count; i++)
            {
                PaletteItem item = staticItems[i];
                int s = ScoreMatch(trimmed, item.Title, item.SearchText);
                if (s > 0)
                    scored.Add(new ScoredItem { Score = s + (item.Category == "TAB" ? 80 : 60), Item = item });
            }

            if (runtime != null)
            {
                // 2. Story scenes (IsMainLabel).
                IList<string> scenes = runtime.GetMainLabels();
                for (int i = 0; i < scenes.Count; i++)
                {
                    string sceneLabel = scenes[i];
                    int s = ScoreMatch(trimmed, sceneLabel, "scene jump label");
                    if (s > 0)
                    {
                        string target = sceneLabel;
                        scored.Add(new ScoredItem
                        {
                            Score = s + 20,
                            Item = new PaletteItem
                            {
                                Category = "SCENE",
                                Title = target,
                                Subtitle = "Jump to story scene",
                                SearchText = target,
                                Execute = delegate { runtime.JumpScene(target); }
                            }
                        });
                    }
                }

                // 3. Composer Backgrounds & CGs.
                if (bgs != null)
                {
                    for (int i = 0; i < bgs.Count; i++)
                    {
                        ComposerBgEntry bg = bgs[i];
                        int s = ScoreMatch(trimmed, bg.Name, bg.Category == "bg" ? "background bg scene" : "cg background scene");
                        if (s > 0)
                        {
                            ComposerBgEntry capture = bg;
                            scored.Add(new ScoredItem
                            {
                                Score = s + 15,
                                Item = new PaletteItem
                                {
                                    Category = "BG/CG",
                                    Title = capture.Name,
                                    Subtitle = capture.Category == "bg" ? "Apply background" : "Apply base CG",
                                    SearchText = capture.Name,
                                    Execute = delegate { runtime.ApplyComposerBackground(capture); }
                                }
                            });
                        }
                    }
                }

                // 4. Character poses (only scan a girl when query references her or is 3+ chars to keep results crisp).
                string lower = trimmed.ToLowerInvariant();
                for (int g = 0; g < GirlKeys.Length; g++)
                {
                    bool mentionsGirl = lower.Contains(GirlKeys[g]) || (lower.Length >= 3 && GirlKeys[g].StartsWith(lower, StringComparison.Ordinal));
                    if (!mentionsGirl) continue;
                    IList<string> variants = runtime.GetGirlVariants(g);
                    int addedForGirl = 0;
                    for (int v = 0; v < variants.Count && addedForGirl < 20; v++)
                    {
                        string variant = variants[v];
                        string fullTitle = GirlKeys[g] + " " + variant;
                        int s = ScoreMatch(trimmed, fullTitle, "pose sprite stage " + GirlDisplay[g]);
                        if (s > 0)
                        {
                            int girlIdx = g;
                            string varCap = variant;
                            scored.Add(new ScoredItem
                            {
                                Score = s,
                                Item = new PaletteItem
                                {
                                    Category = "POSE",
                                    Title = fullTitle,
                                    Subtitle = "Stage " + GirlDisplay[girlIdx] + " at " + runtime.SelectedComposerTransform,
                                    SearchText = fullTitle,
                                    Execute = delegate { runtime.ShowComposerGirl(girlIdx, varCap, runtime.SelectedComposerTransform, 2); }
                                }
                            });
                            addedForGirl++;
                        }
                    }
                }
            }

            scored.Sort(delegate (ScoredItem a, ScoredItem b)
            {
                int cmp = b.Score.CompareTo(a.Score);
                return cmp != 0 ? cmp : string.Compare(a.Item.Title, b.Item.Title, StringComparison.OrdinalIgnoreCase);
            });

            int limit = Math.Min(maxResults, scored.Count);
            for (int i = 0; i < limit; i++)
                cachedResults.Add(scored[i].Item);
            return cachedResults;
        }

        public void DrawResults(string query, Action onClear)
        {
            List<PaletteItem> items = Query(query, 40);
            MenuTheme theme = MenuTheme.Current;

            MenuTheme.BeginCard();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search results for \"" + (query ?? "").Trim() + "\" (" + items.Count + ")", theme != null ? theme.SectionHeaderStyle : GUI.skin.label);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Clear", GUILayout.Width(68f), GUILayout.Height(28f)))
            {
                if (onClear != null) onClear();
            }
            GUILayout.EndHorizontal();

            if (items.Count == 0)
            {
                MenuTheme.MutedLabel("No matching actions, tabs, scenes, backgrounds, or poses — try 'act 3', 'photo', 'monika 1a', 'bg club', or 'clock'");
                MenuTheme.EndCard();
                return;
            }

            PaletteItem clicked = null;
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(true));
            for (int i = 0; i < items.Count; i++)
            {
                PaletteItem item = items[i];
                GUILayout.BeginHorizontal();
                GUILayout.Label(item.Category, theme != null ? theme.PaletteCategoryBadge : GUI.skin.box);
                string label = string.IsNullOrEmpty(item.Subtitle)
                    ? item.Title
                    : item.Title + "   —   " + item.Subtitle;
                if (GUILayout.Button(label, theme != null ? theme.VirtualRow : GUI.skin.button, GUILayout.Height(28f), GUILayout.ExpandWidth(true)))
                    clicked = item;
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
            MenuTheme.EndCard();

            if (clicked != null)
            {
                if (clicked.Execute != null) clicked.Execute();
                if (onClear != null) onClear();
            }
        }
    }
}
