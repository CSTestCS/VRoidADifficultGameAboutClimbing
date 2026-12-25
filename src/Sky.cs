using UnityEngine;

namespace VRoidClimber
{
    /// <summary>
    /// See-through parts near water are drawn before the game draws its sky. So that the sky and not an empty
    /// screen shines through them, this paints the same sky a moment earlier, on the inside of a big ball.
    /// </summary>
    internal sealed class Sky
    {
        private readonly GameObject _ball;
        private readonly MeshRenderer _renderer;
        private Material _source, _copy;

        public Sky(Transform parent)
        {
            _ball = new GameObject("VRoidClimber sky") { hideFlags = HideFlags.HideAndDontSave };
            _ball.transform.SetParent(parent, false);
            const int around = 32, up = 16;
            var v = new Vector3[(around + 1) * (up + 1)];
            var t = new int[around * up * 6];
            for (int y = 0, i = 0, k = 0; y <= up; y++)
                for (int x = 0; x <= around; x++, i++)
                {
                    float a = x * 2 * Mathf.PI / around, b = y * Mathf.PI / up;
                    v[i] = new Vector3(Mathf.Sin(b) * Mathf.Cos(a), -Mathf.Cos(b), Mathf.Sin(b) * Mathf.Sin(a));
                    if (x == around || y == up) continue;
                    int o = i + around + 1;
                    t[k++] = i; t[k++] = i + 1; t[k++] = o; t[k++] = o; t[k++] = i + 1; t[k++] = o + 1;
                }
            var m = new Mesh { name = "VRoidClimber sky", vertices = v, triangles = t };
            m.RecalculateBounds();
            _ball.AddComponent<MeshFilter>().sharedMesh = m;
            _renderer = _ball.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _ball.SetActive(false);
        }

        public void Show(bool on, Camera cam, int layer)
        {
            Material sky = null;
            if (on && cam != null && cam.clearFlags == CameraClearFlags.Skybox)
            {
                var own = cam.GetComponent<Skybox>();
                sky = own != null && own.enabled && own.material != null ? own.material : RenderSettings.skybox;
                // The six-picture sky needs Unity's own box.
                if (sky != null && sky.HasProperty("_FrontTex")) sky = null;
            }
            if (sky == null) { if (_ball.activeSelf) _ball.SetActive(false); return; }
            if (_source != sky)
            {
                if (_copy != null) Object.Destroy(_copy);
                _copy = new Material(sky) { hideFlags = HideFlags.HideAndDontSave };
                _source = sky;
                _renderer.sharedMaterial = _copy;
            }
            else if (_copy.shader == sky.shader) _copy.CopyPropertiesFromMaterial(sky);
            _copy.renderQueue = Shading.EarlyQueue - 10;
            _ball.layer = layer;
            _ball.transform.position = cam.transform.position;
            _ball.transform.rotation = Quaternion.identity;
            // Just inside the far plane, behind everything else.
            var parent = _ball.transform.parent;
            float size = cam.farClipPlane * 0.97f;
            _ball.transform.localScale = Vector3.one * (parent != null ? size / Mathf.Max(1e-6f, parent.lossyScale.x) : size);
            if (!_ball.activeSelf) _ball.SetActive(true);
        }

        public void Hide() { if (_ball != null && _ball.activeSelf) _ball.SetActive(false); }
    }
}
