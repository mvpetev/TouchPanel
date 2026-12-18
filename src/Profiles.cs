using System.Text.Json;
using System.Text.Json.Nodes;

namespace TouchPanel;

// profiles.json: one entry per app or game: how to recognise it, what kind of screen it gets, and its buttons.
// The page receives the whole file and draws the buttons; the app only matches profiles and presses keys.
sealed class Profiles
{
    public sealed class Profile
    {
        public string Id, Name, Kind, Special;
        public int SteamAppId;
        public bool AntiCheat;
        public List<string> Exe = new(), Path = new(), Title = new();
    }

    public readonly List<Profile> List = new();
    public JsonNode Raw { get; private set; }

    public static Profiles Load(string file)
    {
        var p = new Profiles();
        p.Raw = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var n in p.Raw["profiles"].AsArray())
        {
            var pr = new Profile
            {
                Id = (string)n["id"], Name = (string)n["name"], Kind = (string)n["kind"] ?? "app", Special = (string)n["special"],
                SteamAppId = n["steamAppId"] is JsonNode s ? (int)s : 0,
                AntiCheat = n["antiCheat"] is JsonNode a && (bool)a,
            };
            if (n["match"]?["exe"] is JsonArray exe) pr.Exe.AddRange(exe.Select(x => ((string)x).ToLowerInvariant()));
            if (n["match"]?["path"] is JsonArray path) pr.Path.AddRange(path.Select(x => (string)x));
            if (n["match"]?["title"] is JsonArray title) pr.Title.AddRange(title.Select(x => (string)x));
            p.List.Add(pr);
        }
        return p;
    }

    public Profile Match(string exeName, string exePath, string windowTitle = null)
    {
        string exe = (exeName ?? "").ToLowerInvariant();
        if (!exe.EndsWith(".exe")) exe += ".exe";
        // A window title match wins (e.g. TIDAL's web player in a browser tab gets the music screen).
        return (windowTitle == null ? null : List.FirstOrDefault(p => p.Title.Any(t => windowTitle.Contains(t, StringComparison.OrdinalIgnoreCase))))
            ?? List.FirstOrDefault(p => p.Exe.Contains(exe))
            ?? (exePath == null ? null : List.FirstOrDefault(p => p.Path.Any(x => exePath.Contains(x, StringComparison.OrdinalIgnoreCase))));
    }

    public Profile ById(string id) => List.FirstOrDefault(p => p.Id == id);
}
