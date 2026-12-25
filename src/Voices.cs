using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>What a sound of the game is, as far as the voice is concerned.</summary>
    internal enum Role { NotVoice, Effort, Strain, Pain, Fall, Relief, Mute }

    /// <summary>
    /// Swaps the climber's effort sounds for those of a voice pack at the moment the game plays them.
    /// The game keeps deciding when, where and how loud.
    /// </summary>
    internal static class Voices
    {
        internal sealed class Heard
        {
            public string Name;      // without the running number, so that grunt_01 .. grunt_20 are one entry
            public string Source;
            public Role Guess;
            public int Count;
            public float Last, Length;
        }

        private sealed class Sound { public AudioClip Clip; public float Length; }

        public static string Folder;
        public static readonly List<string> Packs = new List<string>();
        public static readonly Dictionary<string, Heard> Sounds = new Dictionary<string, Heard>(StringComparer.OrdinalIgnoreCase);
        public static string Problem;
        /// <summary>Goes up when a sound is heard for the first time.</summary>
        public static int NewSounds;

        private static readonly Dictionary<Role, List<Sound>> _pack = new Dictionary<Role, List<Sound>>();
        private static readonly HashSet<AudioClip> _ours = new HashSet<AudioClip>();
        private static readonly Dictionary<AudioSource, AudioClip> _original = new Dictionary<AudioSource, AudioClip>();
        private static readonly Dictionary<string, Role> _roles = new Dictionary<string, Role>(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<AudioClip> _recent = new Queue<AudioClip>();
        private static string _loaded;
        private static AudioSource _preview;
        private static float _nextPoll;

        // ---------------------------------------------------------------- start

        public static void Install()
        {
            Folder = Path.Combine(BepInEx.Paths.GameRootPath, "VRoid Voices");
            RefreshPacks();
            ReadRoles(Plugin.VoiceSounds.Value);
            var harmony = new Harmony("vroid.climber.voices");
            int hooked = 0;
            void Hook(string prefix, string method, params Type[] args)
            {
                try
                {
                    var target = typeof(AudioSource).GetMethod(method, args);
                    if (target == null) return;
                    harmony.Patch(target, new HarmonyMethod(typeof(Voices).GetMethod(prefix, BindingFlags.NonPublic | BindingFlags.Static)));
                    hooked++;
                }
                catch (Exception e) { Plugin.Log.LogWarning("Cannot listen to AudioSource." + method + ": " + e.Message); }
            }
            Hook(nameof(BeforeOneShot), "PlayOneShot", typeof(AudioClip));
            Hook(nameof(BeforeOneShot), "PlayOneShot", typeof(AudioClip), typeof(float));
            Hook(nameof(BeforeAtPoint), "PlayClipAtPoint", typeof(AudioClip), typeof(Vector3));
            Hook(nameof(BeforeAtPoint), "PlayClipAtPoint", typeof(AudioClip), typeof(Vector3), typeof(float));
            Hook(nameof(BeforePlay), "Play");
            Hook(nameof(BeforePlay), "Play", typeof(ulong));
            Hook(nameof(BeforePlay), "PlayDelayed", typeof(float));
            Hook(nameof(BeforePlay), "PlayScheduled", typeof(double));
            if (hooked == 0) Problem = "The game's sounds could not be reached, so the voice cannot be replaced.";
        }

        public static void RefreshPacks()
        {
            Packs.Clear();
            try
            {
                Directory.CreateDirectory(Folder);
                Packs.AddRange(Directory.GetDirectories(Folder).Where(d => Directory.GetFiles(d, "*.wav").Length > 0).Select(Path.GetFileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception e) { Plugin.Log.LogWarning("Cannot read the voice folder: " + e.Message); }
        }

        // ---------------------------------------------------------------- hooks

        private static void BeforeOneShot(AudioSource __instance, ref AudioClip __0) { __0 = Swap(__0, __instance, __instance != null && __instance.loop && __instance.clip == __0); }
        private static void BeforeAtPoint(ref AudioClip __0) { __0 = Swap(__0, null, false); }
        private static void BeforePlay(AudioSource __instance) { if (__instance != null) SwapSource(__instance); }

        /// <returns>True when the source now holds another clip than before.</returns>
        private static bool SwapSource(AudioSource s)
        {
            var now = s.clip;
            if (now == null || s == _preview) return false;
            var original = now;
            // The game may play the same source again without setting its clip anew.
            if (_ours.Contains(now) && !_original.TryGetValue(s, out original)) return false;
            var use = Swap(original, s, s.loop);
            if (use == now) return false;
            if (use == original) _original.Remove(s); else _original[s] = original;
            s.clip = use;
            return true;
        }

        private static AudioClip Swap(AudioClip clip, AudioSource source, bool loop)
        {
            try
            {
                if (clip == null || source != null && source == _preview || _ours.Contains(clip)) return clip;
                string name = Group(clip.name);
                if (!Sounds.TryGetValue(name, out var h))
                {
                    if (Sounds.Count > 500) return clip;
                    string path = source != null ? ClimberRig.PathOf(source.transform) : "";
                    Sounds[name] = h = new Heard { Name = name, Source = path, Length = clip.length, Guess = loop ? Role.NotVoice : Guess(clip.name, path, clip.length) };
                    NewSounds++;
                }
                h.Count++; h.Last = Time.unscaledTime;
                if (_loaded == null) return clip;
                var role = RoleOf(h);
                if (role == Role.NotVoice) return clip;
                if (role == Role.Mute) return Silence;
                return Pick(role, clip.length) ?? clip;
            }
            catch (Exception e)
            {
                // Sound must never break the game.
                if (Problem == null) Plugin.Log.LogError(e);
                Problem = "Voice error: " + e.Message;
                return clip;
            }
        }

        /// <summary>Four times a second: sounds that Unity started by itself, and the chosen pack.</summary>
        public static void Tick()
        {
            LoadPack();
            if (Time.unscaledTime < _nextPoll) return;
            _nextPoll = Time.unscaledTime + 0.25f;
            foreach (var gone in _original.Keys.Where(k => k == null).ToList()) _original.Remove(gone);
            foreach (var s in UnityEngine.Object.FindObjectsOfType<AudioSource>())
                if (s.isPlaying && s.clip != null && !_ours.Contains(s.clip) && s.time < 0.3f && SwapSource(s)) s.Play();
        }

        // ---------------------------------------------------------------- which sounds are the voice

        /// <summary>grunt_01, Grunt 2 and grunt-03 (1) are all "grunt".</summary>
        public static string Group(string clip)
        {
            string g = Regex.Replace(clip, @"([\s_\-.(]*\d+\)?)+$", "").Trim();
            return (g.Length > 0 ? g : clip).Replace('=', '-').Replace(';', ',');
        }

        private static string[] Tokens(string s) => Regex.Replace(s, @"(?<=[a-z])(?=[A-Z])|[^A-Za-z]+", " ").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        private static readonly string[] FallWords = { "scream", "screaming", "yell", "shout", "falling", "aaah", "aah", "argh" };
        private static readonly string[] PainWords = { "pain", "hurt", "ouch", "oof", "ow", "injured" };
        private static readonly string[] ReliefWords = { "sigh", "breath", "breaths", "breathe", "breathing", "pant", "panting", "gasp", "exhale", "inhale", "relief" };
        private static readonly string[] StrainWords = { "strain", "straining", "struggle", "struggling" };
        private static readonly string[] EffortWords = { "grunt", "grunts", "grunting", "effort", "efforts", "exert", "exertion", "groan", "groans", "moan", "hmph", "huh", "ugh", "voice", "voices", "vocal", "vocals", "vox", "vo", "mouth" };

        public static Role Guess(string clip, string source, float length)
        {
            Role By(string[] t)
            {
                if (t.Any(FallWords.Contains)) return Role.Fall;
                if (t.Any(PainWords.Contains)) return Role.Pain;
                if (t.Any(ReliefWords.Contains)) return Role.Relief;
                if (t.Any(StrainWords.Contains)) return Role.Strain;
                return t.Any(EffortWords.Contains) ? length > 1.3f ? Role.Strain : Role.Effort : Role.NotVoice;
            }
            // Wind and creatures also scream and breathe, but not for longer than a person can.
            if (length > 8) return Role.NotVoice;
            var role = By(Tokens(clip));
            if (role != Role.NotVoice) return role;
            // "Climber/Voice" playing "take 7": the object says what it is.
            string own = source.Substring(source.LastIndexOf('/') + 1);
            return By(Tokens(own));
        }

        public static Role RoleOf(Heard h) => _roles.TryGetValue(h.Name, out var r) ? r : h.Guess;

        public static void SetRole(Heard h, Role r)
        {
            _roles[h.Name] = r;
            Plugin.VoiceSounds.Value = string.Join("; ", _roles.Select(x => x.Key + "=" + x.Value).ToArray());
        }

        private static void ReadRoles(string text)
        {
            _roles.Clear();
            foreach (string part in (text ?? "").Split(';'))
            {
                int eq = part.LastIndexOf('=');
                if (eq < 1) continue;
                string value = part.Substring(eq + 1).Trim();
                foreach (Role r in Enum.GetValues(typeof(Role))) if (r.ToString().Equals(value, StringComparison.OrdinalIgnoreCase)) _roles[part.Substring(0, eq).Trim()] = r;
            }
        }

        // ---------------------------------------------------------------- packs

        private static AudioClip _silence;
        private static AudioClip Silence
        {
            get
            {
                if (_silence == null)
                {
                    _silence = AudioClip.Create("VRoidClimber silence", 2205, 1, 22050, false);
                    _silence.hideFlags = HideFlags.HideAndDontSave;
                    _silence.SetData(new float[2205], 0);
                    _ours.Add(_silence);
                }
                return _silence;
            }
        }

        private static AudioClip Pick(Role role, float length)
        {
            // A small pack may lack a kind: use the closest one.
            Role[] order;
            switch (role)
            {
                case Role.Strain: order = new[] { Role.Strain, Role.Effort, Role.Pain }; break;
                case Role.Pain: order = new[] { Role.Pain, Role.Effort, Role.Strain }; break;
                case Role.Fall: order = new[] { Role.Fall, Role.Pain, Role.Strain, Role.Effort }; break;
                case Role.Relief: order = new[] { Role.Relief, Role.Effort }; break;
                default: order = new[] { Role.Effort, Role.Strain, Role.Pain }; break;
            }
            var list = order.Select(r => _pack.TryGetValue(r, out var l) ? l : null).FirstOrDefault(l => l != null && l.Count > 0);
            if (list == null) return null;
            // Prefer takes about as long as the original, and none that was just heard.
            var near = list.OrderBy(s => Mathf.Abs(Mathf.Log(s.Length / Mathf.Max(0.05f, length)))).Take(Mathf.Max(8, list.Count / 2)).ToList();
            var last = _recent.Reverse().Take(Mathf.Min(3, near.Count / 2)).ToList();
            var fresh = near.Where(s => !last.Contains(s.Clip)).ToList();
            var clip = fresh[UnityEngine.Random.Range(0, fresh.Count)].Clip;
            _recent.Enqueue(clip);
            while (_recent.Count > 3) _recent.Dequeue();
            return clip;
        }

        private static void LoadPack()
        {
            string want = Plugin.VoicePack.Value;
            string key = want.Length == 0 ? null : want + "|" + Plugin.VoiceVolume.Value.ToString("0.00") + "|" + Plugin.VoicePitch.Value.ToString("0.00");
            // Wait until a slider has come to rest.
            if (key == _loaded || GUIUtility.hotControl != 0) return;
            // Put the game's own clips back before ours go away.
            foreach (var o in _original) if (o.Key != null && _ours.Contains(o.Key.clip)) { o.Key.Stop(); o.Key.clip = o.Value; }
            _original.Clear();
            if (_preview != null) _preview.Stop();
            foreach (var c in _ours) if (c != null && c != _silence) UnityEngine.Object.Destroy(c);
            _ours.Clear();
            if (_silence != null) _ours.Add(_silence);
            _pack.Clear(); _recent.Clear();
            _loaded = key;
            if (key == null) return;
            string dir = Path.Combine(Folder, want);
            int n = 0;
            if (Directory.Exists(dir))
                foreach (string f in Directory.GetFiles(dir, "*.wav").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    try
                    {
                        string first = Tokens(Path.GetFileNameWithoutExtension(f)).FirstOrDefault() ?? "";
                        var role = Role.Effort;
                        foreach (Role r in Enum.GetValues(typeof(Role))) if (r != Role.NotVoice && r != Role.Mute && first == r.ToString().ToLowerInvariant()) role = r;
                        var wav = Wav.Read(File.ReadAllBytes(f));
                        float loud = Plugin.VoiceVolume.Value;
                        for (int i = 0; i < wav.Samples.Length; i++)
                        {
                            float x = wav.Samples[i] * loud;
                            // Louder than full volume: round the peaks off instead of cutting them.
                            float a = Mathf.Abs(x);
                            wav.Samples[i] = a <= 0.7f ? x : Mathf.Sign(x) * (0.7f + 0.3f * (float)Math.Tanh((a - 0.7f) / 0.3f));
                        }
                        int rate = Mathf.Clamp(Mathf.RoundToInt(wav.Rate * Plugin.VoicePitch.Value), 4000, 96000);
                        var clip = AudioClip.Create("VRoid voice " + Path.GetFileNameWithoutExtension(f), wav.Samples.Length / wav.Channels, wav.Channels, rate, false);
                        clip.hideFlags = HideFlags.HideAndDontSave;
                        clip.SetData(wav.Samples, 0);
                        _ours.Add(clip);
                        if (!_pack.TryGetValue(role, out var list)) _pack[role] = list = new List<Sound>();
                        list.Add(new Sound { Clip = clip, Length = clip.length });
                        n++;
                    }
                    catch (Exception e) { Plugin.Log.LogWarning(Path.GetFileName(f) + ": " + e.Message); }
            Plugin.Log.LogInfo("Voice pack '" + want + "': " + n + " sounds (" + string.Join(", ", _pack.Select(p => p.Value.Count + " " + p.Key).ToArray()) + ")");
            if (n == 0) { Problem = "The voice pack '" + want + "' has no usable .wav files."; _loaded = key; }
            else if (Problem != null && Problem.StartsWith("The voice pack")) Problem = null;
        }

        private static int _previewStep;

        /// <summary>Lets the player hear the pack in the menu: efforts mostly, then the other kinds in turn.</summary>
        public static void Preview(GameObject host)
        {
            LoadPack();
            if (_pack.Count == 0) return;
            if (_preview == null)
            {
                _preview = host.AddComponent<AudioSource>();
                _preview.spatialBlend = 0; _preview.ignoreListenerPause = true; _preview.playOnAwake = false;
            }
            var roles = new[] { Role.Effort, Role.Strain, Role.Effort, Role.Pain, Role.Effort, Role.Fall, Role.Relief }.Where(_pack.ContainsKey).ToArray();
            var role = roles.Length > 0 ? roles[_previewStep++ % roles.Length] : _pack.Keys.First();
            _preview.Stop();
            _preview.clip = Pick(role, _pack[role][UnityEngine.Random.Range(0, _pack[role].Count)].Length);
            _preview.Play();
        }

        public static string Credit(string pack)
        {
            try { string f = Path.Combine(Path.Combine(Folder, pack), "credits.txt"); return File.Exists(f) ? File.ReadAllLines(f).FirstOrDefault() ?? "" : ""; }
            catch (Exception) { return ""; }
        }

        public static string Report()
        {
            var b = new StringBuilder().AppendLine().AppendLine("Sounds heard so far:");
            foreach (var h in Sounds.Values.OrderBy(h => h.Name)) b.AppendLine("  " + h.Name + "  (" + RoleOf(h) + ", " + h.Length.ToString("0.0") + " s, from " + (h.Source.Length > 0 ? h.Source : "a point in the level") + ")");
            foreach (string engine in OtherEngines()) b.AppendLine("  The game also uses " + engine + ", whose sounds cannot be replaced.");
            return b.ToString();
        }

        /// <summary>Games may play sound through another engine that never passes Unity's own.</summary>
        public static IEnumerable<string> OtherEngines()
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = a.GetName().Name;
                if (n.StartsWith("FMODUnity", StringComparison.OrdinalIgnoreCase)) yield return "FMOD";
                else if (n.StartsWith("AK.Wwise", StringComparison.OrdinalIgnoreCase)) yield return "Wwise";
            }
        }
    }

    /// <summary>Uncompressed .wav files: 8, 16, 24 or 32 bit.</summary>
    internal sealed class Wav
    {
        public float[] Samples;
        public int Channels, Rate;

        public static Wav Read(byte[] d)
        {
            if (d.Length < 44 || Encoding.ASCII.GetString(d, 0, 4) != "RIFF" || Encoding.ASCII.GetString(d, 8, 4) != "WAVE") throw new InvalidDataException("not a .wav file");
            var w = new Wav();
            int format = 0, bits = 0;
            for (long at = 12; at + 8 <= d.Length;)
            {
                string id = Encoding.ASCII.GetString(d, (int)at, 4);
                long size = BitConverter.ToUInt32(d, (int)at + 4);
                int p = (int)at + 8;
                size = Math.Min(size, d.Length - p);
                if (id == "fmt " && size >= 16)
                {
                    format = BitConverter.ToUInt16(d, p); w.Channels = BitConverter.ToUInt16(d, p + 2); w.Rate = BitConverter.ToInt32(d, p + 4); bits = BitConverter.ToUInt16(d, p + 14);
                    if (format == 0xFFFE && size >= 26) format = BitConverter.ToUInt16(d, p + 24);
                }
                else if (id == "data")
                {
                    int b = bits / 8;
                    if (w.Channels < 1 || w.Channels > 8 || w.Rate < 1000 || !(format == 1 && b >= 1 && b <= 4 || format == 3 && b == 4)) throw new InvalidDataException("only uncompressed .wav files can be used");
                    int n = (int)(size / b / w.Channels) * w.Channels;
                    if (n == 0) throw new InvalidDataException("the file is empty");
                    w.Samples = new float[n];
                    for (int i = 0; i < n; i++, p += b)
                        w.Samples[i] = format == 3 ? BitConverter.ToSingle(d, p)
                            : b == 1 ? (d[p] - 128) / 128f
                            : b == 2 ? BitConverter.ToInt16(d, p) / 32768f
                            : b == 3 ? ((d[p] << 8 | d[p + 1] << 16 | d[p + 2] << 24) >> 8) / 8388608f
                            : BitConverter.ToInt32(d, p) / 2147483648f;
                    return w;
                }
                at = p + size + (size & 1);
            }
            throw new InvalidDataException("no sound data found");
        }
    }
}
