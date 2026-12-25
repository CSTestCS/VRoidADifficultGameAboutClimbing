using System;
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

        public static void Apply(Material m, Texture texture, Color color)
        {
            foreach (string n in TextureNames) if (m.HasProperty(n)) m.SetTexture(n, texture);
            foreach (string n in new[] { "_Color", "_BaseColor" }) if (m.HasProperty(n)) m.SetColor(n, color);
            foreach (string n in new[] { "_Glossiness", "_Smoothness", "_GlossMapScale", "_Metallic", "_Shininess" }) if (m.HasProperty(n)) m.SetFloat(n, 0);
            if (m.HasProperty("_SpecColor")) m.SetColor("_SpecColor", Color.black);
            // If the game kept only the textured variants of the shader, an empty slot would read as shiny metal.
            foreach (string n in new[] { "_MetallicGlossMap", "_SpecGlossMap" }) if (m.HasProperty(n)) m.SetTexture(n, Black);
            m.renderQueue = -1;
        }

        private static Texture2D _black;
        private static Texture2D Black
        {
            get
            {
                if (_black == null)
                {
                    _black = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "VRoidClimber black", hideFlags = HideFlags.HideAndDontSave };
                    _black.SetPixels32(Enumerable.Repeat(new Color32(0, 0, 0, 0), 4).ToArray());
                    _black.Apply();
                }
                return _black;
            }
        }
    }
}
