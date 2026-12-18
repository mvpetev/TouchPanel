using System.Text.Json;
using System.Xml.Linq;

namespace TouchPanel;

// Elite Dangerous companion data, all from files the game writes for third-party tools:
// Status.json (live ship state), the Journal (system, station, ship, jump target) and NavRoute.json (plotted route).
// The game's own key bindings are read too, so the panel's buttons press whatever key the game expects.
sealed class EliteMonitor
{
    readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games", "Frontier Developments", "Elite Dangerous");
    string journal; long journalPos;
    DateTime statusTime, routeTime;

    // state from the files
    JsonElement? status;
    string commander, ship, shipInternal, shipName, system, body, station, allegiance, economy, security, targetName, targetClass;
    long population; double fuelCapMain, fuelCapRes, maxJump; int cargoCap; int? targetJumps;
    List<(string name, string cls)> route = new();
    public Dictionary<string, string> Binds { get; private set; } = new();
    public string BindsSource { get; private set; }

    public void LoadBinds()
    {
        try
        {
            string bindingsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Frontier Developments\Elite Dangerous\Options\Bindings");
            string preset = "KeyboardMouseOnly";
            var start = new[] { "StartPreset.4.start", "StartPreset.start" }.Select(f => Path.Combine(bindingsDir, f)).FirstOrDefault(File.Exists);
            if (start != null) preset = File.ReadAllLines(start).FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? preset;

            string file = Directory.Exists(bindingsDir)
                ? Directory.GetFiles(bindingsDir, preset + "*.binds").OrderByDescending(File.GetLastWriteTime).FirstOrDefault() : null;
            if (file == null)
            {
                string install = Steam.InstallDir(359320);
                if (install != null)
                    file = Directory.GetFiles(Path.Combine(install, "Products"), preset + ".binds", SearchOption.AllDirectories).FirstOrDefault();
            }
            if (file == null) { BindsSource = "no bindings file found"; return; }

            var x = XDocument.Load(file);
            var map = new Dictionary<string, string>();
            foreach (var action in x.Root.Elements())
            {
                foreach (var slot in new[] { "Primary", "Secondary" })
                {
                    var b = action.Element(slot);
                    if (b?.Attribute("Device")?.Value != "Keyboard") continue;
                    var spec = Spec(b);
                    if (spec != null) { map[action.Name.LocalName] = spec; break; }
                }
            }
            Binds = map;
            BindsSource = Path.GetFileName(file);
        }
        catch (Exception e) { BindsSource = "bindings error: " + e.Message; }
    }

    static string Spec(XElement b)
    {
        var parts = b.Elements("Modifier").Where(m => m.Attribute("Device")?.Value == "Keyboard")
            .Select(m => Key(m.Attribute("Key")?.Value)).ToList();
        string main = Key(b.Attribute("Key")?.Value);
        if (main == null || parts.Any(p => p == null)) return null;
        parts.Add(main);
        return string.Join("+", parts);
    }

    // Elite's key names are key positions (US layout), so they become scan codes.
    static readonly Dictionary<string, string> Names = new()
    {
        ["Key_LeftShift"] = "Shift", ["Key_RightShift"] = "Shift", ["Key_LeftControl"] = "Ctrl", ["Key_RightControl"] = "Ctrl",
        ["Key_LeftAlt"] = "Alt", ["Key_RightAlt"] = "Alt",
        ["Key_Enter"] = "Enter", ["Key_Space"] = "Space", ["Key_Tab"] = "Tab", ["Key_Escape"] = "Esc", ["Key_Backspace"] = "Backspace",
        ["Key_Delete"] = "Delete", ["Key_Insert"] = "Insert", ["Key_Home"] = "Home", ["Key_End"] = "End",
        ["Key_PageUp"] = "PageUp", ["Key_PageDown"] = "PageDown",
        ["Key_UpArrow"] = "Up", ["Key_DownArrow"] = "Down", ["Key_LeftArrow"] = "Left", ["Key_RightArrow"] = "Right",
        ["Key_Numpad_Add"] = "NumpadAdd", ["Key_Numpad_Subtract"] = "NumpadSubtract", ["Key_Numpad_Multiply"] = "NumpadMultiply",
        ["Key_Numpad_Divide"] = "NumpadDivide", ["Key_Numpad_Decimal"] = "NumpadDecimal", ["Key_Numpad_Enter"] = "NumpadEnter",
        ["Key_Minus"] = "SC0C", ["Key_Equals"] = "SC0D", ["Key_LeftBracket"] = "SC1A", ["Key_RightBracket"] = "SC1B",
        ["Key_SemiColon"] = "SC27", ["Key_Apostrophe"] = "SC28", ["Key_Grave"] = "SC29", ["Key_BackSlash"] = "SC2B",
        ["Key_Comma"] = "SC33", ["Key_Period"] = "SC34", ["Key_Slash"] = "SC35",
    };
    const string Row1 = "QWERTYUIOP", Row2 = "ASDFGHJKL", Row3 = "ZXCVBNM";

    static string Key(string k)
    {
        if (k == null) return null;
        if (Names.TryGetValue(k, out var n)) return n;
        if (k.StartsWith("Key_Numpad_") && k.Length == 12 && char.IsDigit(k[11])) return "Numpad" + k[11];
        if (k.StartsWith("Key_F") && int.TryParse(k[5..], out int f) && f is >= 1 and <= 12) return "F" + f;
        if (k.Length == 5 && k.StartsWith("Key_"))
        {
            char c = k[4];
            if (char.IsDigit(c)) return "SC" + (c == '0' ? 0x0B : 0x01 + (c - '0')).ToString("X2");
            int i;
            if ((i = Row1.IndexOf(c)) >= 0) return "SC" + (0x10 + i).ToString("X2");
            if ((i = Row2.IndexOf(c)) >= 0) return "SC" + (0x1E + i).ToString("X2");
            if ((i = Row3.IndexOf(c)) >= 0) return "SC" + (0x2C + i).ToString("X2");
        }
        return null;
    }

    // ---------- live data ----------
    public void Update()
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            ReadIfChanged("Status.json", ref statusTime, doc => status = doc.RootElement.Clone());
            ReadIfChanged("NavRoute.json", ref routeTime, doc =>
            {
                route = doc.RootElement.TryGetProperty("Route", out var r) && r.ValueKind == JsonValueKind.Array
                    ? r.EnumerateArray().Select(s => (Str(s, "StarSystem"), Str(s, "StarClass"))).ToList() : new();
            });
            ReadJournal();
        }
        catch (Exception e) { Program.Log("Elite: " + e.Message); }
    }

    void ReadIfChanged(string name, ref DateTime seen, Action<JsonDocument> use)
    {
        string f = Path.Combine(dir, name);
        if (!File.Exists(f)) return;
        var t = File.GetLastWriteTimeUtc(f);
        if (t == seen) return;
        string text = ReadShared(f);
        if (string.IsNullOrWhiteSpace(text)) return;              // the game rewrites it; try again next time
        using var doc = JsonDocument.Parse(text);
        use(doc);
        seen = t;
    }

    void ReadJournal()
    {
        var newest = new DirectoryInfo(dir).GetFiles("Journal.*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (newest == null) return;
        if (newest.FullName != journal) { journal = newest.FullName; journalPos = 0; }
        if (newest.Length <= journalPos) return;
        using var fs = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        fs.Seek(journalPos, SeekOrigin.Begin);
        using var r = new StreamReader(fs);
        string chunk = r.ReadToEnd();
        int lastNl = chunk.LastIndexOf('\n');
        if (lastNl < 0) return;                                   // wait for a complete line
        journalPos += System.Text.Encoding.UTF8.GetByteCount(chunk.AsSpan(0, lastNl + 1));
        foreach (var line in chunk[..(lastNl + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try { using var doc = JsonDocument.Parse(line); Event(doc.RootElement); } catch { }
        }
    }

    void Event(JsonElement e)
    {
        switch (Str(e, "event"))
        {
            case "LoadGame":
                commander = Str(e, "Commander"); shipInternal = Str(e, "Ship");
                ship = Str(e, "Ship_Localised") ?? Pretty(shipInternal); shipName = Str(e, "ShipName");
                break;
            case "Loadout":
                // Loadout only has the internal name ("krait_mkii"); keep LoadGame's nice name unless the ship changed.
                if (Str(e, "Ship") is string internalName && !internalName.Equals(shipInternal, StringComparison.OrdinalIgnoreCase))
                { shipInternal = internalName; ship = Pretty(internalName); }
                shipName = Str(e, "ShipName") ?? shipName;
                if (e.TryGetProperty("FuelCapacity", out var fc)) { fuelCapMain = Num(fc, "Main"); fuelCapRes = Num(fc, "Reserve"); }
                cargoCap = (int)Num(e, "CargoCapacity"); maxJump = Num(e, "MaxJumpRange");
                break;
            case "Location": case "FSDJump": case "CarrierJump":
                system = Str(e, "StarSystem"); body = Str(e, "Body");
                allegiance = Str(e, "SystemAllegiance"); economy = Str(e, "SystemEconomy_Localised"); security = Str(e, "SystemSecurity_Localised");
                population = (long)Num(e, "Population");
                station = e.TryGetProperty("Docked", out var d) && d.ValueKind == JsonValueKind.True ? Str(e, "StationName") : null;
                if (Str(e, "event") != "Location") { targetName = null; targetJumps = null; }
                break;
            case "Docked": station = Str(e, "StationName"); break;
            case "Undocked": station = null; break;
            case "SupercruiseExit": case "ApproachBody": body = Str(e, "Body") ?? body; break;
            case "FSDTarget":
                targetName = Str(e, "Name"); targetClass = Str(e, "StarClass");
                targetJumps = e.TryGetProperty("RemainingJumpsInRoute", out var j) ? j.GetInt32() : null;
                break;
            case "NavRouteClear": route = new(); break;
        }
    }

    public object State()
    {
        int idx = system == null ? -1 : route.FindIndex(r => r.name == system);
        var ahead = route.Skip(idx + 1).ToList();
        long flags = 0; object pips = null, fuel = null, dest = null; int? cargo = null, fireGroup = null, guiFocus = null;
        string legal = null; double? balance = null;
        if (status is JsonElement s)
        {
            if (s.TryGetProperty("Flags", out var f)) flags = f.GetInt64();
            if (s.TryGetProperty("Pips", out var pp) && pp.ValueKind == JsonValueKind.Array) pips = pp.EnumerateArray().Select(x => x.GetInt32()).ToArray();
            if (s.TryGetProperty("Fuel", out var fu)) fuel = new { main = Num(fu, "FuelMain"), reservoir = Num(fu, "FuelReservoir") };
            if (s.TryGetProperty("Cargo", out var c)) cargo = (int)c.GetDouble();
            if (s.TryGetProperty("FireGroup", out var fg)) fireGroup = fg.GetInt32();
            if (s.TryGetProperty("GuiFocus", out var gf)) guiFocus = gf.GetInt32();
            legal = Str(s, "LegalState");
            if (s.TryGetProperty("Balance", out var bal)) balance = bal.GetDouble();
            if (s.TryGetProperty("Destination", out var de)) dest = new { name = Str(de, "Name") };
        }
        return new
        {
            commander, ship, shipName, system, body, station, allegiance, economy, security, population,
            flags, pips, fuel, fuelCap = new { main = fuelCapMain, reservoir = fuelCapRes }, cargo, cargoCap, maxJump,
            fireGroup, guiFocus, legal, balance, dest,
            target = targetName == null ? null : new { name = targetName, starClass = targetClass, jumps = targetJumps },
            route = new { total = route.Count, left = ahead.Count, next = ahead.Take(4).Select(r => new { r.name, r.cls }).ToList(), destination = route.Count > 0 ? route[^1].name : null },
            updated = statusTime == default ? null : (DateTime?)statusTime.ToLocalTime(),
        };
    }

    static string ReadShared(string f)
    {
        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd();
    }

    static string Str(JsonElement e, string p) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double Num(JsonElement e, string p) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    static string Pretty(string s) => string.IsNullOrEmpty(s) ? s :
        System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Replace('_', ' ').ToLowerInvariant());
}
