using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TouchPanel;

// Lights, switches and scenes from your own Home Assistant, over its REST API with a long-lived access token.
// Address and token are entered in a small window (tray menu, or "Set up" on the panel) and kept in
// %LOCALAPPDATA%\TouchPanel\homeassistant.json, the token encrypted for this Windows user (DPAPI), so it never ends up
// in config.json or in a copy of the app folder. The panel asks for states only while its Home tab is open.
sealed class HomeAssistant
{
    sealed record Entity(string Id, string Kind, string Name, string State);
    sealed class Saved { public string Url { get; set; } public string Token { get; set; } }

    static readonly string SettingsFile = Path.Combine(Program.DataDir, "homeassistant.json");
    // The kinds a tap makes sense for, in the order they show, with the service a tap calls.
    static readonly (string kind, string service)[] Kinds =
        { ("light", "toggle"), ("switch", "toggle"), ("fan", "toggle"), ("input_boolean", "toggle"), ("scene", "turn_on"), ("script", "turn_on") };
    static readonly string[] Shown = { "light", "scene" };          // without a list of your own in config.json

    readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(6) };
    readonly List<string> wanted;
    string url, token, error;
    volatile List<Entity> entities;
    bool busy;

    public HomeAssistant(IEnumerable<string> wantedEntities)
    {
        wanted = (wantedEntities ?? Enumerable.Empty<string>()).Select(e => e.Trim().ToLowerInvariant()).Where(e => e.Length > 0).ToList();
        try
        {
            if (!File.Exists(SettingsFile)) return;
            var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(SettingsFile));
            url = s.Url;
            token = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s.Token), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) { Program.Log("homeassistant.json: " + e.GetType().Name); url = token = null; }
    }

    public bool Configured => url != null && token != null;
    public string Url => url;

    public object State() => new
    {
        configured = Configured, error,
        entities = entities?.Select(e => new { id = e.Id, kind = e.Kind, name = e.Name, on = e.State == "on", off = e.State is "unavailable" or "unknown" && e.Kind != "scene" }).ToList(),
    };

    HttpRequestMessage Request(HttpMethod method, string baseUrl, string key, string path)
    {
        var r = new HttpRequestMessage(method, baseUrl + path);
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return r;
    }

    public async Task Refresh()
    {
        if (!Configured || busy) return;
        busy = true;
        try { (entities, error) = (await Read(url, token), null); }
        catch (Exception e) { error = Explain(e); }
        finally { busy = false; }
    }

    async Task<List<Entity>> Read(string baseUrl, string key)
    {
        using var reply = await http.SendAsync(Request(HttpMethod.Get, baseUrl, key, "/api/states"));
        reply.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        var all = new List<Entity>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            string id = e.GetProperty("entity_id").GetString(), kind = id[..id.IndexOf('.')];
            if (!Kinds.Any(k => k.kind == kind) || !(wanted.Count > 0 ? wanted.Contains(id) : Shown.Contains(kind))) continue;
            string name = e.TryGetProperty("attributes", out var a) && a.TryGetProperty("friendly_name", out var fn) ? fn.GetString() : null;
            all.Add(new Entity(id, kind, string.IsNullOrWhiteSpace(name) ? id : name, e.GetProperty("state").GetString()));
        }
        return wanted.Count > 0 ? all.OrderBy(e => wanted.IndexOf(e.Id)).ToList()
            : all.OrderBy(e => Array.IndexOf(Shown, e.Kind)).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>A tap: switches a light, runs a scene. Only entities the panel shows can be reached.</summary>
    public async Task Tap(string id)
    {
        var e = entities?.FirstOrDefault(x => x.Id == id);
        if (e == null) return;
        try
        {
            using var r = Request(HttpMethod.Post, url, token, $"/api/services/{e.Kind}/{Kinds.First(k => k.kind == e.Kind).service}");
            r.Content = new StringContent(JsonSerializer.Serialize(new { entity_id = id }), Encoding.UTF8, "application/json");
            using var reply = await http.SendAsync(r);
            reply.EnsureSuccessStatusCode();
            await Task.Delay(350);                          // the light needs a moment to report its new state
        }
        catch (Exception ex) { error = Explain(ex); return; }
        await Refresh();
    }

    static string Explain(Exception e) => e switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "Home Assistant doesn't accept the token",
        HttpRequestException { StatusCode: not null } h => "Home Assistant answered " + (int)h.StatusCode,
        TaskCanceledException => "Home Assistant doesn't answer",
        JsonException or KeyNotFoundException or InvalidOperationException => "The answer wasn't from Home Assistant",
        _ => "Can't reach Home Assistant",
    };

    /// <summary>"homeassistant.local:8123" and a pasted dashboard link both become "http://homeassistant.local:8123".</summary>
    static string CleanUrl(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://")) text = "http://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.GetLeftPart(UriPartial.Authority) : null;
    }

    Form dialog;
    public void ShowSettings()
    {
        if (dialog != null) { dialog.Activate(); return; }
        var f = new Form
        {
            Text = "TouchPanel: Home Assistant", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.Manual, AutoScaleMode = AutoScaleMode.Dpi, Font = new Font("Segoe UI", 10), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(14),
        };
        var urlBox = new TextBox { Width = 420, Text = url ?? "http://homeassistant.local:8123" };
        var tokenBox = new TextBox { Width = 420, UseSystemPasswordChar = true, PlaceholderText = Configured ? "saved; leave empty to keep it" : "" };
        var result = new Label { AutoSize = true, MaximumSize = new Size(420, 0), Text = "In Home Assistant: your profile > Security > Long-lived access tokens > Create token." };
        var save = new Button { Text = "Test and save", AutoSize = true };
        var forget = new Button { Text = "Remove", AutoSize = true, Enabled = Configured };
        save.Click += async (_, _) =>
        {
            string u = CleanUrl(urlBox.Text), t = tokenBox.Text.Trim().Length > 0 ? tokenBox.Text.Trim() : token;
            if (u == null || t == null) { result.Text = u == null ? "That isn't an address." : "The token is missing."; return; }
            // the saved token goes only to the address it was saved for
            if (tokenBox.Text.Trim().Length == 0 && u != url) { result.Text = "New address: please enter the token again."; return; }
            save.Enabled = false; result.Text = "Asking Home Assistant…";
            try
            {
                var list = await Read(u, t);
                Directory.CreateDirectory(Program.DataDir);
                File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Saved { Url = u, Token = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(t), null, DataProtectionScope.CurrentUser)) }));
                (url, token, entities, error) = (u, t, list, null);
                tokenBox.Clear(); forget.Enabled = true;
                result.Text = $"Connected and saved: {list.Count} lights and scenes on the panel.";
                Program.Log("Home Assistant connected");
            }
            catch (Exception e) { result.Text = e is IOException ? "Couldn't save: " + e.Message : Explain(e) + "."; }
            finally { save.Enabled = true; }
        };
        forget.Click += (_, _) => { try { File.Delete(SettingsFile); } catch { } url = token = error = null; entities = null; forget.Enabled = false; tokenBox.PlaceholderText = ""; result.Text = "Removed. The token still exists in Home Assistant: delete it there too if you don't need it."; };
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange(new Control[] { save, forget });
        var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        box.Controls.AddRange(new Control[] { new Label { Text = "Address", AutoSize = true }, urlBox, new Label { Text = "Long-lived access token", AutoSize = true, Margin = new Padding(3, 10, 3, 0) }, tokenBox, buttons, result });
        f.Controls.Add(box);
        f.Shown += (_, _) => { var a = Screen.PrimaryScreen.WorkingArea; f.Location = new Point(a.X + (a.Width - f.Width) / 2, a.Y + (a.Height - f.Height) / 3); f.Activate(); };
        f.FormClosed += (_, _) => { dialog = null; f.Dispose(); };
        dialog = f;
        f.Location = Screen.PrimaryScreen.WorkingArea.Location;
        f.Show();
    }
}
