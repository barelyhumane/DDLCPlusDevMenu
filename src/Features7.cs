using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using RenpyParser;
using RenPyParser.AssetManagement;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    internal sealed class ComposerBgEntry
    {
        public string Name;
        public string Category; // "bg" | "cg"
        public RenpyParser.Scene Scene;
        public string DonorLabel;
    }

    // Batch 7: Scene & Sprite Composer + Photo Mode.
    // Lets the user stage any of the 4 girls with any loaded pose/expression and transform preset,
    // swap any complete background or base CG (with cross-chapter donor bundle loading), and pin
    // DDLC+'s dialogue HUD hidden in Photo Mode (F7).
    internal sealed partial class DDLCPlusRuntime
    {
        private static readonly string[] TransformPrefixes = { "t", "f", "l", "i", "h", "s" };
        private static readonly string[] TransformPrefixNames = { "Standard (t)", "Focus (f)", "Slide (l)", "Instant (i)", "Hop (h)", "Sink (s)" };
        private static readonly string[] TransformSlots = { "11", "21", "22", "31", "32", "33", "41", "42", "43", "44" };
        private static readonly string[] StandaloneTransforms = { "hop", "dip", "sink", "left", "center", "right", "truecenter" };

        private static readonly Regex PartialCutoutPattern = new Regex(
            @"(?:_original|_locked|_clearall|_exp\d*|\bexp\d*|_dust\d*|_details|_cake|_nochoc|_zoom|_wiggle.*|_start|_early|_t)$|^cgfade$|^cg_in|^reveal_cg_|^monika_bg_highlight$",
            RegexOptions.IgnoreCase);

        private static readonly Regex BaseCgPattern = new Regex(
            @"^(?:s_cg|n_cg|y_cg|credits_cg|pluscredits_cg|s_kill_bg|mask_child|y_kill)",
            RegexOptions.IgnoreCase);

        private readonly List<string>[] composerVariants =
        {
            new List<string>(),
            new List<string>(),
            new List<string>(),
            new List<string>()
        };
        private readonly List<string> composerVariantView = new List<string>();
        private readonly List<ComposerBgEntry> composerBgs = new List<ComposerBgEntry>();
        private readonly List<ComposerBgEntry> composerBgView = new List<ComposerBgEntry>();
        private readonly List<string> composerBgLines = new List<string>();

        private int composerBuiltFor = -1;
        private int composerGirl;
        private string composerVariantFilter = "";
        private int composerVariantBuiltGirl = -1;
        private string composerVariantBuiltFilter = null;
        private int composerVariantBuiltCount = -1;
        private string composerSelectedVariant = "1a";
        private Vector2 composerVariantScroll;

        private int composerTransformPrefix; // index into TransformPrefixes ("t")
        private string composerTransformSlot = "11";
        private string composerCustomTransform = "";
        private int composerZOrder = 2;

        private int composerBgCategory; // 0 = All, 1 = Backgrounds, 2 = CGs & Special
        private string composerBgFilter = "";
        private int composerBgBuiltCategory = -1;
        private string composerBgBuiltFilter = null;
        private int composerBgBuiltCount = -1;
        private int composerSelectedBg = -1;
        private Vector2 composerBgScroll;

        public string SelectedComposerTransform
        {
            get
            {
                if (!string.IsNullOrEmpty(composerCustomTransform)) return composerCustomTransform;
                return TransformPrefixes[composerTransformPrefix] + composerTransformSlot;
            }
        }

        // Pure filter used by both Composer and tests: accepts complete full-screen backgrounds and base CGs,
        // rejecting partial transparent CG expression/detail cutouts and helper/raw sub-blocks.
        public static bool IsCompleteBackgroundOrCg(string label)
        {
            if (string.IsNullOrEmpty(label)) return false;
            string s = label.Trim();
            if (s.Length == 0) return false;
            if (PartialCutoutPattern.IsMatch(s)) return false;
            if (s.StartsWith("bg ", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.Equals("black", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("white", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("monika_bg", StringComparison.OrdinalIgnoreCase))
                return true;
            return BaseCgPattern.IsMatch(s);
        }

        private static string ComposerCategoryFor(string label)
        {
            if (label.StartsWith("bg ", StringComparison.OrdinalIgnoreCase) ||
                label.Equals("black", StringComparison.OrdinalIgnoreCase) ||
                label.Equals("white", StringComparison.OrdinalIgnoreCase) ||
                label.Equals("monika_bg", StringComparison.OrdinalIgnoreCase))
                return "bg";
            return "cg";
        }

        private static RenpyParser.Scene BuildComposerScene(string label)
        {
            if (label.StartsWith("bg ", StringComparison.OrdinalIgnoreCase))
                return new RenpyParser.Scene("scene " + label);
            var scene = new RenpyParser.Scene("scene black");
            scene.HasLayer = false;
            scene.Layer = "bg";
            scene.Image = label;
            return scene;
        }

        private void TickComposer()
        {
            if (labels.Count != composerBuiltFor)
                RebuildComposerCatalog();
        }

        private void TickPhotoModeLateUpdate()
        {
            if (!PhotoModeEnabled || main == null) return;
            try
            {
                // Pin GameUICanvas off in LateUpdate so RenpyWindowManager.ToggleDialogueBoxVisibility()
                // does not re-enable it on mouse-up or keypresses while staging/capturing.
                RenpyScreenManager sm = main.screenManager ?? RenpyScreenManager.Instance;
                if (sm != null && sm.GameUICanvas != null && sm.GameUICanvas.enabled)
                    sm.GameUICanvas.enabled = false;
            }
            catch (Exception) { }
        }

        // Prefers a block label that actually has a bundled LabelAssetBundleDependencies asset
        // over an unbundled helper block so EnsureAssetsForLabel never skips a valid donor.
        public static string PreferKnownDonorLabel(string existing, string candidate, HashSet<string> knownBundles)
        {
            if (string.IsNullOrEmpty(candidate)) return existing;
            if (string.IsNullOrEmpty(existing)) return candidate;
            if (knownBundles == null) return existing;
            bool existingKnown = knownBundles.Contains(existing);
            bool candidateKnown = knownBundles.Contains(candidate);
            if (!existingKnown && candidateKnown) return candidate;
            return existing;
        }

        private HashSet<string> GetKnownLabelBundles()
        {
            try
            {
                if (!Renpy.IsInitialized()) return null;
                ActiveLabelAssetBundles res = Renpy.Resources as ActiveLabelAssetBundles;
                return res == null ? null : GetMember(res, "m_KnownLabelAssetBundles") as HashSet<string>;
            }
            catch (Exception) { return null; }
        }

        private void RebuildComposerCatalog()
        {
            composerBuiltFor = labels.Count;
            for (int g = 0; g < composerVariants.Length; g++)
                composerVariants[g].Clear();
            composerBgs.Clear();
            composerVariantBuiltCount = -1;
            composerBgBuiltCount = -1;

            if (labels.Count == 0) return;

            for (int i = 0; i < labels.Count; i++)
            {
                string l = labels[i];
                for (int g = 0; g < Girls.Length; g++)
                {
                    string prefix = Girls[g] + " ";
                    if (l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string variant = l.Substring(prefix.Length).Trim();
                        if (variant.Length > 0)
                            composerVariants[g].Add(variant);
                        break;
                    }
                }
            }
            for (int g = 0; g < composerVariants.Length; g++)
                composerVariants[g].Sort(delegate (string a, string b) { return string.CompareOrdinal(NaturalKey(a), NaturalKey(b)); });

            // Scan both RenpyScene and RenpyShow blocks to capture donor labels for non-permanent bundles
            // (e.g. Side Story backgrounds, n_cg2.cy, plus_cg.cy, stab.cy), preferring bundled labels.
            HashSet<string> knownBundles = GetKnownLabelBundles();
            var donorByAsset = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sceneByAsset = new Dictionary<string, RenpyParser.Scene>(StringComparer.OrdinalIgnoreCase);
            IDictionary blocks = BlocksMap();
            if (blocks != null)
            {
                foreach (DictionaryEntry e in blocks)
                {
                    if (e.Value == null) continue;
                    string blockLabel = Convert.ToString(e.Key, CultureInfo.InvariantCulture);
                    IList contents = BlockContents(e.Value);
                    if (contents == null) continue;
                    for (int i = 0; i < contents.Count; i++)
                    {
                        object line = contents[i];
                        if (line == null) continue;
                        string typeName = line.GetType().Name;
                        if (typeName == "RenpyScene")
                        {
                            RenpyParser.Scene sc = GetMember(line, "scene") as RenpyParser.Scene;
                            if (sc != null && !string.IsNullOrEmpty(sc.AssetName))
                            {
                                string key = sc.AssetName.Trim();
                                string existingDonor;
                                donorByAsset.TryGetValue(key, out existingDonor);
                                donorByAsset[key] = PreferKnownDonorLabel(existingDonor, blockLabel, knownBundles);
                                if (!sceneByAsset.ContainsKey(key)) sceneByAsset[key] = sc;
                            }
                        }
                        else if (typeName == "RenpyShow")
                        {
                            Show sh = GetMember(line, "show") as Show;
                            if (sh != null && !string.IsNullOrEmpty(sh.AssetName))
                            {
                                string key = sh.AssetName.Trim();
                                string existingDonor;
                                donorByAsset.TryGetValue(key, out existingDonor);
                                donorByAsset[key] = PreferKnownDonorLabel(existingDonor, blockLabel, knownBundles);
                            }
                        }
                    }
                }
            }

            var seenBg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < labels.Count; i++)
            {
                string l = labels[i];
                if (!IsCompleteBackgroundOrCg(l) || !seenBg.Add(l)) continue;
                RenpyParser.Scene sc;
                if (!sceneByAsset.TryGetValue(l, out sc) || sc == null || !string.Equals(sc.Layer, "bg", StringComparison.OrdinalIgnoreCase))
                    sc = BuildComposerScene(l);
                string donor;
                donorByAsset.TryGetValue(l, out donor);
                composerBgs.Add(new ComposerBgEntry
                {
                    Name = l,
                    Category = ComposerCategoryFor(l),
                    Scene = sc,
                    DonorLabel = donor
                });
            }
            composerBgs.Sort(delegate (ComposerBgEntry a, ComposerBgEntry b)
            {
                int cat = string.Compare(a.Category, b.Category, StringComparison.Ordinal);
                return cat != 0 ? cat : string.CompareOrdinal(NaturalKey(a.Name), NaturalKey(b.Name));
            });

            EnsureValidSelectedVariant();
        }

        public void SelectComposerGirl(int girlIndex)
        {
            if (girlIndex < 0 || girlIndex >= Girls.Length) return;
            composerGirl = girlIndex;
            EnsureValidSelectedVariant();
        }

        private void EnsureValidSelectedVariant()
        {
            List<string> list = composerVariants[composerGirl];
            if (list.Count == 0) return;
            if (!list.Contains(composerSelectedVariant))
                composerSelectedVariant = list.Contains("1a") ? "1a" : list[0];
        }

        public IList<ComposerBgEntry> GetComposerBackgrounds()
        {
            if (labels.Count != composerBuiltFor) RebuildComposerCatalog();
            return composerBgs;
        }

        public IList<string> GetGirlVariants(int girlIndex)
        {
            if (girlIndex < 0 || girlIndex >= composerVariants.Length) return new string[0];
            if (labels.Count != composerBuiltFor) RebuildComposerCatalog();
            return composerVariants[girlIndex];
        }

        public void ShowComposerGirl(int girlIndex, string variant, string transformName, int zOrder)
        {
            Run("stage character", delegate
            {
                if (!EnsureMain()) return;
                if (girlIndex < 0 || girlIndex >= Girls.Length) return;
                if (labels.Count == 0) RefreshLabels();
                if (labels.Count != composerBuiltFor) RebuildComposerCatalog();

                EnsurePermanentCharacterAssets();
                var keys = new HashSet<string>(labels, StringComparer.Ordinal);
                string girl = Girls[girlIndex];
                string chosenVariant = (variant ?? "").Trim();
                if (chosenVariant.Length == 0 || !keys.Contains(girl + " " + chosenVariant))
                {
                    List<string> available = composerVariants[girlIndex];
                    chosenVariant = available.Contains("1a") ? "1a" : (available.Count > 0 ? available[0] : "1");
                }
                string chosenTransform = (transformName ?? "").Trim();
                if (chosenTransform.Length > 0 && !keys.Contains(chosenTransform))
                    chosenTransform = keys.Contains("t11") ? "t11" : "";

                var show = new Show("")
                {
                    ImageName = girl,
                    Variant = chosenVariant,
                    TransformName = chosenTransform,
                    TransformCallParameters = RenpyCallParameter.Empty,
                    Layer = "master",
                    ZOrder = Mathf.Clamp(zOrder, 0, 20),
                    HasZOrder = true
                };
                main.Show(show);
                consoleOutput = "Staged " + GirlNames[girlIndex] + " " + chosenVariant +
                    (chosenTransform.Length > 0 ? " at " + chosenTransform : "") + " (z=" + show.ZOrder + ").";
                EventLog.Add("composer", consoleOutput);
            });
        }

        public void HideComposerGirl(int girlIndex)
        {
            Run("hide character", delegate
            {
                if (!EnsureMain()) return;
                if (girlIndex < 0 || girlIndex >= Girls.Length) return;
                main.Hide(new Hide(Girls[girlIndex], false));
                consoleOutput = "Hid " + GirlNames[girlIndex] + ".";
                EventLog.Add("composer", consoleOutput);
            });
        }

        private void StepComposerVariant(int delta)
        {
            RebuildComposerVariantView();
            if (composerVariantView.Count == 0) return;
            int idx = composerVariantView.IndexOf(composerSelectedVariant);
            if (idx < 0) idx = delta >= 0 ? 0 : composerVariantView.Count - 1;
            else idx = (idx + delta + composerVariantView.Count) % composerVariantView.Count;
            composerSelectedVariant = composerVariantView[idx];
            ShowComposerGirl(composerGirl, composerSelectedVariant, SelectedComposerTransform, composerZOrder);
        }

        public void ApplyComposerBackground(ComposerBgEntry entry)
        {
            if (entry == null) return;
            Run("apply background", delegate
            {
                if (!EnsureMain()) return;
                EnsureAssetsForLabel(entry.DonorLabel);
                PlaySceneInstruction(entry.Scene);
                consoleOutput = "Applied " + (entry.Category == "bg" ? "background" : "CG") + ": " + entry.Name + ".";
                EventLog.Add("composer", consoleOutput);
            });
        }

        public bool ApplyComposerBackgroundByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (labels.Count != composerBuiltFor) RebuildComposerCatalog();
            for (int i = 0; i < composerBgs.Count; i++)
            {
                if (composerBgs[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    ApplyComposerBackground(composerBgs[i]);
                    return true;
                }
            }
            return false;
        }

        private void RebuildComposerVariantView()
        {
            string filter = (composerVariantFilter ?? "").Trim();
            List<string> src = composerVariants[composerGirl];
            if (composerVariantBuiltGirl == composerGirl && composerVariantBuiltFilter == filter && composerVariantBuiltCount == src.Count)
                return;
            composerVariantBuiltGirl = composerGirl;
            composerVariantBuiltFilter = filter;
            composerVariantBuiltCount = src.Count;
            composerVariantView.Clear();
            for (int i = 0; i < src.Count; i++)
                if (filter.Length == 0 || src[i].IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    composerVariantView.Add(src[i]);
        }

        private void RebuildComposerBgView()
        {
            string filter = (composerBgFilter ?? "").Trim();
            if (composerBgBuiltCategory == composerBgCategory && composerBgBuiltFilter == filter && composerBgBuiltCount == composerBgs.Count)
                return;
            composerBgBuiltCategory = composerBgCategory;
            composerBgBuiltFilter = filter;
            composerBgBuiltCount = composerBgs.Count;
            composerBgView.Clear();
            composerBgLines.Clear();
            composerSelectedBg = -1;
            for (int i = 0; i < composerBgs.Count; i++)
            {
                ComposerBgEntry e = composerBgs[i];
                if (composerBgCategory == 1 && e.Category != "bg") continue;
                if (composerBgCategory == 2 && e.Category != "cg") continue;
                if (filter.Length > 0 && e.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                composerBgView.Add(e);
                composerBgLines.Add((e.Category == "bg" ? "[BG]  " : "[CG]  ") + e.Name);
            }
        }

        // ------------------------------------------------------------ UI

        public void DrawComposerGUI()
        {
            if (main == null)
            {
                MenuTheme.BeginCard();
                MenuTheme.SectionHeader("Story not loaded");
                MenuTheme.MutedLabel("Load into the DDLC story (not the Virtual Desktop) to stage characters, swap backgrounds or CGs, or use Photo Mode");
                MenuTheme.EndCard();
                return;
            }

            if (labels.Count == 0) RefreshLabels();
            if (labels.Count != composerBuiltFor) RebuildComposerCatalog();

            // ---- Photo Mode Card ----
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Photo Mode");
            GUILayout.BeginHorizontal();
            if (PhotoModeEnabled)
            {
                if (MenuTheme.PrimaryButton("Exit Photo Mode (F7)", GUILayout.Height(32f), GUILayout.Width(196f)))
                    SetPhotoMode(false);
            }
            else
            {
                if (GUILayout.Button("Enter Photo Mode (F7)", GUILayout.Height(32f), GUILayout.Width(196f)))
                    SetPhotoMode(true);
            }
            GUILayout.Space(8f);
            MenuTheme.MutedLabel("Hides dialogue HUD and locks story clicks; press F8 to hide this menu");
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            // ---- Character Staging Card ----
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Character & pose staging");

            GUILayout.BeginHorizontal();
            for (int g = 0; g < Girls.Length; g++)
            {
                string btnLabel = GirlNames[g] + " (" + composerVariants[g].Count + ")";
                if (MenuTheme.ChipButton(btnLabel, composerGirl == g, GUILayout.Height(28f)))
                {
                    composerGirl = g;
                    EnsureValidSelectedVariant();
                }
            }
            GUILayout.EndHorizontal();

            RebuildComposerVariantView();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Pose filter", GUILayout.Width(68f));
            composerVariantFilter = GUILayout.TextField(composerVariantFilter, GUILayout.Width(144f));
            if (GUILayout.Button("Prev", GUILayout.Width(64f), GUILayout.Height(28f))) StepComposerVariant(-1);
            if (GUILayout.Button("Next", GUILayout.Width(64f), GUILayout.Height(28f))) StepComposerVariant(1);
            GUILayout.Space(4f);
            MenuTheme.MutedLabel("Selected: " + GirlNames[composerGirl] + " " + composerSelectedVariant, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();

            DrawVirtualList(composerVariantView, ref composerVariantScroll, 136f, composerSelectedVariant, delegate (string v)
            {
                composerSelectedVariant = v;
                ShowComposerGirl(composerGirl, composerSelectedVariant, SelectedComposerTransform, composerZOrder);
            });

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Style", GUILayout.Width(48f));
            for (int p = 0; p < TransformPrefixes.Length; p++)
            {
                bool active = string.IsNullOrEmpty(composerCustomTransform) && composerTransformPrefix == p;
                if (MenuTheme.ChipButton(TransformPrefixNames[p], active))
                {
                    composerTransformPrefix = p;
                    composerCustomTransform = "";
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Slot", GUILayout.Width(48f));
            for (int s = 0; s < TransformSlots.Length; s++)
            {
                string code = TransformPrefixes[composerTransformPrefix] + TransformSlots[s];
                bool active = string.IsNullOrEmpty(composerCustomTransform) && composerTransformSlot == TransformSlots[s];
                if (MenuTheme.ChipButton(code, active, GUILayout.Width(44f)))
                {
                    composerTransformSlot = TransformSlots[s];
                    composerCustomTransform = "";
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Motion", GUILayout.Width(48f));
            for (int m = 0; m < StandaloneTransforms.Length; m++)
            {
                bool active = composerCustomTransform == StandaloneTransforms[m];
                if (MenuTheme.ChipButton(StandaloneTransforms[m], active))
                    composerCustomTransform = StandaloneTransforms[m];
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Z-Order", GUILayout.Width(56f));
            for (int z = 1; z <= 5; z++)
            {
                if (MenuTheme.ChipButton(z.ToString(CultureInfo.InvariantCulture), composerZOrder == z, GUILayout.Width(32f)))
                    composerZOrder = z;
            }
            GUILayout.Space(8f);
            if (MenuTheme.PrimaryButton("Show " + GirlNames[composerGirl], GUILayout.Height(28f)))
                ShowComposerGirl(composerGirl, composerSelectedVariant, SelectedComposerTransform, composerZOrder);
            if (GUILayout.Button("Hide " + GirlNames[composerGirl], GUILayout.Height(28f)))
                HideComposerGirl(composerGirl);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Show all 4 (t41-t44)", GUILayout.Height(28f))) ShowAllGirls(true);
            if (GUILayout.Button("Hide all 4", GUILayout.Height(28f))) ShowAllGirls(false);
            if (ConfirmGate.Button("composer-clear", "Clear stage", GUILayout.Height(28f))) ClearSprites();
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            // ---- Background & CG Switcher Card ----
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Background & CG switcher (" + composerBgs.Count + " scenes)");

            GUILayout.BeginHorizontal();
            if (MenuTheme.ChipButton("All", composerBgCategory == 0, GUILayout.Width(52f))) composerBgCategory = 0;
            if (MenuTheme.ChipButton("Backgrounds", composerBgCategory == 1, GUILayout.Width(100f))) composerBgCategory = 1;
            if (MenuTheme.ChipButton("CGs & special", composerBgCategory == 2, GUILayout.Width(104f))) composerBgCategory = 2;
            GUILayout.Space(8f);
            GUILayout.Label("Filter", GUILayout.Width(40f));
            composerBgFilter = GUILayout.TextField(composerBgFilter, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();

            RebuildComposerBgView();
            string selectedBgLine = composerSelectedBg >= 0 && composerSelectedBg < composerBgLines.Count ? composerBgLines[composerSelectedBg] : null;
            DrawVirtualList(composerBgLines, ref composerBgScroll, 156f, selectedBgLine, delegate (string line)
            {
                int idx = composerBgLines.IndexOf(line);
                if (idx >= 0 && idx < composerBgView.Count)
                {
                    composerSelectedBg = idx;
                    ApplyComposerBackground(composerBgView[idx]);
                }
            });
            MenuTheme.MutedLabel("Click any background or base CG to apply immediately; cross-chapter bundles load automatically");
            MenuTheme.EndCard();
        }
    }
}
