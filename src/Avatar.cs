using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>A VRM file turned into live Unity objects. Supports VRM 0.x and VRM 1.0.</summary>
    internal sealed class Avatar : IDisposable
    {
        public GameObject Root;
        public string Name;
        /// <summary>Human bones by VRM 0.x name (hips, leftUpperArm, ...).</summary>
        public readonly Dictionary<string, Transform> Bones = new Dictionary<string, Transform>();
        public readonly Dictionary<string, Quaternion> RestRotation = new Dictionary<string, Quaternion>();
        public readonly Dictionary<string, Vector3> RestPosition = new Dictionary<string, Vector3>();
        /// <summary>Human bones ordered parent before child.</summary>
        public readonly List<string> Order = new List<string>();
        public float Height;
        public SpringBones Springs;
        public Constraints Constraints;
        /// <summary>One entry per texture.</summary>
        public readonly List<Surface> Surfaces = new List<Surface>();
        public string MaterialFile;
        private DateTime _materialStamp;
        public readonly List<Renderer> Renderers = new List<Renderer>();

        private readonly List<UnityEngine.Object> _owned = new List<UnityEngine.Object>();
        private readonly List<SkinnedMeshRenderer> _blinkers = new List<SkinnedMeshRenderer>();
        private float _nextBlink = 2;

        private GlbFile _file;
        private Json _g;
        private Transform[] _nodes;
        private Texture2D[] _textures;
        private Color32[][] _pixels;
        private AlphaCutter[] _cutters;

        public static Avatar Load(string path, Func<Material> newMaterial, Action<string> log)
        {
            var a = new Avatar { Name = Path.GetFileNameWithoutExtension(path) };
            try
            {
                a.MaterialFile = Path.ChangeExtension(path, null) + " - materials.txt";
                a.Build(path, newMaterial, log);
                return a;
            }
            catch
            {
                a.Dispose();
                throw;
            }
            finally
            {
                a._file = null; a._g = null; a._pixels = null; a._cutters = null;
            }
        }

        private void Build(string path, Func<Material> newMaterial, Action<string> log)
        {
            _file = new GlbFile(path);
            _g = _file.Root;
            var ext = _g["extensions"];
            var vrm0 = ext["VRM"];
            var vrm1 = ext["VRMC_vrm"];
            if (!vrm0.Exists && !vrm1.Exists) throw new InvalidDataException("This is a 3D model, but not a VRM avatar.");

            Root = new GameObject("VRoidClimber Avatar");
            Root.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(Root);
            BuildNodes();

            if (vrm0.Exists)
                foreach (var b in vrm0["humanoid"]["humanBones"].Items) AddBone(b["bone"].Str(), b["node"].Int());
            else
                foreach (var b in vrm1["humanoid"]["humanBones"].Members)
                    AddBone(b.Key.Replace("ThumbProximal", "ThumbIntermediate").Replace("ThumbMetacarpal", "ThumbProximal"), b.Value["node"].Int());
            foreach (string need in new[] { "hips", "head", "leftUpperArm", "leftLowerArm", "leftHand", "rightUpperArm", "rightLowerArm", "rightHand" })
                if (!Bones.ContainsKey(need)) throw new InvalidDataException("The avatar has no '" + need + "' bone.");
            foreach (var t in Root.GetComponentsInChildren<Transform>(true))
                foreach (var b in Bones)
                    if (b.Value == t) Order.Add(b.Key);

            BuildMeshes(vrm0, vrm1, newMaterial, log);
            foreach (var s in Surfaces) s.FinishWeights();
            ReloadMaterials();
            Springs = SpringBones.Create(_g, _nodes, Root.transform);
            Springs.AssignSurfaces(Surfaces);
            Constraints = Constraints.Create(_g, _nodes);
            foreach (var t in _textures) if (t != null) t.Apply(true, true);
        }

        private void AddBone(string name, int node)
        {
            if (node < 0 || node >= _nodes.Length || Bones.ContainsKey(name)) return;
            Bones[name] = _nodes[node];
            RestRotation[name] = _nodes[node].rotation;
            RestPosition[name] = _nodes[node].position;
        }

        // glTF is right-handed, Unity left-handed: mirror along Z.
        private static Vector3 V(Json j) => new Vector3(j[0].Float(), j[1].Float(), -j[2].Float());

        private void BuildNodes()
        {
            var nodes = _g["nodes"];
            _nodes = new Transform[nodes.Count];
            for (int i = 0; i < _nodes.Length; i++)
            {
                _nodes[i] = new GameObject(nodes[i]["name"].Str("node" + i)).transform;
                _nodes[i].SetParent(Root.transform, false);
            }
            for (int i = 0; i < _nodes.Length; i++)
                foreach (var c in nodes[i]["children"].Items)
                {
                    int child = c.Int();
                    if (child < 0 || child >= _nodes.Length || _nodes[i].IsChildOf(_nodes[child]))
                        throw new InvalidDataException("The avatar's bone hierarchy is damaged.");
                    _nodes[child].SetParent(_nodes[i], false);
                }
            for (int i = 0; i < _nodes.Length; i++)
            {
                var n = nodes[i];
                if (n["matrix"].Count == 16)
                {
                    var m = FlipMatrix(Enumerable.Range(0, 16).Select(k => n["matrix"][k].Float()).ToArray(), 0);
                    _nodes[i].localPosition = m.GetColumn(3);
                    _nodes[i].localRotation = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
                    _nodes[i].localScale = new Vector3(m.GetColumn(0).magnitude, m.GetColumn(1).magnitude, m.GetColumn(2).magnitude);
                    continue;
                }
                _nodes[i].localPosition = V(n["translation"]);
                var r = n["rotation"];
                if (r.Count == 4) _nodes[i].localRotation = new Quaternion(-r[0].Float(), -r[1].Float(), r[2].Float(), r[3].Float()).normalized;
                var s = n["scale"];
                if (s.Count == 3) _nodes[i].localScale = new Vector3(s[0].Float(1), s[1].Float(1), s[2].Float(1));
            }
        }

        private static Matrix4x4 FlipMatrix(float[] f, int at)
        {
            var m = new Matrix4x4();
            for (int c = 0; c < 4; c++)
                for (int r = 0; r < 4; r++)
                    m[r, c] = f[at + c * 4 + r] * (r == 2 ? -1 : 1) * (c == 2 ? -1 : 1);
            return m;
        }

        private Texture2D Texture(int index)
        {
            if (_textures == null)
            {
                int n = _g["textures"].Count;
                _textures = new Texture2D[n]; _pixels = new Color32[n][]; _cutters = new AlphaCutter[n];
            }
            if (index < 0 || index >= _textures.Length) return null;
            if (_textures[index] != null) return _textures[index];
            int source = _g["textures"][index]["source"].Int();
            int view = _g["images"][source]["bufferView"].Int();
            if (view < 0) return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "VRoid texture " + index };
            _owned.Add(t);
            if (!t.LoadImage(_file.ReadView(view), false)) return null;
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Trilinear;
            t.anisoLevel = 4;
            return _textures[index] = t;
        }

        private AlphaCutter Cutter(int index)
        {
            if (Texture(index) == null) return null;
            if (_cutters[index] != null) return _cutters[index];
            var t = _textures[index];
            var pixels = t.GetPixels32();
            _cutters[index] = new AlphaCutter(pixels, t.width, t.height);
            if (_cutters[index].HasHoles(128))
            {
                BleedColors(pixels, t.width, t.height);
                t.SetPixels32(pixels);
            }
            return _cutters[index];
        }

        /// <summary>Spreads colour a little into the see-through area, so trimmed edges show no pale rim.</summary>
        private static void BleedColors(Color32[] px, int w, int h)
        {
            var edge = new List<int>();
            var found = new List<Color32>();
            for (int pass = 0; pass < 3; pass++)
            {
                edge.Clear(); found.Clear();
                for (int y = 0, i = 0; y < h; y++)
                    for (int x = 0; x < w; x++, i++)
                    {
                        if (px[i].a >= 128) continue;
                        int n = x > 0 && px[i - 1].a >= 128 ? i - 1 : x < w - 1 && px[i + 1].a >= 128 ? i + 1
                            : y > 0 && px[i - w].a >= 128 ? i - w : y < h - 1 && px[i + w].a >= 128 ? i + w : -1;
                        if (n >= 0) { edge.Add(i); found.Add(px[n]); }
                    }
                for (int i = 0; i < edge.Count; i++) px[edge[i]] = found[i];
            }
            for (int i = 0; i < px.Length; i++) px[i].a = 255;
        }

        private sealed class Look
        {
            public Material Material;
            public Surface Surface;
            public int TextureIndex;
            public bool Cut, DoubleSided;
            public int Cutoff = 128;
            public Vector2 Tiling = Vector2.one, Offset;
        }

        private Look BuildLook(int index, Json vrm0, Func<Material> newMaterial)
        {
            var m = _g["materials"][index];
            var pbr = m["pbrMetallicRoughness"];
            var look = new Look { TextureIndex = pbr["baseColorTexture"]["index"].Int(), DoubleSided = m["doubleSided"].Bool() };
            var color = Color.white;
            var f = pbr["baseColorFactor"];
            if (f.Count == 4) color = new Color(f[0].Float(1), f[1].Float(1), f[2].Float(1), 1).gamma;
            string mode = m["alphaMode"].Str("OPAQUE");
            look.Cut = mode != "OPAQUE";
            if (mode == "MASK") look.Cutoff = Mathf.Clamp(Mathf.RoundToInt(m["alphaCutoff"].Float(0.5f) * 255), 1, 255);
            var tt = pbr["baseColorTexture"]["extensions"]["KHR_texture_transform"];
            if (tt["scale"].Count == 2) look.Tiling = new Vector2(tt["scale"][0].Float(1), tt["scale"][1].Float(1));
            if (tt["offset"].Count == 2) look.Offset = new Vector2(tt["offset"][0].Float(), 1 - tt["offset"][1].Float() - look.Tiling.y);

            var p = vrm0["materialProperties"][index];
            if (p["shader"].Str().Contains("MToon"))
            {
                if (p["textureProperties"]["_MainTex"].Exists) look.TextureIndex = p["textureProperties"]["_MainTex"].Int();
                var c = p["vectorProperties"]["_Color"];
                if (c.Count == 4) color = new Color(c[0].Float(1), c[1].Float(1), c[2].Float(1), 1);
                var st = p["vectorProperties"]["_MainTex"];
                if (st.Count == 4) { look.Offset = new Vector2(st[0].Float(), st[1].Float()); look.Tiling = new Vector2(st[2].Float(1), st[3].Float(1)); }
                var fl = p["floatProperties"];
                if (fl["_BlendMode"].Exists)
                {
                    int blend = Mathf.RoundToInt(fl["_BlendMode"].Float());
                    look.Cut = blend != 0;
                    look.Cutoff = blend == 1 ? Mathf.Clamp(Mathf.RoundToInt(fl["_Cutoff"].Float(0.5f) * 255), 1, 255) : 128;
                }
                if (fl["_CullMode"].Exists) look.DoubleSided = Mathf.RoundToInt(fl["_CullMode"].Float()) == 0;
            }

            // Some converters mark VRoid's see-through face layers as solid, which would paint black boxes on the face.
            string name = m["name"].Str();
            if (name.Contains("FaceBrow") || name.Contains("FaceEye") || name.Contains("EyeHighlight") || name.Contains("EyeExtra") || name.Contains("EyeIris"))
                look.Cut = true;

            look.Material = newMaterial();
            look.Material.name = name;
            _owned.Add(look.Material);
            Shading.Apply(look.Material, Texture(look.TextureIndex), color);

            look.Surface = look.TextureIndex >= 0 ? Surfaces.FirstOrDefault(s => s.TextureIndex == look.TextureIndex) : null;
            if (look.Surface == null)
            {
                string key = FriendlyName(name, index);
                for (int n = 2; Surfaces.Any(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase)); n++) key = FriendlyName(name, index) + " " + n;
                look.Surface = new Surface { Key = key, TextureIndex = look.TextureIndex, DefaultType = Surface.Guess(name) };
                look.Surface.ResetAll();
                Surfaces.Add(look.Surface);
            }
            look.Surface.Looks.Add(new MaterialLook(look.Material, color, Texture(look.TextureIndex), index));
            return look;
        }

        /// <summary>"N00_006_01_Shoes_01_CLOTH (Instance)" becomes "Shoes_01_CLOTH".</summary>
        private static string FriendlyName(string name, int index)
        {
            name = System.Text.RegularExpressions.Regex.Replace(name.Replace("(Instance)", ""), @"^[A-Z]\d+_\d+_(\d+_)?", "");
            name = name.Replace('[', '(').Replace(']', ')').Trim();
            return name.Length > 0 ? name : "Material " + index;
        }

        /// <summary>Reads the player's material settings, or writes the file with defaults the first time.</summary>
        public void ReloadMaterials()
        {
            try
            {
                if (File.Exists(MaterialFile)) Surface.Load(MaterialFile, Surfaces, m => Plugin.Log.LogWarning(Path.GetFileName(MaterialFile) + ": " + m));
                else Surface.Save(MaterialFile, Surfaces);
                _materialStamp = File.GetLastWriteTimeUtc(MaterialFile);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Material settings: " + e.Message); }
        }

        public void SaveMaterials()
        {
            try { Surface.Save(MaterialFile, Surfaces); _materialStamp = File.GetLastWriteTimeUtc(MaterialFile); }
            catch (Exception e) { Plugin.Log.LogWarning("Material settings: " + e.Message); }
        }

        /// <summary>Picks up edits made in a text editor while the game runs.</summary>
        public void CheckMaterialFile()
        {
            if (File.Exists(MaterialFile) && File.GetLastWriteTimeUtc(MaterialFile) != _materialStamp) ReloadMaterials();
        }

        private void BuildMeshes(Json vrm0, Json vrm1, Func<Material> newMaterial, Action<string> log)
        {
            Texture(-1);
            var looks = new Dictionary<int, Look>();
            float bottom = float.MaxValue, top = float.MinValue;
            int triangleTotal = 0;

            for (int nodeIndex = 0; nodeIndex < _nodes.Length; nodeIndex++)
            {
                var node = _g["nodes"][nodeIndex];
                int meshIndex = node["mesh"].Int();
                if (meshIndex < 0) continue;
                // VRM 1.0 can carry a first-person-only copy of the head: skip it.
                bool firstPersonOnly = vrm1["firstPerson"]["meshAnnotations"].Items.Any(a => a["node"].Int() == nodeIndex && a["type"].Str() == "firstPersonOnly");
                if (firstPersonOnly) continue;
                var gltfMesh = _g["meshes"][meshIndex];
                var blink = BlinkTargets(vrm0, vrm1, meshIndex, nodeIndex);

                Transform[] bones; Matrix4x4[] binds;
                var skin = _g["skins"][node["skin"].Int()];
                if (skin.Exists)
                {
                    bones = skin["joints"].Items.Select(j => _nodes[j.Int()]).ToArray();
                    binds = Enumerable.Repeat(Matrix4x4.identity, bones.Length).ToArray();
                    if (skin["inverseBindMatrices"].Exists)
                    {
                        var f = _file.Floats(skin["inverseBindMatrices"].Int(), 16);
                        for (int i = 0; i < binds.Length; i++) binds[i] = FlipMatrix(f, i * 16);
                    }
                }
                else { bones = new[] { _nodes[nodeIndex] }; binds = new[] { Matrix4x4.identity }; }

                var data = new MeshData();
                var parts = new List<KeyValuePair<int, List<int>>>();
                foreach (var prim in gltfMesh["primitives"].Items)
                {
                    if (prim["mode"].Int(4) != 4) continue;
                    int mat = prim["material"].Int();
                    if (!looks.ContainsKey(mat)) looks[mat] = BuildLook(mat, vrm0, newMaterial);
                    var tris = ReadPrimitive(prim, data, bones.Length, skin.Exists, blink);
                    if (looks[mat].Cut)
                    {
                        var cutter = Cutter(looks[mat].TextureIndex);
                        if (cutter != null && cutter.HasHoles(looks[mat].Cutoff)) tris = cutter.Cut(data, tris, looks[mat].Cutoff);
                    }
                    if (looks[mat].DoubleSided) AddBackFaces(data, tris);
                    foreach (int v in tris)
                    {
                        var bw = data.Weight[v];
                        looks[mat].Surface.AddWeight(bones[bw.boneIndex0], bw.weight0);
                        if (bw.weight1 > 0) looks[mat].Surface.AddWeight(bones[bw.boneIndex1], bw.weight1);
                    }
                    int existing = parts.FindIndex(x => x.Key == mat);
                    if (existing >= 0) parts[existing].Value.AddRange(tris);
                    else if (tris.Count > 0) parts.Add(new KeyValuePair<int, List<int>>(mat, tris));
                }
                if (data.Count == 0 || parts.Count == 0) continue;

                var restSkin = bones.Select((b, i) => b.localToWorldMatrix * binds[i]).ToArray();
                foreach (int v in parts.SelectMany(x => x.Value))
                {
                    var w = data.Weight[v];
                    float y = restSkin[w.boneIndex0].MultiplyPoint3x4(data.Pos[v]).y;
                    if (y < bottom) bottom = y;
                    if (y > top) top = y;
                }

                var mesh = new Mesh { name = gltfMesh["name"].Str("mesh") };
                _owned.Add(mesh);
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.SetVertices(data.Pos);
                mesh.SetNormals(data.Normal);
                mesh.SetUVs(0, data.Uv);
                mesh.boneWeights = data.Weight.ToArray();
                mesh.bindposes = binds;
                mesh.subMeshCount = parts.Count;
                for (int i = 0; i < parts.Count; i++) { mesh.SetTriangles(parts[i].Value, i, false); triangleTotal += parts[i].Value.Count / 3; }
                mesh.RecalculateBounds();
                if (data.Normal.Any(n => n == Vector3.zero)) mesh.RecalculateNormals();
                if (blink.Count > 0) mesh.AddBlendShapeFrame("blink", 100, data.Blink.ToArray(), null, null);

                var go = new GameObject("Mesh " + mesh.name);
                go.transform.SetParent(Root.transform, false);
                var r = go.AddComponent<SkinnedMeshRenderer>();
                r.sharedMesh = mesh;
                r.bones = bones;
                r.rootBone = Bones["hips"];
                r.sharedMaterials = parts.Select(x => looks[x.Key].Material).ToArray();
                r.updateWhenOffscreen = true;
                r.quality = SkinQuality.Bone4;
                Renderers.Add(r);
                if (blink.Count > 0) _blinkers.Add(r);
            }
            if (Renderers.Count == 0) throw new InvalidDataException("The avatar has no visible mesh.");

            // Tall hats, ears or hair must not shrink the body.
            float head = RestPosition["head"].y - bottom;
            Height = Mathf.Min(top - bottom, head * 1.25f);
            if (!(Height > 0.01f)) throw new InvalidDataException("The avatar has no usable height.");
            log("Avatar '" + Name + "': " + (vrm0.Exists ? "VRM 0.x" : "VRM 1.0") + ", height " + Height.ToString("0.00") + ", " + triangleTotal + " triangles, " + looks.Count + " materials.");
        }

        private static List<KeyValuePair<int, float>> BlinkTargets(Json vrm0, Json vrm1, int mesh, int node)
        {
            var result = new List<KeyValuePair<int, float>>();
            foreach (var g in vrm0["blendShapeMaster"]["blendShapeGroups"].Items)
                if (g["presetName"].Str() == "blink")
                    foreach (var b in g["binds"].Items)
                        if (b["mesh"].Int() == mesh) result.Add(new KeyValuePair<int, float>(b["index"].Int(), b["weight"].Float(100) / 100));
            foreach (var b in vrm1["expressions"]["preset"]["blink"]["morphTargetBinds"].Items)
                if (b["node"].Int() == node) result.Add(new KeyValuePair<int, float>(b["index"].Int(), b["weight"].Float(1)));
            return result;
        }

        private List<int> ReadPrimitive(Json prim, MeshData data, int boneCount, bool skinned, List<KeyValuePair<int, float>> blink)
        {
            var at = prim["attributes"];
            var pos = _file.Floats(at["POSITION"].Int(), 3);
            int count = pos.Length / 3;
            var nrm = at["NORMAL"].Exists ? _file.Floats(at["NORMAL"].Int(), 3) : null;
            var uv = at["TEXCOORD_0"].Exists ? _file.Floats(at["TEXCOORD_0"].Int(), 2) : null;
            skinned &= at["JOINTS_0"].Exists && at["WEIGHTS_0"].Exists;
            var joints = skinned ? _file.Floats(at["JOINTS_0"].Int(), 4) : null;
            var weights = skinned ? _file.Floats(at["WEIGHTS_0"].Int(), 4) : null;
            if (nrm != null && nrm.Length < count * 3 || uv != null && uv.Length < count * 2 || skinned && (joints.Length < count * 4 || weights.Length < count * 4))
                throw new InvalidDataException("The avatar's mesh data does not match up.");

            float[] morph = null;
            foreach (var b in blink)
            {
                var a = prim["targets"][b.Key]["POSITION"];
                if (!a.Exists) continue;
                var d = _file.Floats(a.Int(), 3);
                if (morph == null) morph = new float[count * 3];
                for (int i = 0; i < morph.Length && i < d.Length; i++) morph[i] += d[i] * b.Value;
            }

            var index = prim["indices"].Exists ? _file.Ints(prim["indices"].Int()) : Enumerable.Range(0, count).ToArray();
            // Exporters often share one big vertex list between parts, so copy only what this part uses.
            var map = new Dictionary<int, int>();
            var tris = new List<int>(index.Length);
            var bi = new int[4]; var bw = new float[4];
            for (int i = 0; i + 2 < index.Length; i += 3)
                for (int k = 2; k >= 0; k--) // mirrored, so reverse the winding
                {
                    int s = index[i + k];
                    if (!map.TryGetValue(s, out int d))
                    {
                        if (s < 0 || s >= count) throw new InvalidDataException("The avatar's mesh points at missing vertices.");
                        var w = new BoneWeight { weight0 = 1 };
                        if (skinned)
                        {
                            for (int c = 0; c < 4; c++)
                            {
                                bi[c] = (int)joints[s * 4 + c];
                                bw[c] = weights[s * 4 + c];
                                if (bi[c] < 0 || bi[c] >= boneCount || !(bw[c] > 0)) { bi[c] = 0; bw[c] = 0; }
                            }
                            w = MeshData.Pack(bi, bw, 4);
                        }
                        d = data.Add(new Vector3(pos[s * 3], pos[s * 3 + 1], -pos[s * 3 + 2]),
                            nrm == null ? Vector3.zero : new Vector3(nrm[s * 3], nrm[s * 3 + 1], -nrm[s * 3 + 2]),
                            uv == null ? Vector2.zero : new Vector2(uv[s * 2], 1 - uv[s * 2 + 1]), w,
                            morph == null ? Vector3.zero : new Vector3(morph[s * 3], morph[s * 3 + 1], -morph[s * 3 + 2]));
                        map[s] = d;
                    }
                    tris.Add(d);
                }
            return tris;
        }

        /// <summary>Two-sided cloth without needing a two-sided shader.</summary>
        private static void AddBackFaces(MeshData data, List<int> tris)
        {
            var map = new Dictionary<int, int>();
            int n = tris.Count;
            for (int i = 0; i < n; i += 3)
                for (int k = 2; k >= 0; k--)
                {
                    int s = tris[i + k];
                    if (!map.TryGetValue(s, out int d))
                        map[s] = d = data.Add(data.Pos[s], -data.Normal[s], data.Uv[s], data.Weight[s], data.Blink[s]);
                    tris.Add(d);
                }
        }

        public void Blink(float dt)
        {
            _nextBlink -= dt;
            if (_nextBlink < -0.2f) _nextBlink = UnityEngine.Random.Range(2f, 6f);
            float w = _nextBlink < 0 ? Mathf.Sin(Mathf.Clamp01(-_nextBlink / 0.2f) * Mathf.PI) * 100 : 0;
            foreach (var r in _blinkers) r.SetBlendShapeWeight(0, w);
        }

        public void Dispose()
        {
            if (Root != null) UnityEngine.Object.Destroy(Root);
            foreach (var o in _owned) if (o != null) UnityEngine.Object.Destroy(o);
            _owned.Clear();
        }
    }
}
