// Sound.cs - makes the sound of your wounds louder.
//
// The game plays a sound of its own when a wound opens; it sits in the sound data that all large monsters share. For a wound this
// plugin has made, the same sound is played a few more times in the same moment and at the same place, which is heard as one louder
// sound. It is asked for with the game's own function "this monster plays its sound number n here". No volume setting is changed,
// so nothing has to be put back, and the wounds of the clutch claw and of other hunters sound as always.
using System;
using System.Numerics;
using SharpPluginLoader.Core.Entities;

namespace AttacksWound
{
    public partial class Plugin
    {
        internal enum Loudness { Normal, Louder, Loudest }

        // how often the sound is played on top of the game's own: 2 more = about twice as loud to the ear
        private static readonly int[] MoreSounds = { 0, 2, 4 };

        // The number of the wound sound in a monster's list of sounds: the one the game plays for this monster comes first, the next
        // ones are for a monster that does not have it.
        private static readonly int[] MostWoundSounds = { 7501, 7201 }, SomeWoundSounds = { 7201, 7501 }, KulveWoundSounds = { 4461, 7501, 7201 };
        private const int MonsterKind = 0x12280;

        internal static int[] WoundSoundsOf(MonsterType kind) => kind switch
        {
            MonsterType.Barroth or MonsterType.Uragaan or MonsterType.Jyuratodus => SomeWoundSounds,
            MonsterType.KulveTaroth => KulveWoundSounds,
            _ => MostWoundSounds,
        };

        private const int SlotPlaySound = 0x408, MonsterSounds = 0xA18, SoundLists = 0x60, ListCount = 0x10, ListData = 0x20;
        private const long PlaySound = 0x1CC42C0, SoundsClass = 0x324C3E8, SoundManager = 0x51C5938, SoundDriver = 0x51CA0A0;

        // code this file relies on; compared at the start and again before every use. When it differs only the extra sound is left out
        private static readonly (long Rva, BytePattern Bytes)[] SoundCode =
        {
            (PlaySound, new("40 55 48 8D 6C 24 A9 48 81 EC B0 00 00 00 F3 0F 10 05 BA A5 31 02 41 8B C0 F3 0F 10 0D B3 A5 31 02 45 33 C0 48 8B 89 18 0A 00 00")),
            (PlaySound + 0xC6, new("48 C7 45 47 02 00 00 00 E8 AD 85 64 FF 48 81 C4 B0 00 00 00 5D C3")),
            (0x130C940, new("48 83 C1 60 E9 47 39 FF 00")),
            (0x2300290, new("4C 8B DC 56 41 54 41 55 41 57 48 83 EC 58 33 C0 40 32 F6 4D 8B E0 44 8B FA 4C 8B E9 89 84 24 98 00 00 00 39 41 10")),
        };

        private long _playSound;
        private int _louder;            // wounds with a louder sound, for the log

        /// <summary>The setting. A text that is not known counts as the normal choice of this mod.</summary>
        internal static Loudness LoudnessOf(string text) => text?.Trim().ToLowerInvariant() switch
        {
            "normal" => Loudness.Normal,
            "loudest" => Loudness.Loudest,
            _ => Loudness.Louder,
        };

        private void StartSound()
        {
            _playSound = _game.Base + PlaySound;
            string bad = SoundCodeProblem();
            if (bad != null) Say($"wounds keep their normal sound: {bad}", true);
        }

        private string SoundCodeProblem()
        {
            foreach (var (rva, bytes) in SoundCode)
            {
                var now = Mem.ReadBytes(_game.Base + rva, bytes.Length);
                if (now == null || !bytes.Matches(now, 0)) return $"the game's sound code is not as expected (+{X(rva)})";
            }
            return null;
        }

        /// <summary>Why this monster can not be asked for a sound now, or null.</summary>
        private string SoundProblem(long monster)
        {
            if (!IsAt(Mem.Read<long>(monster) + SlotPlaySound, PlaySound)) return "this monster plays its sounds in another way";
            long sounds = Mem.Read<long>(monster + MonsterSounds);
            if (sounds == 0 || !IsAt(sounds, SoundsClass)) return "the monster's sounds are not loaded";
            uint count = Mem.Read<uint>(sounds + SoundLists + ListCount);
            if (count < 1 || count > 64 || Mem.Read<long>(sounds + SoundLists + ListData) == 0) return "the monster's sounds are not loaded";
            if (Mem.Read<long>(_game.Base + SoundManager) == 0 || Mem.Read<long>(_game.Base + SoundDriver) == 0) return "the game's sound is not ready";
            return SoundCodeProblem();
        }

        /// <summary>Plays the game's wound sound again at this place, as often as the setting asks for. Runs in the hit, where the game plays sounds of the monster too.</summary>
        private unsafe void PlayWoundSound(long monster, Vector3 place)
        {
            int more = MoreSounds[(int)LoudnessOf(_config.WoundSound)];
            if (more == 0) return;
            string bad = !IsFinite(place) ? "the place is not known" : SoundProblem(monster);
            if (bad != null) { Count("wounds with the normal sound: " + bad); return; }
            // the game's function gives back 1 when the sound was played and 0 when the monster does not have it
            var play = (delegate* unmanaged<nint, Vector3*, int, byte>)_playSound;
            foreach (int sound in WoundSoundsOf((MonsterType)Mem.Read<int>(monster + MonsterKind)))
            {
                int played = 0;
                while (played < more && play((nint)monster, &place, sound) == 1) played++;
                if (played == 0) continue;
                _louder++;
                Write($"SOUND {sound} played {played} more times at {F(place.X)}, {F(place.Y)}, {F(place.Z)}");
                return;
            }
            Count("wounds with the normal sound: the monster has no wound sound");
        }
    }
}
