// Core.cs - what every part of this plugin stands on: the config file, the log, the checks before anything is switched on,
// the quest and player state, and putting everything back when the plugin has to stop.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using ImGuiNET;
using Ui = EmbeddedModMenu.Ui;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Configuration;
using SharpPluginLoader.Core.Entities;

namespace AttacksWound
{
    public partial class Plugin : IPlugin
    {
        public string Name => ModName;
        public string Author => "LoneWolfYamamoto";

        private const string Ver = "1.0.0";
        private const uint GameBuild421810 = 0x66D13CB6;    // the time stamp in the header of the only supported executable

        private Config _config = new();
        private PluginData _data;
        private GameImage _game;
        private readonly Dictionary<string, long> _at = new();   // name of a code place -> address

        // Held while the state changes and while game data is changed or put back. The hooks never take it.
        private readonly object _work = new();

        private volatile bool _ready;           // everything was found and is installed
        private volatile bool _unloading;
        private volatile bool _eventsOff;       // the loader's events of this plugin were turned off (for example by a mod menu)
        private volatile bool _inQuest;         // in a quest, an expedition or the Guiding Lands
        private string _offReason;              // why the plugin does nothing until the game is restarted (null = it works)
        private int _questId = -1;
        private long _player;
        private long _lastUpdate;               // Stopwatch time stamp of the newest OnUpdate
        private System.Threading.Timer _watch;

        // the monsters that are loaded now
        private readonly ConcurrentDictionary<long, byte> _monsters = new();

        // ---------- what the feature files fill in ----------
        partial void FeatureTick(double now);                // about 60 times per second, inside _work
        partial void FeaturePlayer(long player);             // 4 times per second; 0 = no hunter loaded
        partial void FeatureSlowTick(double now);            // once per second
        partial void FeatureQuestStart();
        partial void FeatureQuestEnd(string why);
        partial void FeatureMonsterGone(long monster);
        partial void FeatureStop(string why);                // put every changed value back now
        partial void FeatureSummary(StringBuilder text);

        /// <summary>Everything is ready, switched on and in a quest (or in the field without one). How many hunters are in it does not matter.</summary>
        private bool Allowed => _ready && !_unloading && !_eventsOff && _config.Enabled && _inQuest;

        /// <summary>The hooks may change something now: Allowed, and the state above is fresh.</summary>
        private bool Active => Allowed && SinceUpdate < 1.0;

        private double SinceUpdate => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastUpdate)).TotalSeconds;

        private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        private static string X(long v) => "0x" + v.ToString("X");

        // =====================================================================
        // load and unload
        // =====================================================================
        public PluginData Initialize() => _data = new PluginData();

        public void OnImGuiFreeRender() => EmbeddedModMenu.EmbeddedMenu.Draw();

        public void OnLoad()
        {
            EmbeddedModMenu.EmbeddedMenu.Attach(this);
            try
            {
                LoadConfig();
                if (_config.WriteLog) OpenLog();
                string bad = Start();
                if (bad == null)
                {
                    _ready = true;
                    _watch = new System.Threading.Timer(Watch, null, 1000, 500);
                    Say($"loaded {Ver}: {SettingsText()}");
                }
                else TurnOff(bad);
            }
            catch (Exception e)
            {
                _ready = false;
                Error("load", e);
                TurnOff("an error while loading");
            }
            WriteOut();
        }

        /// <summary>Checks and finds everything, then installs the feature. Returns why it can not be used, or null.</summary>
        private string Start()
        {
            if (_configBad) return "its settings file cannot be read (it is left as it is; correct it or delete it, then restart the game)";
            _game = new GameImage(Process.GetCurrentProcess().MainModule?.BaseAddress.ToInt64() ?? 0);
            if (_game.Stamp != GameBuild421810) return $"this is not game build 421810 (executable time stamp {X(_game.Stamp)})";
            var time = Stopwatch.StartNew();
            string bad = FindCode(CodePlaces);
            Write($"looked for {_at.Count} code places in {time.ElapsedMilliseconds} ms");
            return bad ?? StartFeature();
        }

        private void TurnOff(string why)
        {
            _ready = false;
            if (_offReason != null) return;
            _offReason = why;
            Say($"{Ver} does nothing in this game start: {why}", true);
        }

        /// <summary>One place in the game's code: found by a pattern that must match exactly once, at the known place.</summary>
        private readonly record struct CodePlace(string Name, string Pattern, long Rva, int Offset = 0);

        private string FindCode(IEnumerable<CodePlace> places)
        {
            foreach (var p in places)
            {
                var hits = _game.Find(new BytePattern(p.Pattern), 2);
                if (hits.Count != 1) return $"the game's code is not as expected ({p.Name}: {hits.Count} matches)";
                long start = hits[0] - p.Offset;
                if (start - _game.Base != p.Rva) return $"the game's code is not as expected ({p.Name} is at +{X(start - _game.Base)})";
                _at[p.Name] = start;
            }
            return null;
        }

        /// <summary>Why a function must not be hooked (another plugin may have changed its first bytes), or null.</summary>
        private static string HookProblem(string name, long function, string firstBytes)
        {
            var now = Mem.ReadBytes(function, new BytePattern(firstBytes).Length);
            return now != null && new BytePattern(firstBytes).Matches(now, 0) ? null
                 : $"the start of {name} was changed, probably by another plugin ({Mem.Hex(now)})";
        }

        // Hook.Create switches the hook on before it returns, so another thread can enter the hook a moment before its
        // object is stored. The hook then waits for it, because the original must be called.
        private static T WaitFor<T>(ref T stored) where T : class
        {
            var spin = new SpinWait();
            for (long start = Stopwatch.GetTimestamp(); Volatile.Read(ref stored) == null && Stopwatch.GetElapsedTime(start).TotalSeconds < 5;) spin.SpinOnce();
            return Volatile.Read(ref stored);
        }

        private int _inHooks;       // how many hook calls are running

        private void WaitForHooks()
        {
            long start = Stopwatch.GetTimestamp();
            while (Volatile.Read(ref _inHooks) != 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 300) Thread.Sleep(1);
        }

        public void OnUnload()
        {
            EmbeddedModMenu.EmbeddedMenu.Detach();
            try { _shutdown?.Dispose(); } catch { }
            try { StopHooks(); } catch (Exception e) { Error("unload", e); }
            CloseLog();
        }

        // SharpPluginLoader disposes the IDisposable fields of a plugin before it lets go of it, also when the game closes
        // (OnUnload is not called then). It also saves the config typed as IConfig, which would cut the file down to Name and
        // Version. So this object puts the game's data back, saves the whole file and takes it out of the loader's cache.
        private sealed class Shutdown : IDisposable
        {
            private Action _action;
            public Shutdown(Action action) { _action = action; }
            public void Dispose() { try { Interlocked.Exchange(ref _action, null)?.Invoke(); } catch { } }
        }

        private Shutdown _shutdown;

        private void BeforeUnload()
        {
            _unloading = true;
            try { _watch?.Dispose(); } catch { }
            try
            {
                if (Monitor.TryEnter(_work, 2000))
                {
                    try
                    {
                        FeatureStop("the plugin is unloaded");
                        if (_ready) Summary("unload");
                    }
                    finally { Monitor.Exit(_work); }
                }
                else Write("unload: the work lock was busy, nothing was put back");
            }
            catch (Exception e) { Error("unload", e); }
            if (_dirty) SaveConfig();
            try
            {
                if (typeof(ConfigManager).GetField("Configs", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is IDictionary cache)
                {
                    string key = Author + ":" + Name;
                    if (cache.Contains(key)) cache.Remove(key);
                }
            }
            catch { }
            WriteOut();
        }

        // =====================================================================
        // config
        // =====================================================================
        private bool _configBad;            // the file could not be read: the plugin stays off and the file is never written
        private bool _saveOff;              // the file is never written in this game start
        private volatile bool _dirty;       // changed in the settings screen, not saved yet
        private double _dirtyAt;
        private string _languageSeen;

        private void LoadConfig()
        {
            try { _config = ConfigManager.GetConfig<Config>(this) ?? new Config(); }
            catch (Exception e)
            {
                _config = new Config();
                _configBad = _saveOff = true;
                Say($"{ModName}.json could not be read: {e.GetType().Name}: {e.Message}", true);
            }
            if (!_configBad && _config.Version != new Config().Version)
            {
                _saveOff = true;
                Say($"{ModName}.json has another format version ({_config.Version}): its values are used, and the file is not written", true);
            }
            if (!_saveOff) SaveConfig();    // the file then lists every setting
            _shutdown = new Shutdown(BeforeUnload);
        }

        private void SaveConfig()
        {
            _dirty = false;
            if (_saveOff) return;
            try { ConfigManager.SaveConfig<Config>(this); }
            catch (Exception e)
            {
                _saveOff = true;
                Say($"{ModName}.json could not be written ({e.GetType().Name}: {e.Message}); changes are not saved in this game start", true);
            }
        }

        private static float Clamp(float v, float min, float max, float standard) => float.IsFinite(v) ? Math.Clamp(v, min, max) : standard;

        // =====================================================================
        // log: logs\<name>_<date>.log in the plugin's folder, only with WriteLog
        // =====================================================================
        private readonly ConcurrentQueue<string> _lines = new();
        private readonly object _logLock = new();
        private StreamWriter _log;
        private bool _logFailed;
        private int _lineCount, _errors;
        private readonly SortedDictionary<string, long> _counts = new(StringComparer.Ordinal);

        private bool LogOn => _log != null;

        private void OpenLog()
        {
            lock (_logLock)
            {
                if (_log != null) return;
                try
                {
                    string game = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule?.FileName) ?? Environment.CurrentDirectory;
                    string dir = Path.Combine(game, "nativePC", "plugins", "CSharp", ModName, "logs");
                    Directory.CreateDirectory(dir);
                    var file = new FileStream(Path.Combine(dir, $"{ModName}_{DateTime.Now:yyyy-MM-dd}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    _log = new StreamWriter(file, new UTF8Encoding(false));
                }
                catch (Exception e)
                {
                    _logFailed = true;
                    try { Log.Warn($"[{ModName}] could not open its own log file: {e.GetType().Name}: {e.Message}"); } catch { }
                }
            }
        }

        private void CloseLog()
        {
            WriteOut();
            lock (_logLock) { try { _log?.Dispose(); } catch { } _log = null; }
        }

        /// <summary>One line for the own log. Cheap: the line is only queued here (hooks call this).</summary>
        private void Write(string line)
        {
            if (_log == null) return;
            int n = Interlocked.Increment(ref _lineCount);
            if (n > 20000) return;
            _lines.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {(n == 20000 ? "too many lines, the rest is not written" : line)}");
        }

        private void WriteOut()
        {
            lock (_logLock)
            {
                if (_log == null) return;
                try
                {
                    bool any = false;
                    while (_lines.TryDequeue(out var line)) { _log.WriteLine(line); any = true; }
                    if (any) _log.Flush();
                }
                catch { }
            }
        }

        /// <summary>One line for SharpPluginLoader's log and the own log.</summary>
        private void Say(string line, bool warn = false)
        {
            Write(line);
            try { if (warn) Log.Warn($"[{ModName}] {line}"); else Log.Info($"[{ModName}] {line}"); } catch { }
        }

        private void Error(string where, Exception e)
        {
            int n = Interlocked.Increment(ref _errors);
            if (n <= 20) Write($"ERROR {where}: {e.GetType().Name}: {e.Message} {e.StackTrace}");
            try
            {
                if (n <= 3) Log.Error($"[{ModName}] {where}: {e.GetType().Name}: {e.Message}");
                else if (n == 4) Log.Error($"[{ModName}] more errors; they are not written until the game is restarted");
            }
            catch { }
        }

        /// <summary>Counters for the summary line. Only kept while the log is on.</summary>
        private void Count(string what)
        {
            if (_log == null) return;
            lock (_counts) { _counts.TryGetValue(what, out long n); _counts[what] = n + 1; }
        }

        private void Summary(string why)
        {
            if (_log == null) return;
            var text = new StringBuilder($"SUMMARY {why}, quest {_questId}, errors: {_errors}");
            FeatureSummary(text);
            lock (_counts)
            {
                text.Append(" | counts:");
                foreach (var (what, n) in _counts) text.Append($" [{what}]={n}");
                if (_counts.Count == 0) text.Append(" none");
                _counts.Clear();
            }
            Write(text.ToString());
        }

        // =====================================================================
        // quests and monsters
        // =====================================================================
        public void OnQuestEnter(int questId) => OnQuest("enter", () =>
        {
            if (_inQuest && _questGuessed)
            {
                _questGuessed = false;
                _questId = questId;
                Write($"QUEST {questId} entered (it had already been noticed)");
                return;
            }
            if (_inQuest) EndQuest("a new quest started");
            BeginQuest(questId);
        });

        public void OnQuestLeave(int questId) => OnQuest("leave", () => QuestOver("leave"));
        public void OnQuestReturn(int questId) => OnQuest("return", () => QuestOver("return"));
        public void OnQuestAbandon(int questId) => OnQuest("abandon", () => QuestOver("abandon"));
        public void OnQuestCancel(int questId) => OnQuest("cancel", () => QuestOver("cancel"));

        // in the field without a quest these can only be about a quest that was posted there, and the field goes on
        private void QuestOver(string why) { if (!_inField) EndQuest(why); }

        private void OnQuest(string what, Action action)
        {
            if (!_ready) return;
            try { lock (_work) action(); }
            catch (Exception e) { Error("quest " + what, e); }
        }

        private bool _questGuessed;         // the quest was noticed from its monsters, not from the loader's event
        private bool _sawMonster;
        private int _emptyChecks, _monsterChecks;
        private double _checkQuestUntil;

        private void BeginQuest(int questId, string noticed = null)
        {
            _questId = questId;
            _questGuessed = _inField = false;
            _sawMonster = false;
            _emptyChecks = _monsterChecks = 0;
            lock (_counts) _counts.Clear();
            _inQuest = true;
            Write($"QUEST {questId} start{(noticed == null ? "" : $" ({noticed})")}");
            FeatureQuestStart();
        }

        private void EndQuest(string why)
        {
            if (!_inQuest) return;
            _inQuest = _questGuessed = _inField = false;
            _fieldFrom = Now + 10;
            FeatureQuestEnd("quest " + why);
            Summary("quest " + why);
            WriteOut();
        }

        // The Guiding Lands and expeditions are not quests: the loader tells nothing about them. They are noticed by the number of
        // the stage and treated as a quest without a number. The stage number changes at the start of the loading and the event
        // of a quest comes while it still loads, so the field only starts when the loading is over. When a quest ends and the
        // hunter is still in the same stage 10 seconds later, he has stayed there on an expedition.
        private const int AreaStage = 0xD328, AreaStageBefore = 0xD334, AreaChange = 0xD330;
        private const int AreaCount = 0x803C, AreaList = 0x8048, AreaLoaded = 0x38;
        private bool _inField;
        private int _stage = -1;
        private double _fieldFrom;

        /// <summary>The open regions, the Guiding Lands (109) among them. Arenas and towns have other numbers.</summary>
        internal static bool IsField(int stage) => stage is >= 101 and <= 109;

        private void StepField(double now, int stage, bool loaded)
        {
            if (stage != _stage)
            {
                if (_inField) EndQuest($"field left, stage {_stage} -> {stage}");
                _stage = stage;
                _fieldFrom = now;
            }
            if (_inQuest || !loaded || !IsField(stage) || now < _fieldFrom) return;
            BeginQuest(-1, $"in the field without a quest, stage {stage}");
            _inField = true;
        }

        /// <summary>The number of the stage, -1 when it can not be read. loaded = the hunter is there and the loading is over.</summary>
        private static int ReadStage(long area, long player, out bool loaded)
        {
            loaded = false;
            if (area == 0 || !Mem.TryRead(area + AreaStage, out int stage)) return -1;
            if (player == 0 || !Mem.TryRead(area + AreaStageBefore, out int before) || before != stage) return stage;
            if (!Mem.TryRead(area + AreaChange, out byte change) || change != 0 || !Mem.TryRead(area + AreaCount, out int count) || count < 1 || count > 8) return stage;
            for (int i = 0; i < count; i++)
                if (!Mem.TryRead(area + AreaList + i * 8, out long part) || !Mem.TryRead(part + AreaLoaded, out byte done) || done == 0) return stage;
            loaded = true;
            return stage;
        }

        private static long AreaObject()
        {
            try { return SingletonManager.GetSingleton("sMhArea")?.Instance ?? 0; }
            catch { return 0; }
        }

        public void OnMonsterInitialized(Monster monster)
        {
            try
            {
                if (!_ready || monster == null || monster.Instance == 0) return;
                _monsters[monster.Instance] = 0;
                _sawMonster = true;
            }
            catch (Exception e) { Error("monster", e); }
        }

        private readonly ConcurrentQueue<long> _gone = new();

        public void OnMonsterDestroy(Monster monster)
        {
            try
            {
                if (!_ready || monster == null) return;
                _monsters.TryRemove(monster.Instance, out _);
                _gone.Enqueue(monster.Instance);
            }
            catch (Exception e) { Error("monster", e); }
        }

        /// <summary>
        /// Keeps _monsters equal to the loader's list. After a gap in the updates the quest and monster events may have been
        /// missed (they were turned off, or the plugin was loaded in a quest), so the quest state is then read from the list.
        /// </summary>
        private void CheckMonsters(double now)
        {
            Monster[] all;
            try { all = Monster.GetAllMonsters(); } catch { return; }
            var live = new HashSet<long>();
            foreach (var m in all) if (m != null && m.Instance != 0) live.Add(m.Instance);
            CheckMonsters(now, live);
        }

        private void CheckMonsters(double now, HashSet<long> live)
        {
            if (live.Count > 0)
            {
                _emptyChecks = 0;
                foreach (long m in _monsters.Keys)
                    if (!live.Contains(m) && _monsters.TryRemove(m, out _)) FeatureMonsterGone(m);
                if (_inQuest) _sawMonster = true;
            }
            if (now >= _checkQuestUntil) return;
            if (live.Count == 0)
            {
                _monsterChecks = 0;
                if (_inQuest && !_inField && _sawMonster && ++_emptyChecks >= 10) EndQuest("end was missed");
                return;
            }
            if (!_inQuest && !IsField(_stage) && ++_monsterChecks >= 3) { BeginQuest(-1, "noticed from its monsters"); _questGuessed = true; }
            if (_inQuest) foreach (long m in live) _monsters.TryAdd(m, 0);
        }

        // =====================================================================
        // every frame
        // =====================================================================
        private double _lastTick, _nextPlayer, _nextSecond;
        private bool _wasEnabled = true;

        public void OnUpdate(float deltaTime)
        {
            EmbeddedModMenu.EmbeddedMenu.Update();
            if (!_ready || _unloading) return;
            try
            {
                double now = Now;
                Interlocked.Exchange(ref _lastUpdate, Stopwatch.GetTimestamp());
                lock (_work) Tick(now);
            }
            catch (Exception e) { Error("update", e); }
        }

        private void Tick(double now)
        {
            if (_eventsOff || now - _lastTick > 2.0)
            {
                if (_eventsOff) Write("the plugin's events are on again");
                _eventsOff = false;
                _checkQuestUntil = now + 30;
            }
            _lastTick = now;
            while (_gone.TryDequeue(out long monster)) FeatureMonsterGone(monster);

            if (now >= _nextPlayer)
            {
                _nextPlayer = now + 0.25;
                _player = ReadPlayer();
                FeaturePlayer(_player);
                StepField(now, ReadStage(AreaObject(), _player, out bool loaded), loaded);
                bool enabled = _config.Enabled;
                if (enabled != _wasEnabled)
                {
                    _wasEnabled = enabled;
                    Write($"the mod was turned {(enabled ? "on" : "off")}");
                    if (!enabled) FeatureStop("the mod was turned off");
                }
                if (_config.Language != _languageSeen)      // a mod menu sets it: saved like a change made in the screen
                {
                    if (_languageSeen != null) Changed();
                    _languageSeen = _config.Language;
                }
                if (_dirty && now - Volatile.Read(ref _dirtyAt) > 1.0) { SaveConfig(); Write("settings saved: " + SettingsText()); }
            }
            if (now >= _nextSecond)
            {
                _nextSecond = now + 1;
                if (!_config.WriteLog) { _logFailed = false; if (LogOn) CloseLog(); }
                else if (!LogOn && !_logFailed) { OpenLog(); Write($"log opened, version {Ver}: {SettingsText()}"); }
                CheckMonsters(now);
                FeatureSlowTick(now);
                WriteOut();
            }
            FeatureTick(now);
        }

        private static long ReadPlayer()
        {
            try
            {
                long p = Player.MainPlayer?.Instance ?? 0;
                return p != 0 && Mem.Readable(p, 0x80) ? p : 0;
            }
            catch { return 0; }
        }

        // =====================================================================
        // the watch: other plugins (mod menus) can turn this plugin's events off. OnUpdate then stops without a word, so a
        // timer looks at the loader's own switch and puts the game's data back.
        // =====================================================================
        private static readonly FieldInfo UpdateSwitch = typeof(PluginData).GetField("OnUpdate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private int _watching, _offLooks;

        private bool EventsLookOff()
        {
            if (UpdateSwitch != null && UpdateSwitch.FieldType == typeof(bool) && _data != null) return !(bool)UpdateSwitch.GetValue(_data);
            return Interlocked.Read(ref _lastUpdate) != 0 && SinceUpdate > 20;      // another loader version: only the silence tells
        }

        private void Watch(object _)
        {
            if (Interlocked.Exchange(ref _watching, 1) != 0) return;
            try
            {
                if (_unloading) return;
                if (_ready && !_eventsOff && EventsLookOff())
                {
                    if (++_offLooks >= 2 && Monitor.TryEnter(_work))
                    {
                        try
                        {
                            if (!_unloading && EventsLookOff())
                            {
                                _eventsOff = true;
                                Write("the plugin's events were turned off");
                                FeatureStop("the plugin's events were turned off");
                            }
                        }
                        finally { Monitor.Exit(_work); }
                    }
                }
                else _offLooks = 0;
                if (_eventsOff) WriteOut();
            }
            catch (Exception e) { Error("watch", e); }
            finally { Volatile.Write(ref _watching, 0); }
        }

        // =====================================================================
        // the settings screen. It is drawn inside the loader's own menu (or a mod menu), never in a window of its own.
        // =====================================================================
        public void OnImGuiRender()
        {
            try { DrawScreen(); }
            catch (Exception e) { Error("settings screen", e); }
        }

        private bool Japanese => string.Equals(_config.Language, "ja", StringComparison.OrdinalIgnoreCase);
        private string T(string english, string japanese) => Japanese ? japanese : english;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void DrawScreen()
        {
            bool ja = Japanese;
            if (!Ui.InMenu)
            {
                bool enabled = _config.Enabled;
                if (Ui.Check("enabled", Ui.Enabled(ja), ref enabled)) { _config.Enabled = enabled; Changed(); }
            }
            Ui.Note(StateText());
            ImGui.Spacing();
            DrawFeature();
            ImGui.Spacing();
            if (Ui.Fold("advanced", Ui.Advanced(ja)))
            {
                bool log = _config.WriteLog;
                if (Ui.Check("log", Ui.LogLabel(ja), ref log, Ui.LogHelp(ja))) { _config.WriteLog = log; Changed(); }
            }
            ImGui.Spacing();
            if (Ui.Reset(ja)) { ResetFeature(); Changed(); }
            if (_saveOff) Ui.Warn(T("The settings file could not be read or written, so changes are lost when you close the game.",
                                    "設定ファイルを読み書きできなかったので、変えた所はゲームを閉じるまでです。"));
        }

        private string StateText()
        {
            if (_offReason != null) return T("Off until the game is restarted: ", "ゲームを起動し直すまで止まっています：") + _offReason;
            if (!_config.Enabled) return T("Off.", "切ってあります。");
            if (!_inQuest) return T("Works in quests, on expeditions and in the Guiding Lands.", "クエスト、探索、導きの地で働きます。");
            return FeatureState();
        }

        /// <summary>A setting was changed in the screen: it is saved about a second after the last change.</summary>
        private void Changed()
        {
            Volatile.Write(ref _dirtyAt, Now);
            _dirty = true;
        }
    }
}
