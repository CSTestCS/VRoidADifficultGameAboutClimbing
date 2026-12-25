using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VRoidClimber
{
    /// <summary>Tiny read-only JSON value. Missing members give a Null value instead of throwing.</summary>
    internal sealed class Json
    {
        private static readonly Json NullValue = new Json(null);
        private readonly object _v;
        private Json(object v) { _v = v; }

        public bool Exists => _v != null;
        public Json this[string key] => _v is Dictionary<string, Json> d && d.TryGetValue(key, out var r) ? r : NullValue;
        public Json this[int i] => _v is List<Json> l && i >= 0 && i < l.Count ? l[i] : NullValue;
        public int Count => _v is List<Json> l ? l.Count : 0;
        public IEnumerable<Json> Items => _v as List<Json> ?? new List<Json>();
        public IEnumerable<KeyValuePair<string, Json>> Members => _v as Dictionary<string, Json> ?? new Dictionary<string, Json>();
        public float Float(float fallback = 0) => _v is double d ? (float)d : fallback;
        public int Int(int fallback = -1) => _v is double d ? (int)d : fallback;
        public bool Bool(bool fallback = false) => _v is bool b ? b : fallback;
        public string Str(string fallback = "") => _v as string ?? fallback;

        public static Json Parse(string text)
        {
            int p = 0;
            return Value(text, ref p, 0);
        }

        private static void Skip(string s, ref int p)
        {
            while (p < s.Length && (s[p] <= ' ' || s[p] == '\uFEFF')) p++;
        }

        private static char Peek(string s, int p)
        {
            if (p >= s.Length) throw new FormatException("The file's JSON section is cut short.");
            return s[p];
        }

        private static Json Value(string s, ref int p, int depth)
        {
            if (depth > 200) throw new FormatException("JSON nested too deeply.");
            Skip(s, ref p);
            char c = Peek(s, p);
            if (c == '{')
            {
                var d = new Dictionary<string, Json>();
                p++; Skip(s, ref p);
                if (Peek(s, p) == '}') { p++; return new Json(d); }
                while (true)
                {
                    Skip(s, ref p);
                    string k = String(s, ref p);
                    Skip(s, ref p);
                    if (Peek(s, p) != ':') throw new FormatException("Expected ':' in JSON at " + p);
                    p++;
                    d[k] = Value(s, ref p, depth + 1);
                    Skip(s, ref p);
                    char e = Peek(s, p++);
                    if (e == '}') return new Json(d);
                    if (e != ',') throw new FormatException("Expected ',' in JSON at " + p);
                }
            }
            if (c == '[')
            {
                var l = new List<Json>();
                p++; Skip(s, ref p);
                if (Peek(s, p) == ']') { p++; return new Json(l); }
                while (true)
                {
                    l.Add(Value(s, ref p, depth + 1));
                    Skip(s, ref p);
                    char e = Peek(s, p++);
                    if (e == ']') return new Json(l);
                    if (e != ',') throw new FormatException("Expected ',' in JSON at " + p);
                }
            }
            if (c == '"') return new Json(String(s, ref p));
            int start = p;
            while (p < s.Length && ",]} \t\r\n".IndexOf(s[p]) < 0) p++;
            string word = s.Substring(start, p - start);
            switch (word)
            {
                case "true": return new Json(true);
                case "false": return new Json(false);
                case "null": return NullValue;
            }
            return new Json(double.Parse(word, NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        private static string String(string s, ref int p)
        {
            if (Peek(s, p) != '"') throw new FormatException("Expected a string in JSON at " + p);
            p++;
            var b = new StringBuilder();
            while (true)
            {
                char c = Peek(s, p++);
                if (c == '"') return b.ToString();
                if (c != '\\') { b.Append(c); continue; }
                c = Peek(s, p++);
                switch (c)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (p + 4 > s.Length) throw new FormatException("Bad unicode escape in JSON.");
                        b.Append((char)int.Parse(s.Substring(p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        p += 4;
                        break;
                    default: b.Append(c); break;
                }
            }
        }
    }
}
