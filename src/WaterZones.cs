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

            public void Refresh()
            {
                On = false;
                if (Flat != null) { On = Flat.enabled && Flat.gameObject.activeInHierarchy; if (On) Box = Flat.bounds; }
                else if (Solid != null) { On = Solid.enabled && Solid.gameObject.activeInHierarchy; if (On) Box = Solid.bounds; }
                else if (Drawn != null) { On = Drawn.enabled && Drawn.gameObject.activeInHierarchy; if (On) Box = Drawn.bounds; }
                Surface = Box.max.y;
            }

            /// <summary>Tests the real shape. The bounding box of a pool usually covers its shore as well.</summary>
            private bool InShape(Vector3 p)
            {
                if (Flat != null) return Flat.OverlapPoint(p);
                if (Solid != null)
                {
                    p.z = Mathf.Clamp(p.z, Box.min.z, Box.max.z);
                    return (Solid.ClosestPoint(p) - p).sqrMagnitude < 1e-7f;
                }
                return true;
            }

            /// <summary>Finds the water level straight above or below the climber. False: no water in this column.</summary>
            public bool FindSurface(Vector3 at, float bodyHeight)
            {
                if (Drawn != null)
                {
                    // A plain water sheet has no depth of its own. Stay shallow so caves below a lake remain dry.
                    if (!Falling && Box.size.y < bodyHeight * 1.5f) Box.min = new Vector3(Box.min.x, Surface - bodyHeight * 1.5f, Box.min.z);
                    return true;
                }
                const int steps = 64;
                float top = Box.max.y, step = Box.size.y / steps, best = float.MaxValue;
                bool found = false;
                foreach (float side in new[] { 0f, -0.25f, 0.25f })
                {
                    float x = at.x + side * bodyHeight;
                    int start = -1;
                    for (int i = 0; i <= steps; i++)
                    {
                        bool inside = i < steps && InShape(new Vector3(x, top - (i + 0.5f) * step, at.z));
                        if (inside && start < 0) start = i;
                        if (inside || start < 0) continue;
                        // One continuous stretch of water: keep the one closest to the climber.
                        float upper = top - (start + 0.5f) * step, lower = top - (i - 0.5f) * step;
                        float distance = at.y > upper ? at.y - upper : at.y < lower ? lower - at.y : 0;
                        if (distance < best)
                        {
                            best = distance;
                            float lo = upper, hi = upper + step;
                            for (int k = 0; k < 8; k++) { float mid = (lo + hi) / 2; if (InShape(new Vector3(x, mid, at.z))) lo = mid; else hi = mid; }
                            Surface = lo;
                            found = true;
                        }
                        start = -1;
                    }
                    if (found) break;
                }
                if (!found) return false;
                if (Buoyancy != null)
                {
                    var t = Buoyancy.transform;
                    Surface = Mathf.Min(Surface, t.position.y + Buoyancy.surfaceLevel * t.lossyScale.y);
                }
                return Surface > Box.min.y;
            }

            public bool Contains(Vector3 p, float margin)
            {
                return p.y <= Surface && p.y >= Box.min.y && p.x >= Box.min.x && p.x <= Box.max.x
                    // 2D physics has no depth; for real 3D shapes the climber must be at that depth.
                    && (Flat != null || p.z >= Box.min.z - margin && p.z <= Box.max.z + margin)
                    && InShape(p);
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

        public void Scan(string extraNames, string notWater, Transform[] ignore, StringBuilder report)
        {
            var extra = (extraNames ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            int waterLayer = LayerMask.NameToLayer("Water");
            var banned = (notWater ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            bool Skip(Component c) => !InScene(c) || banned.Contains(c.name, StringComparer.OrdinalIgnoreCase) || ignore.Any(i => i != null && c.transform.IsChildOf(i));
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
                z.Refresh();
                if (!z.On) continue;
                float r = bodyHeight * 1.5f;
                if (center.x + r < z.Box.min.x || center.x - r > z.Box.max.x || center.y - r > z.Box.max.y || center.y + r < z.Box.min.y - (z.Drawn != null ? r : 0)) continue;
                if (!z.FindSurface(center, bodyHeight)) continue;
                if (z.Drawn != null) _near.Add(z); else _near.Insert(0, z); // physics knows better than looks
            }
            // Trigger areas often reach above the water. What the player sees is where the water ends.
            foreach (var z in _near)
            {
                if (z.Drawn != null || z.Falling) continue;
                float seen = float.MinValue;
                foreach (var d in _near)
                    if (d.Drawn != null && !d.Falling && center.x >= d.Box.min.x && center.x <= d.Box.max.x
                        && center.z >= d.Box.min.z - bodyHeight * 0.5f && center.z <= d.Box.max.z + bodyHeight * 0.5f
                        && d.Surface > z.Box.min.y && d.Surface < z.Surface) seen = Mathf.Max(seen, d.Surface);
                if (seen > float.MinValue) z.Surface = seen;
            }
        }

        /// <summary>The object that currently wets the given points, or null when all of them are in the air.</summary>
        public Transform Wetting(IEnumerable<Vector3> points)
        {
            foreach (var p in points)
                foreach (var z in _near)
                    if (z.Contains(p, _body * 0.5f)) return z.Source.transform;
            return null;
        }

        public float SurfaceOf(Transform t) { var z = _near.FirstOrDefault(x => x.Source.transform == t); return z != null ? z.Surface : 0; }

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
