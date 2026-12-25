using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>
    /// Finds the water in the level: physics buoyancy areas first, then anything that is called,
    /// tagged, layered or drawn as water.
    /// </summary>
    internal sealed class WaterZones
    {
        private sealed class Zone
        {
            public Collider2D Flat;
            public BuoyancyEffector2D Buoyancy;
            public Collider Solid;
            public Renderer Drawn;
            public bool Falling; // waterfalls and showers wet you, but nothing floats in them
            public Bounds Box;
            public bool On;
            public float Surface;

            public Component Source => Flat != null ? Flat : Solid != null ? (Component)Solid : Drawn;

            public void Refresh(float bodyHeight)
            {
                On = false;
                if (Flat != null) { On = Flat.enabled && Flat.gameObject.activeInHierarchy; if (On) Box = Flat.bounds; }
                else if (Solid != null) { On = Solid.enabled && Solid.gameObject.activeInHierarchy; if (On) Box = Solid.bounds; }
                else if (Drawn != null) { On = Drawn.enabled && Drawn.gameObject.activeInHierarchy; if (On) Box = Drawn.bounds; }
                if (!On) return;
                Surface = Box.max.y;
                if (Buoyancy != null)
                {
                    var t = Buoyancy.transform;
                    float level = t.position.y + Buoyancy.surfaceLevel * t.lossyScale.y;
                    if (level > Box.min.y && level < Box.max.y) Surface = level;
                }
                // A plain water sheet has no depth of its own. Stay shallow so caves below a lake remain dry.
                if (Drawn != null && !Falling && Box.size.y < bodyHeight * 1.5f) Box.min = new Vector3(Box.min.x, Surface - bodyHeight * 1.5f, Box.min.z);
            }

            public bool Contains(Vector3 p, float margin)
            {
                return p.y <= Surface && p.y >= Box.min.y && p.x >= Box.min.x && p.x <= Box.max.x
                    // 2D physics has no depth; for real 3D shapes the climber must be at that depth.
                    && (Flat != null || p.z >= Box.min.z - margin && p.z <= Box.max.z + margin);
            }
        }

        private static readonly Regex Words = new Regex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+");
        private static readonly HashSet<string> Yes = new HashSet<string> { "water", "lake", "pool", "ocean", "sea", "pond", "river", "underwater", "swim", "swimming", "buoyancy", "waterfall", "shower" };
        private static readonly HashSet<string> No = new HashSet<string> { "bottle", "tower", "wheel", "pump", "pipe", "tank", "drop", "droplet", "drip", "splash", "particle", "particles", "sound", "audio", "sfx", "ambience", "music", "ui", "melon", "lily", "gun", "slide", "ladder", "floor", "wall", "edge", "tile", "tiles", "rock", "rocks", "table", "cue", "sign", "bed", "side", "ground" };

        private List<Zone> _zones = new List<Zone>();
        private readonly List<Zone> _near = new List<Zone>();
        private float _body = 1;
        public int Count => _zones.Count;
        public int NearCount => _near.Count;

        private static List<string> Split(string s) => Words.Matches(s ?? "").Cast<Match>().Select(m => m.Value.ToLowerInvariant()).ToList();

        private static bool NamedWater(IEnumerable<string> names, string[] extra, out bool falling)
        {
            bool yes = false, first = true;
            falling = false;
            foreach (string n in names)
            {
                if (string.IsNullOrEmpty(n)) continue;
                if (extra.Any(x => n.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0)) return true;
                var w = Split(n);
                bool not = w.Any(No.Contains);
                if (not && first) return false; // the object itself is a "water bottle" or a "pool wall"
                first = false;
                if (not) continue;
                if (w.Any(Yes.Contains)) yes = true;
                if (w.Contains("waterfall") || w.Contains("shower") || w.Contains("water") && (w.Contains("fall") || w.Contains("falls"))) falling = true;
            }
            return yes;
        }

        private static bool InScene(Component c) => c.gameObject.scene.IsValid();

        public void Scan(string extraNames, Transform[] ignore, StringBuilder report)
        {
            var extra = (extraNames ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            int waterLayer = LayerMask.NameToLayer("Water");
            bool Skip(Component c) => !InScene(c) || ignore.Any(i => i != null && c.transform.IsChildOf(i));
            IEnumerable<string> Names(Component c)
            {
                yield return c.name;
                if (!c.CompareTag("Untagged")) yield return c.tag;
                foreach (var b in c.GetComponents<MonoBehaviour>()) if (b != null) yield return b.GetType().Name;
            }
            var found = new List<Zone>();
            void Add(Zone z, string why)
            {
                found.Add(z);
                report.AppendLine("  " + (z.Falling ? "[falling] " : "") + ClimberRig.PathOf(z.Source.transform) + "  (" + why + ")");
            }
            report.AppendLine().AppendLine("Water:");

            foreach (var c in Resources.FindObjectsOfTypeAll<Collider2D>())
            {
                if (Skip(c)) continue;
                var effector = c.usedByEffector ? c.GetComponent<BuoyancyEffector2D>() : null;
                if (effector != null) { Add(new Zone { Flat = c, Buoyancy = effector }, "buoyancy area"); continue; }
                if (!c.isTrigger) continue; // something you can stand on is not water
                if (NamedWater(Names(c), extra, out bool falling) || c.gameObject.layer == waterLayer && waterLayer >= 0) Add(new Zone { Flat = c, Falling = falling }, "2D trigger");
            }
            foreach (var c in Resources.FindObjectsOfTypeAll<Collider>())
            {
                if (!c.isTrigger || Skip(c)) continue;
                if (NamedWater(Names(c), extra, out bool falling) || c.gameObject.layer == waterLayer && waterLayer >= 0) Add(new Zone { Solid = c, Falling = falling }, "3D trigger");
            }
            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer || r is SpriteRenderer) || Skip(r)) continue;
                var names = new List<string> { r.name };
                foreach (var m in r.sharedMaterials) if (m != null) { names.Add(m.name); if (m.shader != null) names.Add(m.shader.name.Substring(m.shader.name.LastIndexOf('/') + 1)); }
                bool named = NamedWater(names, extra, out bool falling);
                if (named || r.gameObject.layer == waterLayer && waterLayer >= 0) Add(new Zone { Drawn = r, Falling = falling }, "visible water");
            }
            if (found.Count == 0) report.AppendLine("  none found");
            _zones = found.Take(400).ToList();
        }

        /// <summary>Once per frame: keep only the water next to the climber.</summary>
        public void Focus(Vector3 center, float bodyHeight)
        {
            _body = bodyHeight;
            _near.Clear();
            for (int i = _zones.Count - 1; i >= 0; i--)
            {
                var z = _zones[i];
                if (z.Source == null) { _zones.RemoveAt(i); continue; }
                z.Refresh(bodyHeight);
                if (!z.On) continue;
                float r = bodyHeight * 1.5f;
                if (center.x + r < z.Box.min.x || center.x - r > z.Box.max.x || center.y - r > z.Surface || center.y + r < z.Box.min.y) continue;
                if (z.Drawn != null) _near.Add(z); else _near.Insert(0, z); // physics knows better than looks
            }
        }

        public void Clear() { _near.Clear(); }

        /// <summary>True when the point gets wet here.</summary>
        public bool Touches(Vector3 p)
        {
            foreach (var z in _near) if (z.Contains(p, _body * 0.5f)) return true;
            return false;
        }

        /// <summary>
        /// The water level around a point. The point may be a little above it, so that hair which reaches
        /// the surface settles there instead of bouncing in and out.
        /// </summary>
        public bool Level(Vector3 p, float above, out float surface)
        {
            foreach (var z in _near)
            {
                if (z.Falling || !z.Contains(new Vector3(p.x, Mathf.Min(p.y, Mathf.Max(p.y - above, z.Surface)), p.z), _body * 0.5f)) continue;
                surface = z.Surface;
                return true;
            }
            surface = 0;
            return false;
        }
    }
}
