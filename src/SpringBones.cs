using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>Hair, skirt and accessory sway, following the VRM spring bone rules.</summary>
    internal sealed class SpringBones
    {
        private sealed class Collider { public Transform Node; public Vector3 Offset, Tail; public bool Capsule; public float Radius; }
        private sealed class Joint
        {
            public Transform Bone;
            public Quaternion Rest;
            public Vector3 Axis, LocalTail, Current, Previous, GravityDir;
            public float Stiffness, Gravity, Drag, Radius;
            public Collider[] Colliders;
            public Surface Surface; // null: not affected by water
            public float Wet;
        }

        private readonly List<Joint> _joints = new List<Joint>();
        private Transform _root;
        private bool _started;

        public static SpringBones Create(Json g, Transform[] nodes, Transform root)
        {
            var s = new SpringBones { _root = root };
            Transform Node(int i) => i >= 0 && i < nodes.Length ? nodes[i] : null;
            Vector3 Vec(Json j, float z) => new Vector3(j[0].Float(), j[1].Float(), z * j[2].Float());
            // VRM 0.x stores {x,y,z} members, already in Unity's handedness.
            Vector3 Obj(Json j) => new Vector3(j["x"].Float(), j["y"].Float(), j["z"].Float());

            var v0 = g["extensions"]["VRM"]["secondaryAnimation"];
            var groups = v0["colliderGroups"].Items.Select(c => c["colliders"].Items.Select(x => new Collider
            { Node = Node(c["node"].Int()), Offset = Obj(x["offset"]), Radius = x["radius"].Float() }).Where(x => x.Node != null).ToArray()).ToArray();
            var used = new HashSet<Transform>();
            foreach (var b in v0["boneGroups"].Items)
            {
                var cols = b["colliderGroups"].Items.Select(i => i.Int()).Where(i => i >= 0 && i < groups.Length).SelectMany(i => groups[i]).ToArray();
                foreach (var r in b["bones"].Items)
                {
                    var start = Node(r.Int());
                    if (start == null) continue;
                    foreach (var t in start.GetComponentsInChildren<Transform>(true))
                        if (used.Add(t))
                            s.Add(t, t.childCount > 0 ? t.GetChild(0) : null, b["stiffiness"].Float(1), b["gravityPower"].Float(), Obj(b["gravityDir"]), b["dragForce"].Float(0.4f), b["hitRadius"].Float(0.02f), cols);
                }
            }

            var v1 = g["extensions"]["VRMC_springBone"];
            var colliders = v1["colliders"].Items.Select(c =>
            {
                var sphere = c["shape"]["sphere"]; var capsule = c["shape"]["capsule"];
                var shape = capsule.Exists ? capsule : sphere;
                return new Collider { Node = Node(c["node"].Int()), Capsule = capsule.Exists, Offset = Vec(shape["offset"], -1), Tail = Vec(shape["tail"], -1), Radius = shape["radius"].Float() };
            }).ToArray();
            var groups1 = v1["colliderGroups"].Items.Select(c => c["colliders"].Items.Select(i => i.Int()).Where(i => i >= 0 && i < colliders.Length).Select(i => colliders[i]).Where(x => x.Node != null).ToArray()).ToArray();
            foreach (var spring in v1["springs"].Items)
            {
                var cols = spring["colliderGroups"].Items.Select(i => i.Int()).Where(i => i >= 0 && i < groups1.Length).SelectMany(i => groups1[i]).ToArray();
                var js = spring["joints"];
                for (int i = 0; i + 1 < js.Count; i++)
                {
                    var j = js[i];
                    var t = Node(j["node"].Int()); var tail = Node(js[i + 1]["node"].Int());
                    if (t == null || tail == null || !used.Add(t)) continue;
                    var dir = j["gravityDir"].Exists ? Vec(j["gravityDir"], -1) : Vector3.down;
                    s.Add(t, tail, j["stiffness"].Float(1), j["gravityPower"].Float(), dir, j["dragForce"].Float(0.5f), j["hitRadius"].Float(), cols);
                }
            }
            // Parents must move before their children.
            int Depth(Transform t) { int d = 0; while ((t = t.parent) != null) d++; return d; }
            var ordered = s._joints.OrderBy(j => Depth(j.Bone)).ToList();
            s._joints.Clear(); s._joints.AddRange(ordered);
            return s;
        }

        private void Add(Transform bone, Transform tail, float stiffness, float gravity, Vector3 dir, float drag, float radius, Collider[] cols)
        {
            Vector3 local;
            if (tail != null) local = bone.InverseTransformPoint(tail.position);
            else if (bone.parent != null) local = bone.InverseTransformPoint(bone.position + (bone.position - bone.parent.position).normalized * 0.07f);
            else return;
            if (local.sqrMagnitude < 1e-10f) return;
            _joints.Add(new Joint { Bone = bone, Rest = bone.localRotation, LocalTail = local, Axis = local.normalized, Stiffness = stiffness, Gravity = gravity, GravityDir = dir, Drag = Mathf.Clamp01(drag), Radius = radius, Colliders = cols });
        }

        public void Reset() { _started = false; }

        /// <summary>Each swinging bone behaves like the material that hangs on it.</summary>
        public void AssignSurfaces(List<Surface> surfaces)
        {
            Surface Of(Transform t)
            {
                var best = surfaces.OrderByDescending(s => s.WeightOf(t)).FirstOrDefault();
                return best != null && best.WeightOf(t) > 0 ? best : null;
            }
            foreach (var j in _joints)
            {
                // These belong to the body, not to hair or clothing.
                string name = j.Bone.name.ToLowerInvariant();
                if (name.Contains("bust") || name.Contains("breast")) continue;
                foreach (Transform t in j.Bone.GetComponentsInChildren<Transform>(true)) if ((j.Surface = Of(t)) != null) break;
                for (var t = j.Bone.parent; j.Surface == null && t != null && _joints.Any(x => x.Bone == t); t = t.parent) j.Surface = Of(t);
            }
        }

        public void SetWetness(float wet) { foreach (var j in _joints) j.Wet = wet; }

        public void Update(float dt, WaterZones water, float bodyHeight, float dryTime, float floatStrength)
        {
            float scale = _root.lossyScale.y;
            if (!_started)
            {
                foreach (var j in _joints)
                {
                    j.Bone.localRotation = j.Rest;
                    j.Current = j.Previous = j.Bone.TransformPoint(j.LocalTail);
                }
                _started = true;
                return;
            }
            if (dt <= 0) return;
            float realDt = dt;
            dt = Mathf.Min(dt, 1f / 30);
            foreach (var j in _joints)
            {
                var origin = j.Bone.position;
                var rest = (j.Bone.parent != null ? j.Bone.parent.rotation : Quaternion.identity) * j.Rest;
                j.Bone.rotation = rest;
                float length = (j.Bone.TransformPoint(j.LocalTail) - origin).magnitude;
                float stiffness = j.Stiffness, drag = j.Drag, limit = 0;
                var pull = j.GravityDir * j.Gravity;
                if (j.Surface != null)
                {
                    if (water.Touches(j.Current)) j.Wet = Mathf.MoveTowards(j.Wet, 1, realDt * 2.5f);
                    else j.Wet = Mathf.MoveTowards(j.Wet, 0, realDt / dryTime);
                    if (j.Surface.Soft)
                    {
                        float band = bodyHeight * 0.04f;
                        float natural = Mathf.Max(j.Gravity, 0.3f * j.Stiffness, 0.05f);
                        if (floatStrength > 0 && water.Level(j.Current, band * 2, out float surface))
                        {
                            // Rise when below the surface, sink when above it: comes to rest lying on the water.
                            float lift = Mathf.Clamp((surface - j.Current.y) / band, -1, 1);
                            pull = Vector3.up * (lift * floatStrength * (0.4f + 1.5f * j.Stiffness));
                            stiffness *= 0.35f;
                            drag = Mathf.Max(drag, 0.75f);
                            // Clothes are sewn on: they billow, but must not turn inside out. Hair may rise link by link.
                            limit = (j.Surface.Type == "Hair" ? 45 : 14) * Mathf.Deg2Rad;
                        }
                        else
                        {
                            // Soaked: heavier than dry, and lazier to swing.
                            float extra = (j.Surface[Prop.WetGravityMultiplier] - 1) * j.Wet;
                            pull += Vector3.down * (natural * extra);
                            drag = Mathf.Lerp(drag, Mathf.Max(drag, 0.6f), j.Wet * Mathf.Clamp01(extra));
                        }
                    }
                }
                var next = j.Current + (j.Current - j.Previous) * (1 - drag)
                    + (rest * j.Axis * stiffness + pull) * (dt * scale);
                next = origin + (next - origin).normalized * length;
                foreach (var c in j.Colliders)
                {
                    var p = c.Node.TransformPoint(c.Offset);
                    if (c.Capsule)
                    {
                        var seg = c.Node.TransformPoint(c.Tail) - p;
                        float t = seg.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector3.Dot(next - p, seg) / seg.sqrMagnitude) : 0;
                        p += seg * t;
                    }
                    float r = (c.Radius + j.Radius) * scale;
                    var away = next - p;
                    if (away.sqrMagnitude > r * r || away.sqrMagnitude < 1e-12f) continue;
                    next = p + away.normalized * r;
                    next = origin + (next - origin).normalized * length;
                }
                if (limit > 0) next = origin + Vector3.RotateTowards(rest * j.Axis, (next - origin).normalized, limit, 0) * length;
                if (float.IsNaN(next.x) || (next - origin).sqrMagnitude < 1e-12f) { j.Current = j.Previous = j.Bone.TransformPoint(j.LocalTail); continue; }
                j.Previous = j.Current;
                j.Current = next;
                j.Bone.rotation = Quaternion.FromToRotation(rest * j.Axis, next - origin) * rest;
            }
        }
    }
}
