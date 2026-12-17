using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RenpyLauncher;
using TMPro;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    internal enum ThemeKind
    {
        MetaverseDark = 0,
        LiteratureClub = 1
    }

    internal struct UiPrefsData
    {
        public ThemeKind Theme;
        public float X;
        public float Y;
        public float Width;
        public float Height;
        public bool HasRect;
    }

    internal static class UiPrefs
    {
        public static UiPrefsData Parse(string text)
        {
            var data = new UiPrefsData { Theme = ThemeKind.MetaverseDark };
            if (string.IsNullOrEmpty(text)) return data;

            bool gotX = false, gotY = false, gotW = false, gotH = false;
            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string val = line.Substring(eq + 1).Trim();

                if (key == "theme")
                {
                    if (val.Equals("LiteratureClub", StringComparison.OrdinalIgnoreCase) || val.Equals("pastel", StringComparison.OrdinalIgnoreCase) || val.Equals("light", StringComparison.OrdinalIgnoreCase))
                        data.Theme = ThemeKind.LiteratureClub;
                    else
                        data.Theme = ThemeKind.MetaverseDark;
                }
                else if (key == "x") gotX = TryParseFinite(val, out data.X);
                else if (key == "y") gotY = TryParseFinite(val, out data.Y);
                else if (key == "width") gotW = TryParseFinite(val, out data.Width);
                else if (key == "height") gotH = TryParseFinite(val, out data.Height);
            }

            data.HasRect = gotX && gotY && gotW && gotH && data.Width > 0f && data.Height > 0f;
            return data;
        }

        public static string Format(UiPrefsData data)
        {
            var sb = new StringBuilder();
            sb.AppendLine("theme=" + data.Theme);
            if (data.HasRect && IsFinite(data.X) && IsFinite(data.Y) && IsFinite(data.Width) && IsFinite(data.Height))
            {
                sb.AppendLine("x=" + data.X.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("y=" + data.Y.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("width=" + data.Width.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("height=" + data.Height.ToString("0.##", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public static Rect ClampWindowRect(Rect r, float screenWidth, float screenHeight, float minW = 740f, float minH = 480f)
        {
            float sw = screenWidth > 0f ? screenWidth : 1280f;
            float sh = screenHeight > 0f ? screenHeight : 720f;
            float maxW = Mathf.Max(320f, sw - 16f);
            float maxH = Mathf.Max(240f, sh - 16f);
            float effMinW = Mathf.Min(minW, maxW);
            float effMinH = Mathf.Min(minH, maxH);

            float w = IsFinite(r.width) ? Mathf.Clamp(r.width, effMinW, maxW) : Mathf.Min(1024f, maxW);
            float h = IsFinite(r.height) ? Mathf.Clamp(r.height, effMinH, maxH) : Mathf.Min(720f, maxH);
            float maxX = Mathf.Max(0f, sw - w);
            float maxY = Mathf.Max(0f, sh - h);
            float x = IsFinite(r.x) ? Mathf.Clamp(r.x, 0f, maxX) : Mathf.Max(8f, (sw - w) * 0.5f);
            float y = IsFinite(r.y) ? Mathf.Clamp(r.y, 0f, maxY) : Mathf.Max(8f, (sh - h) * 0.5f);
            return new Rect(x, y, w, h);
        }

        public static UiPrefsData Load(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return Parse(File.ReadAllText(path));
            }
            catch (Exception) { }
            return new UiPrefsData { Theme = ThemeKind.MetaverseDark };
        }

        public static void Save(string path, UiPrefsData data)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, Format(data));
            }
            catch (Exception) { }
        }

        private static bool IsFinite(float f)
        {
            return !float.IsNaN(f) && !float.IsInfinity(f);
        }

        private static bool TryParseFinite(string raw, out float value)
        {
            if (float.TryParse((raw ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && IsFinite(value))
                return true;
            value = 0f;
            return false;
        }
    }

    // Procedural dual-theme IMGUI styling engine built on a strict 4px spacing grid:
    // - Obsidian Graphite (Dark, default): #0f0f10 sidebar, #141415 stage, #19191b cards, 8% hairlines, off-white primary buttons.
    // - Warm Paper (Light): #f1ede5 sidebar, #f7f4ee stage, #fdfbf7 cards, 9% hairlines, deep ink primary buttons.
    // Uses DDLC+'s embedded Aller Regular font (zero synthetic bold/italic), SDF anti-aliased nested radii,
    // and supersampled 16x16 monochrome line icons. Every Texture2D uses HideFlags.HideAndDontSave and is destroyed on Dispose.
    internal sealed class MenuTheme : IDisposable
    {
        public static MenuTheme Current { get; private set; }

        private readonly List<Texture2D> ownedTextures = new List<Texture2D>();
        private GUISkin skin;
        private Font uiFont;
        private bool ownsUiFont;
        private bool allerResolved;
        private float nextFontRetry;
        private bool dirty = true;

        public ThemeKind Kind { get; private set; }
        public int Generation { get; private set; }
        public GUISkin Skin { get { return skin; } }
        public string ActiveFontName { get { return uiFont != null ? uiFont.name : "Default (Arial)"; } }

        public Color AccentColor { get; private set; }
        public Color TextColor { get; private set; }
        public Color SecondaryTextColor { get; private set; }
        public Color MutedTextColor { get; private set; }
        public Color HairlineColor { get; private set; }
        public Color PositiveColor { get; private set; }
        public Color NegativeColor { get; private set; }

        // Procedural 16x16 monochrome line icons + brand & character dots
        public Texture2D BrandMark { get; private set; }
        public Texture2D IconSearch { get; private set; }
        public Texture2D IconTheme { get; private set; }
        public Texture2D IconClose { get; private set; }
        public Texture2D[] TabIconsMuted { get; private set; }
        public Texture2D[] TabIconsActive { get; private set; }
        public Texture2D[] CharacterDots { get; private set; }
        public Texture2D CharacterDotDeleted { get; private set; }
        public Texture2D HairlineTex { get; private set; }

        // Semantic styles
        public GUIStyle Window { get; private set; }
        public GUIStyle Sidebar { get; private set; }
        public GUIStyle Stage { get; private set; }
        public GUIStyle StageHeader { get; private set; }
        public GUIStyle BrandTitle { get; private set; }
        public GUIStyle BreadcrumbLabel { get; private set; }
        public GUIStyle PageTitle { get; private set; }
        public GUIStyle SidebarGroupLabel { get; private set; }
        public GUIStyle SidebarButton { get; private set; }
        public GUIStyle SidebarButtonActive { get; private set; }
        public GUIStyle RosterRowButton { get; private set; }
        public GUIStyle RosterStatusOk { get; private set; }
        public GUIStyle RosterStatusDeleted { get; private set; }
        public GUIStyle Card { get; private set; }
        public GUIStyle StatCard { get; private set; }
        public GUIStyle StatLabel { get; private set; }
        public GUIStyle StatFigure { get; private set; }
        public GUIStyle StatMeta { get; private set; }
        public GUIStyle SectionHeaderStyle { get; private set; }
        public GUIStyle MutedLabelStyle { get; private set; }
        public GUIStyle FooterBar { get; private set; }
        public GUIStyle FooterStatus { get; private set; }
        public GUIStyle FooterHint { get; private set; }
        public GUIStyle SearchBox { get; private set; }
        public GUIStyle SearchInputBare { get; private set; }
        public GUIStyle SearchPlaceholder { get; private set; }
        public GUIStyle Keycap { get; private set; }
        public GUIStyle PrimaryButtonStyle { get; private set; }
        public GUIStyle DangerButtonStyle { get; private set; }
        public GUIStyle ChipButtonStyle { get; private set; }
        public GUIStyle ChipButtonActiveStyle { get; private set; }
        public GUIStyle IconButton { get; private set; }
        public GUIStyle CloseButton { get; private set; }
        public GUIStyle Badge { get; private set; }
        public GUIStyle PhotoBadge { get; private set; }
        public GUIStyle PaletteCategoryBadge { get; private set; }
        public GUIStyle VirtualRow { get; private set; }
        public GUIStyle VirtualRowSelected { get; private set; }
        public GUIStyle ResizeGrip { get; private set; }

        public MenuTheme()
        {
            Kind = ThemeKind.MetaverseDark;
            Current = this;
            Font.textureRebuilt += OnFontTextureRebuilt;
        }

        private void OnFontTextureRebuilt(Font changed)
        {
            if (uiFont != null && ReferenceEquals(changed, uiFont))
                EnsureSmoothFontTexture(uiFont);
        }

        public void SetTheme(ThemeKind kind)
        {
            if (Kind == kind && !dirty) return;
            Kind = kind;
            dirty = true;
        }

        public void ToggleTheme()
        {
            SetTheme(Kind == ThemeKind.MetaverseDark ? ThemeKind.LiteratureClub : ThemeKind.MetaverseDark);
        }

        public string ThemeShortLabel()
        {
            return Kind == ThemeKind.MetaverseDark ? "Graphite" : "Paper";
        }

        // Must be called from OnGUI so GUI.skin is valid to clone.
        public void EnsureBuilt()
        {
            Current = this;
            if (!allerResolved && Time.unscaledTime >= nextFontRetry)
            {
                nextFontRetry = Time.unscaledTime + 1f;
                if (TryResolveAllerFont())
                    dirty = true;
            }
            if (!dirty && skin != null) return;
            Rebuild();
        }

        public void Dispose()
        {
            Font.textureRebuilt -= OnFontTextureRebuilt;
            ReleaseResources();
            if (ownsUiFont && uiFont != null)
                UnityEngine.Object.Destroy(uiFont);
            uiFont = null;
            ownsUiFont = false;
            allerResolved = false;
            if (ReferenceEquals(Current, this))
                Current = null;
        }

        private void ReleaseResources()
        {
            for (int i = 0; i < ownedTextures.Count; i++)
            {
                if (ownedTextures[i] != null)
                    UnityEngine.Object.Destroy(ownedTextures[i]);
            }
            ownedTextures.Clear();
            if (skin != null)
            {
                UnityEngine.Object.Destroy(skin);
                skin = null;
            }
        }

        // ---- Aller Regular font discovery ----

        private static bool IsAllerName(string name)
        {
            return !string.IsNullOrEmpty(name) && name.IndexOf("aller", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsPreferredAllerRegular(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("aller_rg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.Equals("aller", StringComparison.OrdinalIgnoreCase) ||
                   name.IndexOf("aller regular", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void EnsureSmoothFontTexture(Font font)
        {
            if (font == null) return;
            try
            {
                if (font.material != null && font.material.mainTexture != null)
                {
                    font.material.mainTexture.filterMode = FilterMode.Bilinear;
                    font.material.mainTexture.anisoLevel = 1;
                }
            }
            catch (Exception) { }
        }

        private bool TryResolveAllerFont()
        {
            Font found = null;

            try
            {
                AssetBundle gui = LauncherMain.GuiAssetBundle;
                if (gui != null)
                {
                    string[] paths = gui.GetAllAssetNames();
                    if (paths != null)
                    {
                        for (int i = 0; i < paths.Length; i++)
                        {
                            if (!IsPreferredAllerRegular(paths[i])) continue;
                            Font candidate = gui.LoadAsset<Font>(paths[i]);
                            if (candidate != null && candidate.dynamic) { found = candidate; break; }
                        }
                    }
                    if (found == null)
                    {
                        Font[] all = gui.LoadAllAssets<Font>();
                        if (all != null)
                        {
                            for (int i = 0; i < all.Length; i++)
                            {
                                if (all[i] == null || !all[i].dynamic || !IsAllerName(all[i].name)) continue;
                                found = all[i];
                                if (IsPreferredAllerRegular(all[i].name)) break;
                            }
                        }
                    }
                }
            }
            catch (Exception) { }

            if (found == null)
            {
                try
                {
                    Font[] loaded = Resources.FindObjectsOfTypeAll<Font>();
                    for (int i = 0; i < loaded.Length; i++)
                    {
                        if (loaded[i] == null || !loaded[i].dynamic || !IsAllerName(loaded[i].name)) continue;
                        found = loaded[i];
                        if (IsPreferredAllerRegular(loaded[i].name)) break;
                    }
                }
                catch (Exception) { }
            }

            if (found == null)
            {
                try
                {
                    TMP_FontAsset[] tmps = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                    for (int i = 0; i < tmps.Length; i++)
                    {
                        if (tmps[i] == null || !IsAllerName(tmps[i].name)) continue;
                        Font src = tmps[i].sourceFontFile;
                        if (src != null && src.dynamic)
                        {
                            found = src;
                            if (IsPreferredAllerRegular(tmps[i].name)) break;
                        }
                    }
                }
                catch (Exception) { }
            }

            if (found != null)
            {
                if (ownsUiFont && uiFont != null && !ReferenceEquals(uiFont, found))
                    UnityEngine.Object.Destroy(uiFont);
                uiFont = found;
                ownsUiFont = false;
                allerResolved = true;
                EnsureSmoothFontTexture(uiFont);
                Debug.Log("[DDLCPlusDevMenu] UI font loaded from DDLC+: " + uiFont.name);
                return true;
            }

            if (uiFont == null)
            {
                try
                {
                    Font osFont = Font.CreateDynamicFontFromOSFont(new[] { "Aller", "Inter", "Segoe UI", "Calibri" }, 14);
                    if (osFont != null)
                    {
                        osFont.hideFlags = HideFlags.HideAndDontSave;
                        uiFont = osFont;
                        ownsUiFont = true;
                        EnsureSmoothFontTexture(uiFont);
                    }
                }
                catch (Exception) { }
            }
            return false;
        }

        // ---- Procedural SDF textures & supersampled 16x16 line icons ----

        private static Color Hex(int rgb, float alpha = 1f)
        {
            return new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);
        }

        private Texture2D Register(Texture2D tex, FilterMode filter = FilterMode.Bilinear)
        {
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.filterMode = filter;
            tex.wrapMode = TextureWrapMode.Clamp;
            ownedTextures.Add(tex);
            return tex;
        }

        private Texture2D MakeSolid(Color c)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            Color32 c32 = c;
            tex.SetPixels32(new[] { c32, c32, c32, c32 });
            tex.Apply(false);
            return Register(tex, FilterMode.Point);
        }

        // Left-side panel with concentric SDF top-left and bottom-left rounded corners and a 1px right hairline.
        private Texture2D MakeLeftRoundedPanel(int size, float radius, Color fill, Color rightBorder)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];
            Color rightBlended = BlendOver(fill, rightBorder);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float cov = 1f;
                    float pxX = x + 0.5f;
                    float pxY = y + 0.5f;

                    if (pxX < radius && pxY < radius)
                    {
                        float dx = radius - pxX;
                        float dy = radius - pxY;
                        cov = Mathf.Clamp01(0.5f - (Mathf.Sqrt(dx * dx + dy * dy) - radius));
                    }
                    else if (pxX < radius && pxY > size - radius)
                    {
                        float dx = radius - pxX;
                        float dy = pxY - (size - radius);
                        cov = Mathf.Clamp01(0.5f - (Mathf.Sqrt(dx * dx + dy * dy) - radius));
                    }

                    if (cov <= 0.001f)
                    {
                        px[y * size + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }

                    Color c = (x == size - 1) ? rightBlended : fill;
                    c.a *= cov;
                    px[y * size + x] = c;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            return Register(tex, FilterMode.Bilinear);
        }

        private Texture2D MakeEdgeBorder(Color fill, Color border, bool left, bool right, bool top, bool bottom)
        {
            const int size = 16;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];
            Color32 f32 = fill;
            Color32 b32 = fill.a > 0.001f ? (Color32)BlendOver(fill, border) : (Color32)border;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool isBorder = (left && x == 0) || (right && x == size - 1) || (bottom && y == 0) || (top && y == size - 1);
                    px[y * size + x] = isBorder ? b32 : f32;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            return Register(tex, FilterMode.Point);
        }

        private static Color BlendOver(Color dst, Color src)
        {
            float a = src.a;
            float inv = 1f - a;
            return new Color(
                src.r * a + dst.r * inv,
                src.g * a + dst.g * inv,
                src.b * a + dst.b * inv,
                Mathf.Clamp01(a + dst.a * inv));
        }

        // Exact SDF anti-aliased rounded rectangle with 1px hairline border, optional neutral tone shift,
        // and optional 1px inner top specular highlight (inset 0 1px 0 rgba(255,255,255,alpha)).
        private Texture2D MakeRoundedRect(int size, float radius, Color topFill, Color bottomFill, Color border, float topHighlightAlpha = 0f)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];
            float half = size * 0.5f;
            float innerHalf = half - radius - 0.5f;

            for (int y = 0; y < size; y++)
            {
                float v = y / (float)(size - 1); // 0 = bottom, 1 = top in Unity Texture2D
                Color fill = Color.Lerp(bottomFill, topFill, v);
                Color borderBlended = BlendOver(fill, border);

                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Abs((x + 0.5f) - half) - innerHalf;
                    float dy = Mathf.Abs((y + 0.5f) - half) - innerHalf;
                    float ox = Mathf.Max(dx, 0f);
                    float oy = Mathf.Max(dy, 0f);
                    float dist = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(dx, dy), 0f) - radius;

                    float outerCov = Mathf.Clamp01(0.5f - dist);
                    if (outerCov <= 0.001f)
                    {
                        px[y * size + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }

                    // 1px border band inside outer edge (-1..0)
                    float innerCov = Mathf.Clamp01(-0.5f - dist);
                    Color c = Color.Lerp(borderBlended, fill, innerCov);

                    // Subtle 1px inner top specular highlight for dark raised controls / active pill.
                    if (topHighlightAlpha > 0f && y == size - 2 && innerCov > 0.5f)
                        c = BlendOver(c, new Color(1f, 1f, 1f, topHighlightAlpha));

                    c.a *= outerCov;
                    px[y * size + x] = c;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            return Register(tex, FilterMode.Bilinear);
        }

        // 20x20 texture with a crisp 16x16 SDF rounded checkbox at x=1..16, y=2..17 and transparent
        // trailing columns so border=(18,1,0,0) draws it 1:1 on the left of any toggle width.
        private Texture2D MakeCheckbox(Color fill, Color border, Color checkColor, bool isChecked)
        {
            const int size = 20;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];
            Color32 clear = new Color32(0, 0, 0, 0);
            for (int i = 0; i < px.Length; i++) px[i] = clear;

            const float cx = 9f;
            const float cy = 10f;
            const float r = 4f;
            const float half = 7.5f - r;
            Color borderBlended = BlendOver(fill, border);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < 18; x++)
                {
                    float dx = Mathf.Abs((x + 0.5f) - cx) - half;
                    float dy = Mathf.Abs((y + 0.5f) - cy) - half;
                    float dist = Mathf.Sqrt(Mathf.Max(dx, 0f) * Mathf.Max(dx, 0f) + Mathf.Max(dy, 0f) * Mathf.Max(dy, 0f))
                        + Mathf.Min(Mathf.Max(dx, dy), 0f) - r;
                    float outerCov = Mathf.Clamp01(0.5f - dist);
                    if (outerCov <= 0.001f) continue;

                    float innerCov = Mathf.Clamp01(-0.5f - dist);
                    Color c = Color.Lerp(borderBlended, fill, innerCov);
                    c.a *= outerCov;
                    px[y * size + x] = c;
                }
            }

            if (isChecked)
            {
                // Anti-aliased checkmark in pixel coordinates inside the 16x16 box
                for (int y = 4; y <= 15; y++)
                {
                    for (int x = 3; x <= 14; x++)
                    {
                        float d1 = DistToSegment(x + 0.5f, y + 0.5f, 5.2f, 9.8f, 7.8f, 7.1f);
                        float d2 = DistToSegment(x + 0.5f, y + 0.5f, 7.8f, 7.1f, 12.8f, 12.6f);
                        float cov = Mathf.Clamp01(1.05f - Mathf.Min(d1, d2));
                        if (cov > 0.01f)
                        {
                            Color cur = px[y * size + x];
                            px[y * size + x] = BlendOver(cur, new Color(checkColor.r, checkColor.g, checkColor.b, checkColor.a * cov));
                        }
                    }
                }
            }

            tex.SetPixels32(px);
            tex.Apply(false);
            return Register(tex, FilterMode.Bilinear);
        }

        private Texture2D MakeDot(Color color, bool hollow)
        {
            const int size = 16;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) - 8f;
                    float dy = (y + 0.5f) - 8f;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float cov = hollow
                        ? Mathf.Clamp01(0.85f - Mathf.Abs(dist - 3.2f))
                        : Mathf.Clamp01(4.1f - dist);
                    px[y * size + x] = new Color(color.r, color.g, color.b, color.a * cov);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            return Register(tex, FilterMode.Bilinear);
        }

        private static float DistToSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax;
            float vy = by - ay;
            float wx = px - ax;
            float wy = py - ay;
            float c1 = wx * vx + wy * vy;
            if (c1 <= 0f) return Mathf.Sqrt(wx * wx + wy * wy);
            float c2 = vx * vx + vy * vy;
            if (c2 <= c1) return Mathf.Sqrt((px - bx) * (px - bx) + (py - by) * (py - by));
            float t = c1 / c2;
            float dx = px - (ax + t * vx);
            float dy = py - (ay + t * vy);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static float DistToCircleOutline(float px, float py, float cx, float cy, float r)
        {
            float dx = px - cx;
            float dy = py - cy;
            return Mathf.Abs(Mathf.Sqrt(dx * dx + dy * dy) - r);
        }

        private static float DistToRectOutline(float px, float py, float x0, float y0, float x1, float y1)
        {
            float d = DistToSegment(px, py, x0, y0, x1, y0);
            d = Mathf.Min(d, DistToSegment(px, py, x1, y0, x1, y1));
            d = Mathf.Min(d, DistToSegment(px, py, x1, y1, x0, y1));
            d = Mathf.Min(d, DistToSegment(px, py, x0, y1, x0, y0));
            return d;
        }

        // Supersampled 2x SDF monochrome 16x16 line icon rasterizer (1.4px consistent stroke).
        private Texture2D MakeIcon(Color color, Func<float, float, float> sdf)
        {
            const int size = 16;
            const float halfStroke = 0.72f;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // 2x2 supersampling in standard top-down 0..16 space (flip y for Unity texture)
                    float fy = (size - 1 - y);
                    float sum = 0f;
                    for (int sy = 0; sy < 2; sy++)
                    {
                        for (int sx = 0; sx < 2; sx++)
                        {
                            float sampleX = x + 0.25f + sx * 0.5f;
                            float sampleY = fy + 0.25f + sy * 0.5f;
                            float d = sdf(sampleX, sampleY);
                            sum += Mathf.Clamp01(halfStroke + 0.45f - d);
                        }
                    }
                    float alpha = (sum * 0.25f) * color.a;
                    px[y * size + x] = new Color(color.r, color.g, color.b, alpha);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            return Register(tex, FilterMode.Bilinear);
        }

        private Texture2D MakeBrandMark(Color color)
        {
            // Simple flat solid geometric emblem (diamond nib) — no sparkle, no gradient.
            const int size = 18;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float fx = (x + 0.5f) - 9f;
                    float fy = (y + 0.5f) - 9f;
                    float dOuter = (Mathf.Abs(fx) + Mathf.Abs(fy)) * 0.7071f - 5.4f;
                    float dInner = Mathf.Sqrt(fx * fx + fy * fy) - 2.0f;
                    float outerCov = Mathf.Clamp01(0.6f - dOuter);
                    float holeCov = Mathf.Clamp01(0.6f - dInner);
                    float a = Mathf.Clamp01(outerCov - holeCov) * color.a;
                    px[y * size + x] = new Color(color.r, color.g, color.b, a);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false);
            return Register(tex, FilterMode.Bilinear);
        }

        private Texture2D[] BuildTabIcons(Color color)
        {
            return new[]
            {
                // 0: Home (4-grid squares)
                MakeIcon(color, (x, y) => Mathf.Min(
                    Mathf.Min(DistToRectOutline(x, y, 2.5f, 2.5f, 6.8f, 6.8f), DistToRectOutline(x, y, 9.2f, 2.5f, 13.5f, 6.8f)),
                    Mathf.Min(DistToRectOutline(x, y, 2.5f, 9.2f, 6.8f, 13.5f), DistToRectOutline(x, y, 9.2f, 9.2f, 13.5f, 13.5f)))),
                // 1: Story & Scenes (open book)
                MakeIcon(color, (x, y) => Mathf.Min(
                    Mathf.Min(DistToRectOutline(x, y, 2.2f, 3.2f, 8.0f, 12.8f), DistToRectOutline(x, y, 8.0f, 3.2f, 13.8f, 12.8f)),
                    Mathf.Min(DistToSegment(x, y, 4.0f, 6.2f, 6.2f, 6.2f), DistToSegment(x, y, 9.8f, 6.2f, 12.0f, 6.2f)))),
                // 2: Composer (camera/stage frame)
                MakeIcon(color, (x, y) => Mathf.Min(
                    DistToRectOutline(x, y, 2.2f, 3.2f, 13.8f, 12.8f),
                    Mathf.Min(DistToCircleOutline(x, y, 8f, 8f, 2.4f), DistToSegment(x, y, 4.2f, 12.8f, 6.2f, 10.2f)))),
                // 3: Poems (pen / feather line)
                MakeIcon(color, (x, y) => Mathf.Min(
                    Mathf.Min(DistToSegment(x, y, 3.0f, 13.0f, 12.6f, 3.4f), DistToSegment(x, y, 9.8f, 3.4f, 12.6f, 6.2f)),
                    DistToSegment(x, y, 3.0f, 13.0f, 13.0f, 13.0f))),
                // 4: Effects & Remix (sliders)
                MakeIcon(color, (x, y) => Mathf.Min(
                    Mathf.Min(DistToSegment(x, y, 2.4f, 4.5f, 13.6f, 4.5f), DistToSegment(x, y, 2.4f, 8.0f, 13.6f, 8.0f)),
                    Mathf.Min(DistToSegment(x, y, 2.4f, 11.5f, 13.6f, 11.5f),
                        Mathf.Min(DistToCircleOutline(x, y, 5.5f, 4.5f, 1.4f),
                            Mathf.Min(DistToCircleOutline(x, y, 10.5f, 8.0f, 1.4f), DistToCircleOutline(x, y, 6.5f, 11.5f, 1.4f)))))),
                // 5: Unlocks & Steam (diamond/badge)
                MakeIcon(color, (x, y) => Mathf.Min(
                    Mathf.Min(DistToSegment(x, y, 8.0f, 2.2f, 13.5f, 8.0f), DistToSegment(x, y, 13.5f, 8.0f, 8.0f, 13.8f)),
                    Mathf.Min(DistToSegment(x, y, 8.0f, 13.8f, 2.5f, 8.0f), DistToSegment(x, y, 2.5f, 8.0f, 8.0f, 2.2f)))),
                // 6: Desktop (monitor)
                MakeIcon(color, (x, y) => Mathf.Min(
                    DistToRectOutline(x, y, 2.2f, 2.8f, 13.8f, 10.6f),
                    Mathf.Min(DistToSegment(x, y, 8.0f, 10.6f, 8.0f, 13.2f), DistToSegment(x, y, 5.0f, 13.2f, 11.0f, 13.2f)))),
                // 7: Debug & Tools (terminal >_)
                MakeIcon(color, (x, y) => Mathf.Min(
                    Mathf.Min(DistToSegment(x, y, 3.0f, 4.5f, 7.0f, 8.0f), DistToSegment(x, y, 7.0f, 8.0f, 3.0f, 11.5f)),
                    DistToSegment(x, y, 8.4f, 11.5f, 13.2f, 11.5f)))
            };
        }

        // ---- Palette & Skin builder ----

        private void Rebuild()
        {
            ReleaseResources();
            bool dark = Kind == ThemeKind.MetaverseDark;

            // True Graphite neutral ramp (Dark) / Warm Paper neutral ramp (Light)
            Color sidebarBg = dark ? Hex(0x0F0F10, 0.98f) : Hex(0xF1EDE5, 0.98f);
            Color stageBg = dark ? Hex(0x141415, 0.97f) : Hex(0xF7F4EE, 0.98f);
            Color cardBg = dark ? Hex(0x19191B) : Hex(0xFDFBF7);
            Color raisedBg = dark ? Hex(0x222225) : Hex(0xEFE9DF);
            Color raisedHover = dark ? Hex(0x2A2A2E) : Hex(0xE6DFD2);
            Color raisedActive = dark ? Hex(0x313136) : Hex(0xDDD4C5);
            Color inputBg = dark ? Hex(0x151517) : Hex(0xFFFFFF);
            Color activePillTop = dark ? Hex(0x2B2B2E) : Hex(0xFFFFFF);
            Color activePillBottom = dark ? Hex(0x1E1E21) : Hex(0xF4EFE6);

            Color textPrimary = dark ? Hex(0xEDEDED) : Hex(0x1F1B16);
            Color textSecondary = dark ? Hex(0xA1A1A6) : Hex(0x5E554A);
            Color textMuted = dark ? Hex(0x82828A) : Hex(0x7B7266);

            // Quiet 8-9% hairlines from primary text color
            Color hairline = new Color(textPrimary.r, textPrimary.g, textPrimary.b, dark ? 0.09f : 0.11f);
            Color hairlineStrong = new Color(textPrimary.r, textPrimary.g, textPrimary.b, dark ? 0.16f : 0.18f);
            Color windowBorder = new Color(textPrimary.r, textPrimary.g, textPrimary.b, dark ? 0.14f : 0.16f);

            // Primary action: calm off-white on dark / deep ink on light (per unslop tokens)
            Color primaryFill = dark ? Hex(0xEDEDED) : Hex(0x1F1B16);
            Color primaryHover = dark ? Hex(0xFFFFFF) : Hex(0x332C24);
            Color primaryText = dark ? Hex(0x111113) : Hex(0xFDFBF7);

            // Restrained single brand accent (DDLC rose) used only for checkmarks, focus rings & active chips
            Color accent = dark ? Hex(0xE05C92) : Hex(0xC93B76);
            Color accentHover = dark ? Hex(0xEC74A5) : Hex(0xB32F66);
            Color accentText = Color.white;

            Color positive = dark ? Hex(0x4CC38A) : Hex(0x16A34A);
            Color negative = dark ? Hex(0xE5484D) : Hex(0xDC2626);
            Color negativeHover = dark ? Hex(0xEE6368) : Hex(0xEF4444);

            Color scrollTrack = dark ? Hex(0x111113) : Hex(0xECE6DB);
            Color scrollThumb = dark ? Hex(0x303034) : Hex(0xCFC7B8);
            Color scrollThumbHover = dark ? Hex(0x424248) : Hex(0xB9AF9D);

            AccentColor = accent;
            TextColor = textPrimary;
            SecondaryTextColor = textSecondary;
            MutedTextColor = textMuted;
            HairlineColor = hairline;
            PositiveColor = positive;
            NegativeColor = negative;

            // Nested SDF rounded textures: Window 14px, Sidebar 13px concentric left corners, Card 12px, Controls/Active pill 8px, Chip 6px, Keycap 5px
            Texture2D texWindow = MakeRoundedRect(48, 14f, stageBg, stageBg, windowBorder);
            Texture2D texSidebar = MakeLeftRoundedPanel(40, 13f, sidebarBg, hairline);
            Texture2D texStageHeader = MakeEdgeBorder(new Color(0f, 0f, 0f, 0f), hairline, false, false, false, true);
            Texture2D texFooter = MakeEdgeBorder(new Color(0f, 0f, 0f, 0f), hairline, false, false, true, false);
            Texture2D texCard = MakeRoundedRect(40, 12f, cardBg, cardBg, hairline);
            Texture2D texSearch = MakeRoundedRect(32, 8f, inputBg, inputBg, hairline);
            Texture2D texInput = MakeRoundedRect(32, 8f, inputBg, inputBg, hairline);
            Texture2D texInputFocus = MakeRoundedRect(32, 8f, inputBg, inputBg, accent);
            Texture2D texBtn = MakeRoundedRect(32, 8f, raisedBg, raisedBg, hairline, dark ? 0.06f : 0f);
            Texture2D texBtnHover = MakeRoundedRect(32, 8f, raisedHover, raisedHover, hairlineStrong, dark ? 0.09f : 0f);
            Texture2D texBtnActive = MakeRoundedRect(32, 8f, raisedActive, raisedActive, hairlineStrong);
            Texture2D texPrimary = MakeRoundedRect(32, 8f, primaryFill, primaryFill, primaryFill);
            Texture2D texPrimaryHover = MakeRoundedRect(32, 8f, primaryHover, primaryHover, primaryHover);
            Texture2D texDanger = MakeRoundedRect(32, 8f, negative, negative, negative);
            Texture2D texDangerHover = MakeRoundedRect(32, 8f, negativeHover, negativeHover, negativeHover);
            Texture2D texNavHover = MakeRoundedRect(32, 8f, raisedBg, raisedBg, new Color(0f, 0f, 0f, 0f));
            Texture2D texNavActive = MakeRoundedRect(32, 8f, activePillTop, activePillBottom, hairlineStrong, dark ? 0.13f : 0f);
            Texture2D texChip = MakeRoundedRect(28, 6f, raisedBg, raisedBg, hairline);
            Texture2D texChipHover = MakeRoundedRect(28, 6f, raisedHover, raisedHover, hairlineStrong);
            Texture2D texChipActive = MakeRoundedRect(28, 6f, primaryFill, primaryFill, primaryFill);
            Texture2D texKeycap = MakeRoundedRect(24, 5f, raisedBg, raisedBg, hairlineStrong, dark ? 0.06f : 0f);
            Texture2D texBadge = MakeRoundedRect(24, 6f, raisedBg, raisedBg, hairline);
            Texture2D texPhotoBadge = MakeRoundedRect(24, 6f, accent, accent, accentHover);
            Texture2D texTrack = MakeSolid(scrollTrack);
            Texture2D texThumb = MakeRoundedRect(16, 4f, scrollThumb, scrollThumb, scrollThumb);
            Texture2D texThumbHover = MakeRoundedRect(16, 4f, scrollThumbHover, scrollThumbHover, scrollThumbHover);
            Texture2D texClear = MakeSolid(new Color(0f, 0f, 0f, 0f));
            Texture2D texRowHover = MakeRoundedRect(24, 6f, raisedBg, raisedBg, new Color(0f, 0f, 0f, 0f));
            Texture2D texRowSel = MakeRoundedRect(24, 6f, activePillTop, activePillBottom, hairlineStrong, dark ? 0.08f : 0f);
            Texture2D texChkOff = MakeCheckbox(inputBg, hairlineStrong, accentText, false);
            Texture2D texChkOffHover = MakeCheckbox(raisedBg, textSecondary, accentText, false);
            Texture2D texChkOn = MakeCheckbox(accent, accentHover, accentText, true);
            Texture2D texChkOnHover = MakeCheckbox(accentHover, accent, accentText, true);
            HairlineTex = MakeSolid(hairline);

            // Procedural icons (one stroke 1.4px, 16x16)
            BrandMark = MakeBrandMark(textPrimary);
            IconSearch = MakeIcon(textMuted, (x, y) => Mathf.Min(
                DistToCircleOutline(x, y, 6.8f, 6.8f, 4.0f),
                DistToSegment(x, y, 9.8f, 9.8f, 13.4f, 13.4f)));
            IconTheme = dark
                ? MakeIcon(textSecondary, (x, y) => Mathf.Min(
                    DistToCircleOutline(x, y, 8.0f, 8.0f, 3.0f),
                    Mathf.Min(
                        Mathf.Min(DistToSegment(x, y, 8f, 2.0f, 8f, 3.5f), DistToSegment(x, y, 8f, 12.5f, 8f, 14.0f)),
                        Mathf.Min(DistToSegment(x, y, 2.0f, 8f, 3.5f, 8f), DistToSegment(x, y, 12.5f, 8f, 14.0f, 8f)))))
                : MakeIcon(textSecondary, (x, y) =>
                    Mathf.Max(DistToCircleOutline(x, y, 8.0f, 8.0f, 4.4f), -(Mathf.Sqrt((x - 10.6f) * (x - 10.6f) + (y - 6.2f) * (y - 6.2f)) - 3.6f)));
            IconClose = MakeIcon(textSecondary, (x, y) => Mathf.Min(
                DistToSegment(x, y, 4.0f, 4.0f, 12.0f, 12.0f),
                DistToSegment(x, y, 12.0f, 4.0f, 4.0f, 12.0f)));
            TabIconsMuted = BuildTabIcons(textMuted);
            TabIconsActive = BuildTabIcons(textPrimary);

            // Club roster status dots (Sayori coral, Natsuki rose, Yuri violet, Monika emerald)
            CharacterDots = new[]
            {
                MakeDot(Hex(0xE57373), false),
                MakeDot(Hex(0xF06292), false),
                MakeDot(Hex(0x9B7BE0), false),
                MakeDot(Hex(0x4CC38A), false)
            };
            CharacterDotDeleted = MakeDot(textMuted, true);

            if (uiFont == null && !allerResolved)
                TryResolveAllerFont();
            EnsureSmoothFontTexture(uiFont);

            skin = UnityEngine.Object.Instantiate(GUI.skin);
            skin.hideFlags = HideFlags.HideAndDontSave;
            if (uiFont != null)
                skin.font = uiFont;

            skin.label.font = uiFont;
            skin.label.fontStyle = FontStyle.Normal;
            skin.label.normal.textColor = textPrimary;
            skin.label.fontSize = 13;
            skin.label.wordWrap = true;
            skin.label.padding = new RectOffset(2, 2, 2, 2);

            skin.box.font = uiFont;
            skin.box.fontStyle = FontStyle.Normal;
            skin.box.normal.background = texCard;
            skin.box.normal.textColor = textPrimary;
            skin.box.border = new RectOffset(14, 14, 14, 14);
            skin.box.padding = new RectOffset(12, 12, 8, 8);
            skin.box.margin = new RectOffset(0, 0, 4, 4);
            skin.box.fontSize = 13;
            skin.box.alignment = TextAnchor.MiddleLeft;

            skin.button.font = uiFont;
            skin.button.fontStyle = FontStyle.Normal;
            skin.button.normal.background = texBtn;
            skin.button.normal.textColor = textPrimary;
            skin.button.hover.background = texBtnHover;
            skin.button.hover.textColor = textPrimary;
            skin.button.active.background = texBtnActive;
            skin.button.active.textColor = textPrimary;
            skin.button.focused.background = texBtnHover;
            skin.button.focused.textColor = textPrimary;
            skin.button.onNormal.background = texNavActive;
            skin.button.onNormal.textColor = textPrimary;
            skin.button.onHover.background = texBtnHover;
            skin.button.onHover.textColor = textPrimary;
            skin.button.onActive.background = texBtnActive;
            skin.button.onActive.textColor = textPrimary;
            skin.button.onFocused.background = texBtnHover;
            skin.button.onFocused.textColor = textPrimary;
            skin.button.border = new RectOffset(10, 10, 10, 10);
            skin.button.padding = new RectOffset(12, 12, 6, 6);
            skin.button.margin = new RectOffset(4, 4, 4, 4);
            skin.button.fontSize = 13;

            skin.toggle.font = uiFont;
            skin.toggle.fontStyle = FontStyle.Normal;
            skin.toggle.normal.background = texChkOff;
            skin.toggle.normal.textColor = textSecondary;
            skin.toggle.hover.background = texChkOffHover;
            skin.toggle.hover.textColor = textPrimary;
            skin.toggle.active.background = texChkOffHover;
            skin.toggle.active.textColor = textPrimary;
            skin.toggle.focused.background = texChkOffHover;
            skin.toggle.focused.textColor = textPrimary;
            skin.toggle.onNormal.background = texChkOn;
            skin.toggle.onNormal.textColor = textPrimary;
            skin.toggle.onHover.background = texChkOnHover;
            skin.toggle.onHover.textColor = textPrimary;
            skin.toggle.onActive.background = texChkOnHover;
            skin.toggle.onActive.textColor = textPrimary;
            skin.toggle.onFocused.background = texChkOnHover;
            skin.toggle.onFocused.textColor = textPrimary;
            skin.toggle.border = new RectOffset(18, 1, 0, 0);
            skin.toggle.overflow = new RectOffset(0, 0, 0, 0);
            skin.toggle.padding = new RectOffset(24, 8, 0, 0);
            skin.toggle.margin = new RectOffset(4, 4, 8, 8);
            skin.toggle.contentOffset = Vector2.zero;
            skin.toggle.fixedHeight = 20f;
            skin.toggle.fixedWidth = 0f;
            skin.toggle.wordWrap = false;
            skin.toggle.alignment = TextAnchor.MiddleLeft;
            skin.toggle.fontSize = 13;

            skin.textField.font = uiFont;
            skin.textField.fontStyle = FontStyle.Normal;
            skin.textField.normal.background = texInput;
            skin.textField.normal.textColor = textPrimary;
            skin.textField.hover.background = texInput;
            skin.textField.hover.textColor = textPrimary;
            skin.textField.active.background = texInputFocus;
            skin.textField.active.textColor = textPrimary;
            skin.textField.focused.background = texInputFocus;
            skin.textField.focused.textColor = textPrimary;
            skin.textField.border = new RectOffset(10, 10, 10, 10);
            skin.textField.padding = new RectOffset(10, 10, 6, 6);
            skin.textField.margin = new RectOffset(4, 4, 4, 4);
            skin.textField.fontSize = 13;

            skin.textArea.font = uiFont;
            skin.textArea.fontStyle = FontStyle.Normal;
            skin.textArea.normal.background = texInput;
            skin.textArea.normal.textColor = textPrimary;
            skin.textArea.hover.background = texInput;
            skin.textArea.hover.textColor = textPrimary;
            skin.textArea.active.background = texInputFocus;
            skin.textArea.active.textColor = textPrimary;
            skin.textArea.focused.background = texInputFocus;
            skin.textArea.focused.textColor = textPrimary;
            skin.textArea.border = new RectOffset(10, 10, 10, 10);
            skin.textArea.fontSize = 13;

            skin.scrollView.normal.background = texClear;
            skin.verticalScrollbar.normal.background = texTrack;
            skin.verticalScrollbar.hover.background = texTrack;
            skin.verticalScrollbar.active.background = texTrack;
            skin.verticalScrollbar.focused.background = texTrack;
            skin.verticalScrollbar.fixedWidth = 8f;
            skin.verticalScrollbarThumb.normal.background = texThumb;
            skin.verticalScrollbarThumb.hover.background = texThumbHover;
            skin.verticalScrollbarThumb.active.background = texPrimary;
            skin.verticalScrollbarThumb.focused.background = texThumbHover;
            skin.verticalScrollbarThumb.border = new RectOffset(4, 4, 4, 4);
            skin.verticalScrollbarThumb.fixedWidth = 8f;
            skin.verticalScrollbarUpButton.normal.background = texClear;
            skin.verticalScrollbarUpButton.fixedHeight = 0f;
            skin.verticalScrollbarUpButton.fixedWidth = 0f;
            skin.verticalScrollbarDownButton.normal.background = texClear;
            skin.verticalScrollbarDownButton.fixedHeight = 0f;
            skin.verticalScrollbarDownButton.fixedWidth = 0f;

            skin.horizontalScrollbar.normal.background = texTrack;
            skin.horizontalScrollbar.hover.background = texTrack;
            skin.horizontalScrollbar.active.background = texTrack;
            skin.horizontalScrollbar.focused.background = texTrack;
            skin.horizontalScrollbar.fixedHeight = 8f;
            skin.horizontalScrollbarThumb.normal.background = texThumb;
            skin.horizontalScrollbarThumb.hover.background = texThumbHover;
            skin.horizontalScrollbarThumb.active.background = texPrimary;
            skin.horizontalScrollbarThumb.focused.background = texThumbHover;
            skin.horizontalScrollbarThumb.border = new RectOffset(4, 4, 4, 4);
            skin.horizontalScrollbarThumb.fixedHeight = 8f;
            skin.horizontalScrollbarLeftButton.normal.background = texClear;
            skin.horizontalScrollbarLeftButton.fixedHeight = 0f;
            skin.horizontalScrollbarLeftButton.fixedWidth = 0f;
            skin.horizontalScrollbarRightButton.normal.background = texClear;
            skin.horizontalScrollbarRightButton.fixedHeight = 0f;
            skin.horizontalScrollbarRightButton.fixedWidth = 0f;

            skin.horizontalSlider.normal.background = texTrack;
            skin.horizontalSlider.hover.background = texTrack;
            skin.horizontalSlider.active.background = texTrack;
            skin.horizontalSlider.focused.background = texTrack;
            skin.horizontalSlider.border = new RectOffset(2, 2, 2, 2);
            skin.horizontalSlider.overflow = new RectOffset(0, 0, 0, 0);
            skin.horizontalSlider.fixedHeight = 6f;
            skin.horizontalSlider.margin = new RectOffset(4, 4, 9, 4);
            skin.horizontalSliderThumb.normal.background = texPrimary;
            skin.horizontalSliderThumb.hover.background = texPrimaryHover;
            skin.horizontalSliderThumb.active.background = texPrimaryHover;
            skin.horizontalSliderThumb.focused.background = texPrimaryHover;
            skin.horizontalSliderThumb.overflow = new RectOffset(0, 0, 0, 0);
            skin.horizontalSliderThumb.fixedWidth = 14f;
            skin.horizontalSliderThumb.fixedHeight = 14f;
            skin.horizontalSliderThumb.margin = new RectOffset(0, 0, -4, 0);
            skin.horizontalSliderThumb.border = new RectOffset(5, 5, 5, 5);

            skin.settings.cursorColor = textPrimary;
            skin.settings.selectionColor = dark ? Hex(0xEDEDED, 0.22f) : Hex(0x1F1B16, 0.16f);

            // ---- Semantic styles ----

            Window = new GUIStyle
            {
                normal = { background = texWindow, textColor = textPrimary },
                border = new RectOffset(16, 16, 16, 16),
                padding = new RectOffset(1, 1, 1, 1),
                margin = new RectOffset(0, 0, 0, 0)
            };

            Sidebar = new GUIStyle
            {
                normal = { background = texSidebar },
                border = new RectOffset(16, 4, 16, 16),
                padding = new RectOffset(16, 16, 16, 12),
                margin = new RectOffset(0, 0, 0, 0)
            };

            Stage = new GUIStyle
            {
                normal = { background = texClear },
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };

            StageHeader = new GUIStyle
            {
                normal = { background = texStageHeader },
                border = new RectOffset(0, 0, 0, 2),
                padding = new RectOffset(24, 16, 8, 8),
                margin = new RectOffset(0, 0, 0, 0),
                fixedHeight = 44f
            };

            BrandTitle = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 15,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                padding = new RectOffset(6, 4, 0, 0)
            };
            BrandTitle.normal.textColor = textPrimary;

            BreadcrumbLabel = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 13,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                padding = new RectOffset(6, 4, 0, 0)
            };
            BreadcrumbLabel.normal.textColor = textSecondary;

            PageTitle = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 22,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                padding = new RectOffset(0, 0, 0, 4),
                margin = new RectOffset(0, 0, 0, 8)
            };
            PageTitle.normal.textColor = textPrimary;

            SidebarGroupLabel = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 12,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                padding = new RectOffset(8, 4, 0, 0),
                margin = new RectOffset(0, 0, 16, 6)
            };
            SidebarGroupLabel.normal.textColor = textMuted;

            SidebarButton = new GUIStyle(skin.button)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                normal = { background = texClear, textColor = textSecondary },
                hover = { background = texNavHover, textColor = textPrimary },
                active = { background = texNavActive, textColor = textPrimary },
                focused = { background = texNavHover, textColor = textPrimary },
                alignment = TextAnchor.MiddleLeft,
                fontSize = 13,
                border = new RectOffset(10, 10, 10, 10),
                padding = new RectOffset(10, 10, 0, 0),
                margin = new RectOffset(0, 0, 2, 2),
                fixedHeight = 32f
            };

            SidebarButtonActive = new GUIStyle(SidebarButton)
            {
                normal = { background = texNavActive, textColor = textPrimary },
                hover = { background = texNavActive, textColor = textPrimary },
                active = { background = texNavActive, textColor = textPrimary }
            };

            RosterRowButton = new GUIStyle(SidebarButton)
            {
                fixedHeight = 24f,
                margin = new RectOffset(0, 0, 1, 1),
                padding = new RectOffset(10, 8, 0, 0),
                fontSize = 13
            };

            RosterStatusOk = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 11,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleRight,
                wordWrap = false,
                padding = new RectOffset(0, 4, 0, 0)
            };
            RosterStatusOk.normal.textColor = textMuted;

            RosterStatusDeleted = new GUIStyle(RosterStatusOk);
            RosterStatusDeleted.normal.textColor = negative;

            Card = new GUIStyle
            {
                normal = { background = texCard, textColor = textPrimary },
                border = new RectOffset(14, 14, 14, 14),
                padding = new RectOffset(16, 16, 14, 14),
                margin = new RectOffset(0, 0, 0, 12)
            };

            StatCard = new GUIStyle(Card)
            {
                padding = new RectOffset(16, 16, 14, 14),
                margin = new RectOffset(0, 0, 0, 12)
            };

            StatLabel = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 12,
                fontStyle = FontStyle.Normal,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 2)
            };
            StatLabel.normal.textColor = textMuted;

            StatFigure = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 22,
                fontStyle = FontStyle.Normal,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 2, 2)
            };
            StatFigure.normal.textColor = textPrimary;

            StatMeta = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 12,
                fontStyle = FontStyle.Normal,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 2, 0)
            };
            StatMeta.normal.textColor = textSecondary;

            // Quiet text-only section title inside cards (hierarchy via size + spacing, no loud banner box)
            SectionHeaderStyle = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                normal = { background = texClear, textColor = textPrimary },
                padding = new RectOffset(0, 0, 0, 4),
                margin = new RectOffset(0, 0, 0, 6),
                fontSize = 14,
                wordWrap = false,
                alignment = TextAnchor.MiddleLeft
            };

            MutedLabelStyle = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                fontSize = 12,
                wordWrap = true,
                padding = new RectOffset(0, 0, 2, 2)
            };
            MutedLabelStyle.normal.textColor = textMuted;

            FooterBar = new GUIStyle
            {
                normal = { background = texFooter, textColor = textMuted },
                border = new RectOffset(0, 0, 2, 0),
                padding = new RectOffset(16, 8, 4, 4),
                margin = new RectOffset(0, 0, 0, 0),
                fixedHeight = 32f
            };

            FooterStatus = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 12,
                fontStyle = FontStyle.Normal,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(0, 8, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            FooterStatus.normal.textColor = textSecondary;

            FooterHint = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 11,
                fontStyle = FontStyle.Normal,
                wordWrap = false,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(0, 2, 0, 0),
                margin = new RectOffset(0, 2, 2, 2),
                fixedHeight = 20f
            };
            FooterHint.normal.textColor = textMuted;

            SearchBox = new GUIStyle
            {
                normal = { background = texSearch },
                border = new RectOffset(10, 10, 10, 10),
                padding = new RectOffset(8, 6, 4, 4),
                margin = new RectOffset(0, 0, 0, 0),
                fixedHeight = 32f
            };

            SearchInputBare = new GUIStyle(skin.textField)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                fontSize = 13,
                normal = { background = texClear, textColor = textPrimary },
                hover = { background = texClear, textColor = textPrimary },
                active = { background = texClear, textColor = textPrimary },
                focused = { background = texClear, textColor = textPrimary },
                border = new RectOffset(0, 0, 0, 0),
                padding = new RectOffset(2, 2, 2, 2),
                margin = new RectOffset(0, 0, 0, 0),
                alignment = TextAnchor.MiddleLeft,
                fixedHeight = 22f
            };

            SearchPlaceholder = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 13,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                padding = new RectOffset(2, 0, 0, 0)
            };
            SearchPlaceholder.normal.textColor = textMuted;

            Keycap = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontSize = 11,
                fontStyle = FontStyle.Normal,
                normal = { background = texKeycap, textColor = textMuted },
                border = new RectOffset(6, 6, 6, 6),
                padding = new RectOffset(6, 6, 1, 1),
                margin = new RectOffset(2, 4, 2, 2),
                wordWrap = false,
                alignment = TextAnchor.MiddleCenter,
                fixedHeight = 20f
            };

            PrimaryButtonStyle = new GUIStyle(skin.button)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                normal = { background = texPrimary, textColor = primaryText },
                hover = { background = texPrimaryHover, textColor = primaryText },
                active = { background = texPrimary, textColor = primaryText },
                focused = { background = texPrimaryHover, textColor = primaryText }
            };

            DangerButtonStyle = new GUIStyle(skin.button)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                normal = { background = texDanger, textColor = Color.white },
                hover = { background = texDangerHover, textColor = Color.white },
                active = { background = texDanger, textColor = Color.white },
                focused = { background = texDangerHover, textColor = Color.white }
            };

            ChipButtonStyle = new GUIStyle(skin.button)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                normal = { background = texChip, textColor = textSecondary },
                hover = { background = texChipHover, textColor = textPrimary },
                active = { background = texBtnActive, textColor = textPrimary },
                focused = { background = texChipHover, textColor = textPrimary },
                border = new RectOffset(8, 8, 8, 8),
                padding = new RectOffset(10, 10, 4, 4),
                margin = new RectOffset(3, 3, 3, 3),
                fontSize = 12
            };

            ChipButtonActiveStyle = new GUIStyle(ChipButtonStyle)
            {
                normal = { background = texChipActive, textColor = primaryText },
                hover = { background = texPrimaryHover, textColor = primaryText },
                active = { background = texChipActive, textColor = primaryText },
                focused = { background = texPrimaryHover, textColor = primaryText }
            };

            IconButton = new GUIStyle(skin.button)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                normal = { background = texClear, textColor = textSecondary },
                hover = { background = texNavHover, textColor = textPrimary },
                active = { background = texNavActive, textColor = textPrimary },
                focused = { background = texNavHover, textColor = textPrimary },
                border = new RectOffset(8, 8, 8, 8),
                padding = new RectOffset(5, 5, 5, 5),
                margin = new RectOffset(2, 2, 0, 0),
                fixedWidth = 28f,
                fixedHeight = 28f,
                alignment = TextAnchor.MiddleCenter
            };

            CloseButton = new GUIStyle(IconButton)
            {
                hover = { background = texDanger, textColor = Color.white },
                active = { background = texDangerHover, textColor = Color.white }
            };

            Badge = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                normal = { background = texBadge, textColor = textMuted },
                border = new RectOffset(8, 8, 8, 8),
                padding = new RectOffset(8, 8, 2, 2),
                margin = new RectOffset(4, 4, 3, 3),
                fontSize = 12,
                wordWrap = false,
                alignment = TextAnchor.MiddleCenter
            };

            PhotoBadge = new GUIStyle(Badge)
            {
                normal = { background = texPhotoBadge, textColor = Color.white }
            };

            PaletteCategoryBadge = new GUIStyle(Badge)
            {
                font = uiFont,
                fontSize = 11,
                fixedWidth = 64f,
                fixedHeight = 20f,
                padding = new RectOffset(4, 4, 1, 1),
                margin = new RectOffset(2, 8, 2, 2)
            };

            VirtualRow = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                fontSize = 13,
                normal = { background = texClear, textColor = textSecondary },
                hover = { background = texRowHover, textColor = textPrimary },
                active = { background = texRowSel, textColor = textPrimary },
                border = new RectOffset(8, 8, 8, 8),
                fixedHeight = 24f,
                margin = new RectOffset(0, 0, 1, 1),
                padding = new RectOffset(8, 8, 2, 2),
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                clipping = TextClipping.Clip
            };

            VirtualRowSelected = new GUIStyle(VirtualRow)
            {
                normal = { background = texRowSel, textColor = textPrimary },
                hover = { background = texRowSel, textColor = textPrimary }
            };

            ResizeGrip = new GUIStyle(skin.label)
            {
                font = uiFont,
                fontStyle = FontStyle.Normal,
                normal = { background = texClear, textColor = textMuted },
                hover = { background = texNavHover, textColor = textPrimary },
                alignment = TextAnchor.MiddleCenter,
                fontSize = 12,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(4, 0, 2, 0),
                fixedWidth = 20f,
                fixedHeight = 20f
            };

            dirty = false;
            Generation++;
        }

        // ---- Static convenience helpers for feature panels ----

        public static void Hairline()
        {
            if (Current == null || Current.HairlineTex == null) return;
            Rect r = GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true));
            GUI.DrawTexture(r, Current.HairlineTex);
        }

        public static void SectionHeader(string title)
        {
            if (Current != null && Current.SectionHeaderStyle != null)
                GUILayout.Label(title, Current.SectionHeaderStyle);
            else
                GUILayout.Label(title, GUI.skin.box);
        }

        public static void BeginCard()
        {
            if (Current != null && Current.Card != null)
                GUILayout.BeginVertical(Current.Card);
            else
                GUILayout.BeginVertical(GUI.skin.box);
        }

        public static void EndCard()
        {
            GUILayout.EndVertical();
        }

        public static bool PrimaryButton(string text, params GUILayoutOption[] options)
        {
            return Current != null && Current.PrimaryButtonStyle != null
                ? GUILayout.Button(text, Current.PrimaryButtonStyle, options)
                : GUILayout.Button(text, options);
        }

        public static bool DangerButton(string text, params GUILayoutOption[] options)
        {
            return Current != null && Current.DangerButtonStyle != null
                ? GUILayout.Button(text, Current.DangerButtonStyle, options)
                : GUILayout.Button(text, options);
        }

        public static bool ChipButton(string text, bool active, params GUILayoutOption[] options)
        {
            if (Current != null && Current.ChipButtonStyle != null && Current.ChipButtonActiveStyle != null)
                return GUILayout.Button(text, active ? Current.ChipButtonActiveStyle : Current.ChipButtonStyle, options);
            return GUILayout.Button(text, options);
        }

        public static void MutedLabel(string text, params GUILayoutOption[] options)
        {
            if (Current != null && Current.MutedLabelStyle != null)
                GUILayout.Label(text, Current.MutedLabelStyle, options);
            else
                GUILayout.Label(text, options);
        }
    }
}
