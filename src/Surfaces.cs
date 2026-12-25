using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>The adjustable numbers of a material. "Wet" values are reached when it is completely soaked.</summary>
    internal enum Prop { DryRoughness, DryMetallic, DrySpecular, DryOpacity, WetRoughness, WetMetallic, WetSpecular, WetDarkening, WetOpacity, WetGravityMultiplier }

    /// <summary>One texture of the avatar with its material behaviour.</summary>
    internal sealed class Surface
    {
        public static readonly int PropCount = Enum.GetValues(typeof(Prop)).Length;

        public static float Max(Prop p) => p == Prop.WetGravityMultiplier ? 10 : 1;

        public string Key;
        public int TextureIndex;
        public string DefaultType;
        public string Type;
        private readonly float?[] _own = new float?[PropCount];
        public readonly List<MaterialLook> Looks = new List<MaterialLook>();

        /// <summary>How soaked it is, 0..1.</summary>
        public float Wetness;
        /// <summary>Bones that carry this part, with their share of it. Used to see how much is under water.</summary>
        public KeyValuePair<Transform, float>[] Samples = new KeyValuePair<Transform, float>[0];
        private readonly Dictionary<Transform, float> _weights = new Dictionary<Transform, float>();
        private float _shown = -1;
        private int _version;

        public MaterialDef Material => MaterialLibrary.Get(Type);
        public float this[Prop p] => _own[(int)p] ?? Default(p);
        public float Default(Prop p) => Material.Values[(int)p];
        public int OwnCount => _own.Count(x => x.HasValue);
        public void ClearOwn() { for (int i = 0; i < PropCount; i++) _own[i] = null; _shown = -1; }
        public bool IsOwn(Prop p) => _own[(int)p].HasValue;
        public void Set(Prop p, float? v)
        {
            _own[(int)p] = v.HasValue && !float.IsNaN(v.Value) ? Mathf.Clamp(v.Value, 0, Max(p)) : (float?)null;
            _shown = -1;
        }
        public void SetType(string type) { Type = type; _shown = -1; }
        public void ResetAll() { Type = DefaultType; for (int i = 0; i < PropCount; i++) _own[i] = null; _shown = -1; }

        /// <summary>Only soft, soaking things float and hang heavy.</summary>
        public bool Soft => Material.Soaks;

        public static string Guess(string material)
        {
            string s = material.ToUpperInvariant();
            bool Has(params string[] w) => w.Any(s.Contains);
            if (Has("_EYE", "FACEBROW", "FACEEYE", "FACEMOUTH", "EYELASH", "EYELINE", "EYE_", "MATSUGE", "MASTUGE")) return "Unaffected";
            if (Has("SHOE", "BOOT", "LEATHER", "BELT")) return "Leather";
            if (Has("METAL", "BUCKLE", "ZIPPER")) return "Metal";
            if (Has("GLASSES", "PLASTIC", "RUBBER")) return "Plastic";
            if (Has("CLOTH", "WEAR")) return "Cloth";
            if (Has("HAIR")) return "Hair";
            if (Has("SKIN", "FACE", "BODY")) return "Skin";
            return "Cloth";
        }

        public void AddWeight(Transform bone, float w)
        {
            _weights.TryGetValue(bone, out float old);
            _weights[bone] = old + w;
        }

        public float WeightOf(Transform bone) => _weights.TryGetValue(bone, out float w) ? w : 0;

        public void FinishWeights()
        {
            var top = _weights.OrderByDescending(x => x.Value).Take(10).ToList();
            float sum = top.Sum(x => x.Value);
            if (sum > 0) Samples = top.Select(x => new KeyValuePair<Transform, float>(x.Key, x.Value / sum)).ToArray();
        }

        /// <summary>Soak quickly, dry slowly.</summary>
        public void Update(WaterZones water, float dt, float dryTime)
        {
            float under = 0;
            foreach (var s in Samples) if (water.Touches(s.Key.position)) under += s.Value;
            if (under > 0.02f) Wetness = Mathf.MoveTowards(Wetness, Mathf.Max(Wetness, under), dt * 2.5f);
            else Wetness = Mathf.MoveTowards(Wetness, 0, dt / dryTime);
        }

        public bool SeeThrough => Looks.Any(l => l.SeeThrough);

        /// <param name="early">Draw see-through parts together with the solid things, see Shading.EarlyQueue.</param>
        public void Show(bool forceWet, bool early)
        {
            foreach (var l in Looks) l.SetEarly(early);
            if (_version != MaterialLibrary.Version) { _version = MaterialLibrary.Version; _shown = -1; }
            float w = forceWet ? 1 : Wetness;
            if (_shown >= 0 && Mathf.Abs(w - _shown) < 0.002f && (w > 0 || _shown == 0)) return;
            _shown = w;
            float rough = Mathf.Lerp(this[Prop.DryRoughness], this[Prop.WetRoughness], w);
            float metal = Mathf.Lerp(this[Prop.DryMetallic], this[Prop.WetMetallic], w);
            float spec = Mathf.Lerp(this[Prop.DrySpecular], this[Prop.WetSpecular], w);
            float opacity = Mathf.Lerp(this[Prop.DryOpacity], this[Prop.WetOpacity], w);
            float bright = 1 - this[Prop.WetDarkening] * w;
            foreach (var l in Looks) l.Show(bright, rough, metal, spec, opacity);
        }

        // ---------------------------------------------------------------- settings file

        internal static readonly string[] Help =
        {
            "# Roughness   0 = mirror smooth, 1 = matt",
            "# Metallic    0 = not metal, 1 = metal",
            "# Specular    0 = no highlight, 0.5 = natural, 1 = strongest highlight",
            "# Darkening   0 = same colour when wet, 1 = black when wet",
            "# Opacity     1 = solid, 0 = invisible",
            "# WetGravityMultiplier   1 = as light as dry, 3 = clearly heavier, up to 10",
        };

        internal static bool TryProp(string name, out Prop p)
        {
            foreach (Prop x in Enum.GetValues(typeof(Prop))) if (x.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)) { p = x; return true; }
            p = 0;
            return false;
        }

        internal static bool TryNumber(string s, out float v) => float.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        internal static string Number(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        public static void Save(string path, IEnumerable<Surface> surfaces)
        {
            var b = new StringBuilder();
            void Line(string s) { b.Append(s).Append("\r\n"); }
            Line("# The parts of this avatar, one block per texture. The materials themselves are in Materials.txt.");
            Line("# Save this file while the game runs and the change shows at once. The F8 menu edits the same values.");
            Line("#");
            Line("# Type        " + string.Join(", ", MaterialLibrary.All.Select(d => d.Name).ToArray()) + ", or one of your own from Materials.txt.");
            Line("#             Decides the look and the behaviour of the part.");
            Line("# auto        Follow the material (its value is in brackets). Replace it with a number to change this part only.");
            Line("#");
            foreach (string h in Help) Line(h);
            foreach (var s in surfaces)
            {
                Line(""); Line("[" + s.Key + "]"); Line("Type = " + s.Type);
                foreach (Prop p in Enum.GetValues(typeof(Prop)))
                    Line(p + " = " + (s.IsOwn(p) ? Number(s[p]) : "auto (" + Number(s.Default(p)) + ")"));
            }
            File.WriteAllText(path, b.ToString());
        }

        public static void Load(string path, IEnumerable<Surface> surfaces, Action<string> warn)
        {
            var all = surfaces.ToList();
            foreach (var s in all) s.ResetAll();
            Surface current = null;
            int number = 0;
            foreach (string raw in File.ReadAllLines(path))
            {
                number++;
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] == '[')
                {
                    string key = line.Trim('[', ']', ' ');
                    current = all.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
                    if (current == null) warn("Line " + number + ": the avatar has no texture called '" + key + "'.");
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq < 0) { warn("Line " + number + " is not understood: " + line); continue; }
                if (current == null) continue;
                string name = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                if (name.Equals("Type", StringComparison.OrdinalIgnoreCase))
                {
                    var type = MaterialLibrary.Find(value);
                    if (type != null) current.SetType(type.Name); else warn("Line " + number + ": there is no material called '" + value + "'.");
                    continue;
                }
                if (!TryProp(name, out var prop)) { warn("Line " + number + ": unknown setting '" + name + "'."); continue; }
                if (value.StartsWith("auto", StringComparison.OrdinalIgnoreCase)) continue;
                if (TryNumber(value, out float v)) current.Set(prop, v);
                else warn("Line " + number + ": '" + value + "' is not a number.");
            }
        }
    }

    /// <summary>One Unity material and the colour it was exported with.</summary>
    internal sealed class MaterialLook
    {
        private readonly Material _m;
        private readonly Color _base;
        private readonly Shader _solid;
        private readonly Texture _texture;
        /// <summary>Exporters list the inner layers first: skin, then underwear, then what is worn over it.</summary>
        private readonly int _order;
        private RenderingPath _path;
        private bool _seeThrough, _early;
        public bool SeeThrough => _seeThrough;

        public MaterialLook(Material m, Color color, Texture texture, int order)
        {
            _m = m; _base = color; _solid = m.shader; _texture = texture; _order = order;
        }

        public void Show(float bright, float rough, float metal, float spec, float opacity)
        {
            bool seeThrough = opacity < 0.995f;
            if (seeThrough != _seeThrough || _redo)
            {
                _seeThrough = seeThrough;
                _redo = false;
                _path = Shading.Path;
                Shading.MakeSolid(_m, _solid);
                bool early = false;
                if (seeThrough) early = Shading.MakeTransparent(_m, _early);
                Shading.Apply(_m, _texture, _base);
                _m.renderQueue = !seeThrough ? -1 : early ? Shading.EarlyQueue + Mathf.Min(_order, Shading.EarlySteps) : 3000;
            }
            var c = _base * bright;
            c.a = opacity;
            Shading.SetSurface(_m, c, 1 - rough, metal, spec);
            _last = new[] { bright, rough, metal, spec, opacity };
        }

        private bool _redo;
        private float[] _last;

        public void SetEarly(bool early)
        {
            if (early == _early && !(early && _seeThrough && _path != Shading.Path)) return;
            _early = early;
            if (!_seeThrough || _last == null) return;
            _redo = true;
            Show(_last[0], _last[1], _last[2], _last[3], _last[4]);
        }
    }
}
