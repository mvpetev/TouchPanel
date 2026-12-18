using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TouchPanel;

// Local Steam data only (no internet): total playtime per game from localconfig.vdf, and the game's
// library artwork from Steam's cache (served to the page as https://steam.local/<appid>/<file>).
static class Steam
{
    public static readonly string Root =
        (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string)?.Replace('/', '\\')
        ?? @"C:\Program Files (x86)\Steam";

    public static string LibraryCache => Path.Combine(Root, @"appcache\librarycache");

    static Dictionary<int, int> playtime = new();
    static DateTime playtimeRead = DateTime.MinValue;

    /// <summary>Total minutes Steam has recorded (updated by Steam when a session ends).</summary>
    public static int? PlaytimeMinutes(int appId)
    {
        if ((DateTime.Now - playtimeRead).TotalMinutes > 10) { playtimeRead = DateTime.Now; ReadPlaytime(); }
        return playtime.TryGetValue(appId, out int m) ? m : null;
    }

    static void ReadPlaytime()
    {
        try
        {
            var file = Directory.GetDirectories(Path.Combine(Root, "userdata"))
                .Select(d => Path.Combine(d, @"config\localconfig.vdf")).Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
            if (file == null) return;
            string text;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs)) text = r.ReadToEnd();
            var result = new Dictionary<int, int>();
            // "apps" { "<appid>" { ... "Playtime" "123" ... } }
            foreach (Match m in Regex.Matches(text, "\"(\\d{2,8})\"\\s*\\{"))
            {
                int start = m.Index + m.Length, depth = 1, i = start;
                for (; i < text.Length && depth > 0; i++) { if (text[i] == '{') depth++; else if (text[i] == '}') depth--; }
                var block = text.AsSpan(start, Math.Max(0, i - start - 1)).ToString();
                var pt = Regex.Match(block, "^\\s*\"Playtime\"\\s*\"(\\d+)\"", RegexOptions.Multiline);
                if (pt.Success && int.TryParse(m.Groups[1].Value, out int id)) result[id] = int.Parse(pt.Groups[1].Value);
            }
            playtime = result;
        }
        catch (Exception e) { Program.Log("Steam playtime: " + e.Message); }
    }

    static readonly Dictionary<int, object> artCache = new();

    /// <summary>URLs of the cached artwork that exists for this game (hero banner, logo).</summary>
    public static object Art(int appId)
    {
        if (artCache.TryGetValue(appId, out var cached)) return cached;
        string appDir = Path.Combine(LibraryCache, appId.ToString());
        string Find(params string[] names)
        {
            foreach (var n in names)
            {
                // Newer Steam keeps some images in a hashed subfolder: <appid>\<hash>\library_hero.jpg
                if (Directory.Exists(appDir))
                {
                    var f = Directory.GetFiles(appDir, n, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
                    if (f != null) return "https://steam.local/" + Path.GetRelativePath(LibraryCache, f).Replace('\\', '/');
                }
                if (File.Exists(Path.Combine(LibraryCache, $"{appId}_{n}"))) return $"https://steam.local/{appId}_{n}";
            }
            return null;
        }
        return artCache[appId] = new { hero = Find("library_hero.jpg", "library_header.jpg", "header.jpg"), logo = Find("logo.png") };
    }

    /// <summary>Install folder of an installed Steam game, from the library manifests.</summary>
    public static string InstallDir(int appId)
    {
        try
        {
            var vdf = File.ReadAllText(Path.Combine(Root, @"steamapps\libraryfolders.vdf"));
            foreach (Match m in Regex.Matches(vdf, "\"path\"\\s*\"([^\"]+)\""))
            {
                string lib = m.Groups[1].Value.Replace("\\\\", "\\");
                string manifest = Path.Combine(lib, "steamapps", $"appmanifest_{appId}.acf");
                if (!File.Exists(manifest)) continue;
                var dir = Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s*\"([^\"]+)\"").Groups[1].Value;
                return Path.Combine(lib, "steamapps", "common", dir);
            }
        }
        catch { }
        return null;
    }
}
