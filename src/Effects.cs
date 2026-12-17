using System;
using System.Collections.Generic;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    // Self-contained screen effects drawn in OnGUI (static, scanlines, tear bands, glitch blocks, vignette,
    // invert/tints through a GL blend, camera shake). They do not depend on any DDLC+ internals.
    // Strobing effects are limited unless AllowFlashing is switched on (photosensitivity safety).
    internal sealed class ScreenEffects
    {
        public static readonly string[] EffectNames =
        {
            "static", "scanlines", "tear", "blocks", "invert", "invert_flicker", "red", "blue",
            "dark", "vignette", "vignette_flicker", "flash", "blackout_flicker", "shake"
        };

        public static readonly string[][] Presets =
        {
            new[] { "monika_scare", "Monika scare" },
            new[] { "sayori_glitch", "Sayori glitch" },
            new[] { "yuri_blood", "Yuri blood" },
            new[] { "natsuki_ghost", "Natsuki ghost" },
            new[] { "total_corruption", "Total corruption" },
            new[] { "end_glitch", "End glitch" },
            new[] { "blackout", "Blackout" },
        };

        private sealed class EffectState
        {
            public string Name;
            public float Start;
            public float Until;
            public float Intensity;
        }

        private sealed class Step
        {
            public float At;
            public string Name;
            public float Seconds;
            public float Intensity;
        }

        public bool AllowFlashing;
        public string Problem = "";

        private readonly List<EffectState> active = new List<EffectState>();
        private readonly List<Step> pending = new List<Step>();
        private readonly List<Rect> blockRects = new List<Rect>();
        private readonly List<Color> blockColors = new List<Color>();
        private readonly List<Rect> tearRects = new List<Rect>();
        private Texture2D noiseTex;
        private Texture2D scanTex;
        private Texture2D vignetteTex;
        private Color32[] noiseBuffer;
        private Material glMaterial;
        private bool glChecked;
        private float nextBlockRoll;
        private float nextTearRoll;
        private Vector3 shakeApplied;
        private Camera shakeCamera;

        public int Count { get { return active.Count + pending.Count; } }

        public bool IsActive(string name)
        {
            return Find(name) != null;
        }

        private EffectState Find(string name)
        {
            for (int i = 0; i < active.Count; i++)
                if (active[i].Name == name) return active[i];
            return null;
        }

        public string ActiveSummary()
        {
            if (active.Count == 0) return "none";
            var parts = new List<string>();
            for (int i = 0; i < active.Count; i++) parts.Add(active[i].Name);
            return string.Join(", ", parts.ToArray());
        }

        // Returns false when the effect was refused by the flashing safety setting.
        public bool Start(string name, float seconds, float intensity)
        {
            if (!AllowFlashing)
            {
                if (name == "flash") return false;
                if (name == "invert" && seconds > 0f && seconds < 0.5f) return false; // flash-like pulse
            }
            Stop(name);
            float now = Time.unscaledTime;
            active.Add(new EffectState
            {
                Name = name,
                Start = now,
                Until = seconds <= 0f ? float.MaxValue : now + seconds,
                Intensity = Mathf.Clamp01(intensity)
            });
            return true;
        }

        public void Stop(string name)
        {
            for (int i = active.Count - 1; i >= 0; i--)
                if (active[i].Name == name) active.RemoveAt(i);
            if (name == "shake") RestoreCamera();
        }

        public void StopAll()
        {
            active.Clear();
            pending.Clear();
            RestoreCamera();
        }

        public void Tick()
        {
            float now = Time.unscaledTime;
            for (int i = active.Count - 1; i >= 0; i--)
                if (now >= active[i].Until) active.RemoveAt(i);
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                if (now < pending[i].At) continue;
                Step s = pending[i];
                pending.RemoveAt(i);
                Start(s.Name, s.Seconds, s.Intensity);
            }
            if (Find("shake") == null) RestoreCamera();
        }

        // ------------------------------------------------------------ presets

        private void Queue(float delay, string name, float seconds, float intensity)
        {
            pending.Add(new Step { At = Time.unscaledTime + delay, Name = name, Seconds = seconds, Intensity = intensity });
        }

        public void RunPreset(string preset)
        {
            StopAll();
            switch (preset)
            {
                case "monika_scare":
                    Queue(0f, "shake", 1.3f, 1f);
                    Queue(0f, "static", 1.6f, 0.9f);
                    Queue(0.05f, "invert", 0.10f, 1f);
                    Queue(0.20f, "invert", 0.10f, 1f);
                    Queue(0.25f, "blocks", 1.2f, 0.9f);
                    Queue(0.50f, "dark", 2.5f, 0.5f);
                    Queue(0.50f, "vignette_flicker", 4f, 0.9f);
                    break;
                case "sayori_glitch":
                    Queue(0f, "blocks", 2f, 0.8f);
                    Queue(0f, "tear", 2f, 0.8f);
                    Queue(0.3f, "red", 0.8f, 0.6f);
                    Queue(0.5f, "invert_flicker", 1.2f, 1f);
                    Queue(0f, "shake", 0.6f, 0.5f);
                    break;
                case "yuri_blood":
                    Queue(0f, "red", 4f, 0.8f);
                    Queue(0f, "vignette_flicker", 5f, 0.9f);
                    Queue(0.4f, "shake", 0.5f, 0.3f);
                    Queue(0f, "scanlines", 4f, 0.5f);
                    break;
                case "natsuki_ghost":
                    Queue(0f, "dark", 3f, 0.6f);
                    Queue(0f, "static", 3f, 0.5f);
                    Queue(0f, "scanlines", 3f, 0.7f);
                    Queue(0.5f, "blocks", 0.5f, 0.5f);
                    break;
                case "total_corruption":
                    Queue(0f, "static", 6f, 0.8f);
                    Queue(0f, "tear", 6f, 1f);
                    Queue(0f, "blocks", 6f, 1f);
                    Queue(0f, "invert_flicker", 6f, 1f);
                    Queue(0f, "scanlines", 6f, 0.8f);
                    Queue(0f, "shake", 6f, 0.7f);
                    break;
                case "end_glitch":
                    Queue(0f, "static", 3f, 1f);
                    Queue(0f, "tear", 3f, 1f);
                    Queue(0f, "blocks", 3f, 1f);
                    Queue(0f, "shake", 3f, 1f);
                    Queue(0.5f, "invert_flicker", 2.5f, 1f);
                    Queue(3f, "flash", 0.6f, 1f);
                    Queue(3f, "blackout_flicker", 2f, 1f);
                    break;
                case "blackout":
                    Queue(0f, "blackout_flicker", 3f, 1f);
                    break;
            }
            Tick();
        }

        // ------------------------------------------------------------ camera shake

        public void RestoreCamera()
        {
            if (shakeCamera != null && shakeApplied != Vector3.zero)
                shakeCamera.transform.position -= shakeApplied;
            shakeApplied = Vector3.zero;
            shakeCamera = null;
        }

        public void ApplyShake(Camera cam)
        {
            EffectState s = Find("shake");
            if (s == null || cam == null) return;
            float scale = cam.orthographic ? cam.orthographicSize * 0.03f : 0.1f;
            Vector3 offset = new Vector3(UnityEngine.Random.Range(-1f, 1f), UnityEngine.Random.Range(-1f, 1f), 0f) * scale * s.Intensity * (AllowFlashing ? 1f : 0.7f);
            cam.transform.position += offset;
            shakeApplied = offset;
            shakeCamera = cam;
        }

        // ------------------------------------------------------------ drawing

        private void EnsureTextures()
        {
            if (noiseTex == null)
            {
                noiseTex = new Texture2D(128, 72, TextureFormat.RGBA32, false);
                noiseTex.filterMode = FilterMode.Point;
                noiseTex.hideFlags = HideFlags.HideAndDontSave;
                noiseBuffer = new Color32[128 * 72];
                RefreshNoise();
            }
            if (scanTex == null)
            {
                scanTex = new Texture2D(1, 4, TextureFormat.RGBA32, false);
                scanTex.wrapMode = TextureWrapMode.Repeat;
                scanTex.filterMode = FilterMode.Point;
                scanTex.hideFlags = HideFlags.HideAndDontSave;
                scanTex.SetPixels32(new Color32[] { new Color32(0, 0, 0, 0), new Color32(0, 0, 0, 0), new Color32(0, 0, 0, 150), new Color32(0, 0, 0, 150) });
                scanTex.Apply(false);
            }
            if (vignetteTex == null)
            {
                const int size = 128;
                vignetteTex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                vignetteTex.wrapMode = TextureWrapMode.Clamp;
                vignetteTex.filterMode = FilterMode.Bilinear;
                vignetteTex.hideFlags = HideFlags.HideAndDontSave;
                var pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float nx = (x / (float)(size - 1)) * 2f - 1f;
                        float ny = (y / (float)(size - 1)) * 2f - 1f;
                        float d = Mathf.Sqrt(nx * nx + ny * ny) / 1.4142f;
                        byte a = (byte)(Mathf.SmoothStep(0.25f, 1f, d) * 240f);
                        pixels[y * size + x] = new Color32(0, 0, 0, a);
                    }
                vignetteTex.SetPixels32(pixels);
                vignetteTex.Apply(false);
            }
        }

        private bool EnsureGl()
        {
            if (glMaterial != null) return true;
            if (glChecked) return false;
            glChecked = true;
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
            {
                Problem = "Shader 'Hidden/Internal-Colored' is unavailable in this build: using alpha-overlay fallback for invert/tint (use DDLC+ native shader screens below for true invert/tear).";
                return false;
            }
            glMaterial = new Material(shader);
            glMaterial.hideFlags = HideFlags.HideAndDontSave;
            glMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            glMaterial.SetInt("_ZWrite", 0);
            glMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            return true;
        }

        private bool FillGl(Color color, UnityEngine.Rendering.BlendMode src, UnityEngine.Rendering.BlendMode dst)
        {
            if (!EnsureGl()) return false;
            glMaterial.SetInt("_SrcBlend", (int)src);
            glMaterial.SetInt("_DstBlend", (int)dst);
            glMaterial.SetPass(0);
            GL.PushMatrix();
            GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);
            GL.Begin(GL.QUADS);
            GL.Color(color);
            GL.Vertex3(0f, 0f, 0f);
            GL.Vertex3(Screen.width, 0f, 0f);
            GL.Vertex3(Screen.width, Screen.height, 0f);
            GL.Vertex3(0f, Screen.height, 0f);
            GL.End();
            GL.PopMatrix();
            return true;
        }

        private static void FillRect(Rect r, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        private void RefreshNoise()
        {
            for (int i = 0; i < noiseBuffer.Length; i++)
            {
                byte v = (byte)UnityEngine.Random.Range(0, 256);
                noiseBuffer[i] = new Color32(v, v, v, 255);
            }
            noiseTex.SetPixels32(noiseBuffer);
            noiseTex.Apply(false);
        }

        private void RollBlocks(float now, float k)
        {
            if (now < nextBlockRoll) return;
            nextBlockRoll = now + 0.07f;
            blockRects.Clear();
            blockColors.Clear();
            Color[] palette = { new Color(1f, 0f, 1f), new Color(0f, 1f, 1f), new Color(0.2f, 1f, 0.2f), new Color(1f, 0.1f, 0.1f), Color.white, Color.black };
            int count = 6 + (int)(18f * k);
            for (int i = 0; i < count; i++)
            {
                float w = Screen.width * UnityEngine.Random.Range(0.02f, 0.32f);
                float h = Screen.height * UnityEngine.Random.Range(0.006f, 0.08f);
                blockRects.Add(new Rect(UnityEngine.Random.Range(0f, Screen.width - w), UnityEngine.Random.Range(0f, Screen.height - h), w, h));
                Color c = palette[UnityEngine.Random.Range(0, palette.Length)];
                c.a = UnityEngine.Random.Range(0.45f, 0.9f);
                blockColors.Add(c);
            }
        }

        private void RollTear(float now, float k)
        {
            if (now < nextTearRoll) return;
            nextTearRoll = now + (AllowFlashing ? 0.05f : 0.12f);
            tearRects.Clear();
            int count = 3 + (int)(6f * k);
            for (int i = 0; i < count; i++)
            {
                float h = Screen.height * UnityEngine.Random.Range(0.004f, 0.06f);
                tearRects.Add(new Rect(0f, UnityEngine.Random.Range(0f, Screen.height - h), Screen.width, h));
            }
        }

        // Called from OnGUI; draws only during the Repaint event.
        public void Draw()
        {
            if (active.Count == 0 || Event.current.type != EventType.Repaint) return;
            EnsureTextures();
            float now = Time.unscaledTime;
            Rect full = new Rect(0f, 0f, Screen.width, Screen.height);

            for (int i = 0; i < active.Count; i++)
            {
                EffectState s = active[i];
                float k = s.Intensity;
                float t = now - s.Start;
                switch (s.Name)
                {
                    case "static":
                        if (Time.frameCount % 2 == 0) RefreshNoise();
                        GUI.color = new Color(1f, 1f, 1f, 0.15f + 0.45f * k);
                        GUI.DrawTexture(full, noiseTex, ScaleMode.StretchToFill);
                        GUI.color = Color.white;
                        break;
                    case "scanlines":
                        GUI.color = new Color(1f, 1f, 1f, 0.35f + 0.4f * k);
                        GUI.DrawTextureWithTexCoords(full, scanTex, new Rect(0f, 0f, 1f, Screen.height / 4f));
                        GUI.color = Color.white;
                        break;
                    case "tear":
                        RollTear(now, k);
                        for (int b = 0; b < tearRects.Count; b++)
                        {
                            Rect r = tearRects[b];
                            float shift = Screen.width * 0.012f * k;
                            FillRect(new Rect(-shift, r.y, r.width, r.height), new Color(1f, 0.1f, 0.3f, 0.30f));
                            FillRect(new Rect(shift, r.y, r.width, r.height), new Color(0f, 1f, 1f, 0.30f));
                            FillRect(new Rect(0f, r.y + r.height * 0.4f, r.width, r.height * 0.2f), new Color(1f, 1f, 1f, 0.18f));
                        }
                        break;
                    case "blocks":
                        RollBlocks(now, k);
                        for (int b = 0; b < blockRects.Count; b++) FillRect(blockRects[b], blockColors[b]);
                        break;
                    case "invert":
                        if (!FillGl(Color.white, UnityEngine.Rendering.BlendMode.OneMinusDstColor, UnityEngine.Rendering.BlendMode.Zero))
                            FillRect(full, new Color(1f, 1f, 1f, 0.35f * k));
                        break;
                    case "invert_flicker":
                        if (AllowFlashing)
                        {
                            if (Mathf.PerlinNoise(now * 14f, 1.3f) > 0.5f)
                                if (!FillGl(Color.white, UnityEngine.Rendering.BlendMode.OneMinusDstColor, UnityEngine.Rendering.BlendMode.Zero))
                                    FillRect(full, new Color(1f, 1f, 1f, 0.35f * k));
                        }
                        else
                        {
                            // Smooth, slow dimming instead of strobing.
                            float m = 0.65f + 0.35f * Mathf.Sin(now * Mathf.PI);
                            if (!FillGl(new Color(m, m, m, 1f), UnityEngine.Rendering.BlendMode.DstColor, UnityEngine.Rendering.BlendMode.Zero))
                                FillRect(full, new Color(0f, 0f, 0f, 1f - m));
                        }
                        break;
                    case "red":
                        if (!FillGl(new Color(1f, 1f - 0.75f * k, 1f - 0.75f * k, 1f), UnityEngine.Rendering.BlendMode.DstColor, UnityEngine.Rendering.BlendMode.Zero))
                            FillRect(full, new Color(0.85f, 0.05f, 0.05f, 0.45f * k));
                        break;
                    case "blue":
                        if (!FillGl(new Color(1f - 0.7f * k, 1f - 0.7f * k, 1f, 1f), UnityEngine.Rendering.BlendMode.DstColor, UnityEngine.Rendering.BlendMode.Zero))
                            FillRect(full, new Color(0.05f, 0.15f, 0.85f, 0.45f * k));
                        break;
                    case "dark":
                        {
                            float g = 1f - 0.75f * k;
                            if (!FillGl(new Color(g, g, g, 1f), UnityEngine.Rendering.BlendMode.DstColor, UnityEngine.Rendering.BlendMode.Zero))
                                FillRect(full, new Color(0f, 0f, 0f, 0.75f * k));
                        }
                        break;
                    case "vignette":
                        GUI.color = new Color(1f, 1f, 1f, 0.55f + 0.4f * k);
                        GUI.DrawTexture(full, vignetteTex, ScaleMode.StretchToFill);
                        GUI.color = Color.white;
                        break;
                    case "vignette_flicker":
                        {
                            float rate = AllowFlashing ? 11f : 1.5f;
                            float a = Mathf.Clamp01(0.35f + 0.65f * Mathf.PerlinNoise(now * rate, 0.7f)) * (0.5f + 0.5f * k);
                            GUI.color = new Color(1f, 1f, 1f, a);
                            GUI.DrawTexture(full, vignetteTex, ScaleMode.StretchToFill);
                            GUI.color = Color.white;
                        }
                        break;
                    case "flash":
                        {
                            float a = k * (1f - Mathf.Repeat(t, 1f));
                            FillRect(full, new Color(1f, 1f, 1f, a));
                        }
                        break;
                    case "blackout_flicker":
                        {
                            float a = AllowFlashing ? (Mathf.PerlinNoise(now * 9f, 2.1f) > 0.45f ? 0.95f : 0.3f) : 0.85f;
                            FillRect(full, new Color(0f, 0f, 0f, a));
                        }
                        break;
                }
            }
        }
    }
}
