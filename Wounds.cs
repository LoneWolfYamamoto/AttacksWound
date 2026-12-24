// Wounds.cs - the game's wound data of a monster, the choice of the spot, and the call of the game's own wound function.
//
// A monster has a table of wound spots. Every spot names the (part, hitzone) pairs it belongs to, a group (two spots of one group
// share one wound) and an attach point on the body. The monster's wound control holds up to 16 active wounds. Everything is
// checked by type and size before the call, because the game's function trusts these data. One failed check = no call.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;

namespace AttacksWound
{
    public partial class Plugin
    {
        private enum Outcome { Made, Wait, Never }

        // a monster
        private const int MonsterWounds = 0x1C450;          // the wound control, part of the monster object
        private const int MonsterTuning = 0x89E0, MonsterHealth = 0x7670, HealthMax = 0x60, HealthNow = 0x64, MonsterState = 0x1EA80, MonsterSpotBits = 0x1CEB8, MonsterEffects = 0x8A30;
        private const int MonsterJointIndex = 0x4B0, MonsterJoints = 0x4A8, MonsterMatrix = 0x1D0, MonsterPosition = 0x240;
        // the wound control
        private const int WoundSlots = 0x08, SlotSize = 0x40, SlotCount = 16, SlotTime = 0x08, SlotSpot = 0x30, SlotNumber = 0x34, SlotRefreshed = 0x38;
        private const int WoundRing = 0x408, WoundRingHead = 0x448, WoundRingCount = 0x450, WoundOwner = 0x498, WoundCounter = 0x4A8;
        // the table of wound spots
        private const int TuningTable = 0x108, TableSpots = 0x348, TableScars = 0x388, ArrayCount = 0x08, ArrayCapacity = 0x0C, ArrayData = 0x18;
        private const int SpotSize = 0x180, SpotJoint = 0x08, SpotOffset = 0x10, SpotMode = 0x20, SpotBit = 0x58, SpotParts = 0x68, SpotZones = 0xE8, SpotScar = 0x170, SpotGroup = 0x174;
        private const int PairsPerSpot = 8, PairStep = 0x10, MaxSpots = 255;
        // the player's clutch claw
        private const int PlayerClaw = 0x8918, ClawMonster = 0x18A0, ClawSpot = 0x18B8;

        // places in the executable (compared with what the game's objects hold)
        private const long TuningClass = 0x33E2898, TableClass = 0x33E3280, ArrayClass = 0x2F0EFF8, SpotClass = 0x333C3E0, ScarClass = 0x33E3100;
        private const long TableGetter = 0x1CB7330, SpotUsable = 0x1CB9050, AfterWound = 0x23D430, JointMatrix = 0x2236850;
        private const int SlotTableGetter = 0x958, SlotSpotUsable = 0x4B8, SlotAfterWound = 0x8B0, SlotJointMatrix = 0x120;
        private const long EffectManager = 0x51C5D48;

        // which hunter's PC runs a monster
        private const long Network = 0x51C46B8;
        private const int FirstSession = 0x258, SecondSession = 0x260, SessionData = 0x10, DataOnline = 0xBFF0, DataMember = 0xBFEC;
        private const int MonsterLink = 0x12278, LinkMember = 0x1D6B4;

        // code this file relies on; compared at the start and again before every call
        private static readonly (long Rva, BytePattern Bytes)[] KnownCode =
        {
            (0xAFC770, new("85 D2 0F 88 C1 00 00 00 48 89 5C 24 08 57 48 83 EC 50 45 33 C9 0F 57 D2 8B FA 48 8B D9 E8 AE 00 00 00")),
            (0xAFC840, new("48 89 5C 24 08 48 89 74 24 10 57 48 81 EC 50 01 00 00 8B FA 48 8B D9 E8 D4 FC FF FF")),
            (0xAFC530, new("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 56 41 57 48 83 EC 30")),
            (TableGetter, new("48 8B 81 E0 89 00 00 48 8B 80 08 01 00 00 C3")),
            // the game's answer to "does this PC run the monster?" and the two functions it asks (read by RunsHere)
            (0x1BAFFD0, new("40 53 48 83 EC 20 48 8B D9 33 D2 48 8B 0D D6 46 61 03 E8 39 27 F5 FF 84 C0 74 1D 48 8B 0D C6 46 61 03 33 D2 E8 F7 07 F5 FF 3B 83 B4 D6 01 00 0F 94 C0")),
            (0x1CBB480, new("48 8B 89 78 22 01 00 48 85 C9 0F 85 40 4B EF FF")),
            (0x1B007F0, new("81 FA 80 00 00 00 75 06 8B 91 BC 49 05 00 48 8B 05 B3 3E 6C 03 8B CA 48 8B 84 C8 58 02 00 00 48 85 C0 74 10 48 8B 40 10 48 85 C0 74 07 8B 80 EC BF 00 00 C3")),
            (0x1B02720, new("81 FA 80 00 00 00 75 06 8B 91 BC 49 05 00 83 FA 02 73 60 4C 8B 05 ?? ?? ?? ?? 33 C0 49 8B 88 58 02 00 00 48 85 C9 75 04 8B C8 EB 04 48 8B 49 10 " +
                            "4D 8B 80 60 02 00 00 4D 85 C0 74 04 49 8B 40 10 83 FA 01 75 0F 48 85 C0 74 29 0F B6 80 F0 BF 00 00 22 C2 C3")),
            (0x1CB4060, new("40 53 48 83 EC 20 48 8B 01 8B DA FF 90 58 09 00 00 48 8B 80 60 03 00 00 48 8B 04 D8")),
        };

        private long _makeWound;

        private string StartWounds()
        {
            _makeWound = _at["make a wound"];
            return CodeProblem();
        }

        private string CodeProblem()
        {
            foreach (var (rva, bytes) in KnownCode)
            {
                var now = Mem.ReadBytes(_game.Base + rva, bytes.Length);
                if (now == null || !bytes.Matches(now, 0)) return $"the game's wound code is not as expected (+{X(rva)})";
            }
            return null;
        }

        private bool IsAt(long address, long rva) => Mem.TryRead(address, out long v) && v == _game.Base + rva;

        // =====================================================================
        // the monster: its maximum health, and which PC runs it
        // =====================================================================
        /// <summary>Null when both numbers are plausible, else why the monster is refused.</summary>
        private static string ReadHealth(long monster, out float max, out float now)
        {
            max = now = 0;
            long health = Mem.Read<long>(monster + MonsterHealth);
            if (health == 0 || !Mem.TryRead(health + HealthMax, out max) || !Mem.TryRead(health + HealthNow, out now)) return "its health cannot be read";
            if (!(max >= 1f && max <= 1e7f)) return $"its maximum health is not plausible ({F(max)})";
            return now <= max * 1.01f ? null : $"its health is not plausible ({F(now)} of {F(max)})";      // also refuses NaN
        }

        /// <summary>True = this PC runs the monster (always when offline), false = another hunter's PC does, null = not readable.</summary>
        private bool? RunsHere(long monster)
        {
            long link = Mem.Read<long>(monster + MonsterLink), network = Mem.Read<long>(_game.Base + Network);
            if (link == 0 || network == 0) return null;
            if (!Mem.TryRead(network + FirstSession, out long first) || !Mem.TryRead(network + SecondSession, out long second)) return null;
            long one = first == 0 ? 0 : Mem.Read<long>(first + SessionData), two = second == 0 ? 0 : Mem.Read<long>(second + SessionData);
            if (one == 0 || two == 0) return true;
            if (!Mem.TryRead(one + DataOnline, out byte a) || !Mem.TryRead(two + DataOnline, out byte b)) return null;
            if ((a & b & 1) == 0) return true;
            if (!Mem.TryRead(one + DataMember, out int me) || !Mem.TryRead(link + LinkMember, out int runner)) return null;
            return me == runner;
        }

        // =====================================================================
        // the table of wound spots
        // =====================================================================
        private struct SpotTable
        {
            public long Monster, Class, Spots, Scars;
            public int Count, ScarCount;
        }

        /// <summary>Null when the monster's table is the known kind, else why not. never = it will not change for this monster.</summary>
        private string ReadTable(long monster, out SpotTable t, out bool never)
        {
            t = new SpotTable { Monster = monster, Class = Mem.Read<long>(monster) };
            never = true;
            if (!_game.Contains(t.Class)) return "the monster's class is not known";
            if (!IsAt(t.Class + SlotTableGetter, TableGetter) || !IsAt(t.Class + SlotSpotUsable, SpotUsable) || !IsAt(t.Class + SlotAfterWound, AfterWound))
                return "this monster has its own wound rules";
            never = false;
            long tuning = Mem.Read<long>(monster + MonsterTuning);
            if (tuning == 0 || !IsAt(tuning, TuningClass)) return "the monster's tuning data is not loaded";
            long table = Mem.Read<long>(tuning + TuningTable);
            if (table == 0 || !IsAt(table, TableClass)) return "the table of wound spots is not loaded";
            if (!IsAt(table + TableSpots, ArrayClass) || !IsAt(table + TableScars, ArrayClass)) return "the table of wound spots is not as expected";
            uint count = Mem.Read<uint>(table + TableSpots + ArrayCount), capacity = Mem.Read<uint>(table + TableSpots + ArrayCapacity);
            uint scars = Mem.Read<uint>(table + TableScars + ArrayCount);
            t.Spots = Mem.Read<long>(table + TableSpots + ArrayData);
            t.Scars = Mem.Read<long>(table + TableScars + ArrayData);
            if (count < 1 || count > capacity || count > MaxSpots || scars > 4096 || t.Spots == 0 || t.Scars == 0) return "the table of wound spots is not as expected";
            t.Count = (int)count;
            t.ScarCount = (int)scars;
            return null;
        }

        /// <summary>The address of a spot of the table, or 0.</summary>
        private long SpotAt(in SpotTable t, int index)
        {
            if (index < 0 || index >= t.Count) return 0;
            long spot = Mem.Read<long>(t.Spots + index * 8L);
            return spot != 0 && IsAt(spot, SpotClass) ? spot : 0;
        }

        /// <summary>True when the spot names this (part, hitzone). Negative numbers are empty places and never match.</summary>
        internal static bool HasPair(byte[] spot, int part, int zone)
        {
            if (part < 0 || zone < 0) return false;
            for (int i = 0; i < PairsPerSpot; i++)
                if (BitConverter.ToInt32(spot, SpotParts + i * PairStep) == part && BitConverter.ToInt32(spot, SpotZones + i * PairStep) == zone) return true;
            return false;
        }

        /// <summary>The game only wounds a spot whose scar entry names at least one wounded hitzone.</summary>
        private bool HasScar(in SpotTable t, int scar)
        {
            if (scar < 0 || scar >= t.ScarCount) return false;
            long entry = Mem.Read<long>(t.Scars + scar * 8L);
            if (entry == 0 || !IsAt(entry, ScarClass)) return false;
            var zones = Mem.ReadBytes(entry + 8, 32);
            if (zones == null) return false;
            for (int i = 0; i < 8; i++) if (BitConverter.ToInt32(zones, i * 4) >= 0) return true;
            return false;
        }

        // =====================================================================
        // the choice of the spot
        // =====================================================================
        internal struct Candidate
        {
            public int Index, Group;
            public bool GroupFree;          // its group has no active wound yet
            public float Distance;          // from the hit to its attach point; NaN = not known
        }

        /// <summary>
        /// Which of the possible spots is wounded: the one your clutch claw holds, else one whose group has no wound yet,
        /// nearest to the hit, else the first. The list is in table order and not empty. how = the reason, for the log.
        /// </summary>
        internal static Candidate Choose(List<Candidate> list, int clawSpot, out string how)
        {
            foreach (var c in list) if (c.Index == clawSpot) { how = "where the clutch claw holds"; return c; }
            bool anyFree = list.Exists(c => c.GroupFree);
            Candidate best = default;
            bool have = false;
            foreach (var c in list)
            {
                if (anyFree && !c.GroupFree) continue;
                if (!have || c.Distance < best.Distance || (float.IsNaN(best.Distance) && !float.IsNaN(c.Distance))) { best = c; have = true; }
            }
            how = list.Count == 1 ? "the only spot" : float.IsNaN(best.Distance) ? "the first spot" : "the spot nearest to the hit";
            return best;
        }

        /// <summary>The spots that belong to the hit part and hitzone and that the game would wound. Empty: text says why.</summary>
        private List<Candidate> Candidates(in SpotTable t, in HitFacts h, HashSet<int> activeGroups, out string text, out bool never)
        {
            var list = new List<Candidate>();
            uint bits = Mem.Read<uint>(t.Monster + MonsterSpotBits);
            bool anyPair = false, anyScar = false;
            for (int i = 0; i < t.Count; i++)
            {
                long at = SpotAt(t, i);
                var spot = at == 0 ? null : Mem.ReadBytes(at, SpotSize);
                if (spot == null || !HasPair(spot, (int)h.Part, h.Zone)) continue;
                anyPair = true;
                if (!HasScar(t, BitConverter.ToInt32(spot, SpotScar))) continue;
                anyScar = true;
                int bit = BitConverter.ToInt32(spot, SpotBit);
                if (bit >= 0 && ((bits >> (bit & 31)) & 1) != 0) continue;          // the game's own test: not usable now
                int group = BitConverter.ToInt32(spot, SpotGroup);
                float distance = h.HasPosition && AttachPoint(t, spot, out var point) ? Vector3.Distance(point, h.Position) : float.NaN;
                list.Add(new Candidate { Index = i, Group = group, GroupFree = !activeGroups.Contains(group), Distance = distance });
            }
            never = !anyScar;
            text = !anyPair ? "no wound spot belongs to this part and hitzone" : !anyScar ? "the wound spot has no scar data" : "the wound spot is not usable now";
            return list;
        }

        /// <summary>Where the spot sits on the body now.</summary>
        private bool AttachPoint(in SpotTable t, byte[] spot, out Vector3 point)
        {
            point = default;
            int joint = BitConverter.ToInt32(spot, SpotJoint);
            var offset = new Vector3(BitConverter.ToSingle(spot, SpotOffset), BitConverter.ToSingle(spot, SpotOffset + 4), BitConverter.ToSingle(spot, SpotOffset + 8));
            bool turned = spot[SpotMode] == 0;      // the offset turns with the joint
            long matrix = 0;
            if (joint >= 0)
            {
                long table = Mem.Read<long>(t.Monster + MonsterJointIndex);
                if (table == 0 || !Mem.TryRead(table + (joint & 0x1FF), out byte index)) return false;
                if (index != 0xFF)
                {
                    long joints = Mem.Read<long>(t.Monster + MonsterJoints);
                    if (joints == 0) return false;
                    matrix = joints + 0x20 + index * 0xC0L;
                }
            }
            if (matrix == 0)
            {
                if (!turned) return ReadVector(t.Monster + MonsterPosition, out point);
                if (!IsAt(t.Class + SlotJointMatrix, JointMatrix)) return false;
                matrix = t.Monster + MonsterMatrix;
            }
            var bytes = Mem.ReadBytes(matrix, 0x40);
            if (bytes == null) return false;
            point = Place(bytes, offset, turned);
            return IsFinite(point);
        }

        /// <summary>A 4x4 matrix with row vectors: offset * matrix, or only its position plus the offset.</summary>
        internal static Vector3 Place(byte[] m, Vector3 offset, bool turned)
        {
            Vector3 Row(int at) => new(BitConverter.ToSingle(m, at), BitConverter.ToSingle(m, at + 4), BitConverter.ToSingle(m, at + 8));
            return turned ? offset.X * Row(0x00) + offset.Y * Row(0x10) + offset.Z * Row(0x20) + Row(0x30) : Row(0x30) + offset;
        }

        private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        private static bool ReadVector(long address, out Vector3 v)
        {
            var b = Mem.ReadBytes(address, 12);
            v = b == null ? default : new Vector3(BitConverter.ToSingle(b, 0), BitConverter.ToSingle(b, 4), BitConverter.ToSingle(b, 8));
            return b != null && IsFinite(v);
        }

        // =====================================================================
        // the active wounds
        // =====================================================================
        /// <summary>The groups of the active wounds, or null (text says why) when one of them is not as the game's function needs it.</summary>
        private HashSet<int> ActiveGroups(in SpotTable t, long control, out byte[] slots, out string text)
        {
            text = null;
            slots = Mem.ReadBytes(control + WoundSlots, SlotCount * SlotSize);
            var ring = Mem.ReadBytes(control + WoundRing, WoundRingCount + 8 - WoundRing);
            if (slots == null || ring == null) { text = "the active wounds cannot be read"; return null; }
            var groups = new HashSet<int>();
            for (int i = 0; i < SlotCount; i++)
            {
                int index = BitConverter.ToInt32(slots, i * SlotSize + SlotSpot);
                if (index == -1) continue;
                long spot = SpotAt(t, index);
                if (spot == 0 || !Mem.TryRead(spot + SpotGroup, out int group)) { text = "an active wound names an unknown spot"; return null; }
                groups.Add(group);
            }
            if (!RingIsFine(ring, slots)) { text = "the list of active wounds is not as expected"; return null; }
            return groups;
        }

        /// <summary>The game keeps the order of the active wounds in a ring of slot numbers: each used number names another used slot.</summary>
        internal static bool RingIsFine(byte[] ring, byte[] slots)
        {
            ulong head = BitConverter.ToUInt64(ring, WoundRingHead - WoundRing), count = BitConverter.ToUInt64(ring, WoundRingCount - WoundRing);
            if (head > 15 || count > 16) return false;
            int seen = 0;
            for (ulong i = 0; i < count; i++)
            {
                uint slot = BitConverter.ToUInt32(ring, (int)((head + i) & 15) * 4);
                if (slot > 15 || (seen & (1 << (int)slot)) != 0) return false;
                seen |= 1 << (int)slot;
                if (BitConverter.ToInt32(slots, (int)slot * SlotSize + SlotSpot) < 0) return false;
            }
            return true;
        }

        /// <summary>
        /// True when the call made or renewed the wound of this spot. The game's function writes the spot, the wound counter and the
        /// time 0 into the slot it uses, also when it renews a wound of the same group.
        /// </summary>
        internal static bool HasNewWound(byte[] now, byte[] before, uint number, int spot, out bool renewed)
        {
            renewed = false;
            for (int i = 0; i < SlotCount; i++)
            {
                int at = i * SlotSize;
                if (BitConverter.ToInt32(now, at + SlotSpot) != spot || BitConverter.ToUInt32(now, at + SlotNumber) != number) continue;
                bool same = BitConverter.ToInt32(before, at + SlotSpot) == spot && BitConverter.ToUInt32(before, at + SlotNumber) == number;
                if (same && !(BitConverter.ToSingle(now, at + SlotTime) < BitConverter.ToSingle(before, at + SlotTime))) continue;      // it only went on
                renewed = now[at + SlotRefreshed] == 1;
                return true;
            }
            return false;
        }

        // =====================================================================
        // other things the game's function uses
        // =====================================================================
        private string MonsterProblem(long monster)
        {
            if (ReadHealth(monster, out _, out float health) != null || !(health > 0f)) return "the monster is not alive";
            if (!Mem.TryRead(monster + MonsterState, out uint state) || (state & 0x40400) != 0) return "the monster is dying";
            return null;
        }

        private string EffectProblem(long monster)
        {
            long manager = Mem.Read<long>(_game.Base + EffectManager), kind = manager == 0 ? 0 : Mem.Read<long>(manager);
            if (kind == 0 || !Mem.TryRead(kind + 0x108, out long function) || !_game.Contains(function)) return "the game's effects are not ready";
            if (!Mem.TryRead(monster + MonsterEffects, out long effects)) return "the monster's effects cannot be read";
            if (effects == 0) return null;
            if (!Mem.TryRead(effects + 0xB0, out uint count) || count > 4096) return "the monster's effects are not as expected";
            if (count == 0) return null;
            var list = Mem.ReadBytes(Mem.Read<long>(effects + 0xC0), (int)count * 8);
            if (list == null) return "the monster's effects cannot be read";
            for (int i = 0; i < count; i++)
                if (!Mem.TryRead(BitConverter.ToInt64(list, i * 8) + 0x10, out int _)) return "one of the monster's effects cannot be read";
            return null;
        }

        // =====================================================================
        // the call
        // =====================================================================
        private Vector3 WoundPlace(in SpotTable t, int index, in HitFacts h)
        {
            var spot = Mem.ReadBytes(SpotAt(t, index), SpotSize);
            if (spot != null && AttachPoint(t, spot, out var point)) return point;
            return h.HasPosition || !ReadVector(h.Monster + MonsterPosition, out point) ? h.Position : point;
        }

        private readonly Dictionary<(long Monster, int Group), long> _lastCall = new();     // guarded by _calling
        private int _calling, _notConfirmed;

        private void ForgetCalls()
        {
            if (Interlocked.CompareExchange(ref _calling, 1, 0) != 0) return;
            try { _lastCall.Clear(); }
            finally { Volatile.Write(ref _calling, 0); }
        }

        /// <summary>
        /// Wounds the hit place with the game's own function when every check passes. counter = the wound counter after the hit.
        /// place = where the wound is on the body, else where you hit.
        /// </summary>
        private unsafe Outcome MakeWound(in HitFacts h, uint counter, out string text, out Vector3 place)
        {
            place = default;
            if (Interlocked.CompareExchange(ref _calling, 1, 0) != 0) { text = "another wound is being made"; return Outcome.Wait; }
            try
            {
                text = MonsterProblem(h.Monster);
                if (text != null) return Outcome.Wait;
                text = ReadTable(h.Monster, out var table, out bool never);
                if (text != null) return never ? Outcome.Never : Outcome.Wait;
                if (Mem.Read<long>(h.Control + WoundOwner) != h.Monster) { text = "the wound control is not ready"; return Outcome.Wait; }
                var groups = ActiveGroups(table, h.Control, out var before, out text);
                if (groups == null) return Outcome.Wait;
                var list = Candidates(table, h, groups, out text, out never);
                if (list.Count == 0) return never ? Outcome.Never : Outcome.Wait;

                long claw = Mem.Read<long>(Volatile.Read(ref _player) + PlayerClaw);
                int clawSpot = claw != 0 && Mem.Read<long>(claw + ClawMonster) == h.Monster ? Mem.Read<int>(claw + ClawSpot) : -1;
                var spot = Choose(list, clawSpot, out string how);

                if (_lastCall.TryGetValue((h.Monster, spot.Group), out long last) && Stopwatch.GetElapsedTime(last).TotalSeconds < 1)
                {
                    text = "a wound was made here a moment ago";
                    return Outcome.Wait;
                }
                text = EffectProblem(h.Monster) ?? CodeProblem();
                if (text != null) return Outcome.Wait;
                if (!Active || !_monsters.ContainsKey(h.Monster) || Mem.Read<uint>(h.Control + WoundCounter) != counter) { text = "something changed meanwhile"; return Outcome.Wait; }

                _lastCall[(h.Monster, spot.Group)] = Stopwatch.GetTimestamp();
                ((delegate* unmanaged<nint, int, void>)_makeWound)((nint)h.Control, spot.Index);

                // The game counts its wounds; the count is raised by the caller of this function. For a monster that another hunter's PC
                // runs, that PC counts: a higher number here would make this PC ignore the next wounds it is told about.
                if (!h.Elsewhere && Mem.Read<uint>(h.Control + WoundCounter) == counter) Mem.TryWrite(h.Control + WoundCounter, counter + 1);
                var now = Mem.ReadBytes(h.Control + WoundSlots, SlotCount * SlotSize);
                bool renewed = false;
                if (now == null || !HasNewWound(now, before, counter, spot.Index, out renewed))
                {
                    text = "the game's function made no wound";
                    if (Interlocked.Increment(ref _notConfirmed) >= 2) TurnOff("two wounds could not be confirmed");
                    return Outcome.Wait;
                }
                _made++;
                place = WoundPlace(table, spot.Index, h);
                text = $"spot {spot.Index} ({how}, {list.Count} possible, distance {F(spot.Distance)}), {(renewed ? "an old wound was renewed" : "a new wound")}, wounds of this monster {counter} -> {Mem.Read<uint>(h.Control + WoundCounter)}";
                return Outcome.Made;
            }
            finally { Volatile.Write(ref _calling, 0); }
        }
    }
}
