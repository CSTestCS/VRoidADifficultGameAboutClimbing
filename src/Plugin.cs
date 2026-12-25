using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VRoidClimber
{
    [BepInPlugin("vroid.climber", "VRoid Climber", "1.0.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<string> Selected, DotColor, BoneOverrides, ClimberPath;
        internal static ConfigEntry<bool> Enabled, Dots, Reach, AnchorHips;
        internal static ConfigEntry<float> DotSize, Scale;
        internal static ConfigEntry<KeyCode> MenuKey;
        internal static string AvatarFolder, ReportFile;

        private void Awake()
        {
            Log = Logger;
            AvatarFolder = Path.Combine(Paths.GameRootPath, "VRoid Avatars");
            ReportFile = Path.Combine(Paths.BepInExRootPath, "VRoidClimber-report.txt");

            Selected = Config.Bind("Avatar", "File", "", "The .vrm file to use, from the 'VRoid Avatars' folder. Empty: the first one found.");
            Enabled = Config.Bind("Avatar", "Enabled", true, "Show the avatar instead of the climber.");
            Scale = Config.Bind("Avatar", "ExtraScale", 1f, new ConfigDescription("1 = exactly as tall as the climber.", new AcceptableValueRange<float>(0.5f, 1.5f)));
            Reach = Config.Bind("Avatar", "HandsReachGrabPoint", true, "Bend or stretch out the arms so the hands get as close to the real grab point as the avatar's arm length allows. Off: copy the arm pose only.");
            AnchorHips = Config.Bind("Avatar", "AlignHips", false, "Line the avatar up at the hips instead of the shoulders.");
            Dots = Config.Bind("Grab dots", "Show", true, "Mark the real grab points with a small glowing dot.");
            DotSize = Config.Bind("Grab dots", "Size", 1f, new ConfigDescription("Dot size.", new AcceptableValueRange<float>(0.3f, 3f)));
            DotColor = Config.Bind("Grab dots", "Color", "#35FFD0", "Glow colour as #RRGGBB.");
            MenuKey = Config.Bind("Controls", "MenuKey", KeyCode.F8, "Opens the avatar menu.");
            ClimberPath = Config.Bind("Advanced", "ClimberPath", "", "Only treat the character whose path contains this text as the climber. See BepInEx/VRoidClimber-report.txt.");
            BoneOverrides = Config.Bind("Advanced", "BoneOverrides", "", "Fix wrongly detected bones, e.g. leftHand=Bone.012;head=Bone.005");

            Directory.CreateDirectory(AvatarFolder);
            SceneManager.sceneLoaded += (s, m) => Runtime.Ensure();
            Runtime.Ensure();
            Logger.LogInfo("Ready. Avatars go in: " + AvatarFolder);
        }
    }

    // Runs after the game's own scripts and arm IK have finished moving the climber.
    [DefaultExecutionOrder(32000)]
    internal sealed class Runtime : MonoBehaviour
    {
        private static Runtime _instance;

        internal Avatar Avatar;
        internal ClimberRig Rig;
        internal Retargeter Link;
        private readonly GrabDot[] _dots = new GrabDot[2];
        private string _loadedFile, _paintedColor, _toast, _lastReport, _dismissed;
        private float _toastUntil, _nextScan;
        private bool _loading, _menu, _cursorVisible;
        private CursorLockMode _cursorLock;
        private float _timeScale;
        private int _choice, _errors;
        private Vector2 _scroll;
        private List<string> _files = new List<string>();

        public static void Ensure()
        {
            if (_instance != null) return;
            // Own object: some games clear out BepInEx's.
            var go = new GameObject("VRoidClimber") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<Runtime>();
        }

        private void Start() { RefreshFiles(); }

        private void OnDestroy()
        {
            CloseMenu();
            if (Rig != null) Rig.Unhide();
            if (Avatar != null) Avatar.Dispose();
        }

        private void RefreshFiles()
        {
            try
            {
                _files = Directory.GetFiles(Plugin.AvatarFolder, "*", SearchOption.AllDirectories)
                    .Where(f => f.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e) { Plugin.Log.LogWarning("Cannot read the avatar folder: " + e.Message); }
        }

        private string Wanted()
        {
            if (_files.Count == 0) return null;
            return _files.FirstOrDefault(f => Relative(f) == Plugin.Selected.Value) ?? _files[0];
        }

        private static string Relative(string f) => f.Substring(Plugin.AvatarFolder.Length).TrimStart('/', '\\');

        private void Say(string text, float seconds = 6) { _toast = text; _toastUntil = Time.unscaledTime + seconds; }

        private void Update()
        {
            useGUILayout = _menu;
            if (_menu) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 0.5f;
            try { Tick(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        /// <summary>Twice a second: keep hold of the climber, and load whatever avatar is wanted.</summary>
        private void Tick()
        {
            if (Rig != null && (!Rig.Alive || !Rig.Active)) Release();
            if (Rig == null) Scan(0);
            if (Rig == null) return;

            if (_files.Count == 0)
            {
                RefreshFiles();
                if (_files.Count == 0 && _dismissed == null)
                {
                    _dismissed = "hint";
                    Say("VRoid Climber: put a .vrm file into the 'VRoid Avatars' folder, or press " + Plugin.MenuKey.Value + ".", 12);
                }
            }
            string wanted = Wanted();
            if (Plugin.Enabled.Value && wanted != null && wanted != _loadedFile && !_loading) StartCoroutine(LoadAvatar(wanted));
            if (Showing) Rig.Hide(Avatar.Root.transform); // catches items the game adds later
        }

        private bool Showing => Plugin.Enabled.Value && Avatar != null && Rig != null && Link != null;

        private void Scan(int skip)
        {
            var report = new StringBuilder();
            report.AppendLine("VRoid Climber 1.0.0, Unity " + Application.unityVersion + ", scene '" + SceneManager.GetActiveScene().name + "'");
            var found = ClimberRig.FindAll(Avatar != null ? Avatar.Root.transform : null, Plugin.BoneOverrides.Value, report);
            if (Plugin.ClimberPath.Value != "") found = found.Where(r => r.Path.Contains(Plugin.ClimberPath.Value)).ToList();
            string text = report.ToString();
            if (text != _lastReport && text.Contains("Character:"))
            {
                _lastReport = text;
                try { File.WriteAllText(Plugin.ReportFile, text); } catch (Exception e) { Plugin.Log.LogWarning(e.Message); }
            }
            if (found.Count == 0) return;
            _choice = skip % found.Count;
            Rig = found[_choice];
            Link = Avatar != null ? new Retargeter(Rig, Avatar) : null;
            Plugin.Log.LogInfo("Climber found: " + Rig.Path + " (score " + Rig.Score + ", " + found.Count + " candidate(s))");
        }

        private void Release()
        {
            if (Rig != null) Rig.Unhide();
            Rig = null; Link = null;
            if (Avatar != null && Avatar.Root != null) Avatar.Root.SetActive(false);
            HideDots();
        }

        private IEnumerator LoadAvatar(string file)
        {
            _loading = true;
            _loadedFile = file;
            string name = Path.GetFileNameWithoutExtension(file);
            Say("Loading " + name + "...", 60);
            yield return null; yield return null;
            Avatar fresh = null;
            string error = null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var climber = Rig != null ? Rig.Skins.FirstOrDefault(s => s != null) : null;
                fresh = Avatar.Load(file, Shading.Factory(climber, Plugin.Log.LogInfo), Plugin.Log.LogInfo);
            }
            catch (Exception e)
            {
                error = e.Message;
                Plugin.Log.LogError("Could not load " + file + ": " + e);
            }
            // Drop the previous avatar in either case, so the game always shows what the menu says.
            if (Avatar != null) Avatar.Dispose();
            Avatar = fresh; Link = null; _errors = 0;
            if (fresh == null)
            {
                if (Rig != null) Rig.Unhide();
                HideDots();
                Say("Could not load " + name + ": " + error, 15);
            }
            else
            {
                if (Rig != null) Link = new Retargeter(Rig, fresh);
                Say(name + " is ready. Press " + Plugin.MenuKey.Value + " to change avatar.", 5);
                Plugin.Log.LogInfo("Loaded in " + watch.ElapsedMilliseconds + " ms");
            }
            _loading = false;
            _nextScan = 0;
        }

        private void LateUpdate()
        {
            try
            {
                if (Rig != null && !Rig.Alive) Release();
                if (!Showing || !Rig.Active || !Rig.Shown)
                {
                    if (Avatar != null && Avatar.Root != null && Avatar.Root.activeSelf) Avatar.Root.SetActive(false);
                    if (Rig != null && !Showing) Rig.Unhide();
                    HideDots();
                    return;
                }
                if (Avatar.Root == null) { Avatar.Dispose(); Avatar = null; _loadedFile = null; return; }
                if (!Avatar.Root.activeSelf)
                {
                    Rig.Hide(Avatar.Root.transform);
                    int layer = Rig.Skins.First(s => s != null).gameObject.layer;
                    foreach (var r in Avatar.Renderers) r.gameObject.layer = layer;
                    Avatar.Root.SetActive(true);
                    Avatar.Springs.Reset();
                }
                Link.Apply(Plugin.Scale.Value, Plugin.Reach.Value, Plugin.AnchorHips.Value);
                Avatar.Springs.Update(Time.deltaTime);
                Avatar.Blink(Time.deltaTime);
                PlaceDots();
                _errors = 0;
            }
            catch (Exception e)
            {
                if (_errors++ == 0) Plugin.Log.LogError(e);
                if (_errors < 30) return;
                // Never leave the player with an invisible climber.
                Release();
                if (Avatar != null) { Avatar.Dispose(); Avatar = null; }
                Say("VRoid Climber ran into a problem and switched back to the normal climber.", 15);
                _errors = 0;
            }
        }

        private void PlaceDots()
        {
            if (!Plugin.Dots.Value) { HideDots(); return; }
            for (int i = 0; i < 2; i++) if (_dots[i] == null) _dots[i] = new GrabDot(transform);
            if (_paintedColor != Plugin.DotColor.Value)
            {
                _paintedColor = Plugin.DotColor.Value;
                if (!ColorUtility.TryParseHtmlString(_paintedColor, out var c)) c = new Color(0.2f, 1, 0.8f);
                GrabDot.Paint(c);
            }
            var cam = Camera.main;
            if (cam == null && Camera.allCamerasCount > 0) cam = Camera.allCameras[0];
            float size = Rig.RestHeight * Rig.WorldScale * 0.065f * Plugin.DotSize.Value;
            _dots[0].Show(Rig.GrabPoint("left"), size, cam);
            _dots[1].Show(Rig.GrabPoint("right"), size, cam);
        }

        private void HideDots() { foreach (var d in _dots) if (d != null) d.Hide(); }

        // ---------------------------------------------------------------- menu

        private void OpenMenu()
        {
            if (_menu) return;
            RefreshFiles();
            _menu = true;
            _cursorLock = Cursor.lockState; _cursorVisible = Cursor.visible;
            _timeScale = Time.timeScale;
            Time.timeScale = 0; // moving the mouse here must not cost you your grip
        }

        private void CloseMenu()
        {
            if (!_menu) return;
            _menu = false;
            Cursor.lockState = _cursorLock; Cursor.visible = _cursorVisible;
            Time.timeScale = _timeScale;
        }

        private void OnGUI()
        {
            var e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode != KeyCode.None && (e.keyCode == Plugin.MenuKey.Value || _menu && e.keyCode == KeyCode.Escape))
            {
                if (_menu) CloseMenu(); else OpenMenu();
                e.Use();
                return;
            }
            float ui = Mathf.Max(1, Screen.height / 900f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(ui, ui, 1));
            GUI.depth = -1000;
            float w = Screen.width / ui, h = Screen.height / ui;
            if (_toast != null && !_menu)
            {
                if (Time.unscaledTime > _toastUntil) _toast = null;
                else
                {
                    var style = new GUIStyle(GUI.skin.box) { fontSize = 16, wordWrap = true, alignment = TextAnchor.MiddleCenter };
                    float tw = Mathf.Min(620, w - 20);
                    GUI.Box(new Rect((w - tw) / 2, 20, tw, style.CalcHeight(new GUIContent(_toast), tw) + 14), _toast, style);
                }
            }
            if (_menu && useGUILayout) GUI.Window(0x56524D, new Rect((w - 440) / 2, Mathf.Max(10, (h - 600) / 2), 440, 600), Window, "VRoid Climber");
        }

        private void Window(int id)
        {
            GUI.Box(new Rect(0, 0, 440, 600), GUIContent.none);
            GUILayout.Label("Click an avatar. The game is paused while this is open.");
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(270));
            string current = Wanted();
            foreach (string f in _files.ToList())
                if (GUILayout.Button((f == current ? "\u25BA  " : "") + Path.ChangeExtension(Relative(f), null), GUILayout.Height(30)))
                {
                    Plugin.Selected.Value = Relative(f);
                    Plugin.Enabled.Value = true;
                    if (_loadedFile == f && Avatar == null) _loadedFile = null; // try again
                    _nextScan = 0;
                }
            if (_files.Count == 0) GUILayout.Label("No .vrm files yet. Click 'Open avatar folder', drop your avatar in, then click 'Refresh'.");
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open avatar folder", GUILayout.Height(28))) Application.OpenURL(new Uri(Plugin.AvatarFolder).AbsoluteUri);
            if (GUILayout.Button("Refresh", GUILayout.Height(28))) { RefreshFiles(); _loadedFile = null; _nextScan = 0; }
            GUILayout.EndHorizontal();
            GUILayout.Space(6);
            Toggle(Plugin.Enabled, "Use avatar (off = normal climber)");
            Toggle(Plugin.Dots, "Show glowing grab dots");
            Toggle(Plugin.Reach, "Hands reach for the grab point");
            Slider(Plugin.DotSize, "Dot size", 0.3f, 3f);
            Slider(Plugin.Scale, "Avatar size", 0.5f, 1.5f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Wrong character? Try next", GUILayout.Height(28))) { int n = _choice + 1; Release(); Scan(n); _nextScan = 0; }
            if (GUILayout.Button("Close (" + Plugin.MenuKey.Value + ")", GUILayout.Height(28))) CloseMenu();
            GUILayout.EndHorizontal();
            GUILayout.Label(Rig == null ? "Climber: not found yet - start climbing first." : _toast != null && Time.unscaledTime < _toastUntil ? _toast : "Climber: found");
        }

        private static void Toggle(ConfigEntry<bool> e, string label)
        {
            bool v = GUILayout.Toggle(e.Value, " " + label);
            if (v != e.Value) e.Value = v;
        }

        private static void Slider(ConfigEntry<float> e, string label, float min, float max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label + ": " + e.Value.ToString("0.00"), GUILayout.Width(130));
            float v = Mathf.Round(GUILayout.HorizontalSlider(e.Value, min, max) * 20) / 20;
            if (Mathf.Abs(v - e.Value) > 0.001f && GUI.changed) e.Value = v;
            GUILayout.EndHorizontal();
        }
    }
}
