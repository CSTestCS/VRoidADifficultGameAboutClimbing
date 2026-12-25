using System;
using System.IO;
using System.Text;

namespace VRoidClimber
{
    /// <summary>Reads the binary glTF container that every .vrm file is.</summary>
    internal sealed class GlbFile
    {
        public readonly Json Root;
        private readonly byte[] _data;
        private readonly int _bin;
        private readonly int _binLength;

        public GlbFile(string path)
        {
            _data = File.ReadAllBytes(path);
            if (_data.Length < 20 || BitConverter.ToUInt32(_data, 0) != 0x46546C67)
                throw new InvalidDataException("This is not a VRM file (it may be renamed or damaged).");
            if (BitConverter.ToUInt32(_data, 4) != 2)
                throw new InvalidDataException("Unsupported glTF version.");

            int p = 12;
            string json = null;
            while (p + 8 <= _data.Length)
            {
                int length = BitConverter.ToInt32(_data, p);
                uint type = BitConverter.ToUInt32(_data, p + 4);
                p += 8;
                if (length < 0 || length > _data.Length - p)
                    throw new InvalidDataException("The VRM file is cut short. Try exporting it again.");
                if (type == 0x4E4F534A && json == null) json = Encoding.UTF8.GetString(_data, p, length);
                else if (type == 0x004E4942 && _binLength == 0) { _bin = p; _binLength = length; }
                p += (length + 3) & ~3;
            }
            if (json == null) throw new InvalidDataException("The VRM file has no scene description.");
            Root = Json.Parse(json);

            foreach (var e in Root["extensionsRequired"].Items)
            {
                string n = e.Str();
                if (n == "KHR_draco_mesh_compression" || n == "EXT_meshopt_compression" || n == "KHR_texture_basisu")
                    throw new InvalidDataException("This VRM uses compression (" + n + "). Export it from VRoid Studio without compression.");
            }
        }

        private int ViewStart(Json view, int bytesNeeded)
        {
            int offset = view["byteOffset"].Int(0);
            if (view["buffer"].Int(0) != 0 || offset < 0 || bytesNeeded < 0 || (long)offset + bytesNeeded > _binLength)
                throw new InvalidDataException("The VRM file points outside its own data.");
            return _bin + offset;
        }

        public byte[] ReadView(int index)
        {
            var view = Root["bufferViews"][index];
            int length = view["byteLength"].Int(0);
            var result = new byte[length];
            Buffer.BlockCopy(_data, ViewStart(view, length), result, 0, length);
            return result;
        }

        private static int SizeOf(int componentType)
        {
            switch (componentType)
            {
                case 5120: case 5121: return 1;
                case 5122: case 5123: return 2;
                case 5125: case 5126: return 4;
            }
            throw new InvalidDataException("Unknown vertex data type " + componentType);
        }

        private static int Components(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1;
                case "VEC2": return 2;
                case "VEC3": return 3;
                case "VEC4": case "MAT2": return 4;
                case "MAT3": return 9;
                case "MAT4": return 16;
            }
            throw new InvalidDataException("Unknown vertex layout " + type);
        }

        private double Component(int at, int type, bool normalized)
        {
            switch (type)
            {
                case 5120: { double v = (sbyte)_data[at]; return normalized ? Math.Max(v / 127, -1) : v; }
                case 5121: return normalized ? _data[at] / 255.0 : _data[at];
                case 5122: { double v = BitConverter.ToInt16(_data, at); return normalized ? Math.Max(v / 32767, -1) : v; }
                case 5123: { double v = BitConverter.ToUInt16(_data, at); return normalized ? v / 65535 : v; }
                case 5125: return BitConverter.ToUInt32(_data, at);
                default: return BitConverter.ToSingle(_data, at);
            }
        }

        private double[] Raw(int index, out int components)
        {
            var a = Root["accessors"][index];
            if (!a.Exists) throw new InvalidDataException("Missing vertex data " + index);
            int type = a["componentType"].Int();
            int size = SizeOf(type);
            components = Components(a["type"].Str());
            int count = a["count"].Int(0);
            bool norm = a["normalized"].Bool();
            var result = new double[checked(count * components)];

            if (a["bufferView"].Exists && count > 0)
            {
                var view = Root["bufferViews"][a["bufferView"].Int()];
                int stride = view["byteStride"].Int(0);
                if (stride <= 0) stride = size * components;
                int offset = a["byteOffset"].Int(0);
                if (offset < 0) throw new InvalidDataException("Bad vertex data offset.");
                int start = ViewStart(view, checked(offset + stride * (count - 1) + size * components)) + offset;
                for (int i = 0; i < count; i++)
                    for (int c = 0; c < components; c++)
                        result[i * components + c] = Component(start + i * stride + c * size, type, norm);
            }

            var sparse = a["sparse"];
            if (sparse.Exists)
            {
                int n = sparse["count"].Int(0);
                int it = sparse["indices"]["componentType"].Int();
                int isize = SizeOf(it);
                int io = sparse["indices"]["byteOffset"].Int(0), vo = sparse["values"]["byteOffset"].Int(0);
                int ip = ViewStart(Root["bufferViews"][sparse["indices"]["bufferView"].Int()], checked(io + n * isize)) + io;
                int vp = ViewStart(Root["bufferViews"][sparse["values"]["bufferView"].Int()], checked(vo + n * size * components)) + vo;
                for (int i = 0; i < n; i++)
                {
                    int target = (int)Component(ip + i * isize, it, false);
                    if (target < 0 || target >= count) throw new InvalidDataException("Bad sparse vertex index.");
                    for (int c = 0; c < components; c++)
                        result[target * components + c] = Component(vp + (i * components + c) * size, type, norm);
                }
            }
            return result;
        }

        public float[] Floats(int accessor, int expectedComponents)
        {
            var raw = Raw(accessor, out int c);
            if (c != expectedComponents) throw new InvalidDataException("Unexpected vertex layout.");
            return Array.ConvertAll(raw, v => (float)v);
        }

        public int[] Ints(int accessor)
        {
            return Array.ConvertAll(Raw(accessor, out _), v => (int)v);
        }
    }
}
