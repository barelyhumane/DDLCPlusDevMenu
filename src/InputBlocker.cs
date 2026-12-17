using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DDLCPlusDevMenu
{
    // Coordinates game dialogue-dismiss suppression across concurrent owners (typing focus + Photo Mode)
    // so releasing one owner never restores DismissEnabled while another still requires suppression,
    // and releasing the last owner restores whatever state the game originally had.
    internal sealed class DismissSuppressor
    {
        private bool savedOriginal = true;
        private bool hadSaved;

        public bool ForTyping { get; private set; }
        public bool ForPhotoMode { get; private set; }
        public bool IsSuppressed { get { return ForTyping || ForPhotoMode; } }

        public void Sync(bool typing, bool photoMode, Func<bool> readCurrent, Action<bool> writeDismiss)
        {
            bool wasSuppressed = IsSuppressed;
            ForTyping = typing;
            ForPhotoMode = photoMode;
            bool nowSuppressed = IsSuppressed;

            if (nowSuppressed)
            {
                if (!wasSuppressed)
                {
                    savedOriginal = readCurrent != null ? readCurrent() : true;
                    hadSaved = true;
                }
                if (writeDismiss != null) writeDismiss(false);
            }
            else if (wasSuppressed && hadSaved)
            {
                hadSaved = false;
                if (writeDismiss != null) writeDismiss(savedOriginal);
            }
        }

        public void ReleaseAll(Action<bool> writeDismiss)
        {
            bool restore = hadSaved;
            bool value = savedOriginal;
            ForTyping = false;
            ForPhotoMode = false;
            hadSaved = false;
            if (restore && writeDismiss != null)
                writeDismiss(value);
        }
    }

    // Minimal IDebugConsole gate installed into Renpy.s_Renpy.m_DebugConsole.
    // When Active == true, RenpyInputManager.Process() still runs StandaloneInputModule.Process()
    // (preserving mouse raycast blocking!) while skipping ProcessEventSystemInput(), so Space/Enter/
    // Escape/Arrow/H keys typed into dev-menu text boxes never leak into Virtual Desktop or DDLC menus.
    internal sealed class DevMenuDebugConsoleGate : IDebugConsole
    {
        public bool Active { get; set; }
        public bool CanOpen { get { return false; } }
        public DebugInput StartHorizontalLayout { get { return default(DebugInput); } }
        public DebugInput EndHorizontalLayout { get { return default(DebugInput); } }

        public void Initialise() { }
        public void Open() { }
        public void Close() { Active = false; }
        public void Submit() { }
        public void Move(AxisEventData moveEvent) { }
        public void AddDebugInput(DebugInput input) { }
        public void AddDebugCommand(string command, Action<string> action) { }
    }

    // Blocks mouse clicks from reaching DDLC+ / Virtual Desktop underneath the menu via a transparent
    // ScreenSpaceOverlay uGUI Image (so EventSystem.IsPointerOverGameObject() returns true over our window),
    // and gates keyboard navigation/submit/cancel events via Renpy.m_DebugConsole while typing.
    internal sealed class MenuInputBlocker : IDisposable
    {
        private static readonly FieldInfo RenpySingletonField = typeof(Renpy).GetField("s_Renpy", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo DebugConsoleField = typeof(Renpy).GetField("m_DebugConsole", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly DevMenuDebugConsoleGate gate = new DevMenuDebugConsoleGate();
        private GameObject canvasRoot;
        private Canvas blockerCanvas;
        private RectTransform blockerRect;
        private object attachedRenpy;
        private IDebugConsole previousConsole;

        public bool KeyboardGateActive { get { return gate.Active; } }

        public void Sync(bool menuVisible, Rect windowRect, bool typingFocused)
        {
            SyncMouseBlocker(menuVisible, windowRect);
            SyncKeyboardGate(menuVisible && typingFocused);
        }

        private void SyncMouseBlocker(bool menuVisible, Rect windowRect)
        {
            if (!menuVisible)
            {
                if (blockerCanvas != null && blockerCanvas.enabled)
                    blockerCanvas.enabled = false;
                return;
            }

            EnsureCanvas();
            if (blockerCanvas == null || blockerRect == null) return;
            if (!blockerCanvas.enabled) blockerCanvas.enabled = true;

            // IMGUI uses top-left origin; uGUI RectTransform anchored at (0,0) uses bottom-left origin.
            float uguiY = Screen.height - (windowRect.y + windowRect.height);
            blockerRect.anchoredPosition = new Vector2(windowRect.x, uguiY);
            blockerRect.sizeDelta = new Vector2(Mathf.Max(0f, windowRect.width), Mathf.Max(0f, windowRect.height));
        }

        private void EnsureCanvas()
        {
            if (canvasRoot != null && blockerCanvas != null && blockerRect != null) return;
            try
            {
                canvasRoot = new GameObject("DDLCPlusDevMenu_InputBlocker");
                UnityEngine.Object.DontDestroyOnLoad(canvasRoot);

                blockerCanvas = canvasRoot.AddComponent<Canvas>();
                blockerCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                blockerCanvas.sortingOrder = 32000;
                canvasRoot.AddComponent<GraphicRaycaster>();

                var panel = new GameObject("RaycastShield");
                panel.transform.SetParent(canvasRoot.transform, false);
                Image img = panel.AddComponent<Image>();
                img.color = new Color(0f, 0f, 0f, 0f);
                img.raycastTarget = true;

                blockerRect = img.rectTransform;
                blockerRect.anchorMin = Vector2.zero;
                blockerRect.anchorMax = Vector2.zero;
                blockerRect.pivot = Vector2.zero;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DDLCPlusDevMenu] InputBlocker canvas creation failed: " + ex.Message);
            }
        }

        private void SyncKeyboardGate(bool active)
        {
            try
            {
                if (RenpySingletonField == null || DebugConsoleField == null || !Renpy.IsInitialized())
                {
                    gate.Active = false;
                    return;
                }

                object renpyInstance = RenpySingletonField.GetValue(null);
                if (renpyInstance == null)
                {
                    gate.Active = false;
                    return;
                }

                // Re-attach cleanly whenever Renpy.Initialize() creates a fresh s_Renpy instance (e.g. DDLCMain reload).
                if (!ReferenceEquals(renpyInstance, attachedRenpy))
                {
                    IDebugConsole existing = DebugConsoleField.GetValue(renpyInstance) as IDebugConsole;
                    if (!ReferenceEquals(existing, gate))
                    {
                        previousConsole = existing;
                        DebugConsoleField.SetValue(renpyInstance, gate);
                    }
                    attachedRenpy = renpyInstance;
                }

                gate.Active = active;
            }
            catch (Exception)
            {
                gate.Active = false;
            }
        }

        public void Dispose()
        {
            gate.Active = false;
            try
            {
                if (attachedRenpy != null && RenpySingletonField != null && DebugConsoleField != null)
                {
                    object currentRenpy = RenpySingletonField.GetValue(null);
                    if (ReferenceEquals(currentRenpy, attachedRenpy) && ReferenceEquals(DebugConsoleField.GetValue(currentRenpy), gate))
                        DebugConsoleField.SetValue(currentRenpy, previousConsole);
                }
            }
            catch (Exception) { }
            attachedRenpy = null;
            previousConsole = null;

            if (canvasRoot != null)
            {
                UnityEngine.Object.Destroy(canvasRoot);
                canvasRoot = null;
                blockerCanvas = null;
                blockerRect = null;
            }
        }
    }
}
