// ArchivSector-OD's burning engine (MIT, (c) 2026 ArchivSect1986) is written for .NET 10. This fills in what
// .NET Framework 4.8 doesn't have, so its files can be used here nearly as they are.
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}

namespace ArchivSector_OD.Burning
{
    // .NET 10 helpers the engine uses, written out for .NET Framework 4.8.
    internal static class Compat
    {
        public static double Clamp(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }
        public static long Clamp(long v, long lo, long hi) { return v < lo ? lo : v > hi ? hi : v; }
        public static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

        // one command-line argument, quoted the way Windows programs read them
        public static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            var sb = new System.Text.StringBuilder("\"");
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', slashes); sb.Append(c); }
                slashes = 0;
            }
            sb.Append('\\', slashes * 2);
            return sb.Append('"').ToString();
        }

        public static bool Contains(this string s, string value, System.StringComparison how) { return s.IndexOf(value, how) >= 0; }

        public static Bytes AsSpan(this byte[] a) { return new Bytes(a, 0, a.Length); }
        public static Bytes AsSpan(this byte[] a, int start, int length) { return new Bytes(a, start, length); }
    }

    // A piece of a byte array, standing in for Span<byte> where the engine compares sectors or copies a piece out.
    internal struct Bytes
    {
        readonly byte[] _a;
        readonly int _start, _length;
        public Bytes(byte[] a, int start, int length)
        {
            if (start < 0 || length < 0 || start + length > a.Length) throw new System.ArgumentOutOfRangeException(nameof(length));
            _a = a; _start = start; _length = length;
        }

        public unsafe bool SequenceEqual(Bytes o)
        {
            if (_length != o._length) return false;
            if (_length == 0) return true;
            fixed (byte* p0 = &_a[_start], q0 = &o._a[o._start])
            {
                int i = 0;
                for (; i + 8 <= _length; i += 8) if (*(ulong*)(p0 + i) != *(ulong*)(q0 + i)) return false;
                for (; i < _length; i++) if (p0[i] != q0[i]) return false;
            }
            return true;
        }

        public byte[] ToArray() { var b = new byte[_length]; System.Buffer.BlockCopy(_a, _start, b, 0, _length); return b; }
    }
}
