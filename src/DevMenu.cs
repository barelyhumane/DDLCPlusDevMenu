using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DDLCPlusDevMenu
{
    // Entry point used by the simple DDLC+ mod loaders.
    public static class Mod
    {
        private static DevMenuBehaviour instance;

        public static void Start()
        {
            if (instance != null)
                return;

            Debug.Log("[DDLCPlusDevMenu] Mod.Start invoked.");
            var host = new GameObject("DDLCPlusDevMenu");
            UnityEngine.Object.DontDestroyOnLoad(host);
            instance = host.AddComponent<DevMenuBehaviour>();
            Debug.Log("[DDLCPlusDevMenu] Developer menu created. Press F8 to toggle.");
        }
    }

    internal sealed class DevMenuBehaviour : MonoBehaviour
    {
        private readonly SteamAchievementBridge achievements = new SteamAchievementBridge();
        private readonly DDLCPlusRuntime runtime = new DDLCPlusRuntime();
        private readonly ScreenEffects effects = new ScreenEffects();
        private readonly MenuTheme theme = new MenuTheme();
        private readonly MenuInputBlocker inputBlocker = new MenuInputBlocker();
        private readonly CommandPalette palette = new CommandPalette();
        private readonly List<AchievementRow> rows = new List<AchievementRow>();

        private readonly string[] tabNames =
        {
            "Home",
            "Story & Scenes",
            "Composer",
            "Poems",
            "Effects & Remix",
            "Unlocks & Steam",
            "Desktop",
            "Debug & Tools"
        };

        private static readonly string[] RosterNames = { "Sayori", "Natsuki", "Yuri", "Monika" };

        private Rect window = new Rect(32f, 32f, 1024f, 720f);
        private Vector2 contentScroll;
        private Vector2 achScroll;
        private bool visible;
        private bool guiLogged;
        private bool updateLogged;
        private bool updateFaulted;
        private bool showFps = true;
        private bool paused;
        private float fps;
        private float fpsTimer;
        private int fpsFrames;
        private int lastToggleFrame = -1;
        private float startTime;
        private int tab;
        private int pendingTab = -1;
        private bool pendingClearSearch;
        private bool pendingUnfocus;
        private string searchQuery = "";
        private string footerMessage = "Press F8 to open the developer menu";
        private int seenRuntimeStatusVersion = -1;
        private float stageDragWidth = 360f;
        private GUIStyle centeredIconStyle;

        private bool resizing;
        private Vector2 resizeStartMouse;
        private Vector2 resizeStartSize;
        private bool prefsDirty;
        private string prefsPath;

        private bool overlayOn;
        private string overlayText = "";
        private string overlayCache = "";
        private float nextOverlay;
        private float nextAchPoll;

        private string effectSeconds = "3";
        private float effectIntensity = 0.8f;
        private string exactLabel = "start";
        private string desktopClock = "12:00";
        private string timeScale = "1";
        private string saveSlot = "0";

        private void Awake()
        {
            Debug.Log("[DDLCPlusDevMenu] DevMenuBehaviour.Awake invoked.");
        }

        private void Start()
        {
            // Run Unity-API initialization on the main thread (Awake can run on the native bootstrap thread).
            startTime = Time.unscaledTime;
            try
            {
                prefsPath = Path.Combine(runtime.DataDirectory, "ui_prefs.txt");
                UiPrefsData prefs = UiPrefs.Load(prefsPath);
                theme.SetTheme(prefs.Theme);
                if (prefs.HasRect)
                    window = UiPrefs.ClampWindowRect(new Rect(prefs.X, prefs.Y, prefs.Width, prefs.Height), Screen.width, Screen.height);
                else
                    window = UiPrefs.ClampWindowRect(window, Screen.width, Screen.height);
            }
            catch (Exception) { }

            palette.Configure(
                tabNames,
                SelectTab,
                ToggleThemeAndSave,
                ReloadScene,
                StopAllEffects,
                runtime,
                effects);

            RefreshAchievements();
            runtime.RefreshRuntimeLists();
            seenRuntimeStatusVersion = runtime.StatusVersion;
        }

        private void Update()
        {
            if (!updateLogged)
            {
                Debug.Log("[DDLCPlusDevMenu] Update invoked.");
                updateLogged = true;
            }

            // Restore any previous frame's camera shake BEFORE free-camera / runtime movement runs.
            effects.RestoreCamera();
            effects.Tick();

            // A throwing runtime.Update() would otherwise spam the log every frame.
            try
            {
                runtime.Update();
            }
            catch (Exception ex)
            {
                if (!updateFaulted)
                {
                    updateFaulted = true;
                    Debug.LogError("[DDLCPlusDevMenu] runtime.Update failed (further errors suppressed): " + ex);
                    SetLocalStatus("A background feature failed; see the Unity log.");
                }
            }

            SyncFooterStatus();

            bool typing = visible && GUIUtility.keyboardControl != 0;
            runtime.SetTypingSuppressed(typing);
            inputBlocker.Sync(visible, window, typing);

            if (Input.GetKeyDown(KeyCode.F11))
                StopAllEffects();

            if (Input.GetKeyDown(KeyCode.F8))
                ToggleMenu();

            if (!typing)
            {
                if (Input.GetKeyDown(KeyCode.F7))
                    runtime.TogglePhotoMode();
                if (Input.GetKeyDown(KeyCode.F9))
                    SetPaused(!paused);
                if (Input.GetKeyDown(KeyCode.F10))
                    ReloadScene();
            }

            PollAchievements();

            fpsFrames++;
            fpsTimer += Time.unscaledDeltaTime;
            if (fpsTimer >= 0.5f)
            {
                fps = fpsFrames / fpsTimer;
                fpsFrames = 0;
                fpsTimer = 0f;
            }
        }

        private void LateUpdate()
        {
            runtime.LateUpdate();
            effects.ApplyShake(runtime.GameCamera);
        }

        private void OnDestroy()
        {
            effects.StopAll();
            inputBlocker.Dispose();
            runtime.Cleanup();
            theme.Dispose();
            Debug.Log("[DDLCPlusDevMenu] DevMenuBehaviour destroyed.");
        }

        // F8 is read from both Update and OnGUI (the second covers builds where legacy
        // input is flaky); the frame check stops one key press toggling twice.
        private void ToggleMenu()
        {
            if (lastToggleFrame == Time.frameCount)
                return;
            lastToggleFrame = Time.frameCount;
            visible = !visible;
            if (!visible)
            {
                resizing = false;
                runtime.SetTypingSuppressed(false);
                inputBlocker.Sync(false, window, false);
            }
            Debug.Log("[DDLCPlusDevMenu] F8 toggled menu: " + visible);
        }

        private void SelectTab(int index)
        {
            if (index < 0 || index >= tabNames.Length) return;
            pendingTab = index;
            pendingClearSearch = true;
            pendingUnfocus = true;
        }

        private void ClearSearch()
        {
            pendingClearSearch = true;
            pendingUnfocus = true;
        }

        private void ApplyPendingUiTransitions()
        {
            if (pendingTab >= 0)
            {
                tab = pendingTab;
                pendingTab = -1;
                contentScroll = Vector2.zero;
            }
            if (pendingClearSearch)
            {
                searchQuery = "";
                pendingClearSearch = false;
            }
            if (pendingUnfocus)
            {
                GUIUtility.keyboardControl = 0;
                pendingUnfocus = false;
            }
        }

        private void ToggleThemeAndSave()
        {
            theme.ToggleTheme();
            SavePrefs();
            SetLocalStatus("Theme set to " + (theme.Kind == ThemeKind.MetaverseDark ? "Obsidian Graphite" : "Warm Paper"));
        }

        private void StopAllEffects()
        {
            effects.StopAll();
            runtime.StopNativeEffects();
            SetLocalStatus("All screen and native effects stopped (F11).");
        }

        private void SavePrefs()
        {
            if (string.IsNullOrEmpty(prefsPath)) return;
            UiPrefs.Save(prefsPath, new UiPrefsData
            {
                Theme = theme.Kind,
                X = window.x,
                Y = window.y,
                Width = window.width,
                Height = window.height,
                HasRect = true
            });
        }

        private void SetLocalStatus(string message)
        {
            footerMessage = message ?? "";
            seenRuntimeStatusVersion = runtime.StatusVersion;
        }

        private void SyncFooterStatus()
        {
            int ver = runtime.StatusVersion;
            if (ver != seenRuntimeStatusVersion)
            {
                seenRuntimeStatusVersion = ver;
                footerMessage = runtime.Status;
            }
        }

        // ---------------------------------------------------------------- OnGUI

        private void OnGUI()
        {
            if (!guiLogged)
            {
                Debug.Log("[DDLCPlusDevMenu] OnGUI invoked.");
                guiLogged = true;
            }

            Event ev = Event.current;
            if (ev.type == EventType.KeyDown)
            {
                if (ev.keyCode == KeyCode.F8)
                {
                    ToggleMenu();
                    ev.Use();
                }
                else if (visible && ev.keyCode == KeyCode.Escape && (searchQuery.Length > 0 || GUIUtility.keyboardControl != 0))
                {
                    ClearSearch();
                    ev.Use();
                }
            }

            // Clicking outside the menu releases any focused IMGUI text field so game input/dismiss is never stuck.
            if (visible && ev.type == EventType.MouseDown && !window.Contains(ev.mousePosition) && GUIUtility.keyboardControl != 0)
            {
                GUIUtility.keyboardControl = 0;
                runtime.SetTypingSuppressed(false);
                inputBlocker.Sync(true, window, false);
            }

            // Apply deferred tab/search/unfocus transitions strictly during EventType.Layout
            // so Layout and Repaint/MouseUp always draw the exact same GUILayout control tree.
            if (ev.type == EventType.Layout)
                ApplyPendingUiTransitions();

            // Screen effects are drawn first so they sit under the debug overlay and the menu.
            effects.Draw();

            if (overlayOn)
            {
                theme.EnsureBuilt();
                if (Time.unscaledTime >= nextOverlay)
                {
                    nextOverlay = Time.unscaledTime + 0.25f;
                    overlayCache = runtime.OverlayInfo();
                }
                string header = overlayText.Length > 0 ? overlayText + "\n" : "";
                GUIStyle overlayStyle = theme.Skin != null ? theme.Skin.box : GUI.skin.box;
                GUI.Box(new Rect(Screen.width - 640f, 8f, 632f, 150f), header + string.Format(CultureInfo.InvariantCulture, "FPS {0:0}\n", fps) + overlayCache, overlayStyle);
            }

            if (!visible)
            {
                if (GUIUtility.keyboardControl != 0) GUIUtility.keyboardControl = 0;
                if (Time.unscaledTime - startTime < 10f)
                    GUI.Label(new Rect(12f, 12f, 360f, 28f), "DDLC+ Developer Menu loaded - press F8");
                return;
            }

            // Handle active bottom-right resize drag in screen space so fast cursor motion never drops it.
            if (resizing)
            {
                if (ev.rawType == EventType.MouseUp)
                {
                    resizing = false;
                    SavePrefs();
                }
                else if (ev.type == EventType.MouseDrag || ev.type == EventType.MouseMove || ev.type == EventType.Repaint)
                {
                    Vector2 delta = ev.mousePosition - resizeStartMouse;
                    window.width = resizeStartSize.x + delta.x;
                    window.height = resizeStartSize.y + delta.y;
                }
            }

            window = UiPrefs.ClampWindowRect(window, Screen.width, Screen.height);
            theme.EnsureBuilt();

            Rect beforeDrag = window;
            GUISkin prevSkin = GUI.skin;
            try
            {
                GUI.skin = theme.Skin;
                window = GUI.Window(GetInstanceID(), window, DrawWindow, GUIContent.none, theme.Window);
            }
            finally
            {
                GUI.skin = prevSkin;
            }

            if (window.position != beforeDrag.position)
                prefsDirty = true;
            if (prefsDirty && ev.rawType == EventType.MouseUp)
            {
                prefsDirty = false;
                SavePrefs();
            }

            // Keep raycast shield aligned right away when dragging or resizing.
            inputBlocker.Sync(true, window, GUIUtility.keyboardControl != 0);
        }

        private void DrawWindow(int windowId)
        {
            if (centeredIconStyle == null)
            {
                centeredIconStyle = new GUIStyle
                {
                    alignment = TextAnchor.MiddleCenter,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }

            const float sidebarWidth = 224f;
            bool searching = searchQuery.Trim().Length > 0;

            GUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));

            // ---- Left Sidebar (224px, #0f0f10 graphite / #f1ede5 warm paper) ----
            GUILayout.BeginVertical(theme.Sidebar, GUILayout.Width(sidebarWidth), GUILayout.ExpandHeight(true));

            // Brand header row (32px)
            GUILayout.BeginHorizontal(GUILayout.Height(32f));
            GUILayout.Label(new GUIContent("  DDLC+ Dev", theme.BrandMark), theme.BrandTitle, GUILayout.Height(28f), GUILayout.ExpandWidth(true));
            if (GUILayout.Button(new GUIContent(theme.IconTheme, theme.ThemeShortLabel()), theme.IconButton))
                ToggleThemeAndSave();
            GUILayout.EndHorizontal();

            GUILayout.Space(12f);

            // Embedded search box with inline icon and Esc keycap
            GUILayout.BeginHorizontal(theme.SearchBox, GUILayout.Height(32f));
            GUILayout.Label(theme.IconSearch, centeredIconStyle, GUILayout.Width(18f), GUILayout.Height(22f));
            GUI.SetNextControlName("DevMenuSearch");
            searchQuery = GUILayout.TextField(searchQuery, theme.SearchInputBare, GUILayout.ExpandWidth(true), GUILayout.Height(22f));
            Rect searchRect = GUILayoutUtility.GetLastRect();
            if (string.IsNullOrEmpty(searchQuery) && GUI.GetNameOfFocusedControl() != "DevMenuSearch")
                GUI.Label(searchRect, "Search", theme.SearchPlaceholder);
            if (searchQuery.Length > 0)
            {
                if (GUILayout.Button("Esc", theme.Keycap, GUILayout.Width(32f), GUILayout.Height(20f)))
                    ClearSearch();
            }
            else
            {
                GUILayout.Label("Esc", theme.Keycap, GUILayout.Width(32f), GUILayout.Height(20f));
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(12f);
            MenuTheme.Hairline();

            // Navigation group (8 tabs with 16x16 monochrome line icons)
            GUILayout.Label("Navigation", theme.SidebarGroupLabel);
            for (int i = 0; i < tabNames.Length; i++)
            {
                bool active = !searching && tab == i;
                Texture2D icon = active
                    ? (theme.TabIconsActive != null && i < theme.TabIconsActive.Length ? theme.TabIconsActive[i] : null)
                    : (theme.TabIconsMuted != null && i < theme.TabIconsMuted.Length ? theme.TabIconsMuted[i] : null);
                if (GUILayout.Button(new GUIContent("  " + tabNames[i], icon), active ? theme.SidebarButtonActive : theme.SidebarButton, GUILayout.Height(32f)))
                    SelectTab(i);
            }

            GUILayout.Space(8f);
            MenuTheme.Hairline();

            // Characters live .chr roster (clicks jump to Composer with that girl selected)
            GUILayout.Label("Characters", theme.SidebarGroupLabel);
            for (int g = 0; g < RosterNames.Length; g++)
            {
                bool exists;
                bool ready = runtime.TryGetCharacterExists(g, out exists);
                Texture2D dot = (!ready || exists)
                    ? (theme.CharacterDots != null && g < theme.CharacterDots.Length ? theme.CharacterDots[g] : null)
                    : theme.CharacterDotDeleted;

                GUILayout.BeginHorizontal(GUILayout.Height(24f));
                if (GUILayout.Button(new GUIContent("  " + RosterNames[g], dot), theme.RosterRowButton, GUILayout.ExpandWidth(true), GUILayout.Height(24f)))
                {
                    runtime.SelectComposerGirl(g);
                    SelectTab(2);
                }
                string statusText = !ready ? "—" : (exists ? "ok" : "del");
                GUILayout.Label(statusText, (!ready || exists) ? theme.RosterStatusOk : theme.RosterStatusDeleted, GUILayout.Width(30f), GUILayout.Height(24f));
                GUILayout.EndHorizontal();
            }

            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();

            // ---- Right Main Stage (#141415 graphite / #f7f4ee warm paper) ----
            GUILayout.BeginVertical(theme.Stage, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));

            // Top stage breadcrumb header bar (44px)
            GUILayout.BeginHorizontal(theme.StageHeader, GUILayout.Height(44f));
            Texture2D crumbIcon = searching
                ? theme.IconSearch
                : (theme.TabIconsMuted != null && tab < theme.TabIconsMuted.Length ? theme.TabIconsMuted[tab] : null);
            string crumbText = searching ? "Search" : tabNames[tab];
            GUILayout.Label(new GUIContent("  " + crumbText, crumbIcon), theme.BreadcrumbLabel, GUILayout.Height(28f));

            GUILayout.FlexibleSpace();
            Rect dragAreaEnd = GUILayoutUtility.GetLastRect();
            if (Event.current.type == EventType.Repaint && dragAreaEnd.xMax > sidebarWidth + 40f)
                stageDragWidth = dragAreaEnd.xMax - sidebarWidth;

            if (runtime.PhotoModeEnabled)
                GUILayout.Label("Photo Mode", theme.PhotoBadge, GUILayout.Height(22f));

            string sceneName = SceneManager.GetActiveScene().name;
            string pillText = showFps
                ? string.Format(CultureInfo.InvariantCulture, "{0}  ·  {1:0} fps", sceneName, fps)
                : sceneName;
            GUILayout.Label(pillText, theme.Badge, GUILayout.Height(22f));

            GUILayout.Space(4f);
            if (GUILayout.Button(new GUIContent(theme.IconClose, "Close (F8)"), theme.CloseButton))
                ToggleMenu();
            GUILayout.EndHorizontal();

            // Draggable window handles on brand row (excluding theme button) and stage header (excluding badges/close)
            GUI.DragWindow(new Rect(0f, 0f, sidebarWidth - 46f, 44f));
            GUI.DragWindow(new Rect(sidebarWidth, 0f, Mathf.Max(80f, stageDragWidth), 44f));

            // Stage content area (24px horizontal padding, 16px top breathing room)
            GUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));
            GUILayout.Space(24f);
            GUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            GUILayout.Space(16f);

            if (searching)
            {
                GUILayout.Label("Search", theme.PageTitle);
                palette.DrawResults(searchQuery, ClearSearch);
            }
            else
            {
                contentScroll = GUILayout.BeginScrollView(contentScroll, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                GUILayout.Label(tabNames[tab], theme.PageTitle);
                if (tab == 0) DrawHomeTab();
                else if (tab == 1) DrawStoryAndScenesTab();
                else if (tab == 2) runtime.DrawComposerGUI();
                else if (tab == 3) DrawPoemTab();
                else if (tab == 4) DrawEffectsAndRemixTab();
                else if (tab == 5) DrawUnlocksAndSteamTab();
                else if (tab == 6) DrawDesktopTab();
                else DrawDebugAndToolsTab();
                GUILayout.EndScrollView();
            }

            GUILayout.Space(8f);
            GUILayout.EndVertical();
            GUILayout.Space(20f);
            GUILayout.EndHorizontal();

            // Footer bar (32px, top 1px hairline) with keycaps + bottom-right resize grip
            SyncFooterStatus();
            GUILayout.BeginHorizontal(theme.FooterBar, GUILayout.Height(32f));
            GUILayout.Label(footerMessage, theme.FooterStatus, GUILayout.ExpandWidth(true), GUILayout.Height(24f));
            GUILayout.Label("F7", theme.Keycap, GUILayout.ExpandWidth(false), GUILayout.Height(20f));
            GUILayout.Label("Photo", theme.FooterHint, GUILayout.ExpandWidth(false), GUILayout.Height(20f));
            GUILayout.Space(4f);
            GUILayout.Label("F8", theme.Keycap, GUILayout.ExpandWidth(false), GUILayout.Height(20f));
            GUILayout.Label("Menu", theme.FooterHint, GUILayout.ExpandWidth(false), GUILayout.Height(20f));
            GUILayout.Space(4f);
            GUILayout.Label("F11", theme.Keycap, GUILayout.ExpandWidth(false), GUILayout.Height(20f));
            GUILayout.Label("Stop", theme.FooterHint, GUILayout.ExpandWidth(false), GUILayout.Height(20f));
            GUILayout.Space(4f);
            GUILayout.Label("::", theme.ResizeGrip, GUILayout.Width(20f), GUILayout.Height(20f));
            Rect gripRect = GUILayoutUtility.GetLastRect();
            Event cur = Event.current;
            if (cur.type == EventType.MouseDown && cur.button == 0 && gripRect.Contains(cur.mousePosition))
            {
                resizing = true;
                resizeStartMouse = GUIUtility.GUIToScreenPoint(cur.mousePosition);
                resizeStartSize = new Vector2(window.width, window.height);
                cur.Use();
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        // ---------------------------------------------------------------- 8 Consolidated Tabs

        private void DrawHomeTab()
        {
            // Three equal-width summary stat cards
            float statCardWidth = Mathf.Max(150f, (window.width - 224f - 44f - 24f - 18f) / 3f);
            GUILayout.BeginHorizontal();

            GUILayout.BeginVertical(theme.StatCard, GUILayout.Width(statCardWidth));
            GUILayout.Label("Completion", theme.StatLabel);
            GUILayout.Label(runtime.CompletionPercentShort, theme.StatFigure);
            GUILayout.Label("DDLC+ collectibles", theme.StatMeta);
            GUILayout.EndVertical();

            GUILayout.Space(12f);

            GUILayout.BeginVertical(theme.StatCard, GUILayout.Width(statCardWidth));
            GUILayout.Label("Story state", theme.StatLabel);
            GUILayout.Label(runtime.ActLabelShort, theme.StatFigure);
            GUILayout.Label(runtime.PlaythroughMetaShort, theme.StatMeta);
            GUILayout.EndVertical();

            GUILayout.Space(12f);

            GUILayout.BeginVertical(theme.StatCard, GUILayout.ExpandWidth(true));
            GUILayout.Label("Active label", theme.StatLabel);
            string activeLabel = runtime.ActiveLabelSummary;
            GUILayout.Label(activeLabel == "-" ? "—" : activeLabel, theme.StatFigure);
            GUILayout.Label(runtime.LabelCount + " script labels loaded", theme.StatMeta);
            GUILayout.EndVertical();

            GUILayout.EndHorizontal();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Quick actions");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Act 1", GUILayout.Height(32f))) runtime.JumpToStoryPart("act1");
            if (GUILayout.Button("Act 2", GUILayout.Height(32f))) runtime.JumpToStoryPart("act2");
            if (GUILayout.Button("Act 3", GUILayout.Height(32f))) runtime.JumpToStoryPart("act3");
            if (GUILayout.Button("Act 4", GUILayout.Height(32f))) runtime.JumpToStoryPart("act4");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (MenuTheme.PrimaryButton("Unlock all collectibles", GUILayout.Height(32f))) runtime.UnlockAllContent();
            if (GUILayout.Button("Reveal desktop files", GUILayout.Height(32f))) runtime.RevealDesktopFiles();
            if (GUILayout.Button(runtime.SkipAllEnabled ? "Stop skip-all" : "Skip all dialogue", GUILayout.Height(32f))) runtime.ToggleSkipAll();
            if (GUILayout.Button(runtime.PhotoModeEnabled ? "Exit Photo Mode (F7)" : "Photo Mode (F7)", GUILayout.Height(32f))) runtime.TogglePhotoMode();
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Appearance");
            GUILayout.BeginHorizontal();
            if (MenuTheme.ChipButton("Obsidian Graphite", theme.Kind == ThemeKind.MetaverseDark, GUILayout.Height(28f)))
            {
                theme.SetTheme(ThemeKind.MetaverseDark);
                SavePrefs();
            }
            if (MenuTheme.ChipButton("Warm Paper", theme.Kind == ThemeKind.LiteratureClub, GUILayout.Height(28f)))
            {
                theme.SetTheme(ThemeKind.LiteratureClub);
                SavePrefs();
            }
            GUILayout.FlexibleSpace();
            showFps = GUILayout.Toggle(showFps, "Show FPS in header", GUILayout.Width(160f));
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel("Typeface: " + theme.ActiveFontName + "  ·  Time scale " + Time.timeScale.ToString("0.00", CultureInfo.InvariantCulture) + "x");
            MenuTheme.EndCard();
        }

        private void DrawStoryAndScenesTab()
        {
            runtime.DrawActToolsGUI();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Jump & story controls");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Credits", GUILayout.Height(28f))) runtime.JumpToStoryPart("credits");
            if (GUILayout.Button("Random scene", GUILayout.Height(28f))) runtime.JumpRandomScene();
            if (ConfirmGate.Button("story-restart", "Restart game state", GUILayout.Height(28f))) runtime.RestartGameState();
            if (GUILayout.Button("Reload scene", GUILayout.Height(28f))) ReloadScene();
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Label", GUILayout.Width(44f));
            exactLabel = GUILayout.TextField(exactLabel, GUILayout.ExpandWidth(true));
            if (MenuTheme.PrimaryButton("Hard jump", GUILayout.Width(88f), GUILayout.Height(28f))) runtime.HardJump(exactLabel);
            if (GUILayout.Button("Soft jump", GUILayout.Width(82f), GUILayout.Height(28f))) runtime.SoftJump(exactLabel);
            if (GUILayout.Button("Pop to", GUILayout.Width(64f), GUILayout.Height(28f))) runtime.PopToLabel(exactLabel);
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            runtime.DrawStoryVarsGUI();
            runtime.DrawCharacterToolsGUI();
            runtime.DrawScenesGUI();
        }

        private void DrawPoemTab()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Poem minigame controls");
            MenuTheme.MutedLabel(runtime.PoemStatus());
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Perfect Sayori", GUILayout.Height(32f))) runtime.PerfectPoem("sayori");
            if (GUILayout.Button("Perfect Natsuki", GUILayout.Height(32f))) runtime.PerfectPoem("natsuki");
            if (GUILayout.Button("Perfect Yuri", GUILayout.Height(32f))) runtime.PerfectPoem("yuri");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (MenuTheme.ChipButton(runtime.PoemInstantEnabled ? "Speed-poem lock: ON" : "Speed-poem lock: off", runtime.PoemInstantEnabled, GUILayout.Height(28f)))
                runtime.TogglePoemInstant();
            if (GUILayout.Button("Trigger glitch now", GUILayout.Height(28f))) runtime.TriggerPoemGlitchNow();
            if (MenuTheme.ChipButton(runtime.PoemGlitchEnabled ? "Glitch SFX: ON" : "Glitch SFX: off", runtime.PoemGlitchEnabled, GUILayout.Height(28f)))
                runtime.TogglePoemGlitch();
            if (GUILayout.Button("Finish poem", GUILayout.Height(28f))) runtime.EndCurrentPoem();
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel("Speed-poem lock pins elapsed time to 0s for Creative Streak; Trigger glitch plays Act 2 glitch music and sticker");
            MenuTheme.EndCard();

            runtime.DrawPoemWordsGUI();
        }

        private void DrawEffectsAndRemixTab()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Overlay screen effects  ·  Active: " + effects.ActiveSummary());
            effects.AllowFlashing = GUILayout.Toggle(effects.AllowFlashing, "Allow flashing / strobing effects");
            MenuTheme.MutedLabel(effects.AllowFlashing
                ? "Warning: rapid flashing can trigger seizures in people with photosensitive epilepsy — press F11 to stop instantly"
                : "Flashing safety on: flash is refused and flicker is smoothed");
            if (effects.Problem.Length > 0) MenuTheme.MutedLabel(effects.Problem);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Duration (s, 0 = stay)", GUILayout.Width(136f));
            effectSeconds = GUILayout.TextField(effectSeconds, GUILayout.Width(48f));
            GUILayout.Space(8f);
            GUILayout.Label("Intensity " + effectIntensity.ToString("0.00", CultureInfo.InvariantCulture), GUILayout.Width(96f));
            effectIntensity = GUILayout.HorizontalSlider(effectIntensity, 0.1f, 1f, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();

            float seconds;
            if (!float.TryParse(effectSeconds.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) seconds = 3f;

            int col = 0;
            GUILayout.BeginHorizontal();
            for (int i = 0; i < ScreenEffects.EffectNames.Length; i++)
            {
                string name = ScreenEffects.EffectNames[i];
                bool on = effects.IsActive(name);
                if (MenuTheme.ChipButton(name, on))
                {
                    if (on) effects.Stop(name);
                    else if (!effects.Start(name, seconds, effectIntensity))
                        SetLocalStatus(name + " refused: flashing effects are disabled");
                }
                col++;
                if (col % 5 == 0 && i < ScreenEffects.EffectNames.Length - 1)
                {
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            MenuTheme.MutedLabel("Presets");
            int pcol = 0;
            GUILayout.BeginHorizontal();
            for (int i = 0; i < ScreenEffects.Presets.Length; i++)
            {
                if (GUILayout.Button(ScreenEffects.Presets[i][1], GUILayout.Height(28f))) effects.RunPreset(ScreenEffects.Presets[i][0]);
                pcol++;
                if (pcol % 4 == 0 && i < ScreenEffects.Presets.Length - 1)
                {
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (MenuTheme.DangerButton("Stop all effects (F11)", GUILayout.Height(28f))) StopAllEffects();
            if (GUILayout.Button("Hide game effects", GUILayout.Height(28f))) runtime.HideShownEffects();
            if (runtime.PoemGlitchEnabled && GUILayout.Button("Poem glitch off", GUILayout.Height(28f))) runtime.TogglePoemGlitch();
            if (ConfirmGate.Button("clear-sprites", "Clear all sprites", GUILayout.Height(28f))) { StopAllEffects(); runtime.ClearSprites(); }
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            runtime.DrawNativeEffectsGUI(effects.AllowFlashing);
            runtime.DrawEffectCatalogGUI();
            runtime.DrawRemixGUI();
        }

        private void DrawUnlocksAndSteamTab()
        {
            runtime.DrawUnlockGUI();
            runtime.DrawGalleryGUI();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Steam achievements (" + rows.Count + ")");
            MenuTheme.MutedLabel("Separate from DDLC+ local collectibles — press Refresh after Steam finishes initializing");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Refresh", GUILayout.Width(96f), GUILayout.Height(28f))) RefreshAchievements();
            if (MenuTheme.PrimaryButton("Unlock all", GUILayout.Width(104f), GUILayout.Height(28f))) SetAllAchievements(true);
            if (ConfirmGate.Button("clear-all-ach", "Clear all", GUILayout.Width(96f), GUILayout.Height(28f))) SetAllAchievements(false);
            GUILayout.EndHorizontal();

            achScroll = GUILayout.BeginScrollView(achScroll, GUI.skin.box, GUILayout.Height(180f));
            if (rows.Count == 0)
                MenuTheme.MutedLabel("No Steam achievements found yet — launch DDLC+ through Steam and press Refresh");
            else
                for (int i = 0; i < rows.Count; i++) DrawAchievementRow(rows[i]);
            GUILayout.EndScrollView();
            MenuTheme.EndCard();

            MenuTheme.BeginCard();
            GUILayout.BeginHorizontal();
            MenuTheme.SectionHeader("Event log (unlocks, achievements, jumps)");
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Clear log", GUILayout.Width(84f), GUILayout.Height(28f))) EventLog.Clear();
            GUILayout.EndHorizontal();
            List<string> recent = EventLog.Recent(14);
            if (recent.Count == 0)
                MenuTheme.MutedLabel("Nothing logged yet");
            for (int i = 0; i < recent.Count; i++)
                GUILayout.Label(recent[i]);
            MenuTheme.EndCard();

            if (ConfirmGate.Button("unlock-restart", "Reset story state and return to main menu", GUILayout.Height(32f)))
                runtime.RestartGameState();
        }

        private void DrawDesktopTab()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Virtual desktop apps");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Mail", GUILayout.Height(32f))) runtime.OpenDesktopApp("mail");
            if (GUILayout.Button("Files", GUILayout.Height(32f))) runtime.OpenDesktopApp("files");
            if (GUILayout.Button("Music", GUILayout.Height(32f))) runtime.OpenDesktopApp("music");
            if (GUILayout.Button("Gallery", GUILayout.Height(32f))) runtime.OpenDesktopApp("gallery");
            if (GUILayout.Button("Settings", GUILayout.Height(32f))) runtime.OpenDesktopApp("settings");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (MenuTheme.PrimaryButton("Open DDLC story", GUILayout.Height(32f))) runtime.OpenDesktopApp("story");
            if (GUILayout.Button("Reset default wallpaper", GUILayout.Height(32f))) runtime.OpenDesktopApp("wallpaper");
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Virtual files & time locks");
            GUILayout.BeginHorizontal();
            if (MenuTheme.PrimaryButton("Reveal all files & clear time locks", GUILayout.Height(32f))) runtime.RevealDesktopFiles();
            if (GUILayout.Button("Allow deletion", GUILayout.Height(32f))) runtime.SetAllVirtualFileDeletion(true);
            if (GUILayout.Button("Protect files", GUILayout.Height(32f))) runtime.SetAllVirtualFileDeletion(false);
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Virtual desktop clock");
            GUILayout.BeginHorizontal();
            desktopClock = GUILayout.TextField(desktopClock, GUILayout.Width(86f));
            MenuTheme.MutedLabel("HH:MM", GUILayout.Width(54f));
            if (MenuTheme.PrimaryButton("Pin clock", GUILayout.Width(96f), GUILayout.Height(28f))) runtime.SetDesktopClock(desktopClock);
            if (GUILayout.Button("Reset to real time", GUILayout.Width(136f), GUILayout.Height(28f))) runtime.ResetDesktopClock();
            GUILayout.EndHorizontal();
            MenuTheme.MutedLabel("Pins the desktop clock display and unlocks any virtual files matching that hour and minute");
            MenuTheme.EndCard();
        }

        private void DrawDebugAndToolsTab()
        {
            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Save-state tools");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Slot", GUILayout.Width(36f));
            saveSlot = GUILayout.TextField(saveSlot, GUILayout.Width(60f));
            if (MenuTheme.PrimaryButton("Quick-save", GUILayout.Height(28f))) runtime.SaveState(saveSlot);
            if (GUILayout.Button("Quick-load", GUILayout.Height(28f))) runtime.LoadState(saveSlot);
            if (ConfirmGate.Button("delete-slot", "Delete slot", GUILayout.Height(28f))) runtime.DeleteState(saveSlot);
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            MenuTheme.BeginCard();
            MenuTheme.SectionHeader("Camera, time scale & debug overlay");
            GUILayout.BeginHorizontal();
            if (MenuTheme.ChipButton(runtime.FreeCameraEnabled ? "Lock free camera" : "Enable free camera", runtime.FreeCameraEnabled, GUILayout.Height(28f)))
            {
                effects.RestoreCamera();
                runtime.ToggleFreeCamera();
            }
            GUILayout.Space(8f);
            GUILayout.Label("Time", GUILayout.Width(36f));
            timeScale = GUILayout.TextField(timeScale, GUILayout.Width(56f));
            if (GUILayout.Button("Apply", GUILayout.Width(64f), GUILayout.Height(28f)))
            {
                float value;
                if (float.TryParse(timeScale.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                {
                    runtime.SetTimeScale(value);
                    paused = Time.timeScale == 0f;
                }
                else
                    SetLocalStatus("Time scale must be a number");
            }
            if (GUILayout.Button("1.0x", GUILayout.Width(54f), GUILayout.Height(28f)))
            {
                runtime.SetTimeScale(1f);
                paused = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            overlayOn = GUILayout.Toggle(overlayOn, "Corner debug overlay", GUILayout.Width(164f));
            GUILayout.Label("Note", GUILayout.Width(36f));
            overlayText = GUILayout.TextField(overlayText, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
            MenuTheme.EndCard();

            runtime.DrawVariablesGUI();
            runtime.DrawRenpyFunctionCallerGUI();
            runtime.DrawDebugToolsGUI();
        }

        // ---------------------------------------------------------------- Achievements & Helpers

        private void DrawAchievementRow(AchievementRow row)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(row.DisplayName + (row.Hidden ? " (hidden)" : ""), GUILayout.ExpandWidth(true));
            GUILayout.Label(row.Unlocked ? "unlocked" : "locked", GUILayout.Width(72f));
            if (GUILayout.Button("Unlock", GUILayout.Width(64f), GUILayout.Height(24f))) SetAchievement(row, true);
            if (GUILayout.Button("Clear", GUILayout.Width(56f), GUILayout.Height(24f))) SetAchievement(row, false);
            GUILayout.EndHorizontal();
        }

        private void RefreshAchievements()
        {
            rows.Clear();
            string message;
            if (!achievements.TryInitialize(out message))
            {
                SetLocalStatus(message);
                return;
            }

            List<string> names;
            if (!achievements.TryEnumerate(out names, out message))
            {
                SetLocalStatus(message);
                return;
            }

            for (int i = 0; i < names.Count; i++)
            {
                bool unlocked;
                achievements.TryGetState(names[i], out unlocked);
                string display = achievements.GetDisplayAttribute(names[i], "name");
                string hidden = achievements.GetDisplayAttribute(names[i], "hidden");
                rows.Add(new AchievementRow(
                    names[i],
                    string.IsNullOrEmpty(display) ? names[i] : display,
                    unlocked,
                    hidden == "1"));
            }

            SetLocalStatus(rows.Count == 0
                ? "Steam reported 0 achievements. Wait on the main screen and press Refresh."
                : "Found " + rows.Count + " Steam achievement(s).");
        }

        private void SetAchievement(AchievementRow row, bool unlocked)
        {
            string message;
            bool success = unlocked
                ? achievements.TryUnlock(row.ApiName, true, out message)
                : achievements.TryClear(row.ApiName, true, out message);

            bool actual;
            if (achievements.TryGetState(row.ApiName, out actual))
                row.Unlocked = actual;
            else if (success)
                row.Unlocked = unlocked;
            SetLocalStatus(message);
            EventLog.Add("menu", (unlocked ? "unlock " : "clear ") + row.ApiName + " -> " + message);
        }

        private void SetAllAchievements(bool unlocked)
        {
            if (rows.Count == 0)
            {
                RefreshAchievements();
                if (rows.Count == 0)
                {
                    SetLocalStatus("No Steam achievements loaded. Start DDLC+ through Steam and press Refresh.");
                    return;
                }
            }
            int changed = 0;
            int failed = 0;
            string message = "";
            for (int i = 0; i < rows.Count; i++)
            {
                bool ok = unlocked
                    ? achievements.TryUnlock(rows[i].ApiName, false, out message)
                    : achievements.TryClear(rows[i].ApiName, false, out message);
                if (ok) changed++; else failed++;
            }

            string storeMessage;
            achievements.TryStore(out storeMessage);

            for (int i = 0; i < rows.Count; i++)
            {
                bool actual;
                if (achievements.TryGetState(rows[i].ApiName, out actual))
                    rows[i].Unlocked = actual;
            }
            SetLocalStatus((unlocked ? "Unlocked " : "Cleared ") + changed + " achievement(s)" +
                (failed > 0 ? ", " + failed + " failed" : "") + ". " + storeMessage);
        }

        private void PollAchievements()
        {
            if (rows.Count == 0 || Time.unscaledTime < nextAchPoll) return;
            nextAchPoll = Time.unscaledTime + 1f;
            for (int i = 0; i < rows.Count; i++)
            {
                bool actual;
                if (!achievements.TryGetState(rows[i].ApiName, out actual) || actual == rows[i].Unlocked) continue;
                rows[i].Unlocked = actual;
                List<string> recent = EventLog.Recent(2);
                EventLog.Add("achievement", rows[i].ApiName + " (" + rows[i].DisplayName + ") -> " + (actual ? "UNLOCKED" : "cleared") +
                    ". last jump: " + (runtime.LastJump.Length == 0 ? "-" : runtime.LastJump) +
                    (recent.Count > 0 ? ". before it: " + recent[recent.Count - 1] : ""));
            }
        }

        private void SetPaused(bool value)
        {
            paused = value;
            Time.timeScale = paused ? 0f : 1f;
            SetLocalStatus(paused ? "Game clock paused (F9)." : "Game clock resumed (F9).");
        }

        private void ReloadScene()
        {
            paused = false;
            effects.StopAll();
            runtime.ReloadScene();
        }
    }

    internal sealed class AchievementRow
    {
        public readonly string ApiName;
        public readonly string DisplayName;
        public readonly bool Hidden;
        public bool Unlocked;

        public AchievementRow(string apiName, string displayName, bool unlocked, bool hidden)
        {
            ApiName = apiName;
            DisplayName = displayName;
            Unlocked = unlocked;
            Hidden = hidden;
        }
    }

    internal sealed class SteamAchievementBridge
    {
        private Type statsType;
        private MethodInfo getNumAchievements;
        private MethodInfo getAchievementName;
        private MethodInfo getAchievement;
        private MethodInfo setAchievement;
        private MethodInfo clearAchievement;
        private MethodInfo storeStats;
        private MethodInfo getDisplayAttribute; // optional

        public bool TryInitialize(out string message)
        {
            if (statsType != null)
            {
                message = "Steamworks bridge ready.";
                return true;
            }

            Type found = FindType("Steamworks.SteamUserStats");
            if (found == null)
            {
                message = "Steamworks.SteamUserStats was not found in the loaded game assemblies.";
                return false;
            }

            MethodInfo num = found.GetMethod("GetNumAchievements", BindingFlags.Public | BindingFlags.Static);
            MethodInfo name = found.GetMethod("GetAchievementName", BindingFlags.Public | BindingFlags.Static);
            MethodInfo get = found.GetMethod("GetAchievement", BindingFlags.Public | BindingFlags.Static);
            MethodInfo set = found.GetMethod("SetAchievement", BindingFlags.Public | BindingFlags.Static);
            MethodInfo clear = found.GetMethod("ClearAchievement", BindingFlags.Public | BindingFlags.Static);
            MethodInfo store = found.GetMethod("StoreStats", BindingFlags.Public | BindingFlags.Static);

            if (num == null || name == null || get == null || set == null || clear == null || store == null)
            {
                message = "Steamworks was found, but its achievement methods do not match Steamworks.NET.";
                return false;
            }

            getNumAchievements = num;
            getAchievementName = name;
            getAchievement = get;
            setAchievement = set;
            clearAchievement = clear;
            storeStats = store;
            getDisplayAttribute = found.GetMethod("GetAchievementDisplayAttribute", BindingFlags.Public | BindingFlags.Static);
            statsType = found;

            message = "Steamworks bridge ready.";
            return true;
        }

        public bool TryEnumerate(out List<string> names, out string message)
        {
            names = new List<string>();
            try
            {
                uint count = Convert.ToUInt32(getNumAchievements.Invoke(null, null));
                for (uint i = 0; i < count; i++)
                {
                    object value = getAchievementName.Invoke(null, new object[] { i });
                    if (value != null && !string.IsNullOrEmpty(value.ToString()))
                        names.Add(value.ToString());
                }

                message = "Enumerated " + names.Count + " achievement(s).";
                return true;
            }
            catch (Exception ex)
            {
                message = "Achievement enumeration failed: " + ex.GetBaseException().Message;
                return false;
            }
        }

        public string GetDisplayAttribute(string apiName, string key)
        {
            if (getDisplayAttribute == null) return "";
            try
            {
                object value = getDisplayAttribute.Invoke(null, new object[] { apiName, key });
                return value == null ? "" : value.ToString();
            }
            catch
            {
                return "";
            }
        }

        public bool TryGetState(string apiName, out bool unlocked)
        {
            unlocked = false;
            try
            {
                object[] args = { apiName, false };
                bool result = Convert.ToBoolean(getAchievement.Invoke(null, args));
                unlocked = result && Convert.ToBoolean(args[1]);
                return result;
            }
            catch
            {
                return false;
            }
        }

        public bool TryUnlock(string apiName, bool store, out string message)
        {
            return InvokeAchievement(setAchievement, apiName, "Unlocked", store, out message);
        }

        public bool TryClear(string apiName, bool store, out string message)
        {
            return InvokeAchievement(clearAchievement, apiName, "Cleared", store, out message);
        }

        public bool TryStore(out string message)
        {
            try
            {
                bool result = Convert.ToBoolean(storeStats.Invoke(null, null));
                message = result ? "Steam stats stored." : "Steam stats rejected the update.";
                return result;
            }
            catch (Exception ex)
            {
                message = "Steam stats could not be stored: " + ex.GetBaseException().Message;
                return false;
            }
        }

        private bool InvokeAchievement(MethodInfo method, string apiName, string verb, bool store, out string message)
        {
            try
            {
                bool result = Convert.ToBoolean(method.Invoke(null, new object[] { apiName }));
                if (!result)
                {
                    message = verb + " failed for " + apiName + ".";
                    return false;
                }

                if (!store)
                {
                    message = verb + " " + apiName + ".";
                    return true;
                }

                string storeMessage;
                TryStore(out storeMessage);
                message = verb + " " + apiName + ". " + storeMessage;
                return true;
            }
            catch (Exception ex)
            {
                message = verb + " failed for " + apiName + ": " + ex.GetBaseException().Message;
                return false;
            }
        }

        private static Type FindType(string fullName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type type = assemblies[i].GetType(fullName, false);
                if (type != null)
                    return type;
            }
            return null;
        }
    }
}
