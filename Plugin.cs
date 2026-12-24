// Normal Attacks Wound Monsters - a SharpPluginLoader plugin for Monster Hunter World: Iceborne (game build 421810).
//
// With the skill Clutch Claw Boost (the Shaver Jewel) equipped, your attacks wound too: each time you have dealt n% of a
// monster's maximum health to one of its parts (3% unless you change it), your next hit there wounds (tenderizes) the part, as
// the clutch claw would.
//
// How it works
//   This plugin lets the game handle each of your hits first and then adds up the damage you dealt to every part. When the sum
//   reaches n% of the monster's maximum health, the part is due. The next hit on it calls the game's own function that makes a
//   wound, for the spot that belongs to the part and hitzone that was hit. The wound is the game's own: it looks the same,
//   softens the same and runs out after the same time. Its sound is played louder, so you notice it (setting WoundSound).
//
// What counts
//   - All hits the game credits to your hunter: weapon, arrows and ammo, kinsect, slinger, barrels. Raw and element damage.
//     Palicoes and other hunters do not count.
//   - Hits on a place that is wounded are not added, so no wound is saved up while one is open.
//   - The sum starts at 0 after each wound, also when the clutch claw or another hunter made it (that is noticed when you hit
//     the wound). What was dealt above the limit, and the hit that makes the wound, are not carried over.
//   - The maximum health is read at every hit. It is the monster's real one, raised for a party as the game does it.
//
// With other hunters
//   One hunter's PC runs a monster. When it is yours, the game itself tells the others about the wound, so everybody has it.
//   When it is another hunter's PC, the game does not run its hit function here, so your hits are read where the game shows their
//   damage. The wound is then on your PC only: you see it and your hits get its bonus (each hit is sent with the mark "on a
//   wound"), the others do not have it.
//
// Files: Plugin.cs (settings, the hooks and the damage sums), Wounds.cs (the game's wound data and the call), Sound.cs (the louder
// sound), Core.cs (config, log, quest state), Memory.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Threading;
using ImGuiNET;
using Ui = EmbeddedModMenu.Ui;
using SharpPluginLoader.Core.Configuration;
using SharpPluginLoader.Core.Memory;

namespace AttacksWound
{
    public class Config : IConfig
    {
        public string Name { get; set; } = "AttacksWound";
        // SharpPluginLoader's config-format field. This is not the mod version.
        public string Version { get; set; } = "1";
        public bool Enabled { get; set; } = true;
        // A part is wounded each time you have dealt this many percent of the monster's maximum health to it. 1 to 10, step 0.5.
        public float HealthPercent { get; set; } = 3f;
        // How loud the wounds made by this mod sound: "normal" (as in the game), "louder" or "loudest".
        public string WoundSound { get; set; } = "louder";
        // Language of the settings screen: "en" or "ja".
        public string Language { get; set; } = "en";
        // Writes logs\AttacksWound_<date>.log in the plugin's folder.
        public bool WriteLog { get; set; } = false;
    }

    public partial class Plugin
    {
        private const string ModName = "AttacksWound";
        private const int ClutchClawBoost = 223;
        private const float MinPercent = 1f, MaxPercent = 10f, StandardPercent = 3f;

        private const string HitStart = "48 8B C4 53 55 56 57 41 54 41 55 41 56 41 57 48 81 EC B8 00 00 00 4C 8B 6A 28 49 8B E8 4C 8B 3A 48 8B F2";
        private const string ShowStart = "40 55 56 41 55 48 81 EC 80 00 00 00 48 8B F2 4C 8B E9 48 8B 51 08 49 8B E8 48 8B 0D";
        private static readonly CodePlace[] CodePlaces =
        {
            new("monster hit", HitStart, 0x2C66B0),
            new("shown damage", ShowStart, 0x2C3030),
            new("make a wound", "85 D2 0F 88 C1 00 00 00 48 89 5C 24 08 57 48 83 EC 50 45 33 C9 0F 57 D2 8B FA 48 8B D9 E8 AE 00 00 00", 0xAFC770),
            new("wound control", "48 89 5C 24 10 57 48 83 EC 40 48 89 91 98 04 00 00 48 8B DA 48 8B F9 48 85 D2", 0xAFC3D0),
        };

        // the player's skills: one row number per skill, 0 = not equipped
        private const int PlayerSkills = 0x126D8, SkillRows = 0x84, SkillRowSize = 0x18;
        // a hit. The attacker is the hunter also for what he shot, threw or placed, and for his kinsect
        private const int HitAttacker = 0x00, HitNode = 0x28, HitClawTear = 0x70, HitOnWound = 0x9C, HitPosition = 0xE0;
        // which part and hitzone a hit is on; a broken part can hand over to a second pair
        private const int NodePart = 0x60, NodeZone = 0x70, NodePart2 = 0x80, NodeZone2 = 0x90;
        // the damage side of a monster: parts of 0x1F8 bytes
        private const int DamageMonster = 0x08, DamagePartCount = 0x3EE0, DamageNoWound = 0x4408, PartSize = 0x1F8, PartUsesSecond = 0x208;
        // the result of a hit
        private const int ResultDamage = 0x04, ResultElement = 0x0C;

        // both functions take (damage side of the monster, hit, result of the hit)
        private delegate nint HitDelegate(nint damage, nint hit, nint result);
        private HitDelegate _hitDetour, _showDetour;     // kept: the hooks only hold pointers to them
        private Hook<HitDelegate> _hitHook, _showHook;

        private volatile bool _skill;

        /// <summary>The setting, kept between 1 and 10 and rounded to steps of 0.5.</summary>
        private float Percent => Clamp(MathF.Round(_config.HealthPercent * 2f) / 2f, MinPercent, MaxPercent, StandardPercent);

        private string SettingsText() => $"enabled={_config.Enabled}, health percent={F(Percent)}, wound sound={LoudnessOf(_config.WoundSound)}, log={LogOn}";

        private string StartFeature()
        {
            string bad = StartWounds() ?? HookProblem("the monster hit function", _at["monster hit"], HitStart)
                                       ?? HookProblem("the function that shows the damage", _at["shown damage"], ShowStart);
            if (bad != null) return bad;
            StartSound();
            _showDetour = OnShow;
            _showHook = Hook.Create(_at["shown damage"], _showDetour);
            _hitDetour = OnHit;
            _hitHook = Hook.Create(_at["monster hit"], _hitDetour);
            return null;
        }

        private void StopHooks()
        {
            _hitHook?.Dispose();
            _showHook?.Dispose();
            WaitForHooks();
        }

        partial void FeaturePlayer(long player)
        {
            long skills = player == 0 ? 0 : Mem.Read<long>(player + PlayerSkills);
            bool on = skills != 0 && Mem.Read<int>(skills + SkillRows + ClutchClawBoost * SkillRowSize) != 0;
            if (on == _skill) return;
            _skill = on;
            Write($"SKILL Clutch Claw Boost {(on ? "equipped" : "not equipped")}");
        }

        // =====================================================================
        // the damage sums
        // =====================================================================
        private sealed class PartSum
        {
            public float Damage;
            public int Hits, Zone;      // Zone = the hitzone of the last hit that was added
            public bool Due;            // the next hit makes the wound
            public bool Taken;          // a hit that is running now tries it
            public bool Wounded;        // the last hit was on a wound
            public bool Elsewhere;      // another hunter's PC runs the monster
            public string Waits;        // why it could not be done at the last try (for the log)
        }

        private struct HitFacts
        {
            public long Monster, Damage, Control;
            public uint Part, Counter;
            public int Zone;
            public float MaxHealth, Limit;
            public bool Elsewhere;      // another hunter's PC runs the monster
            public bool ClawTear, OnWound, HasPosition;
            public Vector3 Position;
            public PartSum Due;         // set when this hit tries the wound
        }

        private readonly object _sumLock = new();
        private readonly Dictionary<(long Monster, uint Part), PartSum> _sums = new();
        private readonly HashSet<(long Monster, uint Part, int Zone)> _never = new();       // places that can not be wounded
        private readonly HashSet<(long Monster, uint Part, int Zone)> _toProve = new();     // wounds made here, not seen by the game's next hit yet
        private readonly HashSet<long> _noHealth = new();                                   // monsters whose maximum health was refused (for the log)
        private (long Monster, uint Part) _last;                                            // your newest hit, for the settings screen

        private void ForgetSums()
        {
            lock (_sumLock) { _sums.Clear(); _never.Clear(); _toProve.Clear(); _noHealth.Clear(); _last = default; }
        }

        partial void FeatureQuestStart() { ForgetSums(); ForgetCalls(); _made = _proved = _louder = 0; }
        partial void FeatureQuestEnd(string why) => ForgetSums();
        partial void FeatureStop(string why) => ForgetSums();     // wounds are the game's own and run out by themselves: nothing to put back

        partial void FeatureMonsterGone(long monster)
        {
            lock (_sumLock)
            {
                foreach (var k in new List<(long Monster, uint Part)>(_sums.Keys)) if (k.Monster == monster) _sums.Remove(k);
                _never.RemoveWhere(k => k.Monster == monster);
                _toProve.RemoveWhere(k => k.Monster == monster);
                _noHealth.Remove(monster);
                if (_last.Monster == monster) _last = default;
            }
        }

        // =====================================================================
        // the hooks (any thread of the game)
        // =====================================================================
        // The hit function shows the damage at its end, so OnShow runs inside OnHit for a monster that this PC runs. Only when it
        // runs alone the hit went to another hunter's PC.
        [ThreadStatic] private static int t_inHit;

        private nint OnHit(nint damage, nint hit, nint result)
        {
            Interlocked.Increment(ref _inHooks);
            t_inHit++;
            try
            {
                var hook = _hitHook ?? WaitFor(ref _hitHook);
                return hook == null ? 0 : Around(hook, damage, hit, result, false);
            }
            finally { t_inHit--; Interlocked.Decrement(ref _inHooks); }
        }

        private nint OnShow(nint damage, nint hit, nint result)
        {
            Interlocked.Increment(ref _inHooks);
            try
            {
                var hook = _showHook ?? WaitFor(ref _showHook);
                if (hook == null) return 0;
                return t_inHit != 0 ? hook.Original(damage, hit, result) : Around(hook, damage, hit, result, true);
            }
            finally { Interlocked.Decrement(ref _inHooks); }
        }

        private nint Around(Hook<HitDelegate> hook, nint damage, nint hit, nint result, bool elsewhere)
        {
            HitFacts h = default;
            bool mine = false;
            try { mine = Active && _skill && ReadHit(damage, hit, elsewhere, ref h); }
            catch (Exception e) { Error("before a hit", e); }
            nint back = hook.Original(damage, hit, result);
            if (mine)
            {
                try { AfterHit(result, ref h); }
                catch (Exception e) { Error("after a hit", e); }
            }
            if (h.Due != null) lock (_sumLock) h.Due.Taken = false;
            return back;
        }

        /// <summary>Before the game's function: reads the hit. True when it is your hit on a part of a loaded monster.</summary>
        private bool ReadHit(long damage, long hit, bool elsewhere, ref HitFacts h)
        {
            long player = Volatile.Read(ref _player), monster = Mem.Read<long>(damage + DamageMonster);
            if (player == 0 || monster == 0 || Mem.Read<long>(hit + HitAttacker) != player || !_monsters.ContainsKey(monster)) return false;
            if (elsewhere && RunsHere(monster) != false) { Count("your hits that the game did not handle"); return false; }
            long node = Mem.Read<long>(hit + HitNode), parts = Mem.Read<long>(damage + DamagePartCount);
            if (node == 0 || parts < 1 || parts > 16 || !Mem.TryRead(node + NodePart, out uint part) || part >= parts) { Count("hits without a part"); return false; }
            int zone;
            if (Mem.Read<int>(damage + PartUsesSecond + part * (long)PartSize) == 1)
            {
                if (!Mem.TryRead(node + NodePart2, out part) || part >= parts || !Mem.TryRead(node + NodeZone2, out zone)) { Count("hits without a part"); return false; }
            }
            else if (!Mem.TryRead(node + NodeZone, out zone)) { Count("hits without a part"); return false; }
            string bad = ReadHealth(monster, out float max, out _);
            if (bad != null)
            {
                Count("hits on a monster without a usable maximum health");
                lock (_sumLock) if (!_noHealth.Add(monster)) return false;
                Write($"REFUSED monster {X(monster)}: {bad}");
                return false;
            }

            h.Monster = monster;
            h.Damage = damage;
            h.Control = monster + MonsterWounds;
            h.Elsewhere = elsewhere;
            h.Part = part;
            h.Zone = zone;
            h.MaxHealth = max;
            h.Limit = max * Percent / 100f;
            h.ClawTear = Mem.Read<int>(hit + HitClawTear) != 0;
            h.OnWound = Mem.Read<byte>(hit + HitOnWound) != 0;
            h.HasPosition = ReadVector(hit + HitPosition, out h.Position) && h.Position != Vector3.Zero;
            h.Counter = Mem.Read<uint>(h.Control + WoundCounter);

            lock (_sumLock)
            {
                if (h.OnWound && _toProve.Remove((monster, part, zone)))
                {
                    _proved++;
                    Write($"PROOF the game counts this hit as a hit on a wound: monster {X(monster)} part {part} hitzone {zone}");
                }
                if (!_sums.TryGetValue((monster, part), out var sum)) _sums[(monster, part)] = sum = new PartSum();
                sum.Wounded = h.OnWound;
                sum.Elsewhere = elsewhere;
                _last = (monster, part);
                if (sum.Due && !sum.Taken) { sum.Taken = true; h.Due = sum; }
            }
            return true;
        }

        /// <summary>After the game's function: adds the damage, or makes the wound that is due.</summary>
        private void AfterHit(long result, ref HitFacts h)
        {
            Count(h.Elsewhere ? "your hits, monster run by another PC" : "your hits, monster run by this PC");
            uint counter = Mem.Read<uint>(h.Control + WoundCounter);
            bool byGame = counter != h.Counter && Mem.Read<long>(h.Control + WoundOwner) == h.Monster;
            string place = $"monster {X(h.Monster)} part {h.Part} hitzone {h.Zone}";
            if (byGame) { Count("wounds by the game itself"); Write($"GAME WOUND the game itself wounded in this hit: {place}"); }

            if (h.Due == null)
            {
                if (h.OnWound || byGame)
                {
                    // a wound made in another way at the place the sum is about: the sum starts again
                    PartSum old;
                    bool again;
                    lock (_sumLock) again = _sums.TryGetValue((h.Monster, h.Part), out old) && old.Damage > 0f && (byGame || h.Zone == old.Zone);
                    if (again)
                    {
                        Finish(old);
                        Write($"STARTS AGAIN {place}: it was wounded in another way");
                    }
                    Count("hits on a wound, not added");
                    return;
                }
                float damage = Mem.Read<float>(result + ResultDamage) + Mem.Read<float>(result + ResultElement);
                if (!(damage > 0f && damage < 1e6f)) return;
                lock (_sumLock)
                {
                    if (!_sums.TryGetValue((h.Monster, h.Part), out var sum) || sum.Due) return;
                    sum.Damage += damage;
                    sum.Hits++;
                    sum.Zone = h.Zone;
                    if (sum.Damage < h.Limit) return;
                    sum.Due = true;
                    Write($"DUE {place}: {F(sum.Damage)} damage in {sum.Hits} hits, limit {F(h.Limit)} = {F(Percent)}% of {F(h.MaxHealth)}{(h.Elsewhere ? ", monster run by another PC" : "")}");
                }
                Count("parts that became due");
                return;
            }

            if (byGame) { Finish(h.Due); return; }
            lock (_sumLock)
                if (_never.Contains((h.Monster, h.Part, h.Zone))) { Count("due hits on a place that can not be wounded"); return; }
            string text;
            Vector3 spotPlace = default;
            var outcome = Outcome.Wait;
            if (h.OnWound && h.Zone == h.Due.Zone)
            {
                // somebody wounded the place first (you with the claw, or another hunter): no second wound is kept for later
                Finish(h.Due);
                Write($"STARTS AGAIN {place}: it was wounded in another way");
                return;
            }
            if (h.ClawTear) text = "the clutch claw is tearing here";
            else if (h.OnWound) text = "this place is wounded already";
            else if (Mem.Read<int>(h.Damage + DamageNoWound) != 0) text = "the game does not allow wounds now";
            else outcome = MakeWound(h, counter, out text, out spotPlace);

            if (outcome == Outcome.Made)
            {
                float sum = h.Due.Damage;
                Finish(h.Due);
                lock (_sumLock) _toProve.Add((h.Monster, h.Part, h.Zone));
                Write($"WOUND made: {place}, {F(sum)} damage, limit {F(h.Limit)}, {(h.Elsewhere ? "on this PC only, " : "")}{text}");
                PlayWoundSound(h.Monster, spotPlace);
                return;
            }
            Count(outcome == Outcome.Never ? "places that can not be wounded" : "due hits that had to wait");
            lock (_sumLock)
            {
                if (outcome == Outcome.Never) _never.Add((h.Monster, h.Part, h.Zone));
                if (h.Due.Waits == text) return;
                h.Due.Waits = text;
            }
            Write($"{(outcome == Outcome.Never ? "NO WOUND possible" : "WAIT")} {place}: {text}");
        }

        private void Finish(PartSum sum)
        {
            lock (_sumLock) { sum.Damage = 0; sum.Hits = 0; sum.Due = false; sum.Waits = null; }
        }

        // =====================================================================
        // log and settings screen
        // =====================================================================
        private int _made, _proved;

        partial void FeatureSummary(StringBuilder text) =>
            text.Append($" | wounds made: {_made}, of these later hit as wounds: {_proved}, with a louder sound: {_louder}");

        private string FeatureState() => _skill
            ? ProgressText()
            : T("The skill Clutch Claw Boost is not equipped, so nothing changes.", "スキルのクラッチ攻撃強化が付いていないので、何も変わりません。");

        private void DrawFeature()
        {
            float v = Percent;
            if (Ui.Slider("percent", T("Damage needed", "傷が付くまで"), ref v, MinPercent, MaxPercent, "%.1f%%", Ui.Default(Japanese, F(StandardPercent) + "%"),
                          T("Deal this share of the monster's maximum health to one part, and your next hit there wounds it.",
                            "同じ部位に、モンスターの最大体力のこの割合のダメージを与えると、次の攻撃で傷が付きます。")))
            {
                _config.HealthPercent = Math.Clamp(MathF.Round(v * 2f) / 2f, MinPercent, MaxPercent);
                Changed();
            }

            ImGui.TextUnformatted(T("Wound sound", "傷が付いた音"));
            Ui.Help(T("How loud the wounds made by this mod sound. Normal is the game's own loudness.",
                      "この MOD で傷が付いたときの音の大きさです。「ふつう」は、ゲームのままの大きさです。"));
            var now = LoudnessOf(_config.WoundSound);
            LoudnessBox(now, Loudness.Normal, T("Normal", "ふつう"));
            LoudnessBox(now, Loudness.Louder, T("Louder", "大きめ"));
            LoudnessBox(now, Loudness.Loudest, T("Loudest", "もっと大きく"));
        }

        private void LoudnessBox(Loudness now, Loudness one, string label)
        {
            if (one != Loudness.Normal) Ui.SameLineIfFits(Ui.BoxWidth(label));
            if (!Ui.Pick("sound" + (int)one, label, now == one) || now == one) return;
            _config.WoundSound = one.ToString().ToLowerInvariant();
            Changed();
        }

        private void ResetFeature()
        {
            _config.HealthPercent = StandardPercent;
            _config.WoundSound = new Config().WoundSound;
        }

        private static string N(float v) => MathF.Ceiling(v).ToString("#,0", CultureInfo.InvariantCulture);

        /// <summary>The numbers of the monster and part you hit last.</summary>
        private string ProgressText()
        {
            long monster;
            PartSum sum;
            float damage = 0;
            bool due = false, wounded = false, elsewhere = false;
            lock (_sumLock)
            {
                monster = _last.Monster;
                if (_sums.TryGetValue(_last, out sum)) { damage = sum.Damage; due = sum.Due; wounded = sum.Wounded; elsewhere = sum.Elsewhere; }
            }
            if (monster == 0 || sum == null || ReadHealth(monster, out float max, out _) != null)
                return T("Hit a monster, and its numbers appear here.", "モンスターに当てると、ここに数字が出ます。");
            float limit = max * Percent / 100f;
            string text = due ? T("The part you hit last: your next hit wounds it, where a wound is possible.", "最後に当てた部位：次に当てると傷が付きます（傷が付く場所のとき）。")
                 : wounded ? T("The part you hit last is wounded now.", "最後に当てた部位には、いま傷が付いています。")
                 : T($"The part you hit last: {MathF.Floor(damage):#,0} of {N(limit)} damage.", $"最後に当てた部位：{N(limit)} のうち {MathF.Floor(damage):#,0} ダメージ。");
            return elsewhere ? text + "\n" + T("Another hunter's PC runs this monster, so only you see and use the wounds.",
                                               "このモンスターは、ほかのハンターの PC が動かしています。傷は、あなたにだけ見えて、効きます。") : text;
        }
    }
}
