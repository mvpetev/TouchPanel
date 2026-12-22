using System.Diagnostics;
using System.Media;

namespace TouchPanel;

// One countdown and one stopwatch. They live in the app, not in the page, so reloading the page doesn't lose them.
sealed class Timers
{
    DateTime? ends;                 // running: when it ends (UTC, so it stays right over sleep)
    TimeSpan left, total;           // paused: what's left
    bool paused;
    DateTime? ringing;
    SoundPlayer sound;
    readonly Stopwatch watch = new();

    public void Start(int seconds)
    {
        StopRing();
        total = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 24 * 3600));
        ends = DateTime.UtcNow + total; paused = false;
    }

    public void Add(int seconds)
    {
        if (ringing != null || (ends == null && !paused)) { if (seconds > 0) Start(seconds); return; }
        var d = TimeSpan.FromSeconds(seconds);
        if (paused) { if (left + d > TimeSpan.Zero) { left += d; total += d; } }
        else if (ends + d > DateTime.UtcNow) { ends += d; total += d; }
    }

    public void PauseOrResume()
    {
        if (paused) { ends = DateTime.UtcNow + left; paused = false; }
        else if (ends != null) { left = ends.Value - DateTime.UtcNow; ends = null; paused = true; }
    }

    public void Cancel() { StopRing(); ends = null; paused = false; }

    public void WatchToggle() { if (watch.IsRunning) watch.Stop(); else watch.Start(); }
    public void WatchReset() => watch.Reset();

    /// <summary>Called every tick: rings when the time is up, and falls silent by itself after a minute.</summary>
    public void Tick()
    {
        if (ends != null && DateTime.UtcNow >= ends) { ends = null; ringing = DateTime.UtcNow; Ring(); }
        if (ringing != null && sound != null && (DateTime.UtcNow - ringing.Value).TotalSeconds > 60) Silence();
    }

    void Ring()
    {
        try
        {
            var wav = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav");
            if (!File.Exists(wav)) { SystemSounds.Exclamation.Play(); return; }
            sound = new SoundPlayer(wav); sound.PlayLooping();
        }
        catch (Exception e) { Program.Log("timer sound: " + e.Message); }
    }

    void Silence() { try { sound?.Stop(); sound?.Dispose(); } catch { } sound = null; }
    void StopRing() { Silence(); ringing = null; }

    public object State() => new
    {
        active = ends != null || paused, paused, ringing = ringing != null,
        leftMs = Math.Max(0, Math.Round((paused ? left : ends != null ? ends.Value - DateTime.UtcNow : TimeSpan.Zero).TotalMilliseconds)),
        totalMs = Math.Round(total.TotalMilliseconds),
        watchMs = watch.ElapsedMilliseconds, watchRunning = watch.IsRunning,
    };
}
