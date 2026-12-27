using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using static NeonUI;

namespace ModMenu
{
    [BepInPlugin(Guid, "Mod Menu", "1.1.0")]
    public class ModMenuPlugin : BaseUnityPlugin
    {
        public const string Guid = "uchmods.modmenu";

        // None of the installed mods ship a description, so the known ones are described here (keyed by GUID).
        static readonly Dictionary<string, string> KnownDescriptions = new Dictionary<string, string>
        {
            [Guid] = "This menu. Lists installed mods, their hotkeys, settings, Harmony patches and log messages. Rebind keys and change settings live; changes are saved to each mod's .cfg file.",
            ["EvenMorePlayers"] = "Raises the lobby player limit above 4 (up to 'newPlayerLimit') and adapts scoreboards, handicaps, lives display and lobby codes for big lobbies.",
            ["com.Bojack.uch.BetterFreeplay"] = "Free Play improvements: set, cycle and reset custom spawn points. Optional respawn invulnerability and cannon insta-kill.",
            ["com.you.uchinputdisplay"] = "On-screen overlay of your movement / jump / sprint inputs. Glyph positions and the whole layout can be edited in-game. Ctrl + ConfigMenuKey opens its own settings window.",
            ["de.knusbernd.undergroundmenumod"] = "Adds a computer button to the treehouse tablet (host only) that opens the Underground featured-levels page.",
            ["FaNim.AutoDress"] = "Remembers the outfit you picked for each character and puts it back on automatically.",
            ["RemovePlayerPlacements"] = "Host only: hold the Placement Selection Key to highlight each player's placed blocks, then press 1-9 to remove that player's placements.",
        };

        // Hotkeys compiled into a mod (not in its config, so they can't be rebound).
        static readonly Dictionary<string, (string key, string what, string help)[]> KnownFixedHotkeys = new Dictionary<string, (string, string, string)[]>
        {
            ["de.knusbernd.undergroundmenumod"] = new[] { ("F11", "Debug UI dump", "Does nothing in this version of the mod.") },
            ["com.you.uchinputdisplay"] = new[] { ("Escape", "Leave edit mode", "Leaves the key / layout edit mode.") },
            ["RemovePlayerPlacements"] = new[] { ("1 - 9", "Remove placements", "While holding the selection key: remove that player's placements.") },
        };

        static readonly KeyCode[] ModifierKeys =
            { KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftAlt, KeyCode.RightAlt, KeyCode.AltGr };
        static readonly KeyCode[] KeyboardKeys = Enum.GetValues(typeof(KeyCode)).Cast<KeyCode>()
            .Where(k => k != KeyCode.None && k != KeyCode.Escape && k < KeyCode.Mouse0).Distinct().ToArray();
        const string HotkeysPage = "#hotkeys", LogPage = "#log";
        static readonly string LogPath = Path.Combine(Paths.BepInExRootPath, "LogOutput.log");

        class Mod
        {
            public PluginInfo Info;
            public string Description;
            public List<ConfigEntryBase> Hotkeys = new List<ConfigEntryBase>(), Settings = new List<ConfigEntryBase>();
            public List<string> Patches = new List<string>();
            public int Errors, Warnings;
            public string Name => Info.Metadata.Name;
            public bool IsSelf => Info.Metadata.GUID == Guid;
        }

        struct LogLine { public string Level, Source, Text; }

        ConfigEntry<KeyboardShortcut> toggleKey;
        ConfigEntry<string> windowRect;

        bool open, prevCursorVisible;
        CursorLockMode prevLock;
        int lastHeldFrame;
        NeonWindow win;
        string page; // a mod's GUID, a disabled file's path, or one of the # pages
        float scroll, sideScroll, noteUntil;
        string search = "", hover = "", note = "", editText = "";
        bool logOnlyProblems, onlyClashes;
        Mod logMod;

        List<Mod> mods = new List<Mod>();
        List<string> disabledFiles = new List<string>();
        List<LogLine> log = new List<LogLine>();
        List<(string, Color)> logRows; // null = build again

        ConfigEntryBase capturing, editing;
        KeyCode pendingModifier;

        GUIStyle wrap, input;

        void Awake()
        {
            toggleKey = Config.Bind("General", "Toggle Menu Key", new KeyboardShortcut(KeyCode.F8), "Opens / closes the mod menu.");
            windowRect = Config.Bind("General", "Window", "", "Position and width of the menu (x,y,width), saved when you move or resize it. Empty = right of centre.");

            if (!TryParseCombo("LeftControl+F11", out var c) || c.Count != 2 || TryParseCombo("hello", out _) || TryParseCombo("", out _) || TryParseCombo("12", out _))
                Logger.LogError("Self-check failed: hotkey combo parser");

            InputBlock.Init(new Harmony(Guid));
            Logger.LogInfo($"Mod Menu loaded. Press {toggleKey.Value} to open.");
        }

        void Update()
        {
            InputBlock.Bypass = true;
            try
            {
                if (capturing != null) PollCapture();
                else if (toggleKey.Value.IsDown()) SetOpen(!open);
                else if (open && Input.GetKeyDown(KeyCode.Escape))
                {
                    if (ListOpen) CloseList();
                    else if (GUIUtility.keyboardControl != 0) GUIUtility.keyboardControl = 0;
                    else SetOpen(false);
                }

                // Keep blocking until the key or click that closed the menu is released, or the game would react to it.
                if (open || Input.anyKey) lastHeldFrame = Time.frameCount;
                else if (Time.frameCount > lastHeldFrame + 1) InputBlock.Set(false);
            }
            finally { InputBlock.Bypass = false; }

            if (open)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
        }

        void SetOpen(bool value)
        {
            if (value == open) return;
            open = value;
            capturing = editing = null;
            CloseList();
            GUIUtility.keyboardControl = 0;
            if (open)
            {
                InputBlock.Set(true);
                prevCursorVisible = Cursor.visible;
                prevLock = Cursor.lockState;
                Refresh();
            }
            else
            {
                Cursor.visible = prevCursorVisible;
                Cursor.lockState = prevLock;
            }
        }

        // ---------- data ----------

        void Refresh()
        {
            ReadLog();

            var patchesByAsm = new Dictionary<System.Reflection.Assembly, SortedSet<string>>();
            try
            {
                foreach (var m in Harmony.GetAllPatchedMethods())
                {
                    var pi = Harmony.GetPatchInfo(m);
                    if (pi == null) continue;
                    foreach (var p in pi.Prefixes.Concat(pi.Postfixes).Concat(pi.Transpilers).Concat(pi.Finalizers))
                    {
                        var asm = p.PatchMethod?.DeclaringType?.Assembly;
                        if (asm == null) continue;
                        if (!patchesByAsm.TryGetValue(asm, out var set)) patchesByAsm[asm] = set = new SortedSet<string>();
                        set.Add($"{m.DeclaringType?.Name}.{m.Name}");
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("Couldn't list Harmony patches: " + e.Message); }

            string logGuid = logMod?.Info.Metadata.GUID;
            mods = Chainloader.PluginInfos.Values.Where(p => p.Instance != null).Select(p =>
            {
                var mod = new Mod { Info = p };
                if (!KnownDescriptions.TryGetValue(p.Metadata.GUID, out mod.Description))
                {
                    var attr = (System.Reflection.AssemblyDescriptionAttribute)Attribute.GetCustomAttribute(
                        p.Instance.GetType().Assembly, typeof(System.Reflection.AssemblyDescriptionAttribute));
                    mod.Description = string.IsNullOrEmpty(attr?.Description) ? "No description provided by this mod." : attr.Description;
                }
                foreach (var e in p.Instance.Config.Select(kv => kv.Value).OrderBy(e => e.Definition.Section).ThenBy(e => e.Definition.Key))
                    (IsHotkey(e) ? mod.Hotkeys : mod.Settings).Add(e);
                if (patchesByAsm.TryGetValue(p.Instance.GetType().Assembly, out var patches)) mod.Patches = patches.ToList();
                foreach (var l in LogFor(mod))
                {
                    if (l.Level == "Error" || l.Level == "Fatal") mod.Errors++;
                    else if (l.Level == "Warning") mod.Warnings++;
                }
                return mod;
            }).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

            disabledFiles = Directory.GetFiles(Paths.PluginPath, "*.dll.disabled", SearchOption.AllDirectories).OrderBy(f => f).ToList();
            // Refresh made new Mod objects
            logMod = mods.FirstOrDefault(m => m.Info.Metadata.GUID == logGuid);
            logRows = null;
            if (page == null || page[0] != '#' && !disabledFiles.Contains(page) && mods.All(m => m.Info.Metadata.GUID != page)) page = mods[0].Info.Metadata.GUID;
        }

        void ReadLog()
        {
            log.Clear();
            try
            {
                using (var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, fs.Length - 512 * 1024);
                    fs.Seek(start, SeekOrigin.Begin);
                    var lines = new StreamReader(fs).ReadToEnd().Split('\n');
                    foreach (var raw in lines.Skip(start > 0 ? 1 : 0))
                    {
                        string line = raw.TrimEnd('\r');
                        int colon = line.IndexOf(':'), close = line.IndexOf(']');
                        if (line.StartsWith("[") && colon > 0 && close > colon)
                            log.Add(new LogLine { Level = line.Substring(1, colon - 1).Trim(), Source = line.Substring(colon + 1, close - colon - 1).Trim(), Text = line });
                        else if (log.Count > 0 && line.Length > 0) // continuation of a multi-line message (stack traces)
                        {
                            var last = log[log.Count - 1];
                            last.Text += "\n" + line;
                            log[log.Count - 1] = last;
                        }
                    }
                }
                if (log.Count > 3000) log.RemoveRange(0, log.Count - 3000);
            }
            catch (Exception e) { Note("Couldn't read LogOutput.log: " + e.Message); }
        }

        // Mods log under their plugin name; some (e.g. AutoDress) log through Unity with a "[Name]" prefix.
        IEnumerable<LogLine> LogFor(Mod m) => log.Where(l => l.Source == m.Name || l.Text.Contains("[" + m.Name + "]"));

        static bool IsHotkey(ConfigEntryBase e) =>
            e.SettingType == typeof(KeyCode) || e.SettingType == typeof(KeyboardShortcut) ||
            (e.SettingType == typeof(string) && e.Definition.Key.IndexOf("key", StringComparison.OrdinalIgnoreCase) >= 0
                && TryParseCombo((string)e.BoxedValue, out _));

        static bool TryParseCombo(string s, out List<KeyCode> keys)
        {
            keys = new List<KeyCode>();
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var part in s.Split('+').Select(p => p.Trim()))
            {
                if (part.Length == 0 || char.IsDigit(part[0]) || !Enum.IsDefined(typeof(KeyCode), part)) return false;
                keys.Add((KeyCode)Enum.Parse(typeof(KeyCode), part));
            }
            return true;
        }

        static string KeyText(ConfigEntryBase e)
        {
            string s = e.BoxedValue?.ToString() ?? "";
            return s.Length == 0 || s == "None" ? "Not set" : s;
        }

        static string Norm(string key) => key.Replace(" ", "").ToLowerInvariant();

        IEnumerable<(Mod mod, ConfigEntryBase entry, string key, string what, string help)> AllHotkeys()
        {
            foreach (var m in mods)
            {
                foreach (var e in m.Hotkeys) yield return (m, e, KeyText(e), e.Definition.Key, e.Description?.Description ?? "");
                if (KnownFixedHotkeys.TryGetValue(m.Info.Metadata.GUID, out var fixedKeys))
                    foreach (var f in fixedKeys) yield return (m, null, f.key, f.what, f.help);
            }
        }

        // Keys used more than once, with the mods using them.
        Dictionary<string, List<Mod>> Clashes() => AllHotkeys().Where(h => h.key != "Not set")
            .GroupBy(h => Norm(h.key)).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.Select(h => h.mod).ToList());

        // ---------- rebinding ----------

        void PollCapture()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) { capturing = null; Note("Rebind cancelled."); return; }
            foreach (var k in KeyboardKeys)
            {
                if (!Input.GetKeyDown(k)) continue;
                if (ModifierKeys.Contains(k)) { pendingModifier = k; continue; }
                FinishCapture(k, ModifierKeys.Where(Input.GetKey).ToArray());
                return;
            }
            // A modifier pressed and released alone binds the modifier itself (e.g. AltGr).
            if (pendingModifier != KeyCode.None && Input.GetKeyUp(pendingModifier)) FinishCapture(pendingModifier, new KeyCode[0]);
        }

        void FinishCapture(KeyCode main, KeyCode[] modifiers)
        {
            var e = capturing;
            capturing = null;
            pendingModifier = KeyCode.None;
            string note = "";
            if (e.SettingType == typeof(KeyCode))
            {
                e.BoxedValue = main;
                if (modifiers.Length > 0) note = " (this hotkey is a single key, modifiers ignored)";
            }
            else if (e.SettingType == typeof(KeyboardShortcut)) e.BoxedValue = new KeyboardShortcut(main, modifiers);
            else
            {
                e.BoxedValue = string.Join("+", modifiers.Append(main).Select(k => k.ToString()).ToArray());
                note = " (text hotkeys may only apply after a game restart)";
            }
            Note($"{Nice(e.Definition.Key)} set to {KeyText(e)}{note}");
        }

        // ---------- file actions ----------

        static void OpenPath(string path) => Application.OpenURL(new Uri(path).AbsoluteUri);

        void Rename(string from, string to, string done)
        {
            try { File.Move(from, to); Note(done); }
            catch (Exception e) { Note("Couldn't rename file: " + e.Message); }
            disabledFiles = Directory.GetFiles(Paths.PluginPath, "*.dll.disabled", SearchOption.AllDirectories).OrderBy(f => f).ToList();
        }

        static string Rel(string path) => path.StartsWith(Paths.GameRootPath) ? path.Substring(Paths.GameRootPath.Length).TrimStart('\\', '/') : path;

        // ---------- GUI (house style: catcar/Shared/UI.md) ----------

        const float BW = 880, BH = 600, Side = 250, RowH = 36, LogRowH = 17;
        static readonly Color Red = Hex("#FF1E3C"), HoverTint = new Color(1, 1, 1, .04f);

        void OnGUI()
        {
            if (!open) return;
            if (win == null) win = new NeonWindow(windowRect, BW, BH);
            if (!win.Draw("MOD MENU", $"{mods.Count} mods loaded   BepInEx {typeof(Chainloader).Assembly.GetName().Version}   game {Application.version}", Dim, Body, Footer)) SetOpen(false);
        }

        void Note(string s) { note = s; noteUntil = Time.unscaledTime + 4; }

        (string, Color) Footer() =>
            capturing != null ? ($"Press the new key for {Nice(capturing.Definition.Key)}. Hold Ctrl / Shift / Alt for a combo, Esc cancels.", Cream)
            : Time.unscaledTime < noteUntil ? (note, Cyan)
            : (hover.Length > 0 ? hover.Replace("\r", "").Replace('\n', ' ')
                : editing != null ? "Type, Enter to apply, Esc to cancel."
                : $"Hover a setting for help. Drag the title to move, a corner to resize. {toggleKey.Value} or Esc closes.", Dim);

        void Body()
        {
            hover = "";
            var ev = Event.current;
            // Drop text focus on any click or scroll; the text box under the mouse takes it back.
            if (ev.type == EventType.MouseDown || ev.type == EventType.ScrollWheel) GUIUtility.keyboardControl = 0;
            if (GUIUtility.keyboardControl == 0) editing = null;

            float x = 10, w = Side - 20, top = NeonWindow.Head + 12;
            PageButton(new Rect(x, top, w / 2 - 3, 32), "HOTKEYS", HotkeysPage, "Every mod's hotkeys on one page, sorted by key.");
            PageButton(new Rect(x + w / 2 + 3, top, w / 2 - 3, 32), "LOG", LogPage, "The BepInEx log of this session.");
            top += 40;
            var sr = new Rect(x, top, w, 30);
            string q = TextBox(sr, search, "search");
            if (q != search) { search = q; sideScroll = 0; }
            if (search.Length == 0 && GUI.GetNameOfFocusedControl() != "search") Text(new Rect(sr.x + 8, sr.y, sr.width - 8, sr.height), "search mods", 12, Off);
            top += 46;

            var pages = SidePages().Where(p => p.label.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            string clicked = Sidebar(new Rect(x, top, w, BH - top - NeonWindow.Foot - 14), pages.Select(p => p.label).ToList(),
                pages.FirstOrDefault(p => p.id == page).label, ref sideScroll);
            if (clicked != null) GoTo(pages.First(p => p.label == clicked).id);

            Fill(new Rect(Side, NeonWindow.Head, 1, BH - NeonWindow.Head - NeonWindow.Foot), Line);
            var area = new Rect(Side + 16, NeonWindow.Head + 12, BW - Side - 32, BH - NeonWindow.Head - NeonWindow.Foot - 24);
            var mod = mods.FirstOrDefault(m => m.Info.Metadata.GUID == page);
            if (page == HotkeysPage) DrawHotkeyOverview(area);
            else if (page == LogPage) DrawLog(area);
            else if (mod != null) DrawMod(area, mod);
            else if (disabledFiles.Contains(page)) DrawDisabled(area, page);
        }

        void GoTo(string id)
        {
            if (page == id) return;
            page = id;
            scroll = 0;
            capturing = editing = null;
        }

        void PageButton(Rect r, string label, string id, string help)
        {
            if (Hover(r)) hover = help;
            if (Button(r, label, page == id ? Pink : Card, page == id ? Bg : Cyan)) GoTo(id);
        }

        // Side bar rows. The label is what the side bar selects by, so mods sharing a name get their GUID added.
        IEnumerable<(string label, string id)> SidePages()
        {
            foreach (var m in mods)
            {
                string label = mods.Count(o => o.Name == m.Name) > 1 ? $"{m.Name} ({m.Info.Metadata.GUID})" : m.Name;
                if (!File.Exists(m.Info.Location)) label += "  (off next launch)";
                else if (m.Errors > 0) label += $"  ({m.Errors} err)";
                else if (m.Warnings > 0) label += $"  ({m.Warnings} warn)";
                yield return (label, m.Info.Metadata.GUID);
            }
            foreach (var f in disabledFiles.Where(f => mods.All(m => m.Info.Location + ".disabled" != f)))
                yield return ("off: " + f.Substring(Paths.PluginPath.Length + 1).Replace(".dll.disabled", ""), f);
        }

        void DrawMod(Rect a, Mod m)
        {
            var md = m.Info.Metadata;
            var config = m.Info.Instance.Config;
            Text(new Rect(a.x, a.y - 2, a.width, 26), md.Name, 18, Cream, TextAnchor.MiddleLeft, true);
            Text(new Rect(a.x, a.y + 24, a.width, 16), $"v{md.Version}   {md.GUID}   {Rel(m.Info.Location)}", 11, Dim);
            float y = a.y + 46;
            if (wrap == null) wrap = new GUIStyle(GUI.skin.label) { richText = false, wordWrap = true, fontSize = 12, padding = new RectOffset(), normal = { textColor = Cream } };
            float dh = wrap.CalcHeight(new GUIContent(m.Description), a.width);
            GUI.Label(new Rect(a.x, y, a.width, dh), m.Description, wrap);
            y += dh + 6;
            if (m.Info.Dependencies.Any())
            {
                Text(new Rect(a.x, y, a.width, 16), "Requires " + string.Join(", ", m.Info.Dependencies.Select(d => d.DependencyGUID)), 11, Dim);
                y += 20;
            }
            if (m.Errors + m.Warnings > 0)
            {
                var r = new Rect(a.x, y, a.width, 18);
                Text(r, $"{m.Errors} errors, {m.Warnings} warnings in this session's log", 12, m.Errors > 0 ? Red : Cyan);
                if (Hover(r)) hover = "Click to show them.";
                if (Click(r)) { logOnlyProblems = true; logMod = m; logRows = null; GoTo(LogPage); return; }
                y += 22;
            }

            float bw = (a.width - 18) / 4;
            var b = new Rect(a.x, y, bw, 28);
            bool hasConfig = File.Exists(config.ConfigFilePath);
            if (Hover(b)) hover = "Open the .cfg file in your editor.";
            if (Button(b, "CONFIG FILE", Card, Cream, 11, hasConfig)) OpenPath(config.ConfigFilePath);
            b.x += bw + 6;
            if (Hover(b)) hover = "Read the .cfg file again after editing it by hand.";
            if (Button(b, "RELOAD CONFIG", Card, Cream, 11, hasConfig)) { config.Reload(); Note($"Reloaded {Path.GetFileName(config.ConfigFilePath)}"); }
            b.x += bw + 6;
            if (Button(b, "OPEN FOLDER", Card, Cream, 11)) OpenPath(Path.GetDirectoryName(m.Info.Location));
            b.x += bw + 6;
            if (!m.IsSelf)
            {
                string off = m.Info.Location + ".disabled";
                bool willLoad = File.Exists(m.Info.Location);
                if (Hover(b)) hover = willLoad ? "Renames the .dll to .dll.disabled. Every plugin in the same .dll is affected." : "Load this mod normally again.";
                if (Button(b, willLoad ? "DISABLE" : "UNDO DISABLE", willLoad ? Card : Pink, willLoad ? Cream : Bg, 11, willLoad || File.Exists(off)))
                {
                    if (willLoad) Rename(m.Info.Location, off, $"{md.Name} will not load on the next launch. Restart the game to apply.");
                    else Rename(off, m.Info.Location, $"{md.Name} will load normally again.");
                }
            }
            y += 38;
            Fill(new Rect(a.x, y - 5, a.width, 1), Line);
            a.yMin = y;
            Rows(a, ModRows(m));
        }

        // One line of a scrolling page: a heading, a config entry, or a drawn line of its own.
        struct Row { public string Heading; public ConfigEntryBase Entry; public Action<Rect> Draw; }

        List<Row> ModRows(Mod m)
        {
            var rows = new List<Row>();
            var clashes = Clashes();
            var keys = AllHotkeys().Where(h => h.mod == m).ToList();
            if (keys.Count > 0) rows.Add(new Row { Heading = "Hotkeys" });
            foreach (var h in keys)
                rows.Add(new Row { Draw = r => DrawHotkey(r, h.entry, h.key, Nice(h.what), h.help, clashes) });
            foreach (var section in m.Settings.GroupBy(e => e.Definition.Section))
            {
                rows.Add(new Row { Heading = section.Key });
                rows.AddRange(section.Select(e => new Row { Entry = e }));
            }
            rows.Add(new Row { Heading = $"Harmony patches ({m.Patches.Count})" });
            for (int i = 0; i < m.Patches.Count; i += 2)
            {
                string left = m.Patches[i], right = i + 1 < m.Patches.Count ? m.Patches[i + 1] : "";
                rows.Add(new Row { Draw = r =>
                {
                    Text(new Rect(r.x + 4, r.y, r.width / 2 - 8, r.height), left, 11, Dim);
                    Text(new Rect(r.x + r.width / 2, r.y, r.width / 2, r.height), right, 11, Dim);
                } });
            }
            return rows;
        }

        void Rows(Rect a, List<Row> rows)
        {
            int fit = Mathf.Max(1, (int)(a.height / RowH));
            Wheel(a, rows.Count - fit, 1);
            float y = a.y;
            for (int i = (int)scroll; i < rows.Count && i < (int)scroll + fit; i++, y += RowH)
            {
                var r = new Rect(a.x, y, a.width, RowH - 4);
                if (rows[i].Heading != null) { Heading(new Rect(r.x + 4, r.y + 8, r.width, r.height - 8), rows[i].Heading); continue; }
                if (Hover(r)) Fill(r, HoverTint);
                if (rows[i].Entry != null) DrawSetting(r, rows[i].Entry); else rows[i].Draw(r);
            }
            if (rows.Count > fit) Text(new Rect(a.x, a.yMax - 6, a.width, 17), $"scroll for more ({(int)scroll + fit} of {rows.Count})", 10, Dim, TextAnchor.MiddleRight);
        }

        void Wheel(Rect a, int max, int step)
        {
            var ev = Event.current;
            if (ev.type == EventType.ScrollWheel && Hover(a)) { scroll += ev.delta.y > 0 ? step : -step; ev.Use(); }
            scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, max));
        }

        // "ToggleKey" -> "Toggle Key"
        static string Nice(string key) => System.Text.RegularExpressions.Regex.Replace(key, "([a-z])([A-Z])", "$1 $2");

        void DrawHotkey(Rect r, ConfigEntryBase e, string key, string label, string help, Dictionary<string, List<Mod>> clashes, Mod owner = null)
        {
            if (Hover(r)) hover = help;
            bool clash = clashes.TryGetValue(Norm(key), out var users) && capturing != e;
            Text(new Rect(r.x + 4, r.y, 200, r.height), label, 13, clash ? Red : Cream);
            var k = new Rect(r.x + 210, r.y + 3, 160, r.height - 6);
            if (e == null) Field(k, key, false, true);
            else if (Field(k, capturing == e ? "press a key" : key, capturing == e))
            {
                capturing = capturing == e ? null : e;
                pendingModifier = KeyCode.None;
            }

            var n = new Rect(r.x + 380, r.y, r.width - 380 - 46, r.height);
            if (owner != null)
            {
                Text(n, owner.Name, 12, clash ? Red : Hover(n) ? Cream : Dim);
                if (Hover(n)) hover = $"Open {owner.Name}'s page.";
                if (Click(n)) GoTo(owner.Info.Metadata.GUID);
            }
            else if (clash) Text(n, "key used twice", 11, Red);
            else if (e == null) Text(n, "fixed by the mod", 11, Dim);
            if (clash && Hover(k)) hover = "Same key: " + string.Join(", ", users.Select(u => u.Name).Distinct()) + ". Both will fire.";
            if (e != null) DefaultButton(r, e);
        }

        void DrawSetting(Rect r, ConfigEntryBase e)
        {
            if (Hover(r)) hover = e.Description?.Description ?? "";
            Text(new Rect(r.x + 4, r.y, 200, r.height), Nice(e.Definition.Key), 13, Cream);
            var c = new Rect(r.x + 210, r.y + 3, r.width - 260, r.height - 6);
            var slider = new Rect(c.x, c.y + c.height / 2 - 3, c.width - 96, 6);
            var typed = new Rect(c.xMax - 84, c.y, 84, c.height);
            var acc = e.Description?.AcceptableValues;
            var values = acc?.GetType().GetProperty("AcceptableValues")?.GetValue(acc, null) as Array
                ?? (e.SettingType.IsEnum ? Enum.GetValues(e.SettingType) : null);

            if (e.SettingType == typeof(bool))
            {
                bool v = (bool)e.BoxedValue, n = Pill(c, v);
                if (n != v) e.BoxedValue = n;
            }
            else if (values != null && values.Length > 0)
            {
                int i = Array.IndexOf(values, e.BoxedValue);
                int d = Stepper(c, e.BoxedValue.ToString(), false, values.Cast<object>().Select(o => o.ToString()).ToArray(), i);
                if (d != 0) e.BoxedValue = values.GetValue(((i < 0 && d < 0 ? 0 : i) + d + values.Length) % values.Length);
            }
            else if (acc is AcceptableValueRange<float> fr)
            {
                float v = (float)e.BoxedValue, span = fr.MaxValue - fr.MinValue;
                float n = Slider(slider, v, fr.MinValue, fr.MaxValue, e.GetHashCode(), span <= 2.5f ? .01f : span <= 20 ? .05f : 1);
                if (n != v) e.BoxedValue = n;
                ValueBox(typed, e);
            }
            else if (acc is AcceptableValueRange<int> ir)
            {
                int v = (int)e.BoxedValue, n = Mathf.RoundToInt(Slider(slider, v, ir.MinValue, ir.MaxValue, e.GetHashCode(), 1));
                if (n != v) e.BoxedValue = n;
                ValueBox(typed, e);
            }
            else ValueBox(c, e);
            DefaultButton(r, e);
        }

        void DefaultButton(Rect r, ConfigEntryBase e)
        {
            if (Equals(e.BoxedValue, e.DefaultValue) || capturing == e) return;
            var b = new Rect(r.xMax - 42, r.y + 5, 40, r.height - 10);
            if (Hover(b)) hover = "Reset to the default: " + e.DefaultValue;
            if (Button(b, "DEF", Card, Dim, 10)) e.BoxedValue = e.DefaultValue;
        }

        // Click to type, Enter applies, anything else cancels.
        void ValueBox(Rect r, ConfigEntryBase e)
        {
            string id = e.Definition.Section + "/" + e.Definition.Key, saved = e.GetSerializedValue();
            bool focused = GUI.GetNameOfFocusedControl() == id && GUIUtility.keyboardControl != 0;
            if (focused && editing != e) { editing = e; editText = saved; }
            var ev = Event.current;
            if (focused && ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter))
            {
                ev.Use();
                GUIUtility.keyboardControl = 0;
                editing = null;
                e.SetSerializedValue(editText); // parses and clamps like the .cfg file, keeps the old value if it can't
                string now = e.GetSerializedValue();
                Note(now == editText || now != saved ? $"{Nice(e.Definition.Key)} = {now}" : $"'{editText}' was not accepted for {Nice(e.Definition.Key)}");
                return;
            }
            string text = TextBox(r, focused ? editText : saved, id);
            if (focused) editText = text;
        }

        // NeonUI.Field's look around Unity's own text field, which does caret, selection and paste.
        string TextBox(Rect r, string value, string id)
        {
            if (input == null) input = new GUIStyle { fontSize = 13, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, padding = new RectOffset(8, 4, 0, 0), normal = { textColor = Cyan }, focused = { textColor = Cream } };
            Fill(r, GUI.GetNameOfFocusedControl() == id ? Line : Card);
            GUI.SetNextControlName(id);
            return GUI.TextField(r, value, input);
        }

        void DrawHotkeyOverview(Rect a)
        {
            var clashes = Clashes();
            var keys = AllHotkeys().Where(h => !onlyClashes || clashes.ContainsKey(Norm(h.key))).OrderBy(h => Norm(h.key)).ToList();
            Text(new Rect(a.x, a.y - 2, a.width - 140, 26), "Hotkeys", 18, Cream, TextAnchor.MiddleLeft, true);
            Text(new Rect(a.x, a.y + 24, a.width - 140, 18), "Click a key, then press the new one. Click a mod to open it.", 12, Dim);
            var c = new Rect(a.xMax - 130, a.y + 4, 130, 30);
            if (Hover(c)) hover = onlyClashes ? "Click to show all keys." : "Show only keys that are used more than once.";
            if (Button(c, $"CONFLICTS {clashes.Count}", onlyClashes ? Red : Card, onlyClashes ? Bg : clashes.Count > 0 ? Red : Dim, 11)) { onlyClashes = !onlyClashes; scroll = 0; }
            a.yMin += 56;
            Fill(new Rect(a.x, a.y - 6, a.width, 1), Line);
            if (keys.Count == 0) Text(new Rect(a.x, a.y, a.width, 28), "No conflicts.", 12, Dim);
            Rows(a, keys.Select(h => new Row { Draw = r => DrawHotkey(r, h.entry, h.key, Nice(h.what), h.help, clashes, h.mod) }).ToList());
        }

        void DrawDisabled(Rect a, string file)
        {
            Text(new Rect(a.x, a.y - 2, a.width, 26), Path.GetFileName(file).Replace(".disabled", ""), 18, Cream, TextAnchor.MiddleLeft, true);
            Text(new Rect(a.x, a.y + 24, a.width, 18), "Disabled: this file is not loaded.   " + Rel(file), 12, Dim);
            if (Button(new Rect(a.x, a.y + 54, 140, 32), "ENABLE", Pink, Bg))
            {
                Rename(file, file.Substring(0, file.Length - ".disabled".Length), "It will load on the next launch. Restart the game to apply.");
                if (!disabledFiles.Contains(file)) GoTo(mods[0].Info.Metadata.GUID);
            }
        }

        void DrawLog(Rect a)
        {
            Text(new Rect(a.x, a.y - 2, 100, 26), "Log", 18, Cream, TextAnchor.MiddleLeft, true);
            var b = new Rect(a.xMax - 90, a.y, 90, 26);
            if (Button(b, "OPEN FILE", Card, Cream, 11)) OpenPath(LogPath);
            b.x -= 96;
            if (Button(b, "REFRESH", Card, Cream, 11)) Refresh();
            b.x -= 96;
            if (Hover(b)) hover = "Show only warnings and errors.";
            if (Button(b, "PROBLEMS", logOnlyProblems ? Pink : Card, logOnlyProblems ? Bg : Cream, 11)) { logOnlyProblems = !logOnlyProblems; logRows = null; }

            var names = new[] { "All mods" }.Concat(mods.Select(m => m.Name)).ToArray();
            int i = mods.IndexOf(logMod) + 1, d = Stepper(new Rect(a.x, a.y + 34, 218, 26), names[i], false, names, i);
            if (d != 0) { i = (i + d + names.Length) % names.Length; logMod = i == 0 ? null : mods[i - 1]; logRows = null; }

            a.yMin += 72;
            Fill(new Rect(a.x, a.y - 6, a.width, 1), Line);
            int fit = (int)(a.height / LogRowH);
            if (logRows == null) { logRows = LogRows(); scroll = logRows.Count; } // Wheel clamps this to the newest lines
            Wheel(a, logRows.Count - fit, 5);
            if (logRows.Count == 0) Text(new Rect(a.x, a.y, a.width, 28), "Nothing logged.", 12, Dim);
            for (int k = 0; k < fit && (int)scroll + k < logRows.Count; k++)
            {
                var (text, color) = logRows[(int)scroll + k];
                Text(new Rect(a.x, a.y + k * LogRowH, a.width, LogRowH), text, 11, color);
            }
            if (logRows.Count > fit) Text(new Rect(a.x, a.yMax - 6, a.width, 17), $"line {(int)scroll + fit} of {logRows.Count}", 10, Dim, TextAnchor.MiddleRight);
        }

        List<(string, Color)> LogRows()
        {
            var rows = new List<(string, Color)>();
            foreach (var l in logMod != null ? LogFor(logMod) : log)
            {
                bool error = l.Level == "Error" || l.Level == "Fatal", warning = l.Level == "Warning";
                if (logOnlyProblems && !error && !warning) continue;
                foreach (var line in l.Text.Split('\n'))
                    for (int i = 0; i < line.Length; i += 90) // NeonUI text doesn't wrap: 90 characters fit the page
                        rows.Add((line.Substring(i, Math.Min(90, line.Length - i)), error ? Red : warning ? Cyan : Dim));
            }
            return rows;
        }
    }
}
