using Windows.Media.Control;
using Windows.Storage.Streams;

namespace TouchPanel;

// "Now playing" from Windows' media controls (TIDAL, Spotify, browsers, media players ...):
// title, artist, cover, position in the track, shuffle/repeat, and the controls for all of it.
sealed class MediaControl
{
    GlobalSystemMediaTransportControlsSessionManager manager;
    string thumbKey, thumbData;

    public string Source { get; private set; }     // friendly name of the app playing, e.g. "TIDAL"
    public bool Playing { get; private set; }
    public string ThumbKey => thumbKey;
    public string ThumbData => thumbData;

    // Recently played: every track seen, newest first, with a small cover (kept small: it goes to the page).
    public record Played(string key, string title, string artist, string source, string at, string cover);
    public readonly List<Played> History = new();
    public int HistoryVersion { get; private set; }
    string lastTrack;

    public async Task<object> ReadAsync()
    {
        try
        {
            manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var s = manager.GetCurrentSession();
            if (s == null) { Playing = false; Source = null; return null; }
            var props = await s.TryGetMediaPropertiesAsync();
            var info = s.GetPlaybackInfo();
            Playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            Source = SourceName(s.SourceAppUserModelId);
            string key = s.SourceAppUserModelId + "|" + props.Title + "|" + props.Artist;
            if (key != thumbKey) { thumbKey = key; thumbData = await Thumbnail(props.Thumbnail); }
            string track = props.Title + "|" + props.Artist;
            if (!string.IsNullOrWhiteSpace(props.Title) && track != lastTrack)
            {
                lastTrack = track;
                History.RemoveAll(h => h.key == track);
                History.Insert(0, new Played(track, props.Title, props.Artist, Source, DateTime.Now.ToString("HH:mm"), Small(thumbData)));
                if (History.Count > 12) History.RemoveAt(History.Count - 1);
                HistoryVersion++;
            }

            // Position: the app reports it now and then; move it on by the time passed since.
            var tl = s.GetTimelineProperties();
            double start = tl.StartTime.TotalSeconds, end = tl.EndTime.TotalSeconds, pos = tl.Position.TotalSeconds;
            if (Playing && tl.LastUpdatedTime.Year > 2000) pos += (DateTimeOffset.Now - tl.LastUpdatedTime).TotalSeconds * (info.PlaybackRate ?? 1);
            double duration = Math.Max(0, end - start);

            return new
            {
                app = s.SourceAppUserModelId,
                source = Source,
                title = props.Title,
                artist = props.Artist,
                album = props.AlbumTitle,
                playing = Playing,
                canNext = info.Controls.IsNextEnabled,
                canPrev = info.Controls.IsPreviousEnabled,
                canSeek = info.Controls.IsPlaybackPositionEnabled && duration > 0,
                canShuffle = info.Controls.IsShuffleEnabled,
                canRepeat = info.Controls.IsRepeatEnabled,
                shuffle = info.IsShuffleActive ?? false,
                repeat = info.AutoRepeatMode?.ToString().ToLowerInvariant() ?? "none",   // none | track | list
                duration = Math.Round(duration),
                position = duration > 0 ? Math.Round(Math.Clamp(pos - start, 0, duration)) : 0,
                thumbKey,            // the cover itself goes to the page once per track (see PanelForm)
            };
        }
        catch { return null; }
    }

    public async Task CommandAsync(string action, double value = 0)
    {
        try
        {
            manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var s = manager.GetCurrentSession(); if (s == null) return;
            var info = s.GetPlaybackInfo();
            switch (action)
            {
                case "playpause": await s.TryTogglePlayPauseAsync(); break;
                case "next": await s.TrySkipNextAsync(); break;
                case "prev": await s.TrySkipPreviousAsync(); break;
                case "shuffle": await s.TryChangeShuffleActiveAsync(!(info.IsShuffleActive ?? false)); break;
                case "repeat":
                    var next = info.AutoRepeatMode switch
                    {
                        Windows.Media.MediaPlaybackAutoRepeatMode.None => Windows.Media.MediaPlaybackAutoRepeatMode.List,
                        Windows.Media.MediaPlaybackAutoRepeatMode.List => Windows.Media.MediaPlaybackAutoRepeatMode.Track,
                        _ => Windows.Media.MediaPlaybackAutoRepeatMode.None,
                    };
                    await s.TryChangeAutoRepeatModeAsync(next);
                    break;
                case "seek":
                    var tl = s.GetTimelineProperties();
                    await s.TryChangePlaybackPositionAsync((tl.StartTime + TimeSpan.FromSeconds(value)).Ticks);
                    break;
            }
        }
        catch { }
    }

    static string SourceName(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return null;
        string a = aumid.Contains('!') ? aumid[(aumid.LastIndexOf('!') + 1)..] : aumid;
        if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) a = a[..^4];
        if (aumid.Contains("TIDAL", StringComparison.OrdinalIgnoreCase)) return "TIDAL";
        if (aumid.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (System.Text.RegularExpressions.Regex.IsMatch(a, "^[0-9A-F]{16}$")) return "Firefox";   // Firefox registers a hash of its install path
        if (a.Equals("MSEdge", StringComparison.OrdinalIgnoreCase)) return "Edge";
        return a;
    }

    /// <summary>A 96 px JPEG version of a cover, as a data URL (a few KB instead of a few hundred).</summary>
    static string Small(string dataUrl)
    {
        if (dataUrl == null) return null;
        try
        {
            var bytes = Convert.FromBase64String(dataUrl[(dataUrl.IndexOf(',') + 1)..]);
            using var src = new System.Drawing.Bitmap(new MemoryStream(bytes));
            using var dst = new System.Drawing.Bitmap(96, 96);
            using (var g = System.Drawing.Graphics.FromImage(dst))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, 96, 96);
            }
            using var ms = new MemoryStream();
            dst.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg);
            return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch { return null; }
    }

    static async Task<string> Thumbnail(IRandomAccessStreamReference r)
    {
        if (r == null) return null;
        try
        {
            using var stream = await r.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 4_000_000) return null;
            var buffer = new byte[stream.Size];
            using var reader = new DataReader(stream);
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(buffer);
            string type = string.IsNullOrEmpty(stream.ContentType) ? "image/png" : stream.ContentType;
            return "data:" + type + ";base64," + Convert.ToBase64String(buffer);
        }
        catch { return null; }
    }
}
