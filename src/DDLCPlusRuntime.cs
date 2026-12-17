using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using DDLC.Screens.PoetryGameScreen;
using RenpyLauncher;
using RenpyParser;
using RenPyParser.VGPrompter.DataHolders;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DDLCPlusDevMenu
{
    // Two-click guard for destructive buttons (reset story, reset achievements, delete save).
    internal static class ConfirmGate
    {
        private static string armedId;
        private static float armedAt;

        public static bool Button(string id, string text, params GUILayoutOption[] options)
        {
            bool armed = armedId == id && Time.unscaledTime - armedAt < 4f;
            if (!GUILayout.Button(armed ? "Confirm" : text, options))
                return false;
            if (armed)
            {
                armedId = null;
                return true;
            }
            armedId = id;
            armedAt = Time.unscaledTime;
            return false;
        }
    }

    // Bindings for the installed DDLC+ build. The public methods below are
    // called by the IMGUI panel and by the console command dispatcher.
    internal sealed partial class DDLCPlusRuntime
    {
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private RenpyMainBase main;
        private PoetryGameScreen poetry;
        private Camera freeCamera;
        private Transform savedCameraParent;
        private Vector3 savedCameraPosition;
        private Quaternion savedCameraRotation;
        private bool freeCameraEnabled;
        private bool skipAll;
        private bool poemInstant;
        private bool poemGlitch;
        private bool poemGlitchDirty;
        private float nextScan;
        private string label = "start";
        private string flag = "persistent.complete";
        private string flagValue = "true";
        private string command = "help";
        private string consoleOutput = "Runtime console ready.";
        private string labelFilter = "";
        private string flagFilter = "";
        private Vector2 labelScroll;
        private Vector2 flagScroll;
        private Vector2 eventScroll;
        private readonly List<string> labels = new List<string>();
        private readonly List<string> flags = new List<string>();
        private readonly List<string> events = new List<string>();
        private readonly List<string> labelsView = new List<string>();
        private readonly List<string> flagsView = new List<string>();
        private string labelsViewFilter = null;
        private string flagsViewFilter = null;
        private int labelsViewCount = -1;
        private int flagsViewCount = -1;
        private Dictionary<string, string> actMap;
        private bool clockOverrideActive;
        private int clockOverrideHour;
        private int clockOverrideMinute;
        private readonly Dictionary<string, int[]> savedTimeLocks = new Dictionary<string, int[]>();
        private Task pendingSaveTask;
        private Action pendingAfterSave;
        private float pendingSaveDeadline;
        private bool pendingReloadDdlc;
        private float pendingReloadDeadline;
        private LauncherAppId pendingDesktopApp = LauncherAppId.None;
        private float pendingDesktopAppDeadline;
        private readonly DismissSuppressor dismissSuppressor = new DismissSuppressor();
        private bool typingSuppressed;
        private bool diagnosticsOpen;
        private string lastObservedOutput;
        private int statusVersion;
        private readonly bool[] charExists = { true, true, true, true };
        private bool charStatusReady;
        private bool sawMain;

        public bool PhotoModeEnabled { get; private set; }
        public string Status { get { return consoleOutput; } }
        public int StatusVersion
        {
            get
            {
                if (consoleOutput != lastObservedOutput)
                {
                    lastObservedOutput = consoleOutput;
                    statusVersion++;
                }
                return statusVersion;
            }
        }
        public string ActiveLabelSummary
        {
            get
            {
                try
                {
                    if (Renpy.IsInitialized() && Renpy.Resources != null && !string.IsNullOrEmpty(Renpy.Resources.ActiveLabel))
                        return Renpy.Resources.ActiveLabel;
                }
                catch (Exception) { }
                return "-";
            }
        }
        public string CurrentPlaythrough { get { return curPlaythrough; } }

        public string CompletionPercentShort
        {
            get
            {
                UnlockSystem system = UnlockSystem.Instance;
                return system == null
                    ? "—"
                    : string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", system.UnlockedPercentage);
            }
        }

        public string ActLabelShort
        {
            get
            {
                string raw = StripType(curPlaythrough);
                if (raw == "0") return "Act 1";
                if (raw == "1" || raw == "2") return "Act 2";
                if (raw == "3") return "Act 3";
                if (raw == "4") return "Act 4";
                return "Not in story";
            }
        }

        public string PlaythroughMetaShort
        {
            get
            {
                string raw = StripType(curPlaythrough);
                if (string.IsNullOrEmpty(raw) || raw == "?") return "Load DDLC story to inspect";
                return "persistent.playthrough = " + raw;
            }
        }

        public bool TryGetCharacterExists(int index, out bool exists)
        {
            if (charStatusReady && index >= 0 && index < charExists.Length)
            {
                exists = charExists[index];
                return true;
            }
            exists = true;
            return false;
        }

        private void TickCharacterFiles()
        {
            try
            {
                if (!Renpy.IsInitialized() || Renpy.Characters == null)
                {
                    charStatusReady = false;
                    return;
                }
                for (int i = 0; i < Girls.Length && i < charExists.Length; i++)
                    charExists[i] = Renpy.Characters.Exists(Girls[i]);
                charStatusReady = true;
            }
            catch (Exception)
            {
                charStatusReady = false;
            }
        }

        public string DataDirectory
        {
            get
            {
                string dir = Path.Combine(Application.persistentDataPath, "DDLCPlusDevMenu");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        // ---------------------------------------------------------------- per-frame

        public void Update()
        {
            // Free camera, skip-all, auto-pick, and async continuations run every frame;
            // scene/object scans are throttled because FindObjectOfType is expensive.
            if (freeCameraEnabled)
            {
                if (freeCamera == null) freeCameraEnabled = false;
                else UpdateFreeCamera();
            }

            TickPendingSave();
            TickPendingDesktopApp();
            TickPendingReload();
            if (main != null)
            {
                sawMain = true;
            }
            else if (sawMain)
            {
                sawMain = false;
                ResetCustomCursor();
            }
            if (PhotoModeEnabled && main == null)
                SetPhotoMode(false);
            SyncDismissSuppression();

            if (skipAll && main != null)
                TickSkipAll();

            if (autoPickTarget.Length > 0 && IsPoetryGameActive())
                AutoPick();

            if (Time.unscaledTime < nextScan) return;
            nextScan = Time.unscaledTime + 0.25f;

            if (main == null)
                main = UnityEngine.Object.FindObjectOfType<RenpyMainBase>();

            poetry = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
            if (IsPoetryGameActive() && (poemInstant || poemGlitch || poemGlitchDirty))
            {
                string used;
                if (poemInstant)
                    TrySetMember(poetry, new[] { "m_startTime", "startTime" }, Time.time, out used);
                if (poemGlitch || poemGlitchDirty)
                {
                    TrySetMember(poetry, new[] { "PoemGameGlitch", "poemGameGlitch" }, poemGlitch, out used);
                    poemGlitchDirty = false;
                }
            }

            TickFeatures();
        }

        public void LateUpdate()
        {
            if (clockOverrideActive)
                ApplyClockOverrideVisual();
            TickPhotoModeLateUpdate();
        }

        public void Cleanup()
        {
            hooks.Unhook();
            SetPhotoMode(false);
            ResetCustomCursor();
            typingSuppressed = false;
            if (main != null && main.windowManager != null)
                dismissSuppressor.ReleaseAll(delegate (bool v) { try { main.SetDismissEnabled(v); } catch (Exception) { } });
            else
                dismissSuppressor.ReleaseAll(null);
            if (freeCameraEnabled)
                ToggleFreeCamera();
            if (clockOverrideActive)
                RestoreSavedTimeLocks();
            clockOverrideActive = false;
            pendingSaveTask = null;
            pendingAfterSave = null;
            pendingReloadDdlc = false;
            pendingDesktopApp = LauncherAppId.None;
        }

        public void SetTypingSuppressed(bool suppressed)
        {
            if (typingSuppressed == suppressed && !dismissSuppressor.IsSuppressed) return;
            typingSuppressed = suppressed;
            SyncDismissSuppression();
        }

        // Disables DDLC+'s animated Act 2 glitching Sayori cursor (CustomMouseCursor) and restores the normal OS pointer.
        public void ResetCustomCursor()
        {
            try
            {
                if (main != null)
                    main.SetCustomCursorEnabled(false);
            }
            catch (Exception) { }
            try
            {
                UnityPS.Input.CustomMouseCursor[] cursors = UnityEngine.Object.FindObjectsOfType<UnityPS.Input.CustomMouseCursor>();
                for (int i = 0; i < cursors.Length; i++)
                {
                    if (cursors[i] != null)
                        cursors[i].DisableCustomCursor();
                }
            }
            catch (Exception) { }
            try
            {
                Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
            }
            catch (Exception) { }
        }

        // Restores normal dialogue font/outline/spacing when jumping out of corrupted Act 2/3 scenes
        // (such as Yuri's death scene, which sets style.say_dialogue = style.edited, VerilySerifMono,
        // m_CharacterSpacing = 20f, and a cloned thick black outline in RenpyOutlinesUI).
        public void ResetDialogueStyle()
        {
            try
            {
                if (Renpy.IsInitialized())
                    Renpy.SetGlitching(false);
            }
            catch (Exception) { }

            try
            {
                var seen = new HashSet<object>(new RefComparer());
                RenpyExecutionContext[] contexts =
                {
                    GetRootExecutionContext(),
                    main != null ? main.GetExecutionContext() : null,
                    Renpy.IsInitialized() ? Renpy.CurrentContext as RenpyExecutionContext : null
                };
                for (int i = 0; i < contexts.Length; i++)
                {
                    RenpyExecutionContext ctx = contexts[i];
                    if (ctx == null || !seen.Add(ctx)) continue;

                    object normalStyle = ctx.GetVariableObject("style.normal");
                    if (normalStyle != null)
                    {
                        ctx.SetVariableObject("style.say_dialogue", normalStyle);
                        if (ctx.GetVariableObject("style.say_thought") != null)
                            ctx.SetVariableObject("style.say_thought", normalStyle);
                    }
                    object windowStyle = ctx.GetVariableObject("style.window");
                    if (windowStyle != null)
                        ctx.SetVariableObject("style.say_window", windowStyle);
                }
            }
            catch (Exception) { }

            if (main == null || main.windowManager == null) return;
            try
            {
                RenpyWindowManager wm = main.windowManager;
                string used;
                TrySetMember(wm, new[] { "m_CharacterSpacing" }, 0f, out used);
                TrySetMember(wm, new[] { "m_OverrideCharactersPerSecond" }, 0, out used);

                FieldInfo prevDlg = FindField(wm.GetType(), "m_PreviousDialogueStyle");
                if (prevDlg != null) prevDlg.SetValue(wm, null);
                FieldInfo prevWin = FindField(wm.GetType(), "m_PreviousWindowStyle");
                if (prevWin != null) prevWin.SetValue(wm, null);

                TextMeshProUGUI what = wm.whatText;
                if (what != null)
                {
                    RenpyOutlinesUI outlineUi = what.GetComponent<RenpyOutlinesUI>();
                    if (outlineUi != null)
                        outlineUi.ResetStructure();
                    what.outlineWidth = 0f;
                    what.characterSpacing = 0f;
                    what.wordSpacing = 0f;
                    what.enableAutoSizing = true;
                    what.enableWordWrapping = true;

                    if (what.transform.parent != null)
                    {
                        TextMeshProUGUI parentTmp = what.transform.parent.GetComponent<TextMeshProUGUI>();
                        if (parentTmp != null)
                        {
                            parentTmp.characterSpacing = 0f;
                            parentTmp.wordSpacing = 0f;
                            parentTmp.enableAutoSizing = true;
                            parentTmp.enableWordWrapping = true;
                        }
                    }
                }

                if (GetMember(wm, "m_FudgedDialogueStyle") != null && Renpy.IsInitialized() && Renpy.CurrentContext != null)
                    wm.OnRefreshStyle();
            }
            catch (Exception) { }
        }

        public void SetPhotoMode(bool enabled)
        {
            if (enabled && main == null)
            {
                consoleOutput = "Photo Mode requires the DDLC story to be loaded.";
                return;
            }
            if (PhotoModeEnabled == enabled) return;
            PhotoModeEnabled = enabled;
            SyncDismissSuppression();
            try
            {
                if (main != null)
                {
                    if (enabled)
                        main.SetAutoForwardEnabled(false);
                    RenpyScreenManager sm = main.screenManager ?? RenpyScreenManager.Instance;
                    if (sm != null && sm.GameUICanvas != null)
                        sm.GameUICanvas.enabled = !enabled;
                }
            }
            catch (Exception) { }
            consoleOutput = enabled
                ? "Photo Mode ON (dialogue HUD hidden & story locked; press F8 to hide menu, F7 to exit)."
                : "Photo Mode OFF (dialogue HUD restored).";
        }

        public void TogglePhotoMode()
        {
            SetPhotoMode(!PhotoModeEnabled);
        }

        private void SyncDismissSuppression()
        {
            if (main == null || main.windowManager == null)
            {
                if (!typingSuppressed && !PhotoModeEnabled && dismissSuppressor.IsSuppressed)
                    dismissSuppressor.ReleaseAll(null);
                return;
            }
            dismissSuppressor.Sync(
                typingSuppressed,
                PhotoModeEnabled,
                delegate
                {
                    var tte = main.windowManager.tte;
                    return tte != null ? tte.DismissEnabled : true;
                },
                delegate (bool value)
                {
                    try { main.SetDismissEnabled(value); } catch (Exception) { }
                });
        }

        private void TickSkipAll()
        {
            if (PhotoModeEnabled) return;
            if (main.windowManager == null) return;
            if (main.screenManager != null && (main.screenManager.InMainMenu || main.screenManager.AnyModalScreensActive()))
                return;
            if (main.windowManager.PanelHidden) return;

            var ctx = main.GetExecutionContext();
            if (ctx != null)
                SetFloatIfExists("config.allow_skipping", 1f);
            main.SetAutoForwardEnabled(true);
            main.SetDismissEnabled(true);
            var tte = main.windowManager.tte;
            if (tte != null)
            {
                if (!tte.canProceed)
                    tte.ShowTextImmediately();
                tte.AutoForwardTime = 0.01f;
            }
        }

        private void SaveThenRun(Action afterSave)
        {
            bool inMainMenu = main != null && main.screenManager != null && main.screenManager.InMainMenu;
            if (!backupBeforeJump || inMainMenu || Renpy.Saves == null || main == null)
            {
                afterSave();
                return;
            }
            if (pendingSaveTask != null)
            {
                consoleOutput = "A quick-save and jump is already in progress; please wait a moment.";
                return;
            }
            int slot;
            if (!int.TryParse(backupSlot, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot))
                slot = 98;
            try
            {
                pendingSaveTask = Renpy.Saves.Save(slot, true);
                pendingAfterSave = afterSave;
                pendingSaveDeadline = Time.unscaledTime + 10f;
                consoleOutput = "Saving backup to slot " + slot + " before jumping...";
            }
            catch (Exception ex)
            {
                pendingSaveTask = null;
                pendingAfterSave = null;
                Debug.LogWarning("[DDLCPlusDevMenu] Backup save failed; jumping anyway: " + ex.Message);
                afterSave();
            }
        }

        private void TickPendingSave()
        {
            if (pendingSaveTask == null) return;
            bool done = pendingSaveTask.IsCompleted || Time.unscaledTime >= pendingSaveDeadline;
            if (!done) return;

            Action next = pendingAfterSave;
            pendingSaveTask = null;
            pendingAfterSave = null;
            if (next != null)
            {
                try { next(); }
                catch (Exception ex)
                {
                    Exception root = ex.GetBaseException();
                    consoleOutput = "queued jump failed: " + root.GetType().Name + ": " + root.Message;
                    Debug.LogError("[DDLCPlusDevMenu] queued jump failed: " + ex);
                }
            }
        }

        private LauncherMain FindLauncher()
        {
            try
            {
                if (Renpy.IsInitialized() && Renpy.LauncherMain != null)
                    return Renpy.LauncherMain;
            }
            catch (Exception) { }
            return UnityEngine.Object.FindObjectOfType<LauncherMain>();
        }

        private void TickPendingDesktopApp()
        {
            if (pendingDesktopApp == LauncherAppId.None) return;
            if (Time.unscaledTime >= pendingDesktopAppDeadline)
            {
                pendingDesktopApp = LauncherAppId.None;
                return;
            }
            LauncherMain launcher = FindLauncher();
            if (launcher == null || !launcher.IsLauncherActive()) return;
            if (launcher.ActiveAppId == LauncherAppId.DokiDoki || launcher.ActiveAppId == LauncherAppId.None) return;

            LauncherAppId target = pendingDesktopApp;
            pendingDesktopApp = LauncherAppId.None;
            try
            {
                launcher.SwitchToApp(target);
                consoleOutput = "Switched to desktop app: " + target + ".";
            }
            catch (Exception ex)
            {
                consoleOutput = "Switch to " + target + " failed: " + ex.GetBaseException().Message;
            }
        }

        private void TickPendingReload()
        {
            if (!pendingReloadDdlc) return;
            if (Time.unscaledTime >= pendingReloadDeadline)
            {
                pendingReloadDdlc = false;
                return;
            }
            LauncherMain launcher = FindLauncher();
            if (launcher == null || !launcher.IsLauncherActive()) return;
            if (launcher.ActiveAppId != LauncherAppId.Desktop) return;

            pendingReloadDdlc = false;
            try
            {
                DesktopApp desktop = launcher.GetApp<DesktopApp>(LauncherAppId.Desktop);
                if (desktop != null)
                    desktop.LaunchDDLC();
                else
                    launcher.SwitchToApp(LauncherAppId.DokiDoki);
                consoleOutput = "Reloaded DDLC+ cleanly via the virtual desktop.";
            }
            catch (Exception ex)
            {
                consoleOutput = "Reload DDLC+ failed: " + ex.GetBaseException().Message;
            }
        }

        private bool IsPoetryGameActive()
        {
            if (poetry == null) return false;
            if (PoetryGameScreen.Transitioning) return false;
            try
            {
                if (main != null && main.screenManager != null && main.IsInPoetryGame())
                    return true;
            }
            catch (Exception) { }
            return poetry.TextParent != null && poetry.TextParent.activeInHierarchy;
        }

        // ---------------------------------------------------------------- GUI

        public void DrawDebugToolsGUI()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Runtime controls");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reload scene", GUILayout.Height(28f))) ReloadScene();
            if (ConfirmGate.Button("restart", "Restart game state", GUILayout.Height(28f))) RestartGameState();
            if (GUILayout.Button("Skip current", GUILayout.Height(28f))) SkipCurrentDialogue();
            if (GUILayout.Button(skipAll ? "Stop skip-all" : "Skip all", GUILayout.Height(28f))) ToggleSkipAll();
            if (GUILayout.Button("Refresh runtime", GUILayout.Height(28f))) RefreshRuntimeLists();
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Label", GUILayout.Width(44f));
            label = GUILayout.TextField(label, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Hard jump", GUILayout.Width(86f), GUILayout.Height(28f))) HardJump(label);
            if (GUILayout.Button("Soft jump", GUILayout.Width(82f), GUILayout.Height(28f))) SoftJump(label);
            if (GUILayout.Button("Pop to", GUILayout.Width(64f), GUILayout.Height(28f))) PopToLabel(label);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Flag", GUILayout.Width(44f));
            flag = GUILayout.TextField(flag, GUILayout.ExpandWidth(true));
            flagValue = GUILayout.TextField(flagValue, GUILayout.Width(90f));
            if (GUILayout.Button("Set flag", GUILayout.Width(76f), GUILayout.Height(28f))) SetFlag(flag, flagValue);
            if (GUILayout.Button("Refresh", GUILayout.Width(74f), GUILayout.Height(28f))) RefreshFlags();
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Raw script tables & command console");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Labels (" + labels.Count + ")", GUILayout.Width(105f));
            labelFilter = GUILayout.TextField(labelFilter, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
            RebuildView(labels, labelFilter, labelsView, ref labelsViewFilter, ref labelsViewCount);
            DrawVirtualList(labelsView, ref labelScroll, 112f, label, delegate (string s) { label = s; });

            GUILayout.BeginHorizontal();
            GUILayout.Label("Variables (" + flags.Count + ")", GUILayout.Width(105f));
            flagFilter = GUILayout.TextField(flagFilter, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
            RebuildView(flags, flagFilter, flagsView, ref flagsViewFilter, ref flagsViewCount);
            DrawVirtualList(flagsView, ref flagScroll, 112f, flag, delegate (string s) { flag = s; });

            GUILayout.Label("Registered Ren'Py events (" + events.Count + ")");
            DrawVirtualList(events, ref eventScroll, 76f, null, delegate (string s) { });

            GUILayout.BeginHorizontal();
            command = GUILayout.TextField(command, GUILayout.ExpandWidth(true));
            if (MenuTheme.PrimaryButton("Run command", GUILayout.Width(112f), GUILayout.Height(28f))) ExecuteCommand(command);
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel("Type 'help' for console commands; click a label or variable to fill the inputs above");
            MenuTheme.EndCard();

            MenuTheme.BeginCard();
            diagnosticsOpen = GUILayout.Toggle(diagnosticsOpen, (diagnosticsOpen ? "−  " : "+  ") + "Diagnostics & dumps (export runtime data to DDLCPlusDevMenu/)", GUI.skin.button, GUILayout.Height(28f));
            if (diagnosticsOpen)
            {
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Export labels", GUILayout.Height(28f))) ExportLabels();
                if (GUILayout.Button("Export flags", GUILayout.Height(28f))) ExportFlags();
                if (GUILayout.Button("Export methods", GUILayout.Height(28f))) ExportMethods();
                if (GUILayout.Button("Dump main", GUILayout.Height(28f))) DumpTarget("main");
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Dump poem fields", GUILayout.Height(28f))) DumpTarget("poem");
                if (GUILayout.Button("Dump desktop fields", GUILayout.Height(28f))) DumpTarget("desktop");
                if (GUILayout.Button("Dump unlock system", GUILayout.Height(28f))) DumpTarget("unlock");
                if (GUILayout.Button("Dump unlock details", GUILayout.Height(28f))) DumpUnlockDetails();
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Dump label types", GUILayout.Height(28f))) DumpLabelTypes();
                if (GUILayout.Button("Dump poem words", GUILayout.Height(28f))) DumpPoemWords();
                if (ConfirmGate.Button("resetach", "Reset Steam achievements", GUILayout.Height(28f))) ResetSteamAchievements();
                GUILayout.EndHorizontal();
                DrawDiagnostics3();
            }
            MenuTheme.EndCard();
        }

        // Only the visible rows are emitted. Pulls styles from MenuTheme.Current so switching
        // themes immediately restyles every row, and clamps scrollPos when filtering shrinks the list.
        private static void DrawVirtualList(List<string> items, ref Vector2 scrollPos, float height, string selected, Action<string> onSelect)
        {
            const float row = 24f;
            MenuTheme theme = MenuTheme.Current;
            GUIStyle normalRow = theme != null && theme.VirtualRow != null ? theme.VirtualRow : GUI.skin.label;
            GUIStyle selectedRow = theme != null && theme.VirtualRowSelected != null ? theme.VirtualRowSelected : normalRow;

            float maxScroll = Mathf.Max(0f, items.Count * row - height + 8f);
            if (scrollPos.y > maxScroll) scrollPos.y = maxScroll;
            if (scrollPos.y < 0f) scrollPos.y = 0f;

            scrollPos = GUILayout.BeginScrollView(scrollPos, GUI.skin.box, GUILayout.Height(height));
            int visibleRows = Mathf.CeilToInt(height / row) + 2;
            int first = items.Count == 0 ? 0 : Mathf.Clamp((int)(scrollPos.y / row), 0, items.Count - 1);
            int last = Mathf.Min(items.Count, first + visibleRows);
            if (first > 0) GUILayout.Space(first * row);
            for (int i = first; i < last; i++)
            {
                bool isSel = selected != null && items[i] == selected;
                if (GUILayout.Button(items[i], isSel ? selectedRow : normalRow, GUILayout.Height(row)))
                    onSelect(items[i]);
            }
            int remaining = Mathf.Max(0, items.Count - last);
            if (remaining > 0) GUILayout.Space(remaining * row);
            GUILayout.EndScrollView();
        }

        private static void RebuildView(List<string> source, string filter, List<string> view, ref string lastFilter, ref int lastCount)
        {
            filter = filter ?? "";
            if (lastFilter == filter && lastCount == source.Count)
                return;
            view.Clear();
            for (int i = 0; i < source.Count; i++)
                if (filter.Length == 0 || source[i].IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    view.Add(source[i]);
            lastFilter = filter;
            lastCount = source.Count;
        }

        public void RefreshRuntimeLists()
        {
            RefreshLabels();
            RefreshFlags();
            RefreshEvents();
        }

        public int LabelCount { get { return labels.Count; } }
        public int FlagCount { get { return flags.Count; } }
        public int EventCount { get { return events.Count; } }
        public bool SkipAllEnabled { get { return skipAll; } }
        public bool FreeCameraEnabled { get { return freeCameraEnabled; } }
        public bool PoemInstantEnabled { get { return poemInstant; } }
        public bool PoemGlitchEnabled { get { return poemGlitch; } }

        public string UnlockSummary()
        {
            UnlockSystem system = UnlockSystem.Instance;
            return system == null ? "Unlock system is still loading." :
                string.Format(CultureInfo.InvariantCulture, "DDLC+ content completion: {0:0.0}%", system.UnlockedPercentage);
        }

        // ---------------------------------------------------------------- simple toggles

        public void SetTimeScale(float value)
        {
            Time.timeScale = Mathf.Clamp(value, 0f, 4f);
            consoleOutput = "Time scale set to " + Time.timeScale.ToString("0.00", CultureInfo.InvariantCulture) + ".";
        }

        public void ToggleSkipAll()
        {
            skipAll = !skipAll;
            if (!skipAll)
            {
                Run("skip-all", delegate { if (EnsureMain()) main.SetAutoForwardEnabled(false); });
            }
            consoleOutput = skipAll ? "Skip-all dialogue enabled." : "Skip-all dialogue disabled.";
        }

        public void TogglePoemInstant()
        {
            poemInstant = !poemInstant;
            consoleOutput = poemInstant ? "Speed-poem timer lock enabled (elapsed time pinned to 0s for Creative Streak)." : "Speed-poem timer lock disabled.";
        }

        public void TogglePoemGlitch()
        {
            poemGlitch = !poemGlitch;
            poemGlitchDirty = true;
            consoleOutput = poemGlitch ? "Poem glitch SFX/flag enabled." : "Poem glitch SFX/flag disabled.";
        }

        public void TriggerPoemGlitchNow()
        {
            Run("trigger poem glitch", delegate
            {
                poetry = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
                if (!IsPoetryGameActive())
                {
                    consoleOutput = "Start a poem game first.";
                    return;
                }
                MethodInfo show = FindMethod(poetry.GetType(), "ShowSelectedWordResponse");
                if (show == null)
                {
                    consoleOutput = "ShowSelectedWordResponse was not found.";
                    return;
                }
                string used;
                TrySetMember(poetry, new[] { "PoemGameGlitch" }, false, out used);
                var glitchWord = new PoetryGameScreen.SelectableWord
                {
                    Word = new PoetryWord { word = "glitch", untranslatedWord = "glitch", sayouriFavour = 0, natsukiFavour = 0, yuriFavour = 0 },
                    GlitchWord = true
                };
                int playthrough = Mathf.RoundToInt(ReadFloatVariable("persistent.playthrough", 2f));
                int chapter = Math.Max(1, Mathf.RoundToInt(ReadFloatVariable("chapter", 1f)));
                show.Invoke(poetry, new object[] { glitchWord, playthrough, chapter });
                poemGlitch = true;
                poemGlitchDirty = false;
                consoleOutput = "Triggered the Act 2 poem glitch transition (music, glitched Yuri sticker, poem_glitch unlock).";
                EventLog.Add("poem", consoleOutput);
            });
        }

        public void EndCurrentPoem()
        {
            Run("finish poem", delegate
            {
                poetry = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
                if (!IsPoetryGameActive())
                {
                    consoleOutput = "PoetryGameScreen is not active right now. Start a poem game first.";
                    return;
                }
                EnsureSelectedWordsNonNull(poetry);
                consoleOutput = InvokeNoArgs(poetry, "EndPoetryGame")
                    ? "Current poem ended and its normal result flow was requested."
                    : "EndPoetryGame was not found on PoetryGameScreen. Use 'Dump poem fields'.";
            });
        }

        private static void EnsureSelectedWordsNonNull(PoetryGameScreen screen)
        {
            try
            {
                string[] selected = GetMember(screen, "m_SelectedWords") as string[];
                if (selected == null)
                {
                    string used;
                    TrySetMember(screen, new[] { "m_SelectedWords" }, new string[20], out used);
                    selected = GetMember(screen, "m_SelectedWords") as string[];
                }
                if (selected != null)
                {
                    for (int i = 0; i < selected.Length; i++)
                        if (selected[i] == null) selected[i] = "";
                }
            }
            catch (Exception) { }
        }

        public void PerfectPoem(string character)
        {
            Run("perfect poem", delegate
            {
                string who = (character ?? "").ToLowerInvariant();
                if (who == "monika")
                {
                    consoleOutput = "Monika has no poem-total result path in DDLC+.";
                    return;
                }

                poetry = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
                if (!IsPoetryGameActive())
                {
                    consoleOutput = "PoetryGameScreen is not active right now. Start a poem game first.";
                    return;
                }

                string[] sayori = { "sayouriTotal", "sayoriTotal", "SayoriTotal", "sayori_total" };
                string[] natsuki = { "natsukiTotal", "NatsukiTotal", "natsuki_total" };
                string[] yuri = { "yuriTotal", "YuriTotal", "yuri_total" };
                string[] target = who == "sayori" ? sayori : who == "natsuki" ? natsuki : who == "yuri" ? yuri : null;
                if (target == null)
                {
                    consoleOutput = "Unknown poem character: " + character;
                    return;
                }

                // Set the chosen character first and stop if that field does not exist,
                // instead of zeroing the others and still reporting success.
                string used;
                if (!TrySetMember(poetry, target, 1000, out used))
                {
                    consoleOutput = "Could not find the " + who + " score field on PoetryGameScreen. Press 'Dump poem fields' and share poem_fields.txt.";
                    return;
                }
                if (who != "sayori") TrySetMember(poetry, sayori, 0, out used);
                if (who != "natsuki") TrySetMember(poetry, natsuki, 0, out used);
                if (who != "yuri") TrySetMember(poetry, yuri, 0, out used);

                EnsureSelectedWordsNonNull(poetry);

                int playthrough = Mathf.RoundToInt(ReadFloatVariable("persistent.playthrough", 0f));
                string note = (who == "sayori" && playthrough != 0)
                    ? " (Note: in Act 2+, DDLC+ only awards poem winner to Natsuki or Yuri, though perfect_poem_sayori still triggers.)"
                    : "";

                // EndPoetryGame writes the result into the active Ren'Py context and
                // runs the normal unlock checks, so this preserves the game's own flow.
                bool ended = InvokeNoArgs(poetry, "EndPoetryGame");
                consoleOutput = ended
                    ? "Set " + who + " score and requested the normal poem result flow." + note
                    : "Set " + who + " score, but EndPoetryGame was not found. Finish the poem manually.";
            });
        }

        // ---------------------------------------------------------------- story jumps

        private Dictionary<string, string> ActMap()
        {
            if (actMap != null) return actMap;
            actMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Entry points taken from the real label table (labels.txt):
            // Act 1 = ch0..ch5 via 'start', Act 2 = ch10..ch23, Act 3 = ch30_*, Act 4 = ch40_main.
            actMap["act1"] = "start";
            actMap["act2"] = "ch10_main";
            actMap["act3"] = "ch30_main";
            actMap["act4"] = "ch40_main";
            try
            {
                string path = Path.Combine(DataDirectory, "act_labels.txt");
                if (File.Exists(path))
                {
                    foreach (string raw in File.ReadAllLines(path))
                    {
                        string line = raw.Trim();
                        int eq = line.IndexOf('=');
                        if (line.Length == 0 || line.StartsWith("#") || eq <= 0) continue;
                        actMap[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DDLCPlusDevMenu] act_labels.txt could not be read: " + ex.Message);
            }
            return actMap;
        }

        public void JumpToStoryPart(string part)
        {
            System.Text.RegularExpressions.Match actMatch = System.Text.RegularExpressions.Regex.Match(part ?? "", "^act([1-4])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (actMatch.Success)
            {
                JumpToAct(int.Parse(actMatch.Groups[1].Value, CultureInfo.InvariantCulture));
                return;
            }

            Run("story jump", delegate
            {
                if (!EnsureMain()) return;
                if (labels.Count == 0) RefreshLabels();

                string requested = part;
                string mapped;
                if (ActMap().TryGetValue(part, out mapped))
                    requested = mapped;
                else if (part.StartsWith("act", StringComparison.OrdinalIgnoreCase))
                {
                    consoleOutput = part + " is not a known act. Use act1-act4, or edit " + Path.Combine(DataDirectory, "act_labels.txt");
                    return;
                }

                string exact = FindExactLabel(requested);
                if (exact != null)
                {
                    HardJump(exact);
                    return;
                }

                // Delimiter-aware prefix only ("ch2" matches "ch2_main", never "ch20_main").
                var matches = new List<string>();
                for (int i = 0; i < labels.Count; i++)
                {
                    string l = labels[i];
                    if (mainLabels.Count > 0 && !mainLabels.Contains(l)) continue;
                    if (l.StartsWith(requested + "_", StringComparison.OrdinalIgnoreCase) ||
                        l.StartsWith(requested + ".", StringComparison.OrdinalIgnoreCase))
                        matches.Add(l);
                }
                if (matches.Count == 1)
                {
                    HardJump(matches[0]);
                    return;
                }
                consoleOutput = matches.Count == 0
                    ? "No loaded label named " + requested + ". Use Debug > filter or Export labels."
                    : requested + " is ambiguous (" + matches.Count + " labels, e.g. " + string.Join(", ", matches.GetRange(0, Math.Min(5, matches.Count)).ToArray()) + "). Pick one in Debug.";
            });
        }

        public void JumpToRandomLabel()
        {
            Run("random label", delegate
            {
                if (!EnsureMain()) return;
                if (labels.Count == 0) RefreshLabels();
                if (labels.Count == 0)
                {
                    consoleOutput = "No labels are available yet.";
                    return;
                }
                List<string> pool = mainLabels.Count > 0 ? new List<string>(mainLabels) : labels;
                string target = pool[UnityEngine.Random.Range(0, pool.Count)];
                HardJump(target);
            });
        }

        private static void PrepareSpecialJumpLabel(string target)
        {
            try
            {
                if (string.Equals(target, "credits", StringComparison.OrdinalIgnoreCase))
                    BaseCreditsManager.Awaken();
                else if (string.Equals(target, "credits2", StringComparison.OrdinalIgnoreCase))
                    BaseCreditsManager.StartCredits();
            }
            catch (Exception) { }
        }

        public void HardJump(string target)
        {
            Run("hard jump", delegate
            {
                if (!EnsureMain() || !CheckLabel(ref target)) return;
                try { PrepareForJump(new List<string>()); } catch (Exception) { } // repair UI flags and close menus before any jump
                PrepareSpecialJumpLabel(target);
                main.HardJump(target);
                ResetCustomCursor();
                NoteJump("hard", target);
                consoleOutput = "Hard-jumped to label: " + target;
            });
        }

        public void SoftJump(string target)
        {
            Run("soft jump", delegate
            {
                if (!EnsureMain() || !CheckLabel(ref target)) return;
                try { PrepareForJump(new List<string>()); } catch (Exception) { }
                PrepareSpecialJumpLabel(target);
                main.SoftJump(target);
                ResetCustomCursor();
                NoteJump("soft", target);
                consoleOutput = "Soft-jumped to label: " + target;
            });
        }

        public void PopToLabel(string target)
        {
            Run("pop to label", delegate
            {
                if (!EnsureMain() || !CheckLabel(ref target)) return;
                ResetCustomCursor();
                ResetDialogueStyle();
                main.PopToLabel(target);
                NoteJump("pop", target);
                consoleOutput = "Popped execution to label: " + target;
            });
        }

        // Jumping to a label that does not exist can hang or crash the Ren'Py VM,
        // so refuse when the label table is known and the name is not in it.
        private bool CheckLabel(ref string target)
        {
            if (string.IsNullOrEmpty(target))
            {
                consoleOutput = "Enter a label name first.";
                return false;
            }
            target = target.Trim();
            if (labels.Count == 0) RefreshLabels();
            if (labels.Count == 0) return true; // table unreadable: let the game decide
            if (mainLabels.Count == 0) BuildMainLabelSet();
            string exact = FindExactLabel(target);
            if (exact == null)
            {
                consoleOutput = "Label '" + target + "' is not in the loaded script. Use the filter in Debug to find it.";
                return false;
            }
            if (mainLabels.Count > 0 && !mainLabels.Contains(exact))
            {
                consoleOutput = "'" + exact + "' is an asset/transform block, not a scene. Pick it from the Scenes tab.";
                return false;
            }
            target = exact;
            return true;
        }

        private string FindExactLabel(string name)
        {
            for (int i = 0; i < labels.Count; i++)
                if (labels[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                    return labels[i];
            return null;
        }

        // ---------------------------------------------------------------- desktop & scenes

        public void OpenDesktopApp(string app)
        {
            Run("open app", delegate
            {
                LauncherMain launcher = FindLauncher();
                DesktopApp desktop = launcher != null
                    ? launcher.GetApp<DesktopApp>(LauncherAppId.Desktop)
                    : UnityEngine.Object.FindObjectOfType<DesktopApp>();

                if (app == "wallpaper")
                {
                    if (desktop == null) { consoleOutput = "DesktopApp is not initialized yet."; return; }
                    desktop.ShowDefaultWallpaper();
                    if (launcher != null)
                    {
                        string used;
                        TrySetMember(launcher, new[] { "m_WallpaperAssetBundleName" }, string.Empty, out used);
                        TrySetMember(launcher, new[] { "m_WallpaperAssetName" }, string.Empty, out used);
                        TrySetMember(launcher, new[] { "m_WallpaperLanguagePostfix" }, string.Empty, out used);
                        try { launcher.TriggerLauncherSave(); } catch (Exception) { }
                    }
                    consoleOutput = "Reset virtual desktop wallpaper to default.";
                    return;
                }

                LauncherAppId targetId;
                if (app == "mail") targetId = LauncherAppId.Mail;
                else if (app == "files") targetId = LauncherAppId.FileBrowser;
                else if (app == "music") targetId = LauncherAppId.Jukebox;
                else if (app == "gallery") targetId = LauncherAppId.Gallery;
                else if (app == "settings") targetId = LauncherAppId.Settings;
                else if (app == "story") targetId = LauncherAppId.DokiDoki;
                else
                {
                    consoleOutput = "Unknown desktop app: " + app;
                    return;
                }

                if (launcher == null)
                {
                    consoleOutput = "LauncherMain is not active yet.";
                    return;
                }

                if (launcher.ActiveAppId == LauncherAppId.DokiDoki)
                {
                    if (targetId == LauncherAppId.DokiDoki)
                    {
                        consoleOutput = "DDLC story is already open.";
                        return;
                    }
                    if (EnsureMain())
                    {
                        SetPhotoMode(false);
                        ResetCustomCursor();
                        pendingDesktopApp = targetId;
                        pendingDesktopAppDeadline = Time.unscaledTime + 10f;
                        main.ReturnToLauncher();
                        consoleOutput = "Returning to virtual desktop and opening " + app + "...";
                        return;
                    }
                }

                if (targetId == LauncherAppId.DokiDoki)
                {
                    LauncherParameters.StartLabel = "renpymain";
                    LauncherParameters.QuickMenu = false;
                    LauncherParameters.IsSideStory = false;
                    LauncherParameters.ResetDDLC = false;
                    if (desktop != null && launcher.ActiveAppId == LauncherAppId.Desktop)
                        desktop.LaunchDDLC();
                    else
                        launcher.SwitchToApp(LauncherAppId.DokiDoki);
                    consoleOutput = "Launched DDLC story.";
                    return;
                }

                if (launcher.ActiveAppId == targetId)
                {
                    consoleOutput = "Desktop app '" + app + "' is already open.";
                    return;
                }

                launcher.SwitchToApp(targetId);
                consoleOutput = "Opened desktop app: " + app + ".";
            });
        }

        private bool TryParseSlot(string slotText, out int slot)
        {
            if (!int.TryParse(slotText, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot))
            {
                consoleOutput = "Save slot must be a number.";
                return false;
            }
            if (Renpy.Saves == null)
            {
                consoleOutput = "Save manager is not active yet.";
                return false;
            }
            return true;
        }

        public void SaveState(string slotText)
        {
            Run("save", delegate
            {
                int slot;
                if (!TryParseSlot(slotText, out slot)) return;
                Renpy.Saves.Save(slot, true);
                consoleOutput = "Requested quick-save to slot " + slot + ".";
            });
        }

        public void LoadState(string slotText)
        {
            Run("load", delegate
            {
                int slot;
                if (!TryParseSlot(slotText, out slot)) return;
                ResetCustomCursor();
                Renpy.Saves.Load(slot, true);
                consoleOutput = "Requested load from slot " + slot + ".";
            });
        }

        public void DeleteState(string slotText)
        {
            Run("delete save", delegate
            {
                int slot;
                if (!TryParseSlot(slotText, out slot)) return;
                Renpy.Saves.Delete(slot);
                consoleOutput = "Requested deletion of save slot " + slot + ".";
            });
        }

        public void ReloadScene()
        {
            Run("reload scene", delegate
            {
                SetPhotoMode(false);
                ResetCustomCursor();
                Time.timeScale = 1f;
                LauncherMain launcher = FindLauncher();
                UnityEngine.SceneManagement.Scene active = SceneManager.GetActiveScene();
                if (launcher != null && SceneManager.sceneCount > 1 && active.name == "DDLCMain" && main != null)
                {
                    // DDLCMain is loaded additively alongside LauncherScene; a single-scene LoadScene
                    // would destroy LauncherMain and VirtualFileSystem. Unload via ReturnToLauncher and relaunch.
                    pendingReloadDdlc = true;
                    pendingReloadDeadline = Time.unscaledTime + 12f;
                    main.ReturnToLauncher();
                    consoleOutput = "Reloading DDLC+ via virtual desktop (preserving LauncherScene)...";
                    return;
                }
                if (launcher != null && launcher.IsLauncherActive())
                {
                    LauncherAppId cur = launcher.ActiveAppId;
                    if (cur != LauncherAppId.None)
                    {
                        launcher.SwitchToApp(cur);
                        consoleOutput = "Reloaded active launcher app: " + cur + ".";
                        return;
                    }
                }
                SceneManager.LoadScene(active.buildIndex);
                consoleOutput = "Active scene reloaded.";
            });
        }

        // DESTRUCTIVE: LaunchDDLC(true) wipes DDLC data. UI callers must use ConfirmGate.
        public void RestartGameState()
        {
            Run("restart", delegate
            {
                SetPhotoMode(false);
                ResetCustomCursor();
                RenpyLauncher.DesktopApp desktop = UnityEngine.Object.FindObjectOfType<RenpyLauncher.DesktopApp>();
                if (desktop != null)
                {
                    desktop.LaunchDDLC(true);
                    consoleOutput = "Reset DDLC data and relaunched the story from the virtual desktop.";
                    return;
                }

                if (EnsureMain())
                {
                    Renpy.ResetExecutionVariables();
                    main.QuitToMain(true);
                    consoleOutput = "Reset active DDLC story variables and returned to the main menu.";
                    return;
                }

                RenpyLauncher.LauncherMain launcher = UnityEngine.Object.FindObjectOfType<RenpyLauncher.LauncherMain>();
                if (launcher != null)
                {
                    launcher.ResetDDLC();
                    consoleOutput = "Requested a full DDLC reset from the launcher.";
                    return;
                }

                consoleOutput = "Reset is available from the DDLC story or virtual desktop, not this screen.";
            });
        }

        public void SkipCurrentDialogue()
        {
            var effects = UnityEngine.Object.FindObjectsOfType<TextTypewriterEffect.TextTypewriterEffect>();
            for (int i = 0; i < effects.Length; i++)
                effects[i].ShowTextImmediately();
            consoleOutput = "Typewriter dialogue completed on " + effects.Length + " object(s).";
        }

        // ---------------------------------------------------------------- virtual file system

        private static List<FileBrowserEntries.FileBrowserEntry> GetVirtualEntries()
        {
            if (VirtualFileSystem.Instance == null) return null;
            FileBrowserEntries entries = VirtualFileSystem.Entries;
            return entries == null ? null : entries.Entries;
        }

        public void SetAllVirtualFileDeletion(bool enabled)
        {
            Run("file deletion", delegate
            {
                List<FileBrowserEntries.FileBrowserEntry> entries = GetVirtualEntries();
                if (entries == null)
                {
                    consoleOutput = "Virtual file system is not initialized yet.";
                    return;
                }
                int count = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    FileBrowserEntries.FileBrowserEntry entry = entries[i];
                    if (entry == null || entry.AssetType == FileBrowserEntries.FileBrowserEntry.Type.Directory) continue;
                    if (enabled) entry.EnableDeletion();
                    else entry.PreventDeletion();
                    count++;
                }
                consoleOutput = (enabled ? "Enabled" : "Protected") + " deletion for " + count + " virtual file(s).";
            });
        }

        public void RevealDesktopFiles()
        {
            Run("reveal files", delegate
            {
                List<FileBrowserEntries.FileBrowserEntry> entries = GetVirtualEntries();
                if (entries == null)
                {
                    consoleOutput = "Virtual file system is not initialized yet.";
                    return;
                }
                int revealed = 0;
                int timeUnlocked = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    FileBrowserEntries.FileBrowserEntry entry = entries[i];
                    if (entry == null) continue;
                    entry.Visible = true;
                    if (entry.AccessHour != 0 || entry.AccessMinute != 0)
                    {
                        entry.AccessHour = 0;
                        entry.AccessMinute = 0;
                        timeUnlocked++;
                    }
                    if (entry.AssetType != FileBrowserEntries.FileBrowserEntry.Type.Directory)
                    {
                        entry.EnableDeletion();
                        if (entry.Asset != null && !string.IsNullOrEmpty(entry.Asset.Path))
                            entry.Flags |= FileBrowserEntries.FileBrowserEntry.EntryFlags.Open;
                    }
                    revealed++;
                }
                savedTimeLocks.Clear();
                consoleOutput = revealed == 0
                    ? "No virtual files were found."
                    : "Revealed " + revealed + " virtual file/folder entries" + (timeUnlocked > 0 ? " and cleared " + timeUnlocked + " time lock(s)." : ".") + " Reopen Files to refresh if already open.";
            });
        }

        private void RestoreSavedTimeLocks()
        {
            List<FileBrowserEntries.FileBrowserEntry> entries = GetVirtualEntries();
            if (entries == null || savedTimeLocks.Count == 0) return;
            for (int i = 0; i < entries.Count; i++)
            {
                FileBrowserEntries.FileBrowserEntry entry = entries[i];
                if (entry == null || string.IsNullOrEmpty(entry.Path)) continue;
                int[] orig;
                if (savedTimeLocks.TryGetValue(entry.Path, out orig))
                {
                    entry.AccessHour = orig[0];
                    entry.AccessMinute = orig[1];
                }
            }
            savedTimeLocks.Clear();
        }

        private void ApplyClockOverrideVisual()
        {
            LauncherMain launcher = FindLauncher();
            DesktopApp desktop = launcher != null
                ? launcher.GetApp<DesktopApp>(LauncherAppId.Desktop)
                : UnityEngine.Object.FindObjectOfType<DesktopApp>();
            if (desktop == null || desktop.ClockText == null) return;

            CultureInfo culture;
            try { culture = Renpy.GetCurrentCultureInfo(); }
            catch (Exception) { culture = CultureInfo.InvariantCulture; }
            DateTime fake = new DateTime(2021, 6, 30, clockOverrideHour, clockOverrideMinute, 0);
            desktop.ClockText.text = fake.ToString(culture.DateTimeFormat.ShortTimePattern, culture);
        }

        public void ResetDesktopClock()
        {
            Run("reset clock", delegate
            {
                clockOverrideActive = false;
                RestoreSavedTimeLocks();
                LauncherMain launcher = FindLauncher();
                DesktopApp desktop = launcher != null
                    ? launcher.GetApp<DesktopApp>(LauncherAppId.Desktop)
                    : UnityEngine.Object.FindObjectOfType<DesktopApp>();
                if (desktop != null) desktop.ForceUpdateTime();
                consoleOutput = "Virtual desktop clock restored to system time.";
            });
        }

        public void SetDesktopClock(string value)
        {
            Run("desktop clock", delegate
            {
                string[] parts = (value ?? "").Split(':');
                int hour;
                int minute;
                if (parts.Length != 2 ||
                    !int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out hour) ||
                    !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out minute))
                {
                    consoleOutput = "Clock must use HH:MM.";
                    return;
                }

                clockOverrideHour = Mathf.Clamp(hour, 0, 23);
                clockOverrideMinute = Mathf.Clamp(minute, 0, 59);
                clockOverrideActive = true;

                // FileBrowserApp checks DateTime.Now directly against AccessHour (hour % 12) and AccessMinute,
                // so unlock any virtual files whose time window matches the forced clock.
                RestoreSavedTimeLocks();
                int unlockedForTime = 0;
                List<FileBrowserEntries.FileBrowserEntry> entries = GetVirtualEntries();
                if (entries != null)
                {
                    int hour12 = clockOverrideHour % 12;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        FileBrowserEntries.FileBrowserEntry entry = entries[i];
                        if (entry == null || (entry.AccessHour == 0 && entry.AccessMinute == 0)) continue;
                        if (entry.AccessHour == hour12 && entry.AccessMinute == clockOverrideMinute)
                        {
                            if (!string.IsNullOrEmpty(entry.Path))
                                savedTimeLocks[entry.Path] = new[] { entry.AccessHour, entry.AccessMinute };
                            entry.AccessHour = 0;
                            entry.AccessMinute = 0;
                            unlockedForTime++;
                        }
                    }
                }

                ApplyClockOverrideVisual();
                string formatted = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", clockOverrideHour, clockOverrideMinute);
                consoleOutput = "Pinned virtual desktop clock to " + formatted +
                    (unlockedForTime > 0 ? " (unlocked " + unlockedForTime + " time-locked file(s) matching that time)." : ".");
            });
        }

        // ---------------------------------------------------------------- Ren'Py tables

        public void RefreshLabels()
        {
            labels.Clear();
            if (!EnsureMain() || main.Blocks == null)
                return;

            FieldInfo field = FindField(main.Blocks.GetType(), "blocks");
            var map = field == null ? null : field.GetValue(main.Blocks) as IDictionary;
            if (map == null)
            {
                consoleOutput = "Could not read the label table (no 'blocks' dictionary on " + main.Blocks.GetType().FullName + "). Use 'Dump main'.";
                return;
            }
            foreach (DictionaryEntry item in map)
                if (item.Key != null)
                    labels.Add(item.Key.ToString());
            labels.Sort(StringComparer.OrdinalIgnoreCase);
            consoleOutput = "Discovered " + labels.Count + " labels.";
        }

        public void RefreshFlags()
        {
            flags.Clear();
            if (!EnsureMain()) return;
            var context = main.GetExecutionContext();
            if (context == null) return;

            FieldInfo field = FindField(context.GetType(), "m_ExecutionVariables");
            var map = field == null ? null : field.GetValue(context) as IDictionary;
            if (map == null)
            {
                consoleOutput = "Could not read execution variables on " + context.GetType().FullName + ".";
                return;
            }
            foreach (DictionaryEntry item in map)
                if (item.Key != null)
                    flags.Add(item.Key.ToString());
            flags.Sort(StringComparer.OrdinalIgnoreCase);
            consoleOutput = "Discovered " + flags.Count + " execution variables.";
        }

        public void RefreshEvents()
        {
            events.Clear();
            if (!EnsureMain()) return;
            // paramActions is usually declared on RenpyMainBase, not the concrete subclass,
            // so the field search has to walk the base types.
            FieldInfo field = FindField(main.GetType(), "paramActions");
            var map = field == null ? null : field.GetValue(main) as IDictionary;
            if (map != null)
            {
                foreach (DictionaryEntry item in map)
                    if (item.Key != null)
                        events.Add(item.Key.ToString());
                events.Sort(StringComparer.OrdinalIgnoreCase);
            }
            consoleOutput = "Discovered " + events.Count + " registered events.";
        }

        public void SetFlag(string name, string value)
        {
            Run("set flag", delegate
            {
                if (!EnsureMain()) return;
                var context = main.GetExecutionContext();
                if (context == null)
                {
                    consoleOutput = "No active Ren'Py execution context.";
                    return;
                }

                bool boolValue;
                float floatValue;
                // SimpleExpressionEngine stores booleans as Float (1f / 0f); storing a boxed bool
                // via SetVariableObject creates an ObjectRef whose GetBool() is always true (non-null).
                string existing = ExistingVariableType(name);
                if (existing == "String")
                    context.SetVariableString(name, value);
                else if (bool.TryParse(value, out boolValue))
                    context.SetVariableFloat(name, boolValue ? 1f : 0f);
                else if (float.TryParse((value ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out floatValue))
                    context.SetVariableFloat(name, floatValue);
                else
                    context.SetVariableString(name, value);

                if (name != null && name.StartsWith("persistent.", StringComparison.Ordinal) && Renpy.Saves != null)
                {
                    try { Renpy.Saves.SavePersistent(); } catch (Exception) { }
                }

                consoleOutput = "Set " + name + " = " + value;
            });
        }

        // ---------------------------------------------------------------- unlocks / achievements

        // DESTRUCTIVE: UI callers must use ConfirmGate.
        public void ResetSteamAchievements()
        {
            Run("reset achievements", delegate
            {
                RenPyParser.Achievements.AchievementSystem system = RenPyParser.Achievements.AchievementSystem.Instance;
                if (system == null)
                {
                    consoleOutput = "AchievementSystem is not initialized yet.";
                    return;
                }
                system.ResetAchievements();
                consoleOutput = "Requested an achievement reset from DDLC+.";
            });
        }

        // ---------------------------------------------------------------- camera / console

        public void ToggleFreeCamera()
        {
            Run("free camera", delegate
            {
                if (!freeCameraEnabled)
                {
                    if (!EnsureMain()) return;
                    freeCamera = main.Camera != null ? main.Camera : Camera.main;
                    if (freeCamera == null)
                    {
                        consoleOutput = "No active game camera found.";
                        return;
                    }
                    savedCameraParent = freeCamera.transform.parent;
                    savedCameraPosition = freeCamera.transform.position;
                    savedCameraRotation = freeCamera.transform.rotation;
                    freeCamera.transform.SetParent(null, true);
                    freeCameraEnabled = true;
                    consoleOutput = "Free camera enabled. WASD/QE move; hold RMB to look.";
                }
                else
                {
                    if (freeCamera != null)
                    {
                        freeCamera.transform.SetParent(savedCameraParent, true);
                        freeCamera.transform.position = savedCameraPosition;
                        freeCamera.transform.rotation = savedCameraRotation;
                    }
                    if (RenpyScreenManager.Instance != null && RenpyScreenManager.Instance.GameUICanvas != null)
                        RenpyScreenManager.Instance.GameUICanvas.enabled = true;
                    freeCameraEnabled = false;
                    consoleOutput = "Free camera disabled.";
                }
            });
        }

        public void ExecuteCommand(string input)
        {
            if (string.IsNullOrEmpty(input) || input.Trim().Length == 0) return;
            string[] parts = input.Trim().Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            string op = parts[0].ToLowerInvariant();
            if (op == "help")
                consoleOutput = "reload | restart | skip | skipall | scene <label> | flag <n> <value> | unlockall | poem <sayori|natsuki|yuri> | camera free|lock | desktop reveal | labels dump";
            else if (op == "reload") ReloadScene();
            else if (op == "restart") RestartGameState();
            else if (op == "skip") SkipCurrentDialogue();
            else if (op == "skipall") ToggleSkipAll();
            else if (op == "scene" && parts.Length >= 2) HardJump(parts[1]);
            else if (op == "flag" && parts.Length >= 3) SetFlag(parts[1], parts[2]);
            else if (op == "unlockall") UnlockAllContent();
            else if (op == "poem" && parts.Length >= 2) PerfectPoem(parts[1]);
            else if (op == "camera" && parts.Length >= 2)
            {
                bool wantsFree = parts[1].Equals("free", StringComparison.OrdinalIgnoreCase);
                if (wantsFree != freeCameraEnabled) ToggleFreeCamera();
            }
            else if (op == "desktop" && parts.Length >= 2 && parts[1].Equals("reveal", StringComparison.OrdinalIgnoreCase)) RevealDesktopFiles();
            else if (op == "labels" && parts.Length >= 2 && parts[1].Equals("dump", StringComparison.OrdinalIgnoreCase)) ExportLabels();
            else consoleOutput = "Unknown command. Type help.";
        }

        // ---------------------------------------------------------------- diagnostics

        public void ExportLabels()
        {
            Run("export labels", delegate
            {
                RefreshLabels();
                string path = Path.Combine(DataDirectory, "labels.txt");
                File.WriteAllLines(path, labels.ToArray());
                consoleOutput = "Wrote " + labels.Count + " labels to " + path;
            });
        }

        public void DumpTarget(string which)
        {
            Run("dump", delegate
            {
                object target = null;
                string file = which + "_fields.txt";
                if (which == "poem") target = UnityEngine.Object.FindObjectOfType<PoetryGameScreen>();
                else if (which == "desktop") target = UnityEngine.Object.FindObjectOfType<RenpyLauncher.DesktopApp>();
                else if (which == "unlock") target = UnlockSystem.Instance;
                else if (which == "main") { if (EnsureMain()) target = main; }
                if (target == null)
                {
                    consoleOutput = "Nothing to dump: the " + which + " object is not active right now.";
                    return;
                }

                var sb = new StringBuilder();
                for (Type t = target.GetType(); t != null && t != typeof(object); t = t.BaseType)
                {
                    sb.AppendLine("== " + t.FullName);
                    FieldInfo[] fields = t.GetFields(AnyInstance | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        string value;
                        try
                        {
                            object v = fields[i].GetValue(target);
                            value = v == null ? "null" : v.ToString();
                            if (value.Length > 120) value = value.Substring(0, 120) + "...";
                        }
                        catch (Exception ex) { value = "<" + ex.GetType().Name + ">"; }
                        sb.AppendLine("  " + fields[i].FieldType.Name + " " + fields[i].Name + " = " + value);
                    }
                    MethodInfo[] methods = t.GetMethods(AnyInstance | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < methods.Length; i++)
                        sb.AppendLine("  method " + methods[i].Name + "(" + methods[i].GetParameters().Length + " args)");
                }
                string path = Path.Combine(DataDirectory, file);
                File.WriteAllText(path, sb.ToString());
                consoleOutput = "Wrote " + path;
            });
        }

        // ---------------------------------------------------------------- helpers

        private void Run(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Exception root = ex.GetBaseException();
                consoleOutput = name + " failed: " + root.GetType().Name + ": " + root.Message;
                Debug.LogError("[DDLCPlusDevMenu] " + name + " failed: " + ex);
            }
        }

        private bool EnsureMain()
        {
            if (main == null)
                main = UnityEngine.Object.FindObjectOfType<RenpyMainBase>();
            if (main != null) return true;
            consoleOutput = "RenpyMainBase is not active yet.";
            return false;
        }

        private void UpdateFreeCamera()
        {
            if (freeCamera == null) return;
            // Do not fly the camera while a text box has keyboard focus.
            if (GUIUtility.keyboardControl != 0) return;
            float speed = Input.GetKey(KeyCode.LeftShift) ? 12f : 4f;
            Vector3 movement = new Vector3(Input.GetAxisRaw("Horizontal"), 0f, Input.GetAxisRaw("Vertical"));
            if (Input.GetKey(KeyCode.E)) movement.y += 1f;
            if (Input.GetKey(KeyCode.Q)) movement.y -= 1f;
            freeCamera.transform.position += freeCamera.transform.TransformDirection(movement.normalized) * speed * Time.unscaledDeltaTime;
            if (Input.GetMouseButton(1))
            {
                float yaw = Input.GetAxis("Mouse X") * 3f;
                float pitch = Input.GetAxis("Mouse Y") * 3f;
                freeCamera.transform.Rotate(-pitch, yaw, 0f, Space.Self);
            }
        }

        // GetField on a derived type does not return private fields declared on a base
        // class, so every reflective lookup walks the hierarchy.
        private static FieldInfo FindField(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, AnyInstance | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }

        private static MethodInfo FindMethod(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                MethodInfo[] all = t.GetMethods(AnyInstance | BindingFlags.DeclaredOnly);
                for (int i = 0; i < all.Length; i++)
                    if (all[i].Name == name)
                        return all[i];
            }
            return null;
        }

        private static bool InvokeNoArgs(object target, string methodName)
        {
            MethodInfo m = FindMethod(target.GetType(), methodName);
            if (m == null) return false;
            ParameterInfo[] ps = m.GetParameters();
            object[] args = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
                args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue :
                    (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
            m.Invoke(target, args);
            return true;
        }

        // Returns false (instead of silently doing nothing) when no candidate member exists
        // or the value cannot be converted, so callers never report a fake success.
        private static bool TrySetMember(object target, string[] names, object value, out string used)
        {
            used = null;
            if (target == null) return false;
            Type type = target.GetType();
            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    FieldInfo f = FindField(type, names[i]);
                    if (f != null)
                    {
                        f.SetValue(target, ConvertTo(value, f.FieldType));
                        used = f.Name;
                        return true;
                    }
                    PropertyInfo p = type.GetProperty(names[i], AnyInstance);
                    if (p != null && p.CanWrite)
                    {
                        p.SetValue(target, ConvertTo(value, p.PropertyType), null);
                        used = p.Name;
                        return true;
                    }
                }
                catch (Exception) { }
            }
            return false;
        }

        private static object ConvertTo(object value, Type type)
        {
            if (value == null || type.IsInstanceOfType(value)) return value;
            if (type.IsEnum) return Enum.ToObject(type, value);
            return Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
        }
    }
}
