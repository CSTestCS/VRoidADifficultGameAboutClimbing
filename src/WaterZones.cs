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
            /// <summary>Highest point the real shape reaches; the visible water may be a little higher or lower.</summary>
            public float ShapeTop;
            public string LevelFrom = "own shape";

            private float _measured, _nextMeasure;
            private static readonly List<Vector3> Vertices = new List<Vector3>();

            /// <summary>
            /// The drawn edge of the water at the climber. Renderer bounds are often padded to make room
            /// for waves, so read the mesh itself where the game allows it.
            /// </summary>
            public float VisibleTop(float x, float bodyHeight)
            {
                if (Time.unscaledTime < _nextMeasure) return _measured;
                _nextMeasure = Time.unscaledTime + 0.2f;
                _measured = Drawn.bounds.max.y;
                if (Drawn is LineRenderer) return _measured = Drawn.bounds.center.y;
                var filter = Drawn.GetComponent<MeshFilter>();
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null || !mesh.isReadable || mesh.vertexCount == 0 || mesh.vertexCount > 40000) return _measured;
                mesh.GetVertices(Vertices);
                var m = Drawn.localToWorldMatrix;
                float here = float.MinValue, all = float.MinValue;
                foreach (var v in Vertices)
                {
                    var p = m.MultiplyPoint3x4(v);
                    if (p.y > all) all = p.y;
                    if (p.y > here && Mathf.Abs(p.x - x) < bodyHeight * 0.4f) here = p.y;
                }
                // Coarse meshes may have no vertex near the climber, or only some of the bottom edge.
                return _measured = here > float.MinValue && here > all - bodyHeight * 0.5f ? here : all;
            }

            public Component Source => Flat != null ? Flat : Solid != null ? (Component)Solid : Drawn;

            public void Refresh()
            {
                On = false;
                if (Flat != null) { On = Flat.enabled && Flat.gameObject.activeInHierarchy; if (On) Box = Flat.bounds; }
                else if (Solid != null) { On = Solid.enabled && Solid.gameObject.activeInHierarchy; if (On) Box = Solid.bounds; }
                else if (Drawn != null) { On = Drawn.enabled && Drawn.gameObject.activeInHierarchy; if (On) Box = Drawn.bounds; }
                Surface = ShapeTop = Box.max.y;
                LevelFrom = "own shape";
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
                    Surface = ShapeTop = VisibleTop(at.x, bodyHeight);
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
                            Surface = ShapeTop = lo;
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
                    LevelFrom = "buoyancy level";
                    Surface = Mathf.Min(Surface, t.position.y + Buoyancy.surfaceLevel * t.lossyScale.y);
                }
                return Surface > Box.min.y;
            }

            public bool Contains(Vector3 p, float margin)
            {
                return p.y <= Surface && p.y >= Box.min.y && p.x >= Box.min.x && p.x <= Box.max.x
                    // 2D physics has no depth; for real 3D shapes the climber must be at that depth.
                    && (Flat != null || p.z >= Box.min.z - margin && p.z <= Box.max.z + margin)
                    && InShape(new Vector3(p.x, Mathf.Min(p.y, ShapeTop - 0.001f), p.z));
            }
        }

        private static readonly Regex Words = new Regex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+");
        private static readonly HashSet<string> Yes = new HashSet<string> { "water", "lake", "pool", "ocean", "sea", "pond", "river", "underwater", "swim", "swimming", "buoyancy", "waterfall", "shower" };
        private static readonly HashSet<string> No = new HashSet<string> { "bottle", "tower", "wheel", "pump", "pipe", "tank", "drop", "droplet", "drip", "splash", "particle", "particles", "sound", "audio", "sfx", "ambience", "music", "ui", "melon", "lily", "gun", "slide", "ladder", "floor", "wall", "edge", "tile", "tiles", "rock", "rocks", "table", "cue", "sign", "bed", "side", "ground" };

        private List<Zone> _zones = new List<Zone>();
        private readonly List<Zone> _near = new List<Zone>();
        /// <summary>See-through things that are not named water, but may turn out to be its drawn surface.</summary>
        private List<Zone> _hints = new List<Zone>();
        private readonly Dictionary<string, float> _offsets = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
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
            var hints = new List<Zone>();
            void Add(Zone z, string why)
            {
                found.Add(z);
                report.AppendLine("  " + (z.Falling ? "[falling] " : "") + ClimberRig.PathOf(z.Source.transform) + "  (" + why + (z.Drawn == null ? ", top " + (z.Flat != null ? z.Flat.bounds : z.Solid.bounds).max.y.ToString("0.00") + (z.Buoyancy != null ? ", level " + (z.Buoyancy.transform.position.y + z.Buoyancy.surfaceLevel * z.Buoyancy.transform.lossyScale.y).ToString("0.00") : "") : "") + ")");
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
                if (r is ParticleSystemRenderer || r is TrailRenderer || r.GetComponent<TextMesh>() != null || Skip(r)) continue;
                var names = new List<string> { r.name };
                foreach (var m in r.sharedMaterials) if (m != null) { names.Add(m.name); if (m.shader != null) names.Add(m.shader.name.Substring(m.shader.name.LastIndexOf('/') + 1)); }
                bool named = NamedWater(names, extra, out bool falling);
                if (named || r.gameObject.layer == waterLayer && waterLayer >= 0) Add(new Zone { Drawn = r, Falling = falling }, "visible water, " + r.GetType().Name + ", top " + r.bounds.max.y.ToString("0.00") + ", size " + r.bounds.size.ToString("0.0") + ", depth z " + r.bounds.center.z.ToString("0.0"));
                else if (r.sharedMaterial != null && r.sharedMaterial.renderQueue >= 2900 && !(r is SkinnedMeshRenderer)) hints.Add(new Zone { Drawn = r });
            }
            if (found.Count == 0) report.AppendLine("  none found");
            _zones = found.Take(400).ToList();
            _hints = hints.Take(400).ToList();
            report.AppendLine().AppendLine("Large see-through objects:");
            foreach (var h in _hints)
                if (h.Drawn.bounds.size.x > 3) report.AppendLine("  " + ClimberRig.PathOf(h.Drawn.transform) + "  (" + h.Drawn.GetType().Name + ", top " + h.Drawn.bounds.max.y.ToString("0.00") + ", size " + h.Drawn.bounds.size.ToString("0.0") + ", depth z " + h.Drawn.bounds.center.z.ToString("0.0") + ")");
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
            // The physics area and the drawn water rarely end at the same height. What the player sees is right.
            foreach (var z in _near)
            {
                if (z.Drawn == null && !z.Falling)
                {
                    var seen = Drawn(_zones, z, center, bodyHeight, false) ?? Drawn(_hints, z, center, bodyHeight, true);
                    if (seen != null)
                    {
                        z.Surface = seen.VisibleTop(center.x, bodyHeight);
                        z.LevelFrom = "drawn water '" + seen.Drawn.name + "'";
                    }
                }
                if (_offsets.TryGetValue(z.Source.name, out float shift)) z.Surface += shift * bodyHeight;
            }

            // Games stack several objects on one pool (physics, sound, looks). Only one may decide, or the
            // tallest of them would keep the hair afloat above the real surface.
            float Rank(Zone z)
            {
                float dx = Mathf.Max(0, z.Box.min.x - center.x, center.x - z.Box.max.x);
                float dy = Mathf.Max(0, z.Box.min.y - center.y, center.y - z.Surface);
                float far = (dx + dy) / bodyHeight;
                return (z.Buoyancy != null ? 0 : z.Drawn == null ? 1 : 2) + (far > 0.75f ? 10 : 0) + far * 0.1f;
            }
            var main = _near.Where(z => !z.Falling).OrderBy(Rank).FirstOrDefault();
            _near.RemoveAll(z => !z.Falling && z != main);
        }

        /// <summary>The drawn water that belongs to a physics area. It may lie in a layer in front of or behind the climber.</summary>
        private static Zone Drawn(List<Zone> from, Zone water, Vector3 at, float bodyHeight, bool guess)
        {
            Zone best = null;
            float bestScore = float.MaxValue;
            foreach (var d in from)
            {
                if (d.Drawn == null || d.Falling || !d.Drawn.enabled || !d.Drawn.gameObject.activeInHierarchy) continue;
                var b = d.Drawn.bounds;
                if (at.x < b.min.x || at.x > b.max.x) continue;
                float away = Mathf.Max(0, b.min.z - at.z, at.z - b.max.z);
                if (away > bodyHeight * 8) continue;
                // Cheap test on the bounds first; padding only ever makes them larger.
                if (b.max.y < water.Box.min.y || b.min.y > water.Surface + bodyHeight * 0.75f) continue;
                // An unnamed object must look the part: wide, and reaching from the surface down into the water.
                if (guess && (b.size.x < bodyHeight * 4 || b.min.y > water.Surface - bodyHeight * 0.5f && b.size.y > bodyHeight * 0.1f)) continue;
                float top = d.VisibleTop(at.x, bodyHeight), gap = Mathf.Abs(top - water.Surface);
                if (top <= water.Box.min.y || top > water.Surface + bodyHeight * 0.75f || guess && gap > bodyHeight * 0.75f) continue;
                float score = away + gap * 0.5f;
                if (score < bestScore) { bestScore = score; best = d; }
            }
            return best;
        }

        // ---------------------------------------------------------------- waterline set by the player

        public void SetOffsets(string text)
        {
            _offsets.Clear();
            foreach (string part in (text ?? "").Split(';'))
            {
                int eq = part.LastIndexOf('=');
                if (eq > 0 && float.TryParse(part.Substring(eq + 1).Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
                    _offsets[part.Substring(0, eq).Trim()] = v;
            }
        }

        public string Offsets => string.Join("; ", _offsets.Where(o => o.Value != 0).Select(o => o.Key + "=" + o.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        public float OffsetOf(string name) => _offsets.TryGetValue(name, out float v) ? v : 0;
        public void SetOffset(string name, float v) { _offsets[name] = v; }

        /// <summary>The water next to the climber that decides, whether or not the climber touches it.</summary>
        public bool Nearest(out string name, out float surface, out string levelFrom)
        {
            var z = _near.FirstOrDefault(x => !x.Falling);
            name = z != null ? z.Source.name : null; surface = z != null ? z.Surface : 0; levelFrom = z != null ? z.LevelFrom : null;
            return z != null;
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
