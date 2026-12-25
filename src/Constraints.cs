using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>VRM 1.0 node constraints: helper bones that keep sleeves and elbows in shape.</summary>
    internal sealed class Constraints
    {
        private enum Kind { Roll, Aim, Rotation }
        private sealed class Item
        {
            public Kind Kind;
            public Transform Target, Source;
            public Quaternion TargetRest, SourceRest;
            public Vector3 Axis;
            public float Weight;
        }

        private List<Item> _items = new List<Item>();

        public static Constraints Create(Json g, Transform[] nodes)
        {
            var c = new Constraints();
            for (int i = 0; i < nodes.Length; i++)
            {
                var j = g["nodes"][i]["extensions"]["VRMC_node_constraint"]["constraint"];
                foreach (var m in j.Members)
                {
                    int s = m.Value["source"].Int();
                    if (s < 0 || s >= nodes.Length || s == i) continue;
                    var item = new Item { Target = nodes[i], Source = nodes[s], TargetRest = nodes[i].localRotation, SourceRest = nodes[s].localRotation, Weight = Mathf.Clamp01(m.Value["weight"].Float(1)) };
                    if (m.Key == "roll") { item.Kind = Kind.Roll; item.Axis = AxisOf(m.Value["rollAxis"].Str()); }
                    else if (m.Key == "aim") { item.Kind = Kind.Aim; item.Axis = AxisOf(m.Value["aimAxis"].Str()); }
                    else if (m.Key == "rotation") item.Kind = Kind.Rotation;
                    else continue;
                    c._items.Add(item);
                }
            }
            int Depth(Transform t) { int d = 0; while ((t = t.parent) != null) d++; return d; }
            c._items = c._items.OrderBy(x => Depth(x.Target)).ToList();
            return c;
        }

        private static Vector3 AxisOf(string s)
        {
            float sign = s.StartsWith("Negative") ? -1 : 1;
            if (s.EndsWith("X")) return Vector3.right * sign;
            if (s.EndsWith("Y")) return Vector3.up * sign;
            return Vector3.back * sign; // Z is mirrored between glTF and Unity
        }

        public void Apply()
        {
            foreach (var i in _items)
            {
                Quaternion goal;
                if (i.Kind == Kind.Aim)
                {
                    var world = i.Target.parent.rotation * i.TargetRest;
                    var to = i.Source.position - i.Target.position;
                    if (to.sqrMagnitude < 1e-12f) continue;
                    goal = Quaternion.Inverse(i.Target.parent.rotation) * Quaternion.FromToRotation(world * i.Axis, to.normalized) * world;
                }
                else if (i.Kind == Kind.Rotation) goal = i.TargetRest * Quaternion.Inverse(i.SourceRest) * i.Source.localRotation;
                else
                {
                    var turn = i.Source.localRotation * Quaternion.Inverse(i.SourceRest);
                    turn = Quaternion.Inverse(i.TargetRest) * turn * i.TargetRest;
                    goal = i.TargetRest * Quaternion.Inverse(Quaternion.FromToRotation(i.Axis, turn * i.Axis)) * turn;
                }
                i.Target.localRotation = Quaternion.Slerp(i.TargetRest, goal, i.Weight);
            }
        }
    }
}
