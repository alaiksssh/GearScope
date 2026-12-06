using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;

namespace GearScope.Monitoring
{
    /// <summary>
    /// What GearScope itself costs: CPU % of the whole PC since the previous call, and
    /// its memory as Task Manager shows it (private working set). Also gives memory back
    /// to Windows when nothing is on screen.
    /// </summary>
    public static class SelfUsage
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MemCounters
        {
            public uint cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                           QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage,
                           PrivateUsage, PrivateWorkingSetSize;
            public ulong SharedCommitUsage;
        }
        [System.Runtime.InteropServices.DllImport("psapi.dll")]
        static extern bool GetProcessMemoryInfo(IntPtr h, ref MemCounters c, uint size);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(IntPtr h, out long create, out long exit, out long kernel, out long user);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool SetProcessWorkingSetSize(IntPtr h, IntPtr min, IntPtr max);

        static long _lastCpu, _lastTick;

        /// <summary>Private working set in bytes (the "Memory" column of Task Manager).</summary>
        public static long Memory()
        {
            var c = new MemCounters { cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemCounters>() };
            if (!GetProcessMemoryInfo(GetCurrentProcess(), ref c, c.cb)) return Environment.WorkingSet;
            return (long)c.PrivateWorkingSetSize.ToUInt64();
        }

        /// <summary>Committed private memory in bytes (reserved for the process, resident or not).</summary>
        public static long Commit()
        {
            var c = new MemCounters { cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemCounters>() };
            return GetProcessMemoryInfo(GetCurrentProcess(), ref c, c.cb) ? (long)c.PrivateUsage.ToUInt64() : 0;
        }

        /// <summary>CPU used since the previous call, in % of the whole PC (all cores). -1 on the first call.</summary>
        public static double Cpu()
        {
            GetProcessTimes(GetCurrentProcess(), out _, out _, out long k, out long u);
            long cpu = k + u, tick = DateTime.UtcNow.Ticks;
            double pct = -1;
            if (_lastTick > 0 && tick > _lastTick)
                pct = (cpu - _lastCpu) * 100.0 / (tick - _lastTick) / Environment.ProcessorCount;
            _lastCpu = cpu; _lastTick = tick;
            return pct;
        }

        /// <summary>Frees the unused .NET memory and lets Windows take back the pages we don't touch.</summary>
        public static void Trim()
        {
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            }
            catch { }
        }
    }

    /// <summary>
    /// Network latency: one ICMP ping every 2 s to Settings.PingHost (1.1.1.1 by default),
    /// on its own thread, only while a ping value is on screen (Active).
    /// </summary>
    public sealed class PingReader : IDisposable
    {
        public struct Stats
        {
            /// <summary>Last answer in ms, null = timeout / no answer yet.</summary>
            public double? Last;
            public double Avg, Jitter, Loss;
            public string Host;
            public bool HasData;
        }

        public volatile bool Active;
        readonly object _gate = new object();
        /// <summary>Last 30 results (NaN = lost).</summary>
        readonly Queue<double> _recent = new Queue<double>();
        Stats _stats;
        Thread _thread;
        volatile bool _run = true;
        readonly AutoResetEvent _wake = new AutoResetEvent(false);

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "ping", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public Stats Snapshot() { lock (_gate) return _stats; }

        void Loop()
        {
            using var ping = new Ping();
            string host = null;
            while (_run)
            {
                if (!Active) { _wake.WaitOne(1000); continue; }
                string h = string.IsNullOrWhiteSpace(Settings.Current.PingHost) ? "1.1.1.1" : Settings.Current.PingHost.Trim();
                if (h != host) { host = h; lock (_gate) { _recent.Clear(); _stats = new Stats { Host = h }; } }
                double ms = double.NaN;
                try
                {
                    var r = ping.Send(host, 1000);
                    if (r.Status == IPStatus.Success) ms = r.RoundtripTime;
                }
                catch { }
                lock (_gate)
                {
                    _recent.Enqueue(ms);
                    while (_recent.Count > 30) _recent.Dequeue();
                    var ok = _recent.Where(v => !double.IsNaN(v)).ToList();
                    double jit = 0;
                    var arr = _recent.ToArray();
                    int n = 0;
                    for (int i = 1; i < arr.Length; i++)
                        if (!double.IsNaN(arr[i]) && !double.IsNaN(arr[i - 1])) { jit += Math.Abs(arr[i] - arr[i - 1]); n++; }
                    _stats = new Stats
                    {
                        Host = host,
                        HasData = true,
                        Last = double.IsNaN(ms) ? (double?)null : ms,
                        Avg = ok.Count > 0 ? ok.Average() : 0,
                        Jitter = n > 0 ? jit / n : 0,
                        Loss = arr.Length > 0 ? 100.0 * arr.Count(double.IsNaN) / arr.Length : 0
                    };
                }
                _wake.WaitOne(2000);
            }
        }

        public void Dispose() { _run = false; _wake.Set(); }
    }

    /// <summary>
    /// Battery level of each wireless device over the last 7 days, kept in
    /// %APPDATA%\GearScope\battery_history.tsv (name, unix time, percent, charging).
    /// A sample is written when the level or the charging state changes (at most once a
    /// minute) and every 10 minutes otherwise, so a gap longer than 25 minutes means the
    /// device (or the app) was off.
    /// </summary>
    public sealed class BatteryHistory
    {
        public struct Sample
        {
            public DateTime T;
            public int Pct;
            public bool Charging;
        }

        public static readonly BatteryHistory Instance = new BatteryHistory();
        public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
        public static readonly TimeSpan GapAfter = TimeSpan.FromMinutes(25);

        readonly object _gate = new object();
        readonly Dictionary<string, List<Sample>> _data = new Dictionary<string, List<Sample>>(StringComparer.OrdinalIgnoreCase);
        bool _loaded;
        static string FilePath => Path.Combine(Paths.DataDir, "battery_history.tsv");

        void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(FilePath)) return;
                var limit = DateTime.UtcNow - Keep;
                foreach (var line in File.ReadLines(FilePath))
                {
                    var p = line.Split('\t');
                    if (p.Length < 4 || !long.TryParse(p[1], out long unix) || !int.TryParse(p[2], out int pct)) continue;
                    var t = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
                    if (t < limit) continue;
                    if (!_data.TryGetValue(p[0], out var list)) _data[p[0]] = list = new List<Sample>();
                    list.Add(new Sample { T = t, Pct = pct, Charging = p[3] == "1" });
                }
                foreach (var l in _data.Values) l.Sort((a, b) => a.T.CompareTo(b.T));
                // rewrite without the samples older than 7 days
                var sb = new StringBuilder();
                foreach (var kv in _data)
                    foreach (var s in kv.Value) sb.Append(Line(kv.Key, s));
                if (!Settings.ReadOnly) File.WriteAllText(FilePath, sb.ToString());
            }
            catch (Exception ex) { Log.Error("battery history", ex); }
        }

        static string Line(string name, Sample s) =>
            name + "\t" + new DateTimeOffset(s.T).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + "\t" + s.Pct + "\t" + (s.Charging ? "1" : "0") + "\n";

        static string Clean(string name) => (name ?? "").Replace('\t', ' ').Replace('\n', ' ').Trim();

        /// <summary>Called by the engine on every loop with the current devices.</summary>
        public void Record(IEnumerable<DeviceState> devices)
        {
            var now = DateTime.UtcNow;
            StringBuilder add = null;
            lock (_gate)
            {
                EnsureLoaded();
                foreach (var d in devices)
                {
                    if (d.Pct < 0) continue;
                    string name = Clean(d.Name);
                    if (name.Length == 0) continue;
                    if (!_data.TryGetValue(name, out var list)) _data[name] = list = new List<Sample>();
                    if (list.Count > 0)
                    {
                        var last = list[list.Count - 1];
                        bool changed = last.Pct != d.Pct || last.Charging != d.Charging;
                        double age = (now - last.T).TotalSeconds;
                        if (changed ? age < 60 : age < 600) continue;
                    }
                    var s = new Sample { T = now, Pct = d.Pct, Charging = d.Charging };
                    list.Add(s);
                    while (list.Count > 0 && now - list[0].T > Keep) list.RemoveAt(0);
                    (add ??= new StringBuilder()).Append(Line(name, s));
                }
            }
            if (add != null && !Settings.ReadOnly)
                try { File.AppendAllText(FilePath, add.ToString()); } catch { }
        }

        readonly Dictionary<string, (double rate, DateTime at)> _rates = new Dictionary<string, (double, DateTime)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Measured speed in % per hour over the 7 days of history, on battery
        /// (<paramref name="charging"/> false) or while charging. Each run (same state, no
        /// gap, level going one way) counts from its first 1 % step to its last one.
        /// 0 until 3 steps are measured. Cached 5 minutes, so it costs nothing per loop.
        /// </summary>
        public double Rate(string name, bool charging)
        {
            lock (_gate)
            {
                EnsureLoaded();
                name = Clean(name);
                string key = (charging ? "+" : "-") + name;
                var now = DateTime.UtcNow;
                if (_rates.TryGetValue(key, out var c) && (now - c.at).TotalMinutes < 5) return c.rate;
                double steps = 0, hours = 0;
                if (_data.TryGetValue(name, out var list))
                {
                    int i = 0;
                    while (i < list.Count)
                    {
                        if (list[i].Charging != charging) { i++; continue; }
                        int first = -1, last = -1, j = i;
                        while (j + 1 < list.Count)
                        {
                            Sample a = list[j], b = list[j + 1];
                            int diff = charging ? b.Pct - a.Pct : a.Pct - b.Pct;
                            if (b.Charging != charging || diff < 0 || b.T - a.T > GapAfter) break;
                            if (diff > 0) { if (first < 0) first = j + 1; last = j + 1; }
                            j++;
                        }
                        if (first >= 0 && last > first)
                        {
                            steps += Math.Abs(list[last].Pct - list[first].Pct);
                            hours += (list[last].T - list[first].T).TotalHours;
                        }
                        i = j + 1;
                    }
                }
                double rate = steps >= 3 && hours > 0.1 ? steps / hours : 0;
                _rates[key] = (rate, now);
                return rate;
            }
        }

        /// <summary>Samples of one device in the last <paramref name="span"/>, plus the one just before (start of the line).</summary>
        public Sample[] Get(string name, TimeSpan span)
        {
            lock (_gate)
            {
                EnsureLoaded();
                if (!_data.TryGetValue(Clean(name), out var list) || list.Count == 0) return Array.Empty<Sample>();
                var from = DateTime.UtcNow - span;
                int i = list.FindIndex(s => s.T >= from);
                if (i < 0) return new[] { list[list.Count - 1] };
                return list.Skip(Math.Max(0, i - 1)).ToArray();
            }
        }
    }
}
