using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>Growable vertex list that can create new vertices part-way along an edge.</summary>
    internal sealed class MeshData
    {
        public readonly List<Vector3> Pos = new List<Vector3>();
        public readonly List<Vector3> Normal = new List<Vector3>();
        public readonly List<Vector2> Uv = new List<Vector2>();
        public readonly List<BoneWeight> Weight = new List<BoneWeight>();
        public readonly List<Vector3> Blink = new List<Vector3>();
        public int Count => Pos.Count;

        public int Add(Vector3 p, Vector3 n, Vector2 uv, BoneWeight w, Vector3 blink)
        {
            Pos.Add(p); Normal.Add(n); Uv.Add(uv); Weight.Add(w); Blink.Add(blink);
            return Pos.Count - 1;
        }

        public int AddBetween(int a, int b, float t)
        {
            return Add(Vector3.Lerp(Pos[a], Pos[b], t), Vector3.Lerp(Normal[a], Normal[b], t).normalized,
                Vector2.Lerp(Uv[a], Uv[b], t), Mix(Weight[a], Weight[b], t), Vector3.Lerp(Blink[a], Blink[b], t));
        }

        public void Truncate(int count)
        {
            int n = Pos.Count - count;
            Pos.RemoveRange(count, n); Normal.RemoveRange(count, n); Uv.RemoveRange(count, n);
            Weight.RemoveRange(count, n); Blink.RemoveRange(count, n);
        }

        private static readonly int[] MixBone = new int[8];
        private static readonly float[] MixWeight = new float[8];

        private static BoneWeight Mix(BoneWeight a, BoneWeight b, float t)
        {
            int n = 0;
            void Put(int bone, float w)
            {
                if (w <= 0) return;
                for (int i = 0; i < n; i++) if (MixBone[i] == bone) { MixWeight[i] += w; return; }
                MixBone[n] = bone; MixWeight[n++] = w;
            }
            Put(a.boneIndex0, a.weight0 * (1 - t)); Put(a.boneIndex1, a.weight1 * (1 - t));
            Put(a.boneIndex2, a.weight2 * (1 - t)); Put(a.boneIndex3, a.weight3 * (1 - t));
            Put(b.boneIndex0, b.weight0 * t); Put(b.boneIndex1, b.weight1 * t);
            Put(b.boneIndex2, b.weight2 * t); Put(b.boneIndex3, b.weight3 * t);
            return Pack(MixBone, MixWeight, n);
        }

        /// <summary>Keeps the four strongest influences, sorted and adding up to one, as Unity requires.</summary>
        public static BoneWeight Pack(int[] bones, float[] weights, int n)
        {
            for (int i = 1; i < n; i++)
                for (int j = i; j > 0 && weights[j] > weights[j - 1]; j--)
                {
                    float w = weights[j]; weights[j] = weights[j - 1]; weights[j - 1] = w;
                    int b = bones[j]; bones[j] = bones[j - 1]; bones[j - 1] = b;
                }
            if (n > 4) n = 4;
            float sum = 0;
            for (int i = 0; i < n; i++) sum += weights[i];
            var r = new BoneWeight();
            if (sum <= 1e-6f) { r.weight0 = 1; return r; }
            r.boneIndex0 = bones[0]; r.weight0 = weights[0] / sum;
            if (n > 1) { r.boneIndex1 = bones[1]; r.weight1 = weights[1] / sum; }
            if (n > 2) { r.boneIndex2 = bones[2]; r.weight2 = weights[2] / sum; }
            if (n > 3) { r.boneIndex3 = bones[3]; r.weight3 = weights[3] / sum; }
            return r;
        }
    }

    /// <summary>
    /// Cuts the see-through parts of a texture out of the geometry itself.
    /// A mod cannot rely on the game shipping a cut-out shader, so hair strands, lashes and clothing
    /// edges are trimmed as real triangles instead. The result looks right with any opaque shader.
    /// </summary>
    internal sealed class AlphaCutter
    {
        private readonly int _w, _h;
        private readonly List<byte[]> _min = new List<byte[]>(), _max = new List<byte[]>();
        private readonly List<int> _lw = new List<int>(), _lh = new List<int>();
        private MeshData _m;
        private int _cut;
        private float _step;
        private int _budget;
        private Dictionary<long, int> _mid, _cross;
        private List<int> _out;

        public AlphaCutter(Color32[] pixels, int width, int height)
        {
            _w = width; _h = height;
            var a = new byte[pixels.Length];
            // Grow the solid area by one texel: parts that touch in the outfit must not leave hairline gaps.
            for (int y = 0, i = 0; y < height; y++)
                for (int x = 0; x < width; x++, i++)
                {
                    byte v = pixels[i].a;
                    if (v < 255)
                    {
                        if (x > 0) v = Math.Max(v, pixels[i - 1].a);
                        if (x < width - 1) v = Math.Max(v, pixels[i + 1].a);
                        if (y > 0) v = Math.Max(v, pixels[i - width].a);
                        if (y < height - 1) v = Math.Max(v, pixels[i + width].a);
                    }
                    a[i] = v;
                }
            _min.Add(a); _max.Add(a); _lw.Add(width); _lh.Add(height);
            while (width > 1 || height > 1)
            {
                int nw = (width + 1) / 2, nh = (height + 1) / 2;
                byte[] pmin = _min[_min.Count - 1], pmax = _max[_max.Count - 1];
                var lo = new byte[nw * nh]; var hi = new byte[nw * nh];
                for (int y = 0; y < nh; y++)
                    for (int x = 0; x < nw; x++)
                    {
                        int x0 = x * 2, y0 = y * 2, x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
                        int i0 = y0 * width + x0, i1 = y0 * width + x1, i2 = y1 * width + x0, i3 = y1 * width + x1;
                        lo[y * nw + x] = Math.Min(Math.Min(pmin[i0], pmin[i1]), Math.Min(pmin[i2], pmin[i3]));
                        hi[y * nw + x] = Math.Max(Math.Max(pmax[i0], pmax[i1]), Math.Max(pmax[i2], pmax[i3]));
                    }
                _min.Add(lo); _max.Add(hi); _lw.Add(nw); _lh.Add(nh);
                width = nw; height = nh;
            }
        }

        public bool HasHoles(int cutoff) => _min[_min.Count - 1][0] < cutoff;

        private static int Wrap(int i, int n) { i %= n; return i < 0 ? i + n : i; }

        private bool Inside(Vector2 uv)
        {
            return _min[0][Wrap(Mathf.FloorToInt(uv.y * _h), _h) * _w + Wrap(Mathf.FloorToInt(uv.x * _w), _w)] >= _cut;
        }

        /// <summary>1 = fully solid, 0 = fully clear, -1 = mixed.</summary>
        private int Classify(Vector2 a, Vector2 b, Vector2 c)
        {
            int x0 = Mathf.FloorToInt(Mathf.Min(a.x, b.x, c.x) * _w), x1 = Mathf.FloorToInt(Mathf.Max(a.x, b.x, c.x) * _w);
            int y0 = Mathf.FloorToInt(Mathf.Min(a.y, b.y, c.y) * _h), y1 = Mathf.FloorToInt(Mathf.Max(a.y, b.y, c.y) * _h);
            if (x0 < 0 || y0 < 0 || x1 >= _w || y1 >= _h)
            {
                // Tiled coordinates: move to the first tile when possible, otherwise look at the whole texture.
                int sx = Mathf.FloorToInt((float)x0 / _w) * _w, sy = Mathf.FloorToInt((float)y0 / _h) * _h;
                x0 -= sx; x1 -= sx; y0 -= sy; y1 -= sy;
                if (x1 >= _w) { x0 = 0; x1 = _w - 1; }
                if (y1 >= _h) { y0 = 0; y1 = _h - 1; }
            }
            int level = 0;
            while (level < _min.Count - 1 && ((x1 >> level) - (x0 >> level) > 3 || (y1 >> level) - (y0 >> level) > 3)) level++;
            int w = _lw[level];
            bool allIn = true, allOut = true;
            for (int y = y0 >> level; y <= y1 >> level; y++)
                for (int x = x0 >> level; x <= x1 >> level; x++)
                {
                    int i = Math.Min(y, _lh[level] - 1) * w + Math.Min(x, w - 1);
                    if (_min[level][i] < _cut) allIn = false;
                    if (_max[level][i] >= _cut) allOut = false;
                }
            return allIn ? 1 : allOut ? 0 : -1;
        }

        public List<int> Cut(MeshData mesh, List<int> triangles, int cutoff)
        {
            _m = mesh; _cut = cutoff;
            int startCount = mesh.Count;
            // Finest detail first; coarser steps only if a mesh would become too heavy.
            _step = Mathf.Max(3f, Mathf.Max(_w, _h) / 700f);
            for (int attempt = 0; ; attempt++)
            {
                _budget = attempt < 5 ? 120000 + triangles.Count / 3 : int.MaxValue;
                _mid = new Dictionary<long, int>(); _cross = new Dictionary<long, int>(); _out = new List<int>(triangles.Count);
                bool ok = true;
                for (int i = 0; i + 2 < triangles.Count && ok; i += 3)
                    ok = Triangle(triangles[i], triangles[i + 1], triangles[i + 2], 0);
                if (ok) return _out;
                mesh.Truncate(startCount);
                _step *= 2;
            }
        }

        private float Texels(int a, int b)
        {
            var d = _m.Uv[a] - _m.Uv[b];
            return Mathf.Max(Mathf.Abs(d.x) * _w, Mathf.Abs(d.y) * _h);
        }

        private static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        private int Middle(int a, int b)
        {
            long k = Key(a, b);
            if (!_mid.TryGetValue(k, out int m)) _mid[k] = m = _m.AddBetween(a, b, 0.5f);
            return m;
        }

        /// <summary>Finds where the outline crosses an edge that starts solid and ends clear.</summary>
        private int Crossing(int solid, int clear)
        {
            long k = Key(solid, clear);
            if (_cross.TryGetValue(k, out int m)) return m;
            float lo = 0, hi = 1;
            for (int i = 0; i < 6; i++)
            {
                float t = (lo + hi) / 2;
                if (Inside(Vector2.Lerp(_m.Uv[solid], _m.Uv[clear], t))) lo = t; else hi = t;
            }
            return _cross[k] = _m.AddBetween(solid, clear, (lo + hi) / 2);
        }

        private bool Emit(int a, int b, int c)
        {
            _out.Add(a); _out.Add(b); _out.Add(c);
            return _out.Count / 3 <= _budget;
        }

        private bool Triangle(int a, int b, int c, int depth)
        {
            int state = Classify(_m.Uv[a], _m.Uv[b], _m.Uv[c]);
            if (state == 1) return Emit(a, b, c);
            if (state == 0) return true;

            float ab = Texels(a, b), bc = Texels(b, c), ca = Texels(c, a);
            if (depth < 24 && Mathf.Max(ab, bc, ca) > _step)
            {
                if (ab >= bc && ab >= ca) { int m = Middle(a, b); return Triangle(a, m, c, depth + 1) && Triangle(m, b, c, depth + 1); }
                if (bc >= ca) { int m = Middle(b, c); return Triangle(a, b, m, depth + 1) && Triangle(a, m, c, depth + 1); }
                else { int m = Middle(c, a); return Triangle(a, b, m, depth + 1) && Triangle(m, b, c, depth + 1); }
            }

            bool ia = Inside(_m.Uv[a]), ib = Inside(_m.Uv[b]), ic = Inside(_m.Uv[c]);
            int n = (ia ? 1 : 0) + (ib ? 1 : 0) + (ic ? 1 : 0);
            if (n == 3) return Emit(a, b, c);
            if (n == 0) return true;
            // Rotate so that 'a' is the odd one out.
            if (n == 1 ? ib : !ib) { int t = a; a = b; b = c; c = t; }
            else if (n == 1 ? ic : !ic) { int t = a; a = c; c = b; b = t; }
            if (n == 1) return Emit(a, Crossing(a, b), Crossing(a, c));
            int x = Crossing(b, a), y = Crossing(c, a);
            return Emit(x, b, c) && Emit(x, c, y);
        }
    }
}
