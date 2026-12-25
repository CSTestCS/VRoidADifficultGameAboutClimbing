using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRoidClimber
{
    /// <summary>Picks a shader the game really contains, so the avatar is lit like the rest of the scene.</summary>
    internal static class Shading
    {
        private static readonly string[] TextureNames = { "_BaseMap", "_BaseColorMap", "_MainTex" };

        public static Func<Material> Factory(Renderer climber, Action<string> log)
        {
            bool srp = GraphicsSettings.renderPipelineAsset != null;
            string pipeline = srp ? GraphicsSettings.renderPipelineAsset.GetType().Name : "Built-in";
            string[] names = srp
                ? pipeline.StartsWith("HD") ? new[] { "HDRP/Lit", "HDRP/Unlit" } : new[] { "Universal Render Pipeline/Lit", "Universal Render Pipeline/Simple Lit", "Universal Render Pipeline/Unlit" }
                : new[] { "Standard", "Standard (Specular setup)", "Legacy Shaders/Diffuse", "Mobile/Diffuse" };
            Shader found = names.Select(Find).FirstOrDefault(s => s != null);
            if (found == null && climber != null)
            {
                // The climber's own shader certainly works in this game, as long as it takes a texture.
                var m = climber.sharedMaterials.FirstOrDefault(x => x != null && x.shader != null && x.shader.isSupported && TextureNames.Any(x.HasProperty));
                if (m != null) found = m.shader;
            }
            if (found == null) found = new[] { "Unlit/Texture", "Mobile/Unlit (Supports Lightmap)", "Sprites/Default" }.Select(Find).FirstOrDefault(s => s != null);
            if (found == null) throw new InvalidOperationException("No usable shader found in the game.");
            log("Render pipeline: " + pipeline + ", avatar shader: " + found.name);
            return () => new Material(found);
        }

        public static Shader Find(string name)
        {
            var s = Shader.Find(name) ?? Resources.FindObjectsOfTypeAll<Shader>().FirstOrDefault(x => x.name == name);
            return s != null && s.isSupported ? s : null;
        }

        /// <summary>Texture, colour and a neutral matt surface.</summary>
        public static void Apply(Material m, Texture texture, Color color)
        {
            foreach (string n in TextureNames) if (m.HasProperty(n)) m.SetTexture(n, texture);
            // If the game kept only the textured variants of the shader, an empty slot would read as shiny metal.
            // Black colour = no metal, full alpha = the smoothness value alone decides.
            foreach (string n in new[] { "_MetallicGlossMap", "_SpecGlossMap" }) if (m.HasProperty(n)) m.SetTexture(n, Black);
            SetSurface(m, color, 0, 0, 0);
            m.renderQueue = -1;
        }

        private static void Float(Material m, string name, float v) { if (m.HasProperty(name)) m.SetFloat(name, v); }

        /// <summary>
        /// Specular strength is translated for the shader at hand: 0.5 is what real cloth, skin and water reflect,
        /// 1 is a strong highlight. Shaders without a specular slot get it through smoothness and a trace of metal.
        /// </summary>
        public static void SetSurface(Material m, Color color, float smoothness, float metallic, float specular)
        {
            float reflect = specular <= 0.5f ? 0.08f * specular : Mathf.Lerp(0.04f, 0.3f, (specular - 0.5f) * 2);
            bool specularSlot = m.HasProperty("_SpecColor") && !m.HasProperty("_Metallic");
            if (specularSlot)
            {
                float f = Mathf.Lerp(reflect, 0.8f, metallic);
                m.SetColor("_SpecColor", new Color(f, f, f, 1));
            }
            else
            {
                smoothness *= Mathf.Clamp01(specular * 2);
                metallic = Mathf.Max(metallic, Mathf.Clamp01((reflect - 0.04f) / 0.96f));
            }
            if (Ambient(m)) { var a = RenderSettings.ambientLight; float l = Mathf.Clamp(0.45f + a.grayscale, 0.3f, 1); color = new Color(color.r * l, color.g * l, color.b * l, color.a); }
            foreach (string n in new[] { "_Color", "_BaseColor" }) if (m.HasProperty(n)) m.SetColor(n, color);
            foreach (string n in new[] { "_Glossiness", "_Smoothness", "_GlossMapScale" }) Float(m, n, smoothness);
            Float(m, "_Metallic", metallic);
            Float(m, "_Shininess", Mathf.Lerp(0.03f, 1, smoothness));
        }

        // ---------------------------------------------------------------- see-through materials

        private static readonly string[] BlendShaders = { null, "Legacy Shaders/Transparent/Diffuse", "Mobile/Particles/Alpha Blended", "Unlit/Transparent", "Sprites/Default" };
        /// <summary>
        /// Water usually shows a bent and tinted picture of all solid things, taken before see-through things are drawn.
        /// Parts drawn after that would keep their dry colour and place, so near water they are drawn as the last solid things.
        /// </summary>
        public const int EarlyQueue = 2450;
        public const int EarlySteps = 45; // up to 2500 counts as solid

        /// <summary>How the game's camera draws.</summary>
        public static RenderingPath Path = RenderingPath.UsePlayerSettings;

        private sealed class Way { public Shader Shader; public bool SkipDeferred; }
        private static readonly Dictionary<string, Way> _blendFor = new Dictionary<string, Way>();

        private static bool Ambient(Material m) => m.shader.name == "Sprites/Default" || m.shader.name == "Unlit/Transparent";

        /// <summary>
        /// Whether a game shipped the transparent version of its shader cannot be asked, only seen:
        /// draw one test pixel per candidate and use the first that really is see-through.
        /// </summary>
        /// <returns>True when it may be drawn early.</returns>
        public static bool MakeTransparent(Material m, bool early)
        {
            var path = Path;
            string key = m.shader.GetInstanceID() + (early ? " early " + path : "");
            if (!_blendFor.TryGetValue(key, out var use))
            {
                foreach (string name in BlendShaders)
                {
                    var s = name == null ? m.shader : Find(name);
                    if (s == null) continue;
                    if (Blends(s, early, path, false)) use = new Way { Shader = s };
                    else if (early && path == RenderingPath.DeferredShading && Blends(s, early, path, true)) use = new Way { Shader = s, SkipDeferred = true };
                    if (use != null) break;
                }
                _blendFor[key] = use;
                Plugin.Log.LogInfo("See-through shader" + (early ? " near water (" + path + "): " : ": ") + (use != null ? use.Shader.name : early ? "none" : "none, opacity is not available in this game"));
            }
            if (use == null)
            {
                if (early) MakeTransparent(m, false);
                return false;
            }
            m.shader = use.Shader;
            Blend(m, true);
            m.SetShaderPassEnabled("Deferred", !use.SkipDeferred);
            return early;
        }

        public static void MakeSolid(Material m, Shader solid)
        {
            m.shader = solid;
            m.SetShaderPassEnabled("Deferred", true);
            Blend(m, false);
        }

        private static void Blend(Material m, bool on)
        {
            Float(m, "_Mode", on ? 2 : 0);
            Float(m, "_Surface", on ? 1 : 0);
            Float(m, "_SrcBlend", (float)(on ? BlendMode.SrcAlpha : BlendMode.One));
            Float(m, "_DstBlend", (float)(on ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
            Float(m, "_ZWrite", 1); // hide inner layers of the same garment
            m.SetOverrideTag("RenderType", on ? "Transparent" : "");
            foreach (string k in new[] { "_ALPHABLEND_ON", "_SURFACE_TYPE_TRANSPARENT" }) if (on) m.EnableKeyword(k); else m.DisableKeyword(k);
        }

        private static bool Blends(Shader shader, bool early, RenderingPath path, bool skipDeferred)
        {
            var spot = new Vector3(0, -9000, 0);
            var objects = new List<UnityEngine.Object>();
            var before = RenderTexture.active;
            try
            {
                var m = new Material(shader); objects.Add(m);
                Blend(m, true);
                Apply(m, null, Color.white);
                SetSurface(m, new Color(1, 1, 1, 0), 0, 0, 0);
                m.renderQueue = early ? EarlyQueue : 3000;
                if (skipDeferred) m.SetShaderPassEnabled("Deferred", false);
                var quad = GameObject.CreatePrimitive(PrimitiveType.Quad); objects.Add(quad);
                UnityEngine.Object.Destroy(quad.GetComponent<Collider>());
                quad.transform.position = spot;
                quad.GetComponent<Renderer>().sharedMaterial = m;
                var rt = new RenderTexture(8, 8, 16); objects.Add(rt);
                var go = new GameObject("VRoidClimber probe"); objects.Add(go);
                var cam = go.AddComponent<Camera>();
                cam.enabled = false;
                if (path != RenderingPath.UsePlayerSettings) cam.renderingPath = path;
                cam.transform.position = spot + Vector3.back * 0.5f;
                cam.fieldOfView = 40; // the deferred path does not support flat cameras
                cam.nearClipPlane = 0.1f; cam.farClipPlane = 1;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.targetTexture = rt;

                Color Look(Color back)
                {
                    cam.backgroundColor = back;
                    cam.Render();
                    RenderTexture.active = rt;
                    var t = new Texture2D(8, 8, TextureFormat.RGB24, false); objects.Add(t);
                    t.ReadPixels(new Rect(0, 0, 8, 8), 0, 0);
                    return t.GetPixel(4, 4);
                }
                bool clear = Look(Color.green).g > 0.6f && Look(Color.black).grayscale < 0.4f;
                // And it must draw something when it is not see-through, or the test proves nothing.
                SetSurface(m, Color.red, 0, 0, 0);
                var solid = Look(Color.green);
                cam.targetTexture = null;
                return clear && solid.g < 0.5f;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Transparency test failed for " + shader.name + ": " + e.Message); return false; }
            finally
            {
                RenderTexture.active = before;
                foreach (var o in objects)
                {
                    if (o is GameObject g) g.SetActive(false);
                    UnityEngine.Object.Destroy(o);
                }
            }
        }

        private static Texture2D _black;
        private static Texture2D Black
        {
            get
            {
                if (_black == null)
                {
                    _black = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "VRoidClimber black", hideFlags = HideFlags.HideAndDontSave };
                    _black.SetPixels32(Enumerable.Repeat(new Color32(0, 0, 0, 255), 4).ToArray());
                    _black.Apply();
                }
                return _black;
            }
        }
    }
}
