using System.Globalization;
using System.Text.Json;

namespace TouchPanel;

// Weather from Open-Meteo (free for noncommercial use, no account). Off until weatherPlace is set in config.json, because
// it is the one thing here that tells a server on the internet something: the place, every half hour.
sealed class Weather
{
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly string place;
    (double lat, double lon, string name)? where;
    DateTime next = DateTime.MinValue;
    bool busy, failedBefore;
    object now, detail;

    public Weather(string place) => this.place = place?.Trim() ?? "";
    public bool Enabled => place.Length > 0;

    /// <summary>One line for the top bar and the resting clock; null until the first answer.</summary>
    public object Now => now;
    public object Detail => detail;

    public async Task Tick()
    {
        if (!Enabled || busy || DateTime.Now < next) return;
        busy = true;
        try
        {
            where ??= await Find();
            if (where == null) { Program.Log("weather: place not found, check weatherPlace in config.json"); next = DateTime.MaxValue; return; }
            string F(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);     // 2 decimals = about 1 km
            using var doc = JsonDocument.Parse(await http.GetStringAsync(
                $"https://api.open-meteo.com/v1/forecast?latitude={F(where.Value.lat)}&longitude={F(where.Value.lon)}&current=temperature_2m,weather_code,is_day" +
                "&hourly=temperature_2m,weather_code,precipitation_probability,is_day&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=6"));
            Read(doc.RootElement);
            next = DateTime.Now.AddMinutes(30);
            if (failedBefore) { failedBefore = false; Program.Log("weather: back"); }
        }
        catch (Exception e)
        {
            next = DateTime.Now.AddMinutes(5);
            if (!failedBefore) { failedBefore = true; Program.Log("weather: " + e.GetType().Name); }
        }
        finally { busy = false; }
    }

    async Task<(double, double, string)?> Find()
    {
        // "51.5, -0.12" or a name; "Paris, US" picks the country
        var parts = place.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double la) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lo)) return (la, lo, "");
        using var doc = JsonDocument.Parse(await http.GetStringAsync("https://geocoding-api.open-meteo.com/v1/search?count=10&name=" + Uri.EscapeDataString(parts[0])));
        if (!doc.RootElement.TryGetProperty("results", out var results)) return null;
        var list = results.EnumerateArray().ToList();
        if (list.Count == 0) return null;
        var hit = list[0];
        if (parts.Length > 1)
            foreach (var r in list)
                if (new[] { "country", "country_code", "admin1" }.Any(k => r.TryGetProperty(k, out var v) && parts[^1].Equals(v.GetString(), StringComparison.OrdinalIgnoreCase))) { hit = r; break; }
        return (hit.GetProperty("latitude").GetDouble(), hit.GetProperty("longitude").GetDouble(), hit.GetProperty("name").GetString());
    }

    void Read(JsonElement r)
    {
        var c = r.GetProperty("current");
        var h = r.GetProperty("hourly");
        var d = r.GetProperty("daily");
        // Times come in the place's own time; its "current" time says where "now" is in the list of hours.
        string at = c.GetProperty("time").GetString();
        var hours = h.GetProperty("time").EnumerateArray().Select(t => t.GetString()).ToList();
        int first = Math.Max(0, hours.FindIndex(t => string.CompareOrdinal(t[..13], at[..13]) >= 0));
        int T(JsonElement e) => e.ValueKind == JsonValueKind.Number ? (int)Math.Round(e.GetDouble()) : 0;
        var (text, icon) = Code(T(c.GetProperty("weather_code")), T(c.GetProperty("is_day")) == 1);
        var days = Enumerable.Range(0, d.GetProperty("time").GetArrayLength()).Select(i => new
        {
            day = i == 0 ? "Today" : DateTime.Parse(d.GetProperty("time")[i].GetString(), CultureInfo.InvariantCulture).ToString("dddd", CultureInfo.InvariantCulture),
            icon = Code(T(d.GetProperty("weather_code")[i]), true).icon, text = Code(T(d.GetProperty("weather_code")[i]), true).text,
            max = T(d.GetProperty("temperature_2m_max")[i]), min = T(d.GetProperty("temperature_2m_min")[i]),
        }).ToList();
        now = new { temp = T(c.GetProperty("temperature_2m")), text, icon, max = days[0].max, min = days[0].min };
        detail = new
        {
            place = where.Value.name, days,
            hours = Enumerable.Range(first, Math.Min(12, hours.Count - first)).Select(i => new
            {
                h = hours[i][11..16], temp = T(h.GetProperty("temperature_2m")[i]), rain = T(h.GetProperty("precipitation_probability")[i]),
                icon = Code(T(h.GetProperty("weather_code")[i]), T(h.GetProperty("is_day")[i]) == 1).icon,
            }).ToList(),
        };
    }

    // WMO weather codes, as listed in Open-Meteo's documentation.
    static (string text, string icon) Code(int c, bool day) => c switch
    {
        0 => ("Clear", day ? "☀️" : "🌙"), 1 => ("Mostly clear", day ? "🌤️" : "🌙"), 2 => ("Partly cloudy", day ? "⛅" : "☁️"), 3 => ("Overcast", "☁️"),
        45 or 48 => ("Fog", "🌫️"), 51 or 53 or 55 => ("Drizzle", "🌦️"), 56 or 57 => ("Freezing drizzle", "🌧️"),
        61 => ("Light rain", "🌦️"), 63 => ("Rain", "🌧️"), 65 => ("Heavy rain", "🌧️"), 66 or 67 => ("Freezing rain", "🌧️"),
        71 => ("Light snow", "🌨️"), 73 => ("Snow", "🌨️"), 75 => ("Heavy snow", "❄️"), 77 => ("Snow grains", "🌨️"),
        80 or 81 => ("Showers", "🌦️"), 82 => ("Heavy showers", "🌧️"), 85 or 86 => ("Snow showers", "🌨️"),
        95 => ("Thunderstorm", "⛈️"), 96 or 99 => ("Thunderstorm, hail", "⛈️"), _ => ("", "·"),
    };
}
