using UnityEngine;

namespace VRoidClimber
{
    /// <summary>Small glowing dot drawn exactly where the game's climber grabs.</summary>
    internal sealed class GrabDot
    {
        private const int Size = 64;
        private static Texture2D _texture;
        private static Mesh _quad;
        private readonly GameObject _go;
        private readonly Material _material;

        public GrabDot(Transform parent)
        {
            if (_texture == null)
            {
                _texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true) { name = "VRoidClimber dot", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                _quad = new Mesh { name = "VRoidClimber dot", hideFlags = HideFlags.HideAndDontSave };
                _quad.vertices = new[] { new Vector3(-.5f, -.5f), new Vector3(.5f, -.5f), new Vector3(-.5f, .5f), new Vector3(.5f, .5f) };
                _quad.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
                _quad.colors = new[] { Color.white, Color.white, Color.white, Color.white };
                _quad.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            }
            _go = new GameObject("Grab dot");
            _go.transform.SetParent(parent, false);
            _go.AddComponent<MeshFilter>().sharedMesh = _quad;
            var r = _go.AddComponent<MeshRenderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            // Unity ships Sprites/Default with every game.
            _material = new Material(Shading.Find("Sprites/Default") ?? Shading.Find("UI/Default")) { mainTexture = _texture, renderQueue = 4000 };
            r.sharedMaterial = _material;
            _go.SetActive(false);
        }

        /// <summary>White-hot core inside a coloured halo.</summary>
        public static void Paint(Color color)
        {
            var px = new Color[Size * Size];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float d = new Vector2(x + 0.5f - Size / 2f, y + 0.5f - Size / 2f).magnitude / (Size / 2f);
                    float core = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.2f, 0.36f, d));
                    float halo = Mathf.Pow(Mathf.Clamp01(1 - d), 1.6f) * 0.95f;
                    var c = Color.Lerp(color, Color.white, core * 0.85f);
                    c.a = Mathf.Max(core, halo);
                    px[y * Size + x] = c;
                }
            _texture.SetPixels(px);
            _texture.Apply();
        }

        public void Show(Vector3 point, float size, Camera camera)
        {
            if (!_go.activeSelf) _go.SetActive(true);
            var t = _go.transform;
            float shrink = 1;
            if (camera != null)
            {
                // Slide towards the camera along the line of sight: same spot on screen, never hidden behind the hand.
                float pull = size * 6;
                if (camera.orthographic) point -= camera.transform.forward * pull;
                else
                {
                    var eye = camera.transform.position;
                    float d = Vector3.Distance(eye, point);
                    if (d > 1e-4f) shrink = Mathf.Max((d - pull) / d, 0.5f);
                    point = Vector3.Lerp(eye, point, shrink);
                }
                t.rotation = camera.transform.rotation;
            }
            t.position = point;
            t.localScale = Vector3.one * size * shrink * (1 + 0.08f * Mathf.Sin(Time.unscaledTime * 4));
        }

        public void Hide() { if (_go != null && _go.activeSelf) _go.SetActive(false); }
    }
}
