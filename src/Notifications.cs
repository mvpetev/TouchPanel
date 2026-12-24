using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace TouchPanel;

// Windows' notification centre on the panel. Only the number of new ones shows by itself; what they say goes to the page
// only while the Notifications tab is open. (The "changed" event needs a packaged app, so this looks every few seconds.)
sealed class Notifications
{
    sealed record Item(uint Id, string App, string Title, string Text, DateTimeOffset At);

    volatile List<Item> items = new();
    DateTimeOffset seenUntil = DateTimeOffset.Now;
    bool busy; string problem;

    public readonly bool Enabled;
    public Notifications(bool enabled) => Enabled = enabled;

    public int New => items.Count(i => i.At > seenUntil);
    public void MarkSeen() => seenUntil = DateTimeOffset.Now;

    public async Task Refresh()
    {
        if (!Enabled || busy) return;
        busy = true;
        try
        {
            var listener = UserNotificationListener.Current;
            var access = listener.GetAccessStatus();
            if (access == UserNotificationListenerAccessStatus.Unspecified) access = await listener.RequestAccessAsync();
            if (access != UserNotificationListenerAccessStatus.Allowed) { SetProblem("Windows doesn't allow it: Settings > Privacy & security > Notifications"); return; }
            var list = new List<Item>();
            foreach (var n in await listener.GetNotificationsAsync(NotificationKinds.Toast))
            {
                try
                {
                    var texts = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new();
                    string app = "Windows"; try { app = n.AppInfo.DisplayInfo.DisplayName; } catch { }
                    list.Add(new Item(n.Id, app, texts.FirstOrDefault() ?? app, string.Join(" · ", texts.Skip(1)), n.CreationTime));
                }
                catch { }                                   // one unreadable notification doesn't hide the rest
            }
            items = list.OrderByDescending(i => i.At).ToList();
            problem = null;
        }
        catch (Exception e) { SetProblem("Notifications can't be read (" + e.GetType().Name + ")"); }
        finally { busy = false; }
    }

    void SetProblem(string text) { if (problem != text) Program.Log("notifications: " + text); problem = text; items = new(); }

    public void Dismiss(uint id)
    {
        Remove(id);
        items = items.Where(i => i.Id != id).ToList();
    }

    static void Remove(uint id)
    {
        try { UserNotificationListener.Current.RemoveNotification(id); }
        catch (Exception e) { Program.Log("notifications: one could not be removed (" + e.GetType().Name + ")"); }
    }

    /// <summary>Removes these, in Windows too, and looks again. Returns how many Windows still has. One by one and only
    /// what the panel listed, so one that arrives in the meantime isn't lost unread.</summary>
    public async Task<int> Clear(HashSet<uint> ids)
    {
        foreach (uint id in ids) Remove(id);
        int left = ids.Count;
        for (int i = 0; i < 6 && left > 0; i++)
        {
            await Task.Delay(200);
            while (busy) await Task.Delay(50);             // a look that began before the removal still lists them
            await Refresh();
            left = problem != null ? ids.Count : items.Count(n => ids.Contains(n.Id));
        }
        return left;
    }

    public object State() => new
    {
        problem,
        items = items.Select(i => new
        {
            id = i.Id, app = i.App, title = i.Title, text = i.Text.Length > 220 ? i.Text[..220] + "…" : i.Text,
            at = i.At.LocalDateTime.Date == DateTime.Today ? i.At.LocalDateTime.ToString("HH:mm") : i.At.LocalDateTime.ToString("ddd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        }).ToList(),
    };
}
