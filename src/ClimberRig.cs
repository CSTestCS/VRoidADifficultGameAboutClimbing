using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>The game's own climber: its bones, its rest pose and the renderers that draw it.</summary>
    internal sealed class ClimberRig
    {
        internal sealed class Bone
        {
            public Transform T;
            public Matrix4x4 InverseRest;   // bone space <- rest space
            public Vector3 RestPosition;    // in rest space
        }

        public readonly Dictionary<string, Bone> Bones = new Dictionary<string, Bone>();
        public readonly List<Bone> Torso = new List<Bone>();
        public Transform Armature;
        public List<SkinnedMeshRenderer> Skins;
        /// <summary>Rest space -> upright, facing +Z, right = +X.</summary>
        public Quaternion Frame;
        public float RestHeight;
        public float Score;
        private float _unit = 1;

        private readonly HashSet<Renderer> _hidden = new HashSet<Renderer>();

        public bool Alive => Armature != null && Bones.Values.All(b => b.T != null) && Skins.Any(s => s != null);
        public bool Active => Bones["hips"].T.gameObject.activeInHierarchy;
        /// <summary>False while the game itself hides the climber, e.g. in a cutscene.</summary>
        public bool Shown => Skins.Any(s => s != null && s.enabled && s.gameObject.activeInHierarchy);
        public string Path => PathOf(Armature);

        /// <summary>Rest space -> world for one bone; its rotation is how far the bone turned from the rest pose.</summary>
        public Matrix4x4 Delta(Bone b) => b.T.localToWorldMatrix * b.InverseRest;
        public float WorldScale => Mathf.Pow(Mathf.Abs(Delta(Bones["hips"]).determinant), 1f / 3);

        public Vector3 GrabPoint(string side)
        {
            var hand = Bones[side + "Hand"].T.position;
            foreach (string f in new[] { "Middle", "Index", "Ring" })
                if (Bones.TryGetValue(side + f + "Proximal", out var k)) return Vector3.Lerp(hand, k.T.position, 0.85f);
            return hand + (hand - Bones[side + "LowerArm"].T.position) * 0.25f;
        }

        public static string PathOf(Transform t)
        {
            if (t == null) return "";
            string s = t.name;
            while ((t = t.parent) != null) s = t.name + "/" + s;
            return s;
        }

        // ---------------------------------------------------------------- finding

        /// <summary>Every human-like skinned character in the loaded scenes, most climber-like first.</summary>
        public static List<ClimberRig> FindAll(Transform ignore, string overrides, StringBuilder report)
        {
            foreach (var animator in UnityEngine.Object.FindObjectsOfType<Animator>())
                if (!animator.hasTransformHierarchy && animator.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                    AnimatorUtility.DeoptimizeTransformHierarchy(animator.gameObject); // bones were folded away by an import option

            var skins = UnityEngine.Object.FindObjectsOfType<SkinnedMeshRenderer>()
                .Where(s => s.sharedMesh != null && s.bones.Any(b => b != null) && (ignore == null || !s.transform.IsChildOf(ignore))).ToList();

            var result = new List<ClimberRig>();
            var tried = new HashSet<string>();
            void Try(Transform armature, List<SkinnedMeshRenderer> group)
            {
                string key = armature.GetInstanceID() + ":" + group.Count;
                if (!tried.Add(key)) return;
                var rig = Create(armature, group, overrides, report);
                if (rig != null) result.Add(rig);
            }

            var byArmature = skins.GroupBy(ArmatureOf).Where(g => g.Key != null).ToList();
            foreach (var g in byArmature) Try(g.Key, g.ToList());
            // Body parts split over several armatures: join them at a shared parent.
            var unresolved = byArmature.Where(g => !result.Any(r => r.Armature == g.Key)).ToList();
            foreach (var g in unresolved)
                for (var t = g.Key.parent; t != null; t = t.parent)
                {
                    var under = skins.Where(s => ArmatureOf(s) != null && ArmatureOf(s).IsChildOf(t)).ToList();
                    if (under.Count < 2 || result.Any(r => r.Armature.IsChildOf(t))) continue;
                    int before = result.Count;
                    Try(t, under);
                    if (result.Count > before) break;
                }
            return result.OrderByDescending(r => r.Score).ToList();
        }

        /// <summary>The object that holds the topmost bone.</summary>
        private static Transform ArmatureOf(SkinnedMeshRenderer s)
        {
            var bones = new HashSet<Transform>(s.bones.Where(b => b != null));
            var top = s.bones.First(b => b != null);
            for (var t = top; t != null; t = t.parent) if (bones.Contains(t)) top = t;
            return top.parent != null ? top.parent : top;
        }

        private static ClimberRig Create(Transform armature, List<SkinnedMeshRenderer> skins, string overrides, StringBuilder report)
        {
            report.AppendLine().AppendLine("Character: " + PathOf(armature));
            skins = skins.OrderByDescending(s => s.bones.Length).ToList();
            var rest = RestPoses(skins, armature);
            foreach (var s in skins)
                report.AppendLine("  skin '" + s.name + "' bones " + s.bones.Length + ", rest size " + s.sharedMesh.bounds.size.ToString("0.###") + ", shader " + (s.sharedMaterial != null ? s.sharedMaterial.shader.name : "-"));

            var all = new List<BoneNames.Candidate>();
            void Walk(Transform t, int depth)
            {
                var c = BoneNames.Classify(t, rest.ContainsKey(t), depth);
                all.Add(c);
                if (depth < 40 && all.Count < 1500)
                {
                    report.AppendLine("  " + new string(' ', depth * 2) + t.name + (c.Bound ? " *" : "") + (c.Kind != null ? "  <" + c.Side + c.Finger + c.Kind + ">" : ""));
                    foreach (Transform child in t) Walk(child, depth + 1);
                }
            }
            Walk(armature, 0);

            var map = BoneNames.Map(all, out var torso);
            var animator = armature.GetComponentInParent<Animator>();
            if (animator != null && animator.isHuman) UseHumanoid(animator, map, torso);
            foreach (string pair in (overrides ?? "").Split(';'))
            {
                int eq = pair.IndexOf('=');
                if (eq < 0) continue;
                string name = pair.Substring(eq + 1).Trim();
                var t = all.Select(c => c.T).FirstOrDefault(x => x.name == name);
                if (t != null) map[pair.Substring(0, eq).Trim()] = t;
            }

            var rig = new ClimberRig { Armature = armature, Skins = skins };
            if (map.ContainsKey("hips") && map.ContainsKey("head"))
            {
                // Some rigs are stored in millimetres and scaled up in the scene. Work in body-sized units,
                // because Unity treats very short vectors as zero.
                float body = (MakeBone(map["head"], rest).RestPosition - MakeBone(map["hips"], rest).RestPosition).magnitude;
                if (body > 1e-12f)
                {
                    rig._unit = 1 / body;
                    var enlarge = Matrix4x4.Scale(Vector3.one * rig._unit);
                    foreach (var t in rest.Keys.ToList()) rest[t] = enlarge * rest[t];
                }
            }
            foreach (var m in map) rig.Bones[m.Key] = MakeBone(m.Value, rest);
            foreach (var t in torso) rig.Torso.Add(MakeBone(t, rest));

            var missing = new[] { "hips", "head", "leftUpperArm", "leftLowerArm", "leftHand", "rightUpperArm", "rightLowerArm", "rightHand" }.Where(n => !map.ContainsKey(n)).ToList();
            if (missing.Count > 0)
            {
                report.AppendLine("  -> not usable, missing: " + string.Join(", ", missing.ToArray()));
                return null;
            }
            if (!rig.Measure(out string problem))
            {
                report.AppendLine("  -> not usable: " + problem);
                return null;
            }
            rig.Score = rig.Rate();
            foreach (var m in rig.Bones.OrderBy(x => x.Key)) report.AppendLine("  " + m.Key + " = " + m.Value.T.name);
            report.AppendLine("  torso = " + string.Join(" > ", rig.Torso.Select(b => b.T.name).ToArray()));
            report.AppendLine("  -> usable, rest height " + rig.RestHeight.ToString("0.###") + " torsos, world height " + (rig.RestHeight * rig.WorldScale).ToString("0.###") + ", score " + rig.Score);
            return rig;
        }

        private static void UseHumanoid(Animator a, Dictionary<string, Transform> map, List<Transform> torso)
        {
            foreach (HumanBodyBones h in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (h == HumanBodyBones.LastBone) continue;
                var t = a.GetBoneTransform(h);
                if (t == null) continue;
                string n = h.ToString();
                map[char.ToLowerInvariant(n[0]) + n.Substring(1)] = t;
            }
            var chain = new[] { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest }.Select(a.GetBoneTransform).Where(t => t != null).ToList();
            if (chain.Count > 0) { torso.Clear(); torso.AddRange(chain); }
        }

        /// <summary>Rest pose of every skinned bone, expressed in the space of the first skin.</summary>
        private static Dictionary<Transform, Matrix4x4> RestPoses(List<SkinnedMeshRenderer> skins, Transform armature)
        {
            var rest = new Dictionary<Transform, Matrix4x4>();
            foreach (var s in skins)
            {
                var bones = s.bones;
                var binds = s.sharedMesh.bindposes;
                var own = new Dictionary<Transform, Matrix4x4>();
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null || own.ContainsKey(bones[i])) continue;
                    if (i < binds.Length && Mathf.Abs(binds[i].determinant) > 1e-20f) own[bones[i]] = binds[i].inverse;
                    else if (binds.Length == 0) own[bones[i]] = armature.worldToLocalMatrix * bones[i].localToWorldMatrix;
                }
                var align = Matrix4x4.identity;
                foreach (var b in own)
                    if (rest.TryGetValue(b.Key, out var known)) { align = known * b.Value.inverse; break; }
                foreach (var b in own) if (!rest.ContainsKey(b.Key)) rest[b.Key] = align * b.Value;
            }
            return rest;
        }

        private static Bone MakeBone(Transform t, Dictionary<Transform, Matrix4x4> rest)
        {
            if (!rest.TryGetValue(t, out var m))
            {
                // Not part of the skin: take its place relative to the nearest bone that is.
                var near = t.parent;
                while (near != null && !rest.ContainsKey(near)) near = near.parent;
                if (near == null) near = t.GetComponentsInChildren<Transform>(true).FirstOrDefault(rest.ContainsKey);
                m = near != null ? rest[near] * near.worldToLocalMatrix * t.localToWorldMatrix : t.localToWorldMatrix;
            }
            return new Bone { T = t, InverseRest = m.inverse, RestPosition = m.GetColumn(3) };
        }

        private bool Measure(out string problem)
        {
            Vector3 P(string n) => Bones[n].RestPosition;
            problem = null;
            var up = P("head") - P("hips");
            var right = (P("rightUpperArm") - P("leftUpperArm")).normalized;
            if (up.magnitude < 0.5f || Vector3.Cross(right, up).magnitude < 0.3f) { problem = "body has no clear shape"; return false; }
            var forward = Vector3.Cross(right, up);
            if (Bones.ContainsKey("leftToes") && Bones.ContainsKey("leftFoot") && Bones.ContainsKey("rightToes") && Bones.ContainsKey("rightFoot"))
            {
                var toes = P("leftToes") - P("leftFoot") + P("rightToes") - P("rightFoot");
                if (Vector3.Dot(toes.normalized, forward.normalized) < -0.3f)
                {
                    // Left and right were named from the viewer's side.
                    forward = -forward;
                    var swapped = Bones.ToDictionary(b => b.Key.StartsWith("left") ? "right" + b.Key.Substring(4) : b.Key.StartsWith("right") ? "left" + b.Key.Substring(5) : b.Key, b => b.Value);
                    Bones.Clear();
                    foreach (var b in swapped) Bones[b.Key] = b.Value;
                }
            }
            Frame = Quaternion.LookRotation(forward, up);

            var u = Frame * Vector3.up;
            // Snap to the mesh axis so the bounding box measures height and not a diagonal.
            foreach (var axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
                if (Mathf.Abs(Vector3.Dot(axis, u)) > 0.94f) u = axis * Mathf.Sign(Vector3.Dot(axis, u));
            var size = Skins[0].sharedMesh.bounds.size * _unit;
            RestHeight = Mathf.Abs(u.x) * size.x + Mathf.Abs(u.y) * size.y + Mathf.Abs(u.z) * size.z;
            if (Bones.ContainsKey("leftFoot") && Bones.ContainsKey("rightFoot"))
            {
                float legs = Vector3.Dot(P("head") - (P("leftFoot") + P("rightFoot")) / 2, u);
                // Raised arms, tools or split bodies make the box unreliable: use body proportions then.
                if (legs > 0 && (RestHeight < legs * 1.08f || RestHeight > legs * 1.45f)) RestHeight = legs * 1.24f;
            }
            if (!(RestHeight > 0)) { problem = "no height"; return false; }
            return true;
        }

        private float Rate()
        {
            float score = Bones.Count * 0.2f;
            var texts = new List<string>();
            for (var t = Armature; t != null; t = t.parent)
            {
                texts.Add(t.name.ToLowerInvariant());
                foreach (var c in t.GetComponents<Component>()) if (c != null) texts.Add(c.GetType().Name.ToLowerInvariant());
            }
            foreach (var c in Armature.GetComponentsInChildren<Component>()) if (c != null && !(c is Transform)) texts.Add(c.GetType().Name.ToLowerInvariant());
            foreach (var s in Skins) texts.Add(s.name.ToLowerInvariant());
            bool Any(params string[] w) => texts.Any(t => w.Any(t.Contains));
            if (Any("climb")) score += 20;
            if (Any("player")) score += 15;
            if (Any("hero")) score += 8;
            if (Any("rigidbody", "joint2d", "configurablejoint")) score += 8;
            if (Any("ghost", "npc", "statue", "skeleton", "spectator", "credits")) score -= 25;
            var cam = Camera.main;
            if (cam != null)
            {
                var v = cam.WorldToViewportPoint(Bones["hips"].T.position);
                if (v.z > 0 && v.x > -0.2f && v.x < 1.2f && v.y > -0.2f && v.y < 1.2f) score += 6;
            }
            return score;
        }

        // ---------------------------------------------------------------- hiding

        /// <summary>Stops drawing the original. It keeps moving, so physics and animation are untouched.</summary>
        public void Hide(Transform ignore)
        {
            foreach (var s in Skins)
            {
                if (s == null) continue;
                Hide(s);
            }
            foreach (var r in Armature.GetComponentsInChildren<Renderer>(true))
                if ((r is MeshRenderer || r is SkinnedMeshRenderer) && (ignore == null || !r.transform.IsChildOf(ignore))
                    && Bones.Values.Any(b => r.transform.IsChildOf(b.T))) Hide(r);
            foreach (var a in Armature.GetComponentsInParent<Animator>())
                a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            foreach (var a in Armature.GetComponentsInParent<Animation>())
                a.cullingType = AnimationCullingType.AlwaysAnimate;
        }

        private void Hide(Renderer r)
        {
            if (!r.forceRenderingOff) { r.forceRenderingOff = true; _hidden.Add(r); }
        }

        public void Unhide()
        {
            foreach (var r in _hidden) if (r != null) r.forceRenderingOff = false;
            _hidden.Clear();
        }
    }
}
