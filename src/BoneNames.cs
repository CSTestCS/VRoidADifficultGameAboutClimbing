using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>
    /// Works out which transform is which body part from its name, whatever tool the rig came from
    /// (Blender, Rigify, Mixamo, 3ds Max, Maya, Daz, Unreal...). Results use VRM bone names.
    /// </summary>
    internal static class BoneNames
    {
        internal sealed class Candidate
        {
            public Transform T;
            public bool Bound; // really deforms the climber's mesh
            public int Depth;
            public string Kind, Side, Finger;
            public bool Helper;
        }

        private static readonly Regex Words = new Regex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+");
        private static readonly HashSet<string> Helpers = new HashSet<string> { "ik", "fk", "twist", "pole", "target", "ctrl", "control", "controller", "nub", "tip", "end", "roll", "helper", "jiggle", "mch", "socket", "attach", "dummy", "collider", "corrective", "hint", "goal", "tweak" };
        private static readonly string[] Fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };

        public static Candidate Classify(Transform t, bool bound, int depth)
        {
            var c = new Candidate { T = t, Bound = bound, Depth = depth };
            string name = t.name;
            int cut = name.LastIndexOfAny(new[] { ':', '|' });
            if (cut >= 0) name = name.Substring(cut + 1);
            var words = Words.Matches(name).Cast<Match>().Select(m => m.Value.ToLowerInvariant()).ToList();
            var kept = new List<string>();
            foreach (string w in words)
            {
                if (w == "l" || w == "left") c.Side = "left";
                else if (w == "r" || w == "right") c.Side = "right";
                else if (Helpers.Contains(w)) c.Helper = true;
                else if (!char.IsDigit(w[0])) kept.Add(w);
            }
            string s = string.Concat(kept);
            if (c.Side == null)
                foreach (string side in new[] { "left", "right" })
                    if (s.Length > side.Length && (s.StartsWith(side) || s.EndsWith(side))) { c.Side = side; s = s.Replace(side, ""); }

            bool Has(params string[] parts) => parts.Any(p => s.Contains(p));
            bool Word(params string[] parts) => parts.Any(p => kept.Contains(p) || s == p);

            if (c.Side != null)
            {
                if (Has("thumb")) c.Finger = "Thumb";
                else if (Has("index", "pointer")) c.Finger = "Index";
                else if (Has("middle")) c.Finger = "Middle";
                else if (Word("ring") || Has("ringfinger", "handring", "fingerring")) c.Finger = "Ring";
                else if (Has("pinky", "pinkie", "little")) c.Finger = "Little";
                if (c.Finger != null) { c.Kind = Has("toe") || Has("metacarpal") ? null : "Finger"; return c; }
                if (Word("finger", "fingers")) return c;
                if (Has("hand", "wrist", "palm")) c.Kind = "Hand";
                else if (Has("forearm", "lowerarm", "armlower", "lowarm", "armlow", "elbow", "forarm")) c.Kind = "LowerArm";
                else if (Has("upperarm", "armupper", "uparm", "armup", "bicep", "shldr")) c.Kind = "UpperArm";
                else if (Has("shoulder", "clavicle", "collar")) c.Kind = "Shoulder";
                else if (Has("toe")) c.Kind = "Toes";
                else if (Has("foot", "ankle")) c.Kind = "Foot";
                else if (Has("shin", "calf", "lowerleg", "leglower", "lowleg", "leglow", "knee")) c.Kind = "LowerLeg";
                else if (Has("thigh", "upperleg", "legupper", "upleg", "legup") || Word("hip")) c.Kind = "UpperLeg";
                else if (Word("arm")) c.Kind = "Arm";
                else if (Word("leg")) c.Kind = "Leg";
                return c;
            }
            if (Word("hip", "hips", "pelvis", "waist")) c.Kind = "Hips";
            else if (Has("spine", "chest", "torso", "ribs", "ribcage", "abdomen", "belly", "stomach")) c.Kind = "Torso";
            else if (Word("neck")) c.Kind = "Neck";
            else if (Word("head", "skull")) c.Kind = "Head";
            else if (Word("body", "root", "cog", "core")) c.Kind = "Root";
            return c;
        }

        public static Dictionary<string, Transform> Map(List<Candidate> all, out List<Transform> torso)
        {
            var map = new Dictionary<string, Transform>();
            int Rank(Candidate c) => (c.Helper ? 2 : 0) + (c.Bound ? 0 : 1);
            Candidate Best(string kind, string side) => all.Where(c => c.Kind == kind && c.Side == side).OrderBy(Rank).ThenBy(c => c.Depth).FirstOrDefault();
            void Set(string key, Candidate c) { if (c != null && !map.ContainsKey(key)) map[key] = c.T; }

            Set("head", Best("Head", null) ?? Best("Neck", null));
            Set("neck", Best("Neck", null));
            foreach (string side in new[] { "left", "right" })
            {
                Limb(all, map, side, "Arm", "Hand", Rank, Best);
                Limb(all, map, side, "Leg", "Foot", Rank, Best);
                Set(side + "Shoulder", Best("Shoulder", side));
                Set(side + "Toes", Best("Toes", side));
                foreach (string f in Fingers)
                {
                    var chain = all.Where(c => c.Kind == "Finger" && c.Side == side && c.Finger == f && !c.Helper).OrderBy(c => c.Bound ? 0 : 1).ThenBy(c => c.Depth).ToList();
                    if (chain.Any(c => c.Bound)) chain.RemoveAll(c => !c.Bound);
                    string[] seg = { "Proximal", "Intermediate", "Distal" };
                    for (int i = 0; i < 3 && i < chain.Count; i++) map[side + f + seg[i]] = chain[i].T;
                }
            }

            torso = all.Where(c => c.Kind == "Torso" && !c.Helper).OrderBy(c => c.Depth).Select(c => c.T).ToList();
            Transform head = map.TryGetValue("head", out var h) ? h : null;
            if (head != null && torso.Any(t => head.IsChildOf(t))) torso.RemoveAll(t => !head.IsChildOf(t));
            var hips = Best("Hips", null);
            if (hips != null) map["hips"] = hips.T;
            else if (map.ContainsKey("leftUpperLeg") && head != null)
            {
                // The lowest bone that carries both the legs and the head is the pelvis.
                var t = map["leftUpperLeg"].parent;
                while (t != null && !head.IsChildOf(t)) t = t.parent;
                if (t != null && all.Any(c => c.T == t)) map["hips"] = t;
            }
            if (!map.ContainsKey("hips") && torso.Count > 0) map["hips"] = torso[0];
            if (!map.ContainsKey("hips")) Set("hips", Best("Root", null));
            if (map.TryGetValue("hips", out var hp)) torso.Remove(hp);
            return map;
        }

        private static void Limb(List<Candidate> all, Dictionary<string, Transform> map, string side, string limb, string endKind, Func<Candidate, int> rank, Func<string, string, Candidate> best)
        {
            var upper = best("Upper" + limb, side);
            var lower = best("Lower" + limb, side);
            var end = best(endKind, side);
            if (upper == null || lower == null || end == null)
            {
                // Plain names such as "Arm.L", "Arm.L.001": sort out the joints from the chain itself.
                var chain = all.Where(c => c.Side == side && !c.Helper && (c.Kind == limb || c.Kind == "Upper" + limb || c.Kind == "Lower" + limb))
                    .OrderBy(c => c.Depth).ToList();
                if (chain.Any(c => c.Bound)) chain.RemoveAll(c => !c.Bound);
                if (end == null && chain.Count >= 3) { end = chain[chain.Count - 1]; chain.RemoveAt(chain.Count - 1); }
                if (upper == null && chain.Count > 0 && chain[0] != lower)
                {
                    // A short first link is the collar bone, not the upper arm.
                    if (limb == "Arm" && chain.Count >= 3 && Vector3.Distance(chain[0].T.position, chain[1].T.position) < 0.65f * Vector3.Distance(chain[1].T.position, chain[2].T.position))
                    {
                        map[side + "Shoulder"] = chain[0].T;
                        chain.RemoveAt(0);
                    }
                    upper = chain[0];
                }
                if (upper != null && lower == null && end != null)
                {
                    float Dist(Transform a, Transform b) => Vector3.Distance(a.position, b.position);
                    lower = chain.Where(c => c != upper && c != end && c.Depth > upper.Depth)
                        .OrderBy(c => Mathf.Abs(Dist(upper.T, c.T) - Dist(c.T, end.T))).FirstOrDefault();
                }
            }
            if (upper != null) map[side + "Upper" + limb] = upper.T;
            if (lower != null) map[side + "Lower" + limb] = lower.T;
            if (end != null) map[side + endKind] = end.T;
        }
    }
}
