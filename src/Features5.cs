using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using RenpyParser;
using RenPyParser.AssetManagement;
using RenPyParser.Images;
using RenPyParser.Screens.Invert;
using RenPyParser.Screens.Tear;
using RenPyParser.VGPrompter.DataHolders;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    internal sealed class CatalogEntry
    {
        public string Kind;   // show | hide | scene | other
        public string Text;
        public string Label;  // script label the instruction was found in
        public string Image;  // image name for show/hide
        public object Line;   // the game's own instruction object
    }

    internal sealed class PendingHide
    {
        public float At;
        public CatalogEntry Entry;
    }

    // Batch 5: replay the game's own show/hide/scene instructions (blood, glitch sprites, vignette, noise,
    // ghost faces ...) through RenpyMainBase.OnShow / OnHide / OnScene, the handlers the script engine uses.
    internal sealed partial class DDLCPlusRuntime
    {
        private readonly List<CatalogEntry> effectCatalog = new List<CatalogEntry>();
        private readonly List<CatalogEntry> effectView = new List<CatalogEntry>();
        private readonly List<string> effectLines = new List<string>();
        private readonly List<CatalogEntry> effectShown = new List<CatalogEntry>();
        private readonly List<PendingHide> effectHides = new List<PendingHide>();
        private string effectFilter = "glitch";
        private string effectStatus = "Press Build catalog once the story has loaded.";
        private string effectPlaySeconds = "2";
        private string effectBuiltFilter = null;
        private bool effectBuiltLike = true;
        private int effectBuiltCount = -1;
        private bool effectEffectLike = true;
        private bool effectViewActive;
        private int effectSelected = -1;
        private Vector2 effectScroll;

        private static readonly Regex EffectWords = new Regex(
            "glitch|tear|invert|static|vignette|scare|blood|bsod|blur|shake|eyes|flash|dizzy|faint|noise|stab|ghost|mask|flicker|corrupt|distort|sticker|zoom|vein",
            RegexOptions.IgnoreCase);

        public Camera GameCamera
        {
            get
            {
                if (main != null && main.Camera != null) return main.Camera;
                return Camera.main;
            }
        }

        private static IList BlockContents(object block)
        {
            IList contents = GetMember(block, "Contents") as IList;
            if (contents != null) return contents;
            FieldInfo backing = FindField(block.GetType(), "<Contents>k__BackingField");
            return backing == null ? null : backing.GetValue(block) as IList;
        }

        // Ensures assets from the permanently-loaded bundles (all 4 girls, bg, cg, gui) are
        // registered in the current label's LabelAssetBundleDependencies so ShowAllGirls and
        // character remixes never fail with "No Asset Bundle could be determined".
        private void EnsurePermanentCharacterAssets()
        {
            try
            {
                if (!Renpy.IsInitialized()) return;
                ActiveLabelAssetBundles res = Renpy.Resources as ActiveLabelAssetBundles;
                if (res == null || !res.HasLabelAssetBundleLoaded) return;

                LabelAssetBundleDependencies curDeps = GetMember(res, "LabelAssetBundle") as LabelAssetBundleDependencies;
                ActiveAssetBundles activeBundles = GetMember(res, "m_ActiveAssetBundles") as ActiveAssetBundles;
                IDictionary loadedMap = activeBundles == null ? null : GetMember(activeBundles, "m_ActiveAssetBundles") as IDictionary;
                if (curDeps == null || loadedMap == null) return;

                string[] perm = { "sayori", "natsuki", "yuri", "monika", "bg", "cg", "gui" };
                for (int p = 0; p < perm.Length; p++)
                {
                    string bundleName = perm[p];
                    if (!loadedMap.Contains(bundleName)) continue;
                    AssetBundle ab = loadedMap[bundleName] as AssetBundle;
                    if (ab == null) continue;
                    string[] assetPaths = ab.GetAllAssetNames();
                    if (assetPaths == null) continue;
                    for (int i = 0; i < assetPaths.Length; i++)
                    {
                        string fullPath = assetPaths[i];
                        string shortName = Path.GetFileNameWithoutExtension(fullPath);
                        if (string.IsNullOrEmpty(shortName)) continue;
                        string existing;
                        if (!curDeps.TryGetBundle(shortName, out existing))
                            curDeps.AddAsset(shortName, bundleName, fullPath);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DDLCPlusDevMenu] EnsurePermanentCharacterAssets failed: " + ex.Message);
            }
        }

        // Merges asset->bundle mappings from a donor script label into the active LabelAssetBundle
        // (loading any missing bundle without unloading the current scene's bundles) so replaying
        // an effect from another chapter actually loads its sprites.
        private void EnsureAssetsForLabel(string donorLabel)
        {
            EnsurePermanentCharacterAssets();
            if (string.IsNullOrEmpty(donorLabel)) return;
            try
            {
                if (!Renpy.IsInitialized()) return;
                ActiveLabelAssetBundles res = Renpy.Resources as ActiveLabelAssetBundles;
                if (res == null || !res.HasLabelAssetBundleLoaded || string.Equals(res.ActiveLabel, donorLabel, StringComparison.Ordinal))
                    return;

                var known = GetMember(res, "m_KnownLabelAssetBundles") as HashSet<string>;
                if (known == null || !known.Contains(donorLabel)) return;

                LabelAssetBundleDependencies curDeps = GetMember(res, "LabelAssetBundle") as LabelAssetBundleDependencies;
                ActiveAssetBundles activeBundles = GetMember(res, "m_ActiveAssetBundles") as ActiveAssetBundles;
                IDictionary loadedMap = activeBundles == null ? null : GetMember(activeBundles, "m_ActiveAssetBundles") as IDictionary;
                object activeTracker = activeBundles == null ? null : GetMember(activeBundles, "m_ActiveBundles");
                MethodInfo forceAdd = activeTracker == null ? null : FindMethod(activeTracker.GetType(), "ForceAdd");
                if (curDeps == null || loadedMap == null) return;

                AssetBundle tempLabelBundle = null;
                try
                {
                    tempLabelBundle = ActiveAssetBundles.PerformLoadBundle("label " + donorLabel);
                    if (tempLabelBundle == null) return;
                    LabelAssetBundleDependencies[] allDeps = tempLabelBundle.LoadAllAssets<LabelAssetBundleDependencies>();
                    if (allDeps == null || allDeps.Length == 0 || allDeps[0] == null) return;

                    IDictionary donorMap = GetMember(allDeps[0], "m_AssetsToBundles") as IDictionary;
                    if (donorMap == null) return;

                    foreach (DictionaryEntry e in donorMap)
                    {
                        string assetKey = e.Key as string;
                        Tuple<string, string> pair = e.Value as Tuple<string, string>;
                        if (string.IsNullOrEmpty(assetKey) || pair == null) continue;
                        string bundleName = pair.Item1;
                        string fullPath = pair.Item2;
                        if (!loadedMap.Contains(bundleName))
                        {
                            try
                            {
                                AssetBundle loaded = ActiveAssetBundles.PerformLoadBundle(bundleName);
                                if (loaded != null)
                                {
                                    loadedMap[bundleName] = loaded;
                                    if (forceAdd != null) forceAdd.Invoke(activeTracker, new object[] { bundleName });
                                }
                            }
                            catch (Exception) { continue; }
                        }
                        string existing;
                        if (!curDeps.TryGetBundle(assetKey, out existing))
                            curDeps.AddAsset(assetKey, bundleName, fullPath);
                    }
                }
                finally
                {
                    if (tempLabelBundle != null) tempLabelBundle.Unload(true);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DDLCPlusDevMenu] EnsureAssetsForLabel(" + donorLabel + ") failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------ catalog

        private CatalogEntry MakeCatalogEntry(string type, object line, string label)
        {
            if (type == "RenpyShow")
            {
                Show show = GetMember(line, "show") as Show;
                string text = MemberText(line, "ShowData");
                if (text == "?" || text.Length == 0)
                {
                    if (show == null) return null;
                    text = "show " + show.AssetName;
                }
                return new CatalogEntry { Kind = "show", Text = text, Label = label, Line = line, Image = show == null ? "" : (show.Name ?? show.ImageName ?? "") };
            }
            if (type == "RenpyHide")
            {
                Hide hide = GetMember(line, "hide") as Hide;
                string text = MemberText(line, "HideData");
                if (text == "?" || text.Length == 0)
                {
                    if (hide == null) return null;
                    text = "hide " + hide.Name;
                }
                return new CatalogEntry { Kind = "hide", Text = text, Label = label, Line = line, Image = hide == null ? "" : (hide.Name ?? "") };
            }
            if (type == "RenpyScene")
            {
                RenpyParser.Scene scene = GetMember(line, "scene") as RenpyParser.Scene;
                string text = MemberText(line, "SceneData");
                if (text == "?" || text.Length == 0)
                {
                    if (scene == null) return null;
                    text = "scene " + scene.AssetName;
                }
                return new CatalogEntry { Kind = "scene", Text = text, Label = label, Line = line, Image = scene == null ? "" : (scene.Layer ?? "bg") };
            }
            return null;
        }

        public void BuildEffectCatalog()
        {
            Run("effect catalog", delegate
            {
                if (!EnsureMain()) return;
                IDictionary blocks = BlocksMap();
                if (blocks == null) { consoleOutput = "Could not read the script blocks."; return; }

                effectCatalog.Clear();
                effectBuiltCount = -1;
                var seen = new HashSet<string>();
                var typeCounts = new Dictionary<string, int>();
                int blocksRead = 0;

                foreach (DictionaryEntry e in blocks)
                {
                    if (e.Value == null) continue;
                    IList contents = BlockContents(e.Value);
                    if (contents == null) continue;
                    blocksRead++;
                    string label = Convert.ToString(e.Key, CultureInfo.InvariantCulture);
                    for (int i = 0; i < contents.Count; i++)
                    {
                        object line = contents[i];
                        if (line == null) continue;
                        string type = line.GetType().Name;
                        int n;
                        typeCounts.TryGetValue(type, out n);
                        typeCounts[type] = n + 1;

                        CatalogEntry entry = MakeCatalogEntry(type, line, label);
                        if (entry != null && seen.Add(entry.Kind + "|" + entry.Text))
                            effectCatalog.Add(entry);
                    }
                }
                effectCatalog.Sort(delegate (CatalogEntry a, CatalogEntry b) { return string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase); });

                // Which instruction types exist is useful to know for the next round of features.
                var sb = new StringBuilder();
                foreach (KeyValuePair<string, int> pair in typeCounts) sb.AppendLine(pair.Value + "  " + pair.Key);
                File.WriteAllText(Path.Combine(DataDirectory, "effect_line_types.txt"), sb.ToString());

                int shows = 0, hides = 0, scenes = 0;
                for (int i = 0; i < effectCatalog.Count; i++)
                {
                    string kind = effectCatalog[i].Kind;
                    if (kind == "show") shows++; else if (kind == "hide") hides++; else if (kind == "scene") scenes++;
                }
                effectStatus = "Catalog: " + shows + " show, " + hides + " hide, " + scenes + " scene instructions from " + blocksRead + " blocks.";
                consoleOutput = effectStatus;
            });
        }

        private void RebuildEffectView()
        {
            string filter = (effectFilter ?? "").Trim();
            if (effectBuiltFilter == filter && effectBuiltLike == effectEffectLike && effectBuiltCount == effectCatalog.Count) return;
            effectBuiltFilter = filter;
            effectBuiltLike = effectEffectLike;
            effectBuiltCount = effectCatalog.Count;
            effectView.Clear();
            effectLines.Clear();
            effectSelected = -1;
            for (int i = 0; i < effectCatalog.Count && effectView.Count < 1500; i++)
            {
                CatalogEntry entry = effectCatalog[i];
                if (effectEffectLike && !EffectWords.IsMatch(entry.Text)) continue;
                if (filter.Length > 0 && entry.Text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                effectView.Add(entry);
                effectLines.Add("[" + entry.Kind + "]  " + entry.Text + "     <" + entry.Label + ">");
            }
        }

        private void TickEffectCatalog()
        {
            float now = Time.unscaledTime;
            for (int i = effectHides.Count - 1; i >= 0; i--)
            {
                if (now < effectHides[i].At) continue;
                CatalogEntry entry = effectHides[i].Entry;
                effectHides.RemoveAt(i);
                try { DoHideImage(entry); } catch (Exception) { }
            }
            if (effectViewActive)
            {
                effectViewActive = false;
                RebuildEffectView();
            }
        }

        // ------------------------------------------------------------ replay

        private void DoHideImage(CatalogEntry shown)
        {
            if (main == null || string.IsNullOrEmpty(shown.Image)) return;

            // Prefer a real 'hide' instruction for the same image from the script.
            for (int i = 0; i < effectCatalog.Count; i++)
            {
                CatalogEntry c = effectCatalog[i];
                if (c.Kind == "hide" && c.Image == shown.Image)
                {
                    Hide existing = GetMember(c.Line, "hide") as Hide;
                    if (existing != null)
                    {
                        main.Hide(existing);
                        return;
                    }
                }
            }

            // None recorded: construct a Hide directly (Hide has no parameterless constructor).
            main.Hide(new Hide(shown.Image, false));
        }

        private void PlaySceneInstruction(RenpyParser.Scene scene)
        {
            RenpyScriptExecution exec = GetMember(main, "scriptExecution") as RenpyScriptExecution;
            RenpyExecutionContext ctx = GetRootExecutionContext();
            if (exec == null || ctx == null)
            {
                consoleOutput = "Script execution engine is not active.";
                return;
            }

            // Replicate RenpyScriptExecution.HandleWith Scene path (OnScene + fetch layer + ATL Image block).
            Renpy.Images.OnScene(scene);
            ActiveImage layerImage = main.OnFetchImage(scene.Layer);
            if (layerImage == null) return;
            layerImage.Transform.Initialize(ctx);

            string assetLabel = (scene.AssetName ?? "").Trim();
            ValueTuple<RenpyBlock, int> blockTuple;
            if (!ctx.script.TryResolveLabel(assetLabel, out blockTuple))
            {
                consoleOutput = "Scene asset block '" + assetLabel + "' was not found.";
                return;
            }

            MethodInfo runAtl = FindMethod(exec.GetType(), "RunATLBlockOnNewContext");
            if (runAtl != null)
            {
                runAtl.Invoke(exec, new object[]
                {
                    blockTuple,
                    RenpyCallParameter.Empty,
                    RenpyScriptExecution.ATLBlockType.Image,
                    ctx,
                    1,
                    layerImage,
                    false,
                    false,
                    false,
                    null
                });
            }
        }

        public void TriggerNativeTearScreen()
        {
            Run("native tear screen", delegate
            {
                if (!EnsureMain()) return;
                RenpyScreenManager sm = main.screenManager ?? RenpyScreenManager.Instance;
                if (sm == null) { consoleOutput = "ScreenManager not active."; return; }
                RenpyTearScreenUI tear = sm.GetScreen<RenpyTearScreenUI>(RenpyScreenID.TearScreen);
                if (tear == null) { consoleOutput = "RenpyTearScreenUI not found."; return; }
                tear.SetDependencies();
                tear.Setup(20, 1f, 1f, -30, 30);
                sm.RequestShowScreen(RenpyScreenID.TearScreen);
                consoleOutput = "Started DDLC+'s native Tear screen effect (F11 or Stop to hide).";
                EventLog.Add("effect", consoleOutput);
            });
        }

        public void TriggerNativeInvertScreen(bool allowFlashing)
        {
            Run("native invert screen", delegate
            {
                if (!allowFlashing)
                {
                    consoleOutput = "Native Invert screen was refused because flashing effects are disabled.";
                    return;
                }
                if (!EnsureMain()) return;
                RenpyScreenManager sm = main.screenManager ?? RenpyScreenManager.Instance;
                if (sm == null) { consoleOutput = "ScreenManager not active."; return; }
                RenpyInvertScreenUI inv = sm.GetScreen<RenpyInvertScreenUI>(RenpyScreenID.InvertScreen);
                if (inv == null) { consoleOutput = "RenpyInvertScreenUI not found."; return; }
                inv.SetDependencies();
                inv.Setup(0.5f, 0f);
                sm.RequestShowScreen(RenpyScreenID.InvertScreen);
                consoleOutput = "Started DDLC+'s native Invert screen effect (0.5s).";
                EventLog.Add("effect", consoleOutput);
            });
        }

        public void StopNativeEffects()
        {
            ResetCustomCursor();
            ResetDialogueStyle();
            try
            {
                RenpyScreenManager sm = (main != null ? main.screenManager : null) ?? RenpyScreenManager.Instance;
                if (sm == null) return;
                if (sm.IsScreenShowing(RenpyScreenID.TearScreen))
                    sm.RequestHideScreen(RenpyScreenID.TearScreen);
                if (sm.IsScreenShowing(RenpyScreenID.InvertScreen))
                    sm.RequestHideScreen(RenpyScreenID.InvertScreen);
            }
            catch (Exception) { }
        }

        public void DrawNativeEffectsGUI(bool allowFlashing)
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("DDLC+ native shader screens");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Native screen tear", GUILayout.Height(28f))) TriggerNativeTearScreen();
            if (GUILayout.Button("Native screen invert (0.5s)", GUILayout.Height(28f))) TriggerNativeInvertScreen(allowFlashing);
            if (GUILayout.Button("Hide native screens", GUILayout.Height(28f))) { StopNativeEffects(); consoleOutput = "Hidden native tear/invert screens."; }
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();
        }

        public void PlayEffectEntry(CatalogEntry entry, float autoHideSeconds)
        {
            Run("play effect", delegate
            {
                if (!EnsureMain()) return;
                if (entry.Kind == "show")
                {
                    Show show = GetMember(entry.Line, "show") as Show;
                    if (show == null) { consoleOutput = "Show payload missing."; return; }
                    EnsureAssetsForLabel(entry.Label);
                    // main.Show runs RunShowInstruction (loads sprite asset + runs ATL transform),
                    // whereas OnShow only created an empty invisible GameObject.
                    main.Show(show);
                    effectShown.Add(entry);
                    if (autoHideSeconds > 0f)
                        effectHides.Add(new PendingHide { At = Time.unscaledTime + autoHideSeconds, Entry = entry });
                }
                else if (entry.Kind == "scene")
                {
                    RenpyParser.Scene scene = GetMember(entry.Line, "scene") as RenpyParser.Scene;
                    if (scene == null) { consoleOutput = "Scene payload missing."; return; }
                    EnsureAssetsForLabel(entry.Label);
                    PlaySceneInstruction(scene);
                }
                else if (entry.Kind == "hide")
                {
                    Hide hide = GetMember(entry.Line, "hide") as Hide;
                    if (hide == null) { consoleOutput = "Hide payload missing."; return; }
                    main.Hide(hide);
                }
                else
                {
                    consoleOutput = "Unsupported instruction kind: " + entry.Kind;
                    return;
                }
                consoleOutput = "Played: " + entry.Text + (autoHideSeconds > 0f && entry.Kind == "show" ? " (hides after " + autoHideSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s)" : "");
                EventLog.Add("effect", consoleOutput);
            });
        }

        public void HideEntryImage(CatalogEntry entry)
        {
            Run("hide image", delegate
            {
                if (!EnsureMain()) return;
                DoHideImage(entry);
                effectShown.Remove(entry);
                consoleOutput = "Hid image '" + entry.Image + "'.";
            });
        }

        public void HideShownEffects()
        {
            Run("hide shown effects", delegate
            {
                if (!EnsureMain()) return;
                StopNativeEffects();
                int count = 0;
                for (int i = effectShown.Count - 1; i >= 0; i--)
                {
                    try { DoHideImage(effectShown[i]); count++; } catch (Exception) { }
                }
                effectShown.Clear();
                effectHides.Clear();
                consoleOutput = "Hid " + count + " effect image(s) shown from this menu.";
            });
        }

        // Panic button: removes everything on the master layer, including character sprites.
        public void ClearSprites()
        {
            Run("clear sprites", delegate
            {
                if (!EnsureMain()) return;
                main.ClearMasterLayer();
                effectShown.Clear();
                effectHides.Clear();
                consoleOutput = "Cleared the master layer. The story will re-show sprites at the next scene.";
                EventLog.Add("effect", consoleOutput);
            });
        }

        // ------------------------------------------------------------ UI

        public void DrawEffectCatalogGUI()
        {
            effectViewActive = true;
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Script effect catalog (replayed from DDLC+ blocks)");
            MenuTheme.MutedLabel("Replays the game's real show, hide, and scene instructions with automatic cross-chapter bundle loading");

            GUILayout.BeginHorizontal();
            if (MenuTheme.PrimaryButton("Build catalog", GUILayout.Width(116f), GUILayout.Height(28f))) BuildEffectCatalog();
            GUILayout.Space(8f);
            effectEffectLike = GUILayout.Toggle(effectEffectLike, "Effect-like only", GUILayout.Width(124f));
            GUILayout.Label("Filter", GUILayout.Width(38f));
            effectFilter = GUILayout.TextField(effectFilter, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel(effectStatus);

            string[] chips = { "glitch", "blood", "static", "noise", "vignette", "eyes", "stab", "ghost", "mask", "scare", "dizzy", "bsod", "sticker", "" };
            GUILayout.BeginHorizontal();
            for (int i = 0; i < chips.Length; i++)
            {
                bool active = string.Equals(effectFilter ?? "", chips[i], StringComparison.OrdinalIgnoreCase);
                if (MenuTheme.ChipButton(chips[i].Length == 0 ? "All" : chips[i], active))
                    effectFilter = chips[i];
                if ((i + 1) % 7 == 0 && i < chips.Length - 1)
                {
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                }
            }
            GUILayout.EndHorizontal();

            RebuildEffectView();
            MenuTheme.MutedLabel(effectLines.Count + " matching instructions");
            string selectedLine = effectSelected >= 0 && effectSelected < effectLines.Count ? effectLines[effectSelected] : null;
            DrawVirtualList(effectLines, ref effectScroll, 184f, selectedLine, delegate (string line) { effectSelected = effectLines.IndexOf(line); });

            if (effectSelected >= 0 && effectSelected < effectView.Count)
            {
                CatalogEntry sel = effectView[effectSelected];
                GUILayout.Label("Selected: " + sel.Text);
                GUILayout.BeginHorizontal();
                if (MenuTheme.PrimaryButton("Play", GUILayout.Width(76f), GUILayout.Height(28f))) PlayEffectEntry(sel, 0f);
                GUILayout.Label("Auto-hide (s)", GUILayout.Width(86f));
                effectPlaySeconds = GUILayout.TextField(effectPlaySeconds, GUILayout.Width(44f));
                if (GUILayout.Button("Play & auto-hide", GUILayout.Width(132f), GUILayout.Height(28f)))
                {
                    float seconds;
                    float.TryParse((effectPlaySeconds ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);
                    PlayEffectEntry(sel, seconds > 0f ? seconds : 2f);
                }
                if (sel.Kind == "show" && GUILayout.Button("Hide image", GUILayout.Width(96f), GUILayout.Height(28f))) HideEntryImage(sel);
                GUILayout.EndHorizontal();
            }
            MenuTheme.EndCard();
        }
    }
}
