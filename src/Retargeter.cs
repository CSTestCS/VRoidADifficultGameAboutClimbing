using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>Copies the climber's pose onto the avatar every frame, by direction, never by bone length.</summary>
    internal sealed class Retargeter
    {
        private struct Link { public Transform Target; public ClimberRig.Bone Source; public Quaternion Offset; }

        private readonly ClimberRig _rig;
        private readonly Avatar _avatar;
        private readonly List<Link> _links = new List<Link>();
        private readonly Quaternion _toRest;   // avatar rest space -> climber rest space
        private readonly Dictionary<string, Quaternion> _fix = new Dictionary<string, Quaternion>();
        private Vector3 _lastHips;
        private Quaternion _lastTurn;
        private bool _placed;

        private static readonly string[] FingerNames = { "Thumb", "Index", "Middle", "Ring", "Little" };

        public Retargeter(ClimberRig rig, Avatar avatar)
        {
            _rig = rig; _avatar = avatar;
            Vector3 T(string n) => avatar.RestPosition[n];
            var up = T("head") - T("hips");
            var frame = Quaternion.LookRotation(Vector3.Cross(T("rightUpperArm") - T("leftUpperArm"), up), up);
            _toRest = rig.Frame * Quaternion.Inverse(frame);

            foreach (string side in new[] { "left", "right" })
            {
                Direction(side + "UpperArm", side + "LowerArm", Quaternion.identity);
                Direction(side + "LowerArm", side + "Hand", Quaternion.identity);
                Direction(side + "UpperLeg", side + "LowerLeg", Quaternion.identity);
                Direction(side + "LowerLeg", side + "Foot", Quaternion.identity);
                var hand = HandFix(side);
                _fix[side + "Hand"] = hand;
                foreach (string f in FingerNames)
                {
                    Direction(side + f + "Proximal", side + f + "Intermediate", hand);
                    Direction(side + f + "Intermediate", side + f + "Distal", Fix(side + f + "Proximal", hand));
                    _fix[side + f + "Distal"] = Fix(side + f + "Intermediate", hand);
                }
            }

            var spine = new[] { "spine", "chest", "upperChest" }.Where(avatar.Bones.ContainsKey).ToList();
            foreach (string name in avatar.Order)
            {
                ClimberRig.Bone source;
                int s = spine.IndexOf(name);
                if (s >= 0)
                {
                    if (rig.Torso.Count == 0) continue;
                    float t = spine.Count == 1 ? 0.5f : (float)s / (spine.Count - 1);
                    source = rig.Torso[Mathf.RoundToInt(t * (rig.Torso.Count - 1))];
                }
                else if (!rig.Bones.TryGetValue(name, out source)) continue; // simply follows its parent
                _links.Add(new Link { Target = avatar.Bones[name], Source = source, Offset = Fix(name, Quaternion.identity) * _toRest * avatar.RestRotation[name] });
            }
        }

        private Quaternion Fix(string name, Quaternion fallback) => _fix.TryGetValue(name, out var q) ? q : fallback;

        private bool Both(params string[] names) => names.All(n => _rig.Bones.ContainsKey(n) && _avatar.Bones.ContainsKey(n));

        private Vector3 Source(string from, string to) => _rig.Bones[to].RestPosition - _rig.Bones[from].RestPosition;
        private Vector3 Target(string from, string to) => _toRest * (_avatar.RestPosition[to] - _avatar.RestPosition[from]);

        /// <summary>The climber may rest with its arms down while VRoid rests in a T: line the limbs up first.</summary>
        private void Direction(string bone, string child, Quaternion start)
        {
            _fix[bone] = Both(bone, child) ? Quaternion.FromToRotation(start * Target(bone, child), Source(bone, child)) * start : start;
        }

        private Quaternion HandFix(string side)
        {
            string hand = side + "Hand";
            foreach (var pair in new[] { new[] { "Index", "Little" }, new[] { "Index", "Ring" }, new[] { "Middle", "Thumb" }, new[] { "Index", "Thumb" } })
            {
                string a = side + pair[0] + "Proximal", b = side + pair[1] + "Proximal";
                if (!Both(a, b)) continue;
                Vector3 sa = Source(hand, a), sb = Source(hand, b), ta = Target(hand, a), tb = Target(hand, b);
                Vector3 sn = Vector3.Cross(sa.normalized, sb.normalized), tn = Vector3.Cross(ta.normalized, tb.normalized);
                if (sn.magnitude < 0.05f || tn.magnitude < 0.05f) continue;
                return Quaternion.LookRotation(sa, sn) * Quaternion.Inverse(Quaternion.LookRotation(ta, tn));
            }
            return Fix(side + "LowerArm", Quaternion.identity);
        }

        private static Quaternion RotationOf(Matrix4x4 m) => Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));

        public void Apply(float scaleFactor, bool reach, bool anchorHips)
        {
            float scale = _rig.RestHeight * _rig.WorldScale / _avatar.Height * scaleFactor;
            if (!(scale > 1e-6f) || float.IsInfinity(scale)) throw new System.InvalidOperationException("The climber's size could not be measured.");
            var root = _avatar.Root.transform;
            if (Mathf.Abs(root.localScale.y / scale - 1) > 0.002f)
            {
                root.localScale = Vector3.one * scale;
                _avatar.Springs.Reset();
            }

            foreach (var l in _links) l.Target.rotation = RotationOf(_rig.Delta(l.Source)) * l.Offset;

            // Shoulders sit where the climber's do, so the reach is as close as the avatar's body allows.
            var hips = _avatar.Bones["hips"];
            Vector3 want, have;
            if (anchorHips) { want = _rig.Bones["hips"].T.position; have = hips.position; }
            else
            {
                want = (_rig.Bones["leftUpperArm"].T.position + _rig.Bones["rightUpperArm"].T.position) / 2;
                have = (_avatar.Bones["leftUpperArm"].position + _avatar.Bones["rightUpperArm"].position) / 2;
            }
            hips.position += want - have;
            if (!_placed || (hips.position - _lastHips).sqrMagnitude > _avatar.Height * _avatar.Height * scale * scale * 0.25f
                || Quaternion.Angle(hips.rotation, _lastTurn) > 100)
                _avatar.Springs.Reset(); // respawn or teleport: do not whip the hair across the map
            _lastHips = hips.position;
            _lastTurn = hips.rotation;
            _placed = true;

            if (reach) { Reach("left"); Reach("right"); }
            _avatar.Constraints.Apply();
        }

        /// <summary>Bends or straightens the arm so the palm meets the grab point, or points at it if out of reach.</summary>
        private void Reach(string side)
        {
            Transform upper = _avatar.Bones[side + "UpperArm"], lower = _avatar.Bones[side + "LowerArm"], hand = _avatar.Bones[side + "Hand"];
            var handRotation = hand.rotation;
            var goal = _rig.GrabPoint(side) - (AvatarPalm(side) - hand.position);
            Vector3 o = upper.position, toGoal = goal - o;
            float a = (lower.position - o).magnitude, b = (hand.position - lower.position).magnitude, d = toGoal.magnitude;
            if (a < 1e-6f || b < 1e-6f || d < 1e-6f) return;
            var dir = toGoal / d;
            d = Mathf.Clamp(d, Mathf.Abs(a - b) + 0.001f * a, (a + b) * 0.9995f);

            var bend = Vector3.ProjectOnPlane(lower.position - o, dir);
            if (bend.sqrMagnitude < 1e-10f * a * a) bend = Vector3.ProjectOnPlane(-(_avatar.Bones["hips"].rotation * Vector3.up), dir);
            float along = (a * a + d * d - b * b) / (2 * d);
            var elbow = o + dir * along + bend.normalized * Mathf.Sqrt(Mathf.Max(0, a * a - along * along));

            upper.rotation = Quaternion.FromToRotation(lower.position - o, elbow - o) * upper.rotation;
            lower.rotation = Quaternion.FromToRotation(hand.position - lower.position, o + dir * d - lower.position) * lower.rotation;
            hand.rotation = handRotation;
        }

        public Vector3 AvatarPalm(string side)
        {
            var hand = _avatar.Bones[side + "Hand"].position;
            foreach (string f in new[] { "Middle", "Index", "Ring" })
                if (_avatar.Bones.TryGetValue(side + f + "Proximal", out var k)) return Vector3.Lerp(hand, k.position, 0.85f);
            return hand + (hand - _avatar.Bones[side + "LowerArm"].position) * 0.25f;
        }
    }
}
