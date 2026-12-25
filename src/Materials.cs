using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace VRoidClimber
{
    /// <summary>A material such as "Cloth". Every part made of it follows its values, on every avatar.</summary>
    internal sealed class MaterialDef
    {
        public string Name;
        /// <summary>The built-in material it started from. Built-in ones are based on themselves.</summary>
        public string BasedOn;
        /// <summary>Soaks up water: gets heavy, and floats while submerged.</summary>
        public bool Soaks;
        public float[] Values;
        public bool BuiltIn => Name == BasedOn;
    }

    /// <summary>The shared materials, kept in 'VRoid Avatars/Materials.txt'.</summary>
    internal static class MaterialLibrary
    {
        //                                                          dry: rough metal spec opac | wet: rough metal spec dark opac gravity
        private static readonly KeyValuePair<string, float[]>[] Factory =
        {
            P("Cloth",      1f, 0f, 0f, 1f,         0.5f, 0f, 0.5f, 0.4f, 1f, 3f),
            P("Hair",       1f, 0f, 0f, 1f,         0.25f, 0f, 0.65f, 0.4f, 1f, 3f),
            P("Skin",       1f, 0f, 0f, 1f,         0.3f, 0f, 0.55f, 0.08f, 1f, 1f),
            P("Leather",    0.7f, 0f, 0.4f, 1f,     0.2f, 0f, 0.6f, 0.2f, 1f, 1.5f),
            P("Plastic",    0.4f, 0f, 0.5f, 1f,     0.1f, 0f, 0.6f, 0.05f, 1f, 1f),
            P("Metal",      0.35f, 0.9f, 0.5f, 1f,  0.1f, 0.9f, 0.6f, 0.05f, 1f, 1f),
            P("Unaffected", 1f, 0f, 0f, 1f,         1f, 0f, 0f, 0f, 1f, 1f),
        };
        private static KeyValuePair<string, float[]> P(string n, params float[] v) => new KeyValuePair<string, float[]>(n, v);

        public static readonly List<MaterialDef> All = new List<MaterialDef>();
        /// <summary>Goes up with every change, so parts know when to refresh.</summary>
        public static int Version;
        private static string _file;
        private static DateTime _stamp;

        static MaterialLibrary() { FactoryReset(); }

        private static MaterialDef Fresh(string name)
        {
            var f = Factory.First(x => x.Key == name);
            return new MaterialDef { Name = name, BasedOn = name, Values = (float[])f.Value.Clone(), Soaks = name == "Cloth" || name == "Hair" || name == "Leather" };
        }

        private static void FactoryReset() { All.Clear(); All.AddRange(Factory.Select(f => Fresh(f.Key))); Version++; }

        public static MaterialDef Find(string name) => All.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        public static MaterialDef Get(string name) => Find(name) ?? All[0];

        public static void Set(MaterialDef d, Prop p, float v)
        {
            if (float.IsNaN(v)) return;
            d.Values[(int)p] = Mathf.Clamp(v, 0, Surface.Max(p));
            Version++;
        }

        public static void Reset(MaterialDef d)
        {
            var f = Fresh(d.BasedOn);
            d.Values = f.Values; d.Soaks = f.Soaks;
            Version++;
        }

        public static string CleanName(string name) => new string((name ?? "").Where(c => !char.IsControl(c) && "[]=#".IndexOf(c) < 0).ToArray()).Trim();

        public static MaterialDef Add(string name, MaterialDef from, Func<Prop, float> value)
        {
            var d = new MaterialDef { Name = name, BasedOn = from.BasedOn, Soaks = from.Soaks, Values = Enumerable.Range(0, Surface.PropCount).Select(i => value((Prop)i)).ToArray() };
            All.Add(d);
            Version++;
            return d;
        }

        public static void Remove(MaterialDef d) { if (!d.BuiltIn && All.Remove(d)) Version++; }

        // ---------------------------------------------------------------- file

        public static void Open(string file)
        {
            _file = file;
            if (File.Exists(file)) Read(); else Save();
        }

        /// <summary>True when the file was changed outside the game and has been read again.</summary>
        public static bool Check()
        {
            if (_file == null || !File.Exists(_file) || File.GetLastWriteTimeUtc(_file) == _stamp) return false;
            Read();
            return true;
        }

        public static void Save()
        {
            var b = new StringBuilder();
            void Line(string s) { b.Append(s).Append("\r\n"); }
            Line("# Your materials, shared by all avatars. Every part made of a material follows the values here,");
            Line("# except where the part has its own number in '<avatar> - materials.txt'.");
            Line("# Save this file while the game runs and the change shows at once. The F8 menu edits the same values.");
            Line("# To add a material, copy a block, rename it and add a line such as: BasedOn = Cloth");
            Line("#");
            Line("# SoaksUpWater   yes = gets heavy when wet and floats while under water");
            foreach (string s in Surface.Help) Line(s);
            foreach (var d in All)
            {
                Line(""); Line("[" + d.Name + "]");
                if (!d.BuiltIn) Line("BasedOn = " + d.BasedOn);
                Line("SoaksUpWater = " + (d.Soaks ? "yes" : "no"));
                foreach (Prop p in Enum.GetValues(typeof(Prop))) Line(p + " = " + Surface.Number(d.Values[(int)p]));
            }
            try { File.WriteAllText(_file, b.ToString()); _stamp = File.GetLastWriteTimeUtc(_file); }
            catch (Exception e) { Plugin.Log.LogWarning("Cannot save the materials: " + e.Message); }
        }

        private static void Read()
        {
            try
            {
                _stamp = File.GetLastWriteTimeUtc(_file);
                var lines = File.ReadAllLines(_file);
                FactoryReset();
                MaterialDef d = null;
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    void Warn(string why) => Plugin.Log.LogWarning(Path.GetFileName(_file) + ", line " + (i + 1) + ": " + why);
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (line[0] == '[')
                    {
                        string name = CleanName(line);
                        if (name.Length == 0) { d = null; Warn("a material needs a name."); continue; }
                        d = Find(name);
                        if (d == null) { d = Fresh("Cloth"); d.Name = name; All.Add(d); }
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq < 0 || d == null) { Warn("not understood: " + line); continue; }
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    if (key.Equals("BasedOn", StringComparison.OrdinalIgnoreCase))
                    {
                        var f = Factory.FirstOrDefault(x => x.Key.Equals(value, StringComparison.OrdinalIgnoreCase));
                        if (d.BuiltIn || f.Key == null) { Warn("BasedOn must name a built-in material, for a material of your own."); continue; }
                        d.BasedOn = f.Key; Reset(d);
                    }
                    else if (key.Equals("SoaksUpWater", StringComparison.OrdinalIgnoreCase))
                        d.Soaks = value.StartsWith("y", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
                    else if (!Surface.TryProp(key, out var p)) Warn("unknown setting '" + key + "'.");
                    else if (!Surface.TryNumber(value, out float v)) Warn("'" + value + "' is not a number.");
                    else Set(d, p, v);
                }
                Version++;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Cannot read the materials: " + e.Message); }
        }
    }
}
