using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TouchPanel;

// Network latency for the system panel: an ICMP ping every 2 s to the internet (config pingTarget, default 1.1.1.1)
// and to the router (the default gateway, looked up again every minute). Over the last 30 pings (one minute):
// ping (median of the last 5, so one slow reply doesn't jump the number), jitter (average change between consecutive
// replies: what makes online games rubber-band) and packet loss. A ping carries no data, only an echo request.
sealed class NetLatency : IDisposable
{
    const int Window = 30, TimeoutMs = 1000;
    readonly string target;
    readonly System.Threading.Timer timer;
    readonly object gate = new();
    readonly Queue<double?> net = new(), lan = new();   // null = no reply
    IPAddress gateway; DateTime gatewayAt = DateTime.MinValue;
    int busy;

    public NetLatency(string target, int intervalMs)
    {
        this.target = string.IsNullOrWhiteSpace(target) ? "1.1.1.1" : target.Trim();
        timer = new System.Threading.Timer(_ => _ = Tick(), null, 500, Math.Max(1000, intervalMs));
    }

    async Task Tick()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return;   // the previous round is still waiting for replies
        try
        {
            if ((DateTime.Now - gatewayAt).TotalSeconds > 60) { gateway = Gateway(); gatewayAt = DateTime.Now; }
            var tNet = Send(target);
            var tLan = gateway != null ? Send(gateway.ToString()) : Task.FromResult<double?>(null);
            var r = await Task.WhenAll(tNet, tLan);
            lock (gate) { Add(net, r[0]); if (gateway != null) Add(lan, r[1]); }
        }
        catch { }
        finally { Volatile.Write(ref busy, 0); }
    }

    static async Task<double?> Send(string host)
    {
        try
        {
            using var p = new Ping();
            var reply = await p.SendPingAsync(host, TimeoutMs);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch { return null; }
    }

    static void Add(Queue<double?> q, double? v) { q.Enqueue(v); while (q.Count > Window) q.Dequeue(); }

    // The IPv4 default gateway of the first network adapter that is up (the router).
    static IPAddress Gateway()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
        }
        catch { return null; }
    }

    public object State()
    {
        lock (gate)
        {
            if (net.Count == 0) return null;
            var all = net.ToArray();
            var ok = all.Where(v => v.HasValue).Select(v => v.Value).ToArray();
            var lastFew = all.Reverse().Take(5).Where(v => v.HasValue).Select(v => v.Value).OrderBy(v => v).ToArray();
            double? ping = lastFew.Length > 0 ? lastFew[lastFew.Length / 2] : null;
            double jitter = 0; int pairs = 0;
            for (int i = 1; i < all.Length; i++) if (all[i].HasValue && all[i - 1].HasValue) { jitter += Math.Abs(all[i].Value - all[i - 1].Value); pairs++; }
            var lanOk = lan.Where(v => v.HasValue).Select(v => v.Value).ToArray();
            return new
            {
                target,
                ping,
                jitter = pairs > 0 ? Math.Round(jitter / pairs, 1) : (double?)null,
                loss = Math.Round(100.0 * all.Count(v => !v.HasValue) / all.Length),
                min = ok.Length > 0 ? ok.Min() : (double?)null,
                max = ok.Length > 0 ? ok.Max() : (double?)null,
                samples = all.Select(v => v ?? -1).ToArray(),              // -1 = lost, for the sparkline
                router = lanOk.Length > 0 ? lanOk[^1] : (double?)null,
                routerLoss = lan.Count > 0 ? Math.Round(100.0 * lan.Count(v => !v.HasValue) / lan.Count) : (double?)null,
                gateway = gateway?.ToString(),
            };
        }
    }

    public void Dispose() => timer.Dispose();
}
