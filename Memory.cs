// Memory.cs - fail-safe reads and writes of the game's memory, and the byte pattern search.
//
// Every read goes through ReadProcessMemory on this process, so a bad pointer gives "not readable" instead of a crash.
// Every write first checks that the whole range is committed, writable memory. No game function is called from here.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AttacksWound
{
    internal static unsafe class Mem
    {
        [DllImport("kernel32.dll")]
        private static extern int ReadProcessMemory(nint process, nint address, void* buffer, nint size, out nint done);

        [DllImport("kernel32.dll")]
        private static extern int WriteProcessMemory(nint process, nint address, void* buffer, nint size, out nint done);

        [DllImport("kernel32.dll")]
        private static extern nuint VirtualQuery(nint address, out Region info, nuint length);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Region
        {
            public nint Base, AllocationBase;
            public uint AllocationProtect;
            public ushort PartitionId;
            public nint Size;
            public uint State, Protect, Type;
        }

        private const nint Self = -1;               // the pseudo handle of this process
        private const uint Committed = 0x1000;
        private const uint GuardOrNoAccess = 0x101;
        private const uint CanWrite = 0x04 | 0x08 | 0x40 | 0x80;
        private const uint CanRead = CanWrite | 0x02 | 0x20;

        public static bool Plausible(long p) => p >= 0x10000 && p < 0x7FFF_FFFF_0000;

        public static bool TryRead<T>(long address, out T value) where T : unmanaged
        {
            value = default;
            if (!Plausible(address)) return false;
            T v;
            if (ReadProcessMemory(Self, (nint)address, &v, sizeof(T), out nint done) == 0 || done != sizeof(T)) return false;
            value = v;
            return true;
        }

        /// <summary>The value, or 0 when the address is not readable.</summary>
        public static T Read<T>(long address) where T : unmanaged => TryRead(address, out T v) ? v : default;

        public static bool TryReadBytes(long address, byte[] into)
        {
            if (!Plausible(address) || into.Length == 0) return false;
            fixed (byte* p = into)
                return ReadProcessMemory(Self, (nint)address, p, into.Length, out nint done) != 0 && done == into.Length;
        }

        /// <summary>The bytes, or null when one of them is not readable.</summary>
        public static byte[] ReadBytes(long address, int count)
        {
            if (count <= 0 || count > 0x10000) return null;
            var b = new byte[count];
            return TryReadBytes(address, b) ? b : null;
        }

        public static bool Readable(long address, int count)
        {
            if (count <= 0 || count > 0x400 || !Plausible(address)) return false;
            byte* b = stackalloc byte[count];
            return ReadProcessMemory(Self, (nint)address, b, count, out nint done) != 0 && done == count;
        }

        /// <summary>True when the whole range is committed, writable memory.</summary>
        public static bool Writable(long address, int count)
        {
            if (count <= 0 || !Plausible(address)) return false;
            long at = address, end = address + count;
            while (at < end)
            {
                if (!Query(at, out var r) || r.State != Committed || (r.Protect & GuardOrNoAccess) != 0 || (r.Protect & CanWrite) == 0) return false;
                long next = (long)r.Base + (long)r.Size;
                if (next <= at) return false;
                at = next;
            }
            return true;
        }

        /// <summary>Writes one value and reads it back. False when the memory is not writable or the value did not stay.</summary>
        public static bool TryWrite<T>(long address, T value) where T : unmanaged, IEquatable<T>
        {
            if (!Writable(address, sizeof(T))) return false;
            T v = value;
            if (WriteProcessMemory(Self, (nint)address, &v, sizeof(T), out nint done) == 0 || done != sizeof(T)) return false;
            return TryRead(address, out T back) && back.Equals(value);
        }

        /// <summary>Clears one bit with a single atomic instruction, so a change made by the game at the same moment is not lost.</summary>
        public static bool TryClearBit(long address, int bit)
        {
            if (bit < 0 || bit > 31 || (address & 3) != 0 || !TryRead(address, out uint _) || !Writable(address, 4)) return false;
            Interlocked.And(ref *(int*)address, ~(1 << bit));
            return TryRead(address, out uint back) && (back & (1u << bit)) == 0;
        }

        /// <summary>A zero-terminated text of at most max bytes, or null.</summary>
        public static string ReadText(long address, int max)
        {
            var text = new byte[max];
            var part = new byte[16];
            for (int got = 0; got < max; got += part.Length)
            {
                if (!TryReadBytes(address + got, part)) return null;
                int end = Array.IndexOf(part, (byte)0);
                int take = Math.Min(end < 0 ? part.Length : end, max - got);
                Array.Copy(part, 0, text, got, take);
                if (end >= 0) return Encoding.UTF8.GetString(text, 0, got + take);
            }
            return null;    // no end within max: not a text this plugin knows
        }

        internal static bool Query(long address, out Region region) => VirtualQuery((nint)address, out region, (nuint)sizeof(Region)) != 0;

        internal static bool IsReadable(in Region r) => r.State == Committed && (r.Protect & GuardOrNoAccess) == 0 && (r.Protect & CanRead) != 0;

        public static string Hex(byte[] b) => b == null ? "not readable" : BitConverter.ToString(b).Replace('-', ' ');
    }

    /// <summary>A byte pattern such as "48 8B ?? 05" ("??" or "?" = any byte).</summary>
    internal sealed class BytePattern
    {
        private readonly byte[] _bytes;
        private readonly bool[] _fixed;
        private readonly int _runAt, _runLength;    // the longest run of fixed bytes: only this is searched for

        public int Length => _bytes.Length;

        public BytePattern(string text)
        {
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            _bytes = new byte[parts.Length];
            _fixed = new bool[parts.Length];
            int run = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i][0] == '?') { run = 0; continue; }
                _bytes[i] = Convert.ToByte(parts[i], 16);
                _fixed[i] = true;
                if (++run > _runLength) { _runLength = run; _runAt = i - run + 1; }
            }
            if (_runLength == 0) throw new ArgumentException("a pattern needs a fixed byte");
        }

        public bool Matches(ReadOnlySpan<byte> data, int at)
        {
            if (at < 0 || at + _bytes.Length > data.Length) return false;
            for (int i = 0; i < _bytes.Length; i++)
                if (_fixed[i] && data[at + i] != _bytes[i]) return false;
            return true;
        }

        /// <summary>Adds the places of the matches (base + offset) until there are max of them.</summary>
        public void Find(ReadOnlySpan<byte> data, long baseAddress, int max, List<long> found)
        {
            var run = new ReadOnlySpan<byte>(_bytes, _runAt, _runLength);
            for (int from = 0; from < data.Length && found.Count < max;)
            {
                int hit = data.Slice(from).IndexOf(run);
                if (hit < 0) return;
                int start = from + hit - _runAt;
                if (Matches(data, start)) found.Add(baseAddress + start);
                from += hit + 1;
            }
        }
    }

    /// <summary>The game's executable in memory: its build stamp and its code sections.</summary>
    internal sealed unsafe class GameImage
    {
        public readonly long Base;
        public readonly uint Size, Stamp;
        private readonly List<(long From, long To)> _code = new();

        public GameImage(long moduleBase)
        {
            Base = moduleBase;
            if (moduleBase == 0 || !Mem.TryRead(moduleBase + 0x3C, out int pe) || pe <= 0 || pe > 0x1000) return;
            long header = moduleBase + pe;
            if (!Mem.TryRead(header, out uint magic) || magic != 0x4550) return;
            Stamp = Mem.Read<uint>(header + 8);
            Size = Mem.Read<uint>(header + 0x50);
            int sections = Mem.Read<ushort>(header + 6);
            long table = header + 0x18 + Mem.Read<ushort>(header + 0x14);
            for (int i = 0; i < Math.Min(sections, 64); i++)
            {
                long s = table + i * 40L;
                uint size = Mem.Read<uint>(s + 8), rva = Mem.Read<uint>(s + 12), flags = Mem.Read<uint>(s + 36);
                if ((flags & 0x20000000) == 0 || size == 0 || rva == 0 || rva >= Size) continue;
                _code.Add((moduleBase + rva, moduleBase + Math.Min(Size, (long)rva + size)));
            }
        }

        public bool Contains(long address) => address >= Base && address < Base + Size;

        /// <summary>The matches inside the code sections, at most max. Only readable memory is looked at.</summary>
        public List<long> Find(BytePattern pattern, int max)
        {
            var found = new List<long>();
            foreach (var (from, to) in _code)
            {
                long runStart = -1, at = from;
                while (at < to && found.Count < max)
                {
                    bool known = Mem.Query(at, out var r);
                    long end = known ? Math.Min(to, (long)r.Base + (long)r.Size) : to;
                    if (end <= at) break;
                    if (known && Mem.IsReadable(r)) { if (runStart < 0) runStart = at; }
                    else if (runStart >= 0) { FindIn(runStart, at, pattern, max, found); runStart = -1; }
                    at = end;
                }
                if (runStart >= 0) FindIn(runStart, at, pattern, max, found);
            }
            return found;
        }

        private static void FindIn(long from, long to, BytePattern pattern, int max, List<long> found)
        {
            if (to - from < pattern.Length || to - from > int.MaxValue) return;
            pattern.Find(new ReadOnlySpan<byte>((void*)from, (int)(to - from)), from, max, found);
        }
    }
}
