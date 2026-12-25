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
    [BepInPlugin("vroid.climber", "VRoid Climber", "1.2.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<string> Selected, DotColor, BoneOverrides, ClimberPath, WaterNames, NotWater, WaterLines, VoicePack, VoiceSounds;
        internal static ConfigEntry<bool> Enabled, Dots, Reach, AnchorHips, WaterEffects;
        internal static ConfigEntry<float> DotSize, Scale, DryTime, FloatStrength, FloatBendLimit, VoiceVolume, VoicePitch;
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
            WaterEffects = Config.Bind("Water", "Enabled", true, "Water makes the avatar wet: darker and shinier materials, heavy hair and cloth that float while under water.");
            DryTime = Config.Bind("Water", "SecondsToDry", 60f, new ConfigDescription("How long it takes to dry completely after leaving the water.", new AcceptableValueRange<float>(5, 300)));
            FloatStrength = Config.Bind("Water", "FloatStrength", 1f, new ConfigDescription("How strongly hair and cloth rise to the surface. 0 = they do not float.", new AcceptableValueRange<float>(0, 3)));
            FloatBendLimit = Config.Bind("Water", "FloatBendLimit", 180f, new ConfigDescription("How far each link of floating hair and cloth may bend away from its normal shape, in degrees. 180 = no limit. About 15 lets skirts and sleeves billow without turning inside out.", new AcceptableValueRange<float>(0, 180)));
            WaterNames = Config.Bind("Water", "WaterNames", "", "Extra object names to treat as water, separated by commas. The look of each texture is set in '<avatar> - materials.txt' next to the .vrm file.");
            NotWater = Config.Bind("Water", "NotWater", "", "Object names that are not water although they look like it, separated by commas. The button in F8 > Water adds them here.");
            WaterLines = Config.Bind("Water", "WaterlineOffsets", "", "Corrections of the water level per water object, as a share of the climber's height, e.g. Lake=-0.25. Set with the slider in F8 > Water.");
            VoicePack = Config.Bind("Voice", "Pack", "", "The folder in 'VRoid Voices' that replaces the climber's effort sounds. Empty: the game's own voice.");
            VoiceVolume = Config.Bind("Voice", "Volume", 1f, new ConfigDescription("How loud the voice pack is.", new AcceptableValueRange<float>(0.1f, 3f)));
            VoicePitch = Config.Bind("Voice", "Pitch", 1f, new ConfigDescription("Higher or deeper voice.", new AcceptableValueRange<float>(0.7f, 1.4f)));
            VoiceSounds = Config.Bind("Voice", "Sounds", "", "What each sound of the game is: NotVoice, Effort, Strain, Pain, Fall, Relief or Mute, e.g. grunt=Effort; wind=NotVoice. Set in F8 > Voice.");
            MenuKey = Config.Bind("Controls", "MenuKey", KeyCode.F8, "Opens the avatar menu.");
            ClimberPath = Config.Bind("Advanced", "ClimberPath", "", "Only treat the character whose path contains this text as the climber. See BepInEx/VRoidClimber-report.txt.");
            BoneOverrides = Config.Bind("Advanced", "BoneOverrides", "", "Fix wrongly detected bones, e.g. leftHand=Bone.012;head=Bone.005");

            Directory.CreateDirectory(AvatarFolder);
            MaterialLibrary.Open(Path.Combine(AvatarFolder, "Materials.txt"));
            try { Voices.Install(); }
            catch (Exception e) { Voices.Problem = "Voices are not available: " + e.Message; Log.LogError(e); }
            SceneManager.sceneLoaded += (s, m) => Runtime.SceneChanged();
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
        private bool _voicesWork = true;
        private readonly WaterZones _water = new WaterZones();
        private Transform _wettedBy;
        private bool _waterDirty = true, _previewWet, _materialsChanged, _libraryChanged;
        private Sky _sky;
        private string _climberReport = "";
        private int _tab, _material, _scope, _soundsReported;
        private string _newName = "", _note = "", _waterReport = "";
        private Vector2 _typeScroll, _voiceScroll;
        private Vector2 _materialScroll;
        private const float WindowWidth = 480;
        private float _height = 680;
        private List<string> _files = new List<string>();

        public static void Ensure()
        {
            if (_instance != null) return;
            // Own object: some games clear out BepInEx's.
            var go = new GameObject("VRoidClimber") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<Runtime>();
        }

        public static void SceneChanged()
        {
            Ensure();
            _instance._waterDirty = true;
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
            if (_voicesWork)
                try { Voices.Tick(); }
                catch (Exception e) { _voicesWork = false; Voices.Problem = "Voices are not available: " + e.Message; Plugin.Log.LogError(e); }
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 0.5f;
            try { Tick(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        /// <summary>Twice a second: keep hold of the climber, and load whatever avatar is wanted.</summary>
        private void Tick()
        {
            if (Rig != null && (!Rig.Alive || !Rig.Active)) Release();
            if (_soundsReported != Voices.NewSounds) { _soundsReported = Voices.NewSounds; WriteReport(); }
            if (!_libraryChanged && MaterialLibrary.Check() && Avatar != null && !_materialsChanged) Avatar.ReloadMaterials();
            if (Rig == null) Scan(0);
            if (Rig == null) return;
            if (_waterDirty) ScanWater();
            if (Avatar != null && !_materialsChanged) Avatar.CheckMaterialFile();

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
            report.AppendLine("VRoid Climber 1.2.0, Unity " + Application.unityVersion + ", scene '" + SceneManager.GetActiveScene().name + "'");
            var found = ClimberRig.FindAll(Avatar != null ? Avatar.Root.transform : null, Plugin.BoneOverrides.Value, report);
            if (Plugin.ClimberPath.Value != "") found = found.Where(r => r.Path.Contains(Plugin.ClimberPath.Value)).ToList();
            string text = _climberReport = report.ToString();
            if (text != _lastReport && text.Contains("Character:"))
            {
                _lastReport = text;
                WriteReport();
            }
            if (found.Count == 0) return;
            _choice = skip % found.Count;
            Rig = found[_choice];
            Link = Avatar != null ? new Retargeter(Rig, Avatar) : null;
            Plugin.Log.LogInfo("Climber found: " + Rig.Path + " (score " + Rig.Score + ", " + found.Count + " candidate(s))");
        }

        private void ScanWater()
        {
            _waterDirty = false;
            _water.SetOffsets(Plugin.WaterLines.Value);
            var report = new StringBuilder();
            _water.Scan(Plugin.WaterNames.Value, Plugin.NotWater.Value, new[] { Rig.Armature, transform, Avatar != null ? Avatar.Root.transform : null }, report);
            Plugin.Log.LogInfo("Water areas in this level: " + _water.Count);
            _waterReport = report.ToString();
            WriteReport();
        }

        private void WriteReport()
        {
            try { File.WriteAllText(Plugin.ReportFile, _climberReport + _waterReport + Voices.Report()); } catch (Exception e) { Plugin.Log.LogWarning(e.Message); }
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
            FinishMaterialEdits();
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
                UpdateWater(Time.deltaTime);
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

        private void UpdateWater(float dt)
        {
            float body = Rig.RestHeight * Rig.WorldScale;
            if (Plugin.WaterEffects.Value) _water.Focus(Avatar.Bones["hips"].position, body);
            else
            {
                _water.Clear();
                SetWetness(0);
            }
            var by = _water.Wetting(Avatar.Bones.Values.Select(b => b.position));
            if (by != _wettedBy)
            {
                // Kept in the log so that a wrong water area can be traced.
                if (by != null) Plugin.Log.LogInfo("In water: " + ClimberRig.PathOf(by) + ", surface at " + _water.SurfaceOf(by).ToString("0.00") + (_water.Nearest(out _, out _, out string from) ? " (from " + from + ")" : "") + ", hips at " + Avatar.Bones["hips"].position.y.ToString("0.00"));
                else Plugin.Log.LogInfo("Out of the water.");
                _wettedBy = by;
            }
            Avatar.Springs.Update(dt, _water, body, Plugin.DryTime.Value, Plugin.FloatStrength.Value, Plugin.FloatBendLimit.Value);
            var cam = Camera.main;
            if (cam == null && Camera.allCamerasCount > 0) cam = Camera.allCameras[0];
            if (cam != null) Shading.Path = cam.actualRenderingPath;
            foreach (var s in Avatar.Surfaces)
            {
                s.Update(_water, dt, Plugin.DryTime.Value);
                s.Show(_previewWet && _menu && _tab == 1, _water.NearCount > 0);
            }
            if (_sky == null) _sky = new Sky(transform);
            _sky.Show(_water.NearCount > 0 && Avatar.Surfaces.Any(s => s.SeeThrough), cam, Avatar.Renderers.Select(x => x.gameObject.layer).FirstOrDefault());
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

        private void HideDots()
        {
            foreach (var d in _dots) if (d != null) d.Hide();
            if (_sky != null && !Showing) _sky.Hide();
        }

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
            FinishMaterialEdits();
            Cursor.lockState = _cursorLock; Cursor.visible = _cursorVisible;
            Time.timeScale = _timeScale;
        }

        private void FinishMaterialEdits()
        {
            if (_libraryChanged) MaterialLibrary.Save();
            _libraryChanged = false;
            if (_materialsChanged && Avatar != null) Avatar.SaveMaterials();
            _materialsChanged = false;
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
            _height = Mathf.Min(760, h - 12);
            if (_menu && _tab == 2) DrawWaterline(ui);
            if (_menu && useGUILayout) GUI.Window(0x56524D, new Rect(_tab >= 1 ? 12 : (w - WindowWidth) / 2, Mathf.Max(6, (h - _height) / 2), WindowWidth, _height), Window, "VRoid Climber");
        }

        private static readonly string[] Tabs = { "Avatar", "Materials", "Water", "Voice" };

        private void Window(int id)
        {
            GUI.Box(new Rect(0, 0, WindowWidth, _height), GUIContent.none);
            _tab = GUILayout.Toolbar(_tab, Tabs, GUILayout.Height(28));
            GUILayout.Space(4);
            if (_tab == 0) AvatarTab();
            else if (_tab == 1) MaterialsTab();
            else if (_tab == 2) WaterTab();
            else VoiceTab();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close (" + Plugin.MenuKey.Value + ")", GUILayout.Height(28))) CloseMenu();
        }

        /// <summary>Shows on screen where the mod believes the water ends.</summary>
        private void DrawWaterline(float ui)
        {
            if (Event.current.type != EventType.Repaint || !Showing || !_water.Nearest(out _, out float level, out _)) return;
            var cam = Camera.main;
            if (cam == null && Camera.allCamerasCount > 0) cam = Camera.allCameras[0];
            if (cam == null) return;
            var at = Avatar.Bones["hips"].position;
            var p = cam.WorldToScreenPoint(new Vector3(at.x, level, at.z));
            if (p.z <= 0) return;
            float y = (Screen.height - p.y) / ui;
            var before = GUI.color;
            GUI.color = new Color(1, 0.9f, 0.2f, 0.95f);
            GUI.DrawTexture(new Rect(0, y - 1.5f, Screen.width / ui, 3), Texture2D.whiteTexture);
            GUI.color = before;
        }

        private void AvatarTab()
        {
            GUILayout.Label("Click an avatar. The game is paused while this is open.");
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(250));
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
            if (GUILayout.Button("Wrong character? Try next", GUILayout.Height(28))) { int n = _choice + 1; Release(); Scan(n); _nextScan = 0; }
            GUILayout.Label(Rig == null ? "Climber: not found yet - start climbing first." : _toast != null && Time.unscaledTime < _toastUntil ? _toast : "Climber: found");
        }

        private void MaterialsTab()
        {
            if (Avatar == null) { GUILayout.Label("Choose an avatar first."); return; }
            GUILayout.Label("Pick a part:");
            _materialScroll = GUILayout.BeginScrollView(_materialScroll, GUILayout.Height(112));
            _material = Mathf.Clamp(_material, 0, Avatar.Surfaces.Count - 1);
            for (int i = 0; i < Avatar.Surfaces.Count; i++)
            {
                var x = Avatar.Surfaces[i];
                if (GUILayout.Button((i == _material ? "\u25BA  " : "") + x.Key + "   (" + x.Type + (x.OwnCount > 0 ? ", changed" : "") + ")")) { _material = i; _note = ""; }
            }
            GUILayout.EndScrollView();

            var s = Avatar.Surfaces[_material];
            GUILayout.Label("What is it made of?");
            var names = MaterialLibrary.All.Select(d => d.Name).ToArray();
            int type = MaterialLibrary.All.IndexOf(s.Material);
            _typeScroll = GUILayout.BeginScrollView(_typeScroll, GUILayout.Height(64));
            int picked = GUILayout.SelectionGrid(type, names, 4);
            GUILayout.EndScrollView();
            if (picked != type && picked >= 0) { s.SetType(names[picked]); _materialsChanged = true; _note = ""; }

            var def = s.Material;
            GUILayout.Label("Change:");
            _scope = GUILayout.Toolbar(_scope, new[] { "All " + def.Name, "Only this part" }, GUILayout.Height(26));
            bool all = _scope == 0;

            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUILayout.Width(225));
            GUILayout.Label("DRY");
            foreach (Prop p in new[] { Prop.DryRoughness, Prop.DryMetallic, Prop.DrySpecular, Prop.DryOpacity }) MaterialSlider(s, def, p, all);
            if (all)
            {
                bool soaks = GUILayout.Toggle(def.Soaks, " Soaks up water, floats");
                if (soaks != def.Soaks) { def.Soaks = soaks; _libraryChanged = true; }
            }
            GUILayout.EndVertical();
            GUILayout.BeginVertical(GUILayout.Width(225));
            GUILayout.Label("WET");
            foreach (Prop p in new[] { Prop.WetRoughness, Prop.WetMetallic, Prop.WetSpecular, Prop.WetDarkening, Prop.WetOpacity }) MaterialSlider(s, def, p, all);
            if (s.Soft) MaterialSlider(s, def, Prop.WetGravityMultiplier, all);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            _previewWet = GUILayout.Toggle(_previewWet, " Preview wet look on the avatar");
            GUILayout.BeginHorizontal();
            if (all)
            {
                if (s.OwnCount > 0 && GUILayout.Button("Let this part follow", GUILayout.Height(26))) { s.ClearOwn(); _materialsChanged = true; }
                if (GUILayout.Button("Reset " + def.Name, GUILayout.Height(26))) { MaterialLibrary.Reset(def); _libraryChanged = true; }
                if (!def.BuiltIn && GUILayout.Button("Delete " + def.Name, GUILayout.Height(26)))
                {
                    foreach (var x in Avatar.Surfaces) if (x.Material == def) x.SetType(def.BasedOn);
                    MaterialLibrary.Remove(def);
                    _libraryChanged = _materialsChanged = true;
                }
            }
            else
            {
                GUI.enabled = s.OwnCount > 0;
                if (GUILayout.Button("Save into " + def.Name, GUILayout.Height(26)))
                {
                    foreach (Prop p in Enum.GetValues(typeof(Prop))) MaterialLibrary.Set(def, p, s[p]);
                    s.ClearOwn();
                    _libraryChanged = _materialsChanged = true;
                    _note = "Saved: everything made of " + def.Name + " now looks like this part.";
                }
                GUI.enabled = true;
                if (GUILayout.Button("Reset this part", GUILayout.Height(26))) { s.ResetAll(); _materialsChanged = true; }
                if (GUILayout.Button("Reset all parts", GUILayout.Height(26))) { foreach (var x in Avatar.Surfaces) x.ResetAll(); _materialsChanged = true; }
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("New material:", GUILayout.Width(95));
            _newName = GUILayout.TextField(_newName, 24, GUILayout.Width(190));
            if (GUILayout.Button("Save as new", GUILayout.Height(24)))
            {
                string name = MaterialLibrary.CleanName(_newName);
                if (name.Length == 0) _note = "Type a name for the new material first.";
                else if (MaterialLibrary.Find(name) != null) _note = "There already is a material called " + name + ".";
                else
                {
                    MaterialLibrary.Add(name, def, p => s[p]);
                    s.SetType(name); s.ClearOwn();
                    _libraryChanged = _materialsChanged = true;
                    _newName = ""; _scope = 0;
                    _note = name + " is ready to be used on other parts.";
                }
            }
            GUILayout.EndHorizontal();
            int own = s.OwnCount, users = Avatar.Surfaces.Count(x => x.Material == s.Material);
            GUILayout.Label(_note.Length > 0 ? _note : !all ? "* = this part differs from " + def.Name + "." : own > 0 ? "This part has " + own + " value(s) of its own (*), which " + def.Name + " does not change." : "Used by " + users + " part(s) here. Applies to all your avatars.");
        }

        private void MaterialSlider(Surface s, MaterialDef def, Prop p, bool all)
        {
            float old = all ? def.Values[(int)p] : s[p];
            string label = p == Prop.WetGravityMultiplier ? "Gravity x" : p.ToString().Substring(3) + " ";
            GUILayout.BeginHorizontal();
            GUILayout.Label(label + old.ToString("0.00") + (s.IsOwn(p) ? " *" : ""), GUILayout.Width(112));
            GUILayout.BeginVertical();
            GUILayout.Space(9);
            float v = GUILayout.HorizontalSlider(old, 0, Surface.Max(p));
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            if (Mathf.Abs(v - old) < 0.0005f) return;
            v = Mathf.Round(v * 100) / 100;
            if (all) { MaterialLibrary.Set(def, p, v); _libraryChanged = true; }
            else { s.Set(p, v); _materialsChanged = true; }
            _note = "";
        }

        private static readonly string[] RoleNames = { "not voice", "effort", "long strain", "pain", "falling", "relief", "silence" };

        private void VoiceTab()
        {
            GUILayout.Label("Voice for the climber's effort sounds. Click one to hear it, click again for more.");
            string pack = Plugin.VoicePack.Value;
            if (GUILayout.Button((pack == "" ? "\u25BA  " : "") + "The game's own voice", GUILayout.Height(28))) Plugin.VoicePack.Value = "";
            foreach (string v in Voices.Packs)
                if (GUILayout.Button((pack == v ? "\u25BA  " : "") + v, GUILayout.Height(28))) { Plugin.VoicePack.Value = v; _previewSoon = true; }
            if (_previewSoon && GUIUtility.hotControl == 0 && Event.current.type == EventType.Repaint) { _previewSoon = false; Voices.Preview(gameObject); }
            if (pack != "") GUILayout.Label(Voices.Credit(pack));
            Slider(Plugin.VoiceVolume, "Volume", 0.1f, 3);
            Slider(Plugin.VoicePitch, "Pitch", 0.7f, 1.4f, 0.01f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open voice folder", GUILayout.Height(26))) Application.OpenURL(new Uri(Voices.Folder).AbsoluteUri);
            if (GUILayout.Button("Refresh", GUILayout.Height(26))) Voices.RefreshPacks();
            GUILayout.EndHorizontal();
            if (Voices.Problem != null) GUILayout.Label(Voices.Problem);
            else if (Voices.Sounds.Count == 0 && Voices.OtherEngines().Any()) GUILayout.Label("This game plays its sound through " + Voices.OtherEngines().First() + ", which the mod cannot change.");
            GUILayout.Space(4);
            GUILayout.Label("Sounds the game played, newest first. If a grunt was not replaced, or something else was, click the button next to it until it is right:");
            _voiceScroll = GUILayout.BeginScrollView(_voiceScroll, GUILayout.ExpandHeight(true));
            foreach (var h in Voices.Sounds.Values.OrderByDescending(x => x.Last).Take(40).ToList())
            {
                GUILayout.BeginHorizontal();
                var role = Voices.RoleOf(h);
                GUILayout.Label((role != Role.NotVoice ? "\u25CF " : "") + h.Name + "  (" + h.Count + "x)", GUILayout.Width(310));
                if (GUILayout.Button(RoleNames[(int)role])) Voices.SetRole(h, (Role)(((int)role + 1) % RoleNames.Length));
                GUILayout.EndHorizontal();
            }
            if (Voices.Sounds.Count == 0) GUILayout.Label("None yet. Close this menu, climb a little, and come back.");
            GUILayout.EndScrollView();
        }

        private bool _previewSoon;

        private void WaterTab()
        {
            Toggle(Plugin.WaterEffects, "Water effects (wet look, heavy and floating hair and cloth)");
            GUILayout.Space(6);
            Slider(Plugin.DryTime, "Seconds to dry", 5, 300, 1);
            Slider(Plugin.FloatStrength, "Float strength", 0, 3);
            Slider(Plugin.FloatBendLimit, "Float bend limit", 0, 180, 1);
            GUILayout.Label("Bend limit: 180 = none. Around 15 keeps skirts and sleeves from turning inside out.");
            GUILayout.Space(6);
            float wet = Avatar != null && Avatar.Surfaces.Count > 0 ? Avatar.Surfaces.Max(s => s.Wetness) : 0;
            GUILayout.Label("Water found in this level: " + _water.Count + "\nThe climber is in: " + (_wettedBy != null ? _wettedBy.name : "no water") + "\nWettest part: " + Mathf.RoundToInt(wet * 100) + "%");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Soak now", GUILayout.Height(28))) SetWetness(1);
            if (GUILayout.Button("Dry now", GUILayout.Height(28))) SetWetness(0);
            GUILayout.EndHorizontal();
            if (_water.Nearest(out string water, out _, out string from))
            {
                GUILayout.Label("Level taken from: " + from + "\nIf the bright line is not on the water, move it there:");
                float old = _water.OffsetOf(water);
                float shift = Mathf.Round(GUILayout.HorizontalSlider(old, -1, 1) * 100) / 100;
                if (Mathf.Abs(shift - old) > 0.004f) { _water.SetOffset(water, shift); Plugin.WaterLines.Value = _water.Offsets; }
            }
            if (_wettedBy != null && GUILayout.Button("'" + _wettedBy.name + "' is not water, ignore it", GUILayout.Height(28)))
            {
                Plugin.NotWater.Value = (Plugin.NotWater.Value.Length > 0 ? Plugin.NotWater.Value + ", " : "") + _wettedBy.name;
                _waterDirty = true;
            }
            if (Plugin.NotWater.Value.Length > 0 && GUILayout.Button("Forget ignored: " + Plugin.NotWater.Value, GUILayout.Height(28))) { Plugin.NotWater.Value = ""; _waterDirty = true; }
            if (GUILayout.Button("Search for water again", GUILayout.Height(28))) _waterDirty = true;
            GUILayout.Space(6);
            GUILayout.Label("Water in the game does nothing? Stand in it, click 'Search for water again' and look at the end of BepInEx/VRoidClimber-report.txt. You can add the object's name to WaterNames in BepInEx/config/vroid.climber.cfg.");
        }

        private void SetWetness(float w)
        {
            if (Avatar == null) return;
            foreach (var s in Avatar.Surfaces) s.Wetness = w;
            Avatar.Springs.SetWetness(w);
        }

        private static void Toggle(ConfigEntry<bool> e, string label)
        {
            bool v = GUILayout.Toggle(e.Value, " " + label);
            if (v != e.Value) e.Value = v;
        }

        private static void Slider(ConfigEntry<float> e, string label, float min, float max, float step = 0.05f)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label + ": " + e.Value.ToString("0.00"), GUILayout.Width(150));
            float v = Mathf.Round(GUILayout.HorizontalSlider(e.Value, min, max) / step) * step;
            if (Mathf.Abs(v - e.Value) > 0.001f && GUI.changed) e.Value = v;
            GUILayout.EndHorizontal();
        }
    }
}
