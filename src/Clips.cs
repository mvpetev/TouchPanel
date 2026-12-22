using System.Runtime.InteropServices;

namespace TouchPanel;

// Text snippets (config.json) and, if switched on, the last few texts copied to the clipboard; a tap puts one into the
// app in front. Copied texts are kept in memory only, never on disk or in the log. What password managers mark as
// private is skipped, an item disappears when its app clears the clipboard again, and what looks like a password is
// shown masked.
sealed class Clips
{
    sealed record Item(int Id, string Text, bool Secret, DateTime At);

    readonly List<Item> items = new();
    readonly bool history;
    int nextId = 1;
    uint ownSequence;               // clipboard changes up to this number were made by the panel itself

    public Clips(bool history) => this.history = history;
    public bool History => history;

    public void Listen(IntPtr window) { if (history && !AddClipboardFormatListener(window)) Program.Log("clipboard: can't listen, error " + Marshal.GetLastWin32Error()); }

    /// <summary>The clipboard changed (UI thread).</summary>
    public void Changed()
    {
        if (!history || GetClipboardSequenceNumber() <= ownSequence) return;
        try
        {
            var d = Clipboard.GetDataObject();
            if (d == null) return;
            var formats = d.GetFormats(false);
            if (formats.Length == 0)
            {
                // Emptied: password managers do that a while after copying, so the newest text goes too.
                if (items.Count > 0 && (DateTime.Now - items[0].At).TotalMinutes < 5) items.RemoveAt(0);
                return;
            }
            if (formats.Contains("ExcludeClipboardContentFromMonitorProcessing") || formats.Contains("Clipboard Viewer Ignore")) return;
            if (formats.Contains("CanIncludeInClipboardHistory") && d.GetData("CanIncludeInClipboardHistory") is MemoryStream ms && ms.ReadByte() == 0) return;
            if (d.GetData(DataFormats.UnicodeText) is not string text || string.IsNullOrWhiteSpace(text) || text.Length > 20_000) return;
            items.RemoveAll(i => i.Text == text);
            items.Insert(0, new Item(nextId++, text, LooksSecret(text), DateTime.Now));
            if (items.Count > 12) items.RemoveAt(items.Count - 1);
        }
        catch (ExternalException) { }          // another program has the clipboard open: this change is missed
        catch (Exception e) { Program.Log("clipboard: " + e.GetType().Name); }
    }

    // One word of 8 to 64 characters mixing letters, digits and usually symbols: shown as dots, still pastes.
    static bool LooksSecret(string t)
    {
        t = t.Trim();
        if (t.Length is < 8 or > 64 || t.Any(char.IsWhiteSpace) || t.Contains("://") || t.Contains('\\') || t.StartsWith("www.")) return false;
        int kinds = (t.Any(char.IsLower) ? 1 : 0) + (t.Any(char.IsUpper) ? 1 : 0) + (t.Any(char.IsDigit) ? 1 : 0) + (t.Any(c => !char.IsLetterOrDigit(c)) ? 1 : 0);
        return kinds >= 3;
    }

    public object State() => items.Select(i => new
    {
        id = i.Id, at = i.At.ToString("HH:mm"), length = i.Text.Length, secret = i.Secret,
        text = i.Secret ? null : i.Text.Trim() is var t && t.Length > 160 ? t[..160] + "…" : i.Text.Trim(),
    }).ToList();

    public void Clear() => items.Clear();
    public void Remove(int id) => items.RemoveAll(i => i.Id == id);

    public bool PasteItem(int id, IntPtr window)
    {
        var item = items.FirstOrDefault(i => i.Id == id);
        return item != null && Put(item.Text) && KeySender.Send("Ctrl+V", 30, KeySender.LayoutOf(window));
    }

    /// <summary>One line is typed, which leaves the clipboard alone. Several lines are pasted, because typed line ends
    /// would send a chat message early; copied text is put back afterwards.</summary>
    public void Insert(string snippet, IntPtr window)
    {
        string text = snippet.Replace("{date}", DateTime.Now.ToString("d")).Replace("{time}", DateTime.Now.ToString("t"));
        if (!text.Contains('\n')) { KeySender.Type(text, window); return; }
        string before = null;
        try { if (Clipboard.ContainsText()) before = Clipboard.GetText(); } catch { }
        if (!Put(text.Replace("\r\n", "\n").Replace("\n", "\r\n"))) return;
        KeySender.Send("Ctrl+V", 30, KeySender.LayoutOf(window));
        if (before == null) return;
        var t = new System.Windows.Forms.Timer { Interval = 900 };
        t.Tick += (_, _) => { t.Dispose(); if (GetClipboardSequenceNumber() == ownSequence) Put(before); };
        t.Start();
    }

    bool Put(string text)
    {
        try { Clipboard.SetDataObject(text, true, 5, 60); ownSequence = GetClipboardSequenceNumber(); return true; }
        catch (Exception e) { Program.Log("clipboard: " + e.GetType().Name); return false; }
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
}
