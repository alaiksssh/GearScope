using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace GearScope.Monitoring
{
    public class CpuData
    {
        public string Name;
        public float? Load, Temp, ClockMHz, PowerW;
        public float[] Threads = Array.Empty<float>();
    }

    public class GpuData
    {
        public string Name;
        public float? Load, Temp, HotSpot, MemUsedMB, MemTotalMB, ClockMHz, PowerW, FanRpm, FanPct;
    }

    public class DiskSensor
    {
        public string Name { get; set; }
        public float? Temp { get; set; }
        public float? Activity { get; set; }
        public float? ReadBps { get; set; }
        public float? WriteBps { get; set; }
    }

    public class NamedValue
    {
        public string Name { get; set; }
        public string Value { get; set; }
        public string Kind { get; set; }
    }

    /// <summary>
    /// LibreHardwareMonitor wrapper. Must be used from a single thread (the engine thread).
    /// Admin rights + PawnIO driver give CPU temperatures, SMART and motherboard sensors.
    /// </summary>
    public sealed class HardwareReader : IDisposable
    {
        Computer _pc;
        IHardware _cpu, _gpu, _board;
        List<IHardware> _storage = new List<IHardware>();
        public string BoardName { get; private set; } = "";
        public bool Ready { get; private set; }

        public void Open()
        {
            try
            {
                _pc = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMotherboardEnabled = true,
                    IsStorageEnabled = true,
                    IsMemoryEnabled = false,
                    IsNetworkEnabled = false,
                    IsControllerEnabled = false,
                    IsPsuEnabled = false,
                    IsBatteryEnabled = false,
                };
                _pc.Open();
                foreach (var hw in _pc.Hardware)
                {
                    switch (hw.HardwareType)
                    {
                        case HardwareType.Cpu: _cpu ??= hw; break;
                        case HardwareType.Motherboard: _board ??= hw; BoardName = hw.Name; break;
                        case HardwareType.Storage: _storage.Add(hw); break;
                    }
                }
                // Discrete GPU first (AMD / NVIDIA), then the one with the most memory
                var gpus = _pc.Hardware.Where(h => h.HardwareType == HardwareType.GpuAmd || h.HardwareType == HardwareType.GpuNvidia
                                                   || h.HardwareType == HardwareType.GpuIntel).ToList();
                foreach (var g in gpus) g.Update();
                _gpu = gpus.OrderByDescending(g => g.HardwareType == HardwareType.GpuIntel ? 0 : 1)
                           .ThenByDescending(g => Find(g, SensorType.SmallData, "GPU Memory Total") ?? 0)
                           .FirstOrDefault();
                Ready = true;
                Log.Write("LHM open: cpu=" + _cpu?.Name + " gpu=" + _gpu?.Name + " board=" + BoardName + " disks=" + _storage.Count);
            }
            catch (Exception ex) { Log.Error("LHM open", ex); }
        }

        static void UpdateTree(IHardware hw)
        {
            if (hw == null) return;
            try
            {
                hw.Update();
                foreach (var s in hw.SubHardware) s.Update();
            }
            catch { }
        }

        static float? Find(IHardware hw, SensorType type, params string[] names)
        {
            if (hw == null) return null;
            foreach (var n in names)
                foreach (var s in hw.Sensors)
                    if (s.SensorType == type && string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase) && s.Value.HasValue)
                        return s.Value;
            return null;
        }

        public CpuData ReadCpu()
        {
            var d = new CpuData { Name = CleanCpuName(_cpu?.Name) };
            if (_cpu == null) return d;
            UpdateTree(_cpu);
            d.Load = Find(_cpu, SensorType.Load, "CPU Total");
            d.Temp = Find(_cpu, SensorType.Temperature, "Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Core (Tdie)", "Core Average");
            if (d.Temp == null)
            {
                var t = _cpu.Sensors.Where(s => s.SensorType == SensorType.Temperature && s.Value > 0 && !s.Name.Contains("Distance"))
                                    .Select(s => s.Value).FirstOrDefault();
                d.Temp = t;
            }
            d.PowerW = Find(_cpu, SensorType.Power, "Package", "CPU Package");
            var clocks = _cpu.Sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core #") && s.Value > 0)
                                     .Select(s => s.Value.Value).ToList();
            if (clocks.Count > 0) d.ClockMHz = clocks.Average();
            var threads = _cpu.Sensors.Where(s => s.SensorType == SensorType.Load && s.Name.StartsWith("CPU Core #") && !s.Name.Contains("Max"))
                                      .OrderBy(s => s.Index).Select(s => s.Value ?? 0).ToArray();
            d.Threads = threads;
            return d;
        }

        public GpuData ReadGpu()
        {
            var d = new GpuData { Name = _gpu?.Name };
            if (_gpu == null) return d;
            UpdateTree(_gpu);
            d.Load = Find(_gpu, SensorType.Load, "GPU Core");
            if (d.Load == null)
            {
                var d3d = _gpu.Sensors.Where(s => s.SensorType == SensorType.Load && s.Name.StartsWith("D3D") && s.Value.HasValue)
                                      .Select(s => s.Value.Value).DefaultIfEmpty(0).Max();
                d.Load = d3d;
            }
            d.Temp = Find(_gpu, SensorType.Temperature, "GPU Core", "GPU Temperature");
            d.HotSpot = Find(_gpu, SensorType.Temperature, "GPU Hot Spot");
            d.MemUsedMB = Find(_gpu, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used");
            d.MemTotalMB = Find(_gpu, SensorType.SmallData, "GPU Memory Total", "D3D Dedicated Memory Total");
            d.ClockMHz = Find(_gpu, SensorType.Clock, "GPU Core");
            d.PowerW = Find(_gpu, SensorType.Power, "GPU Package", "GPU Power", "GPU Core");
            d.FanRpm = _gpu.Sensors.Where(s => s.SensorType == SensorType.Fan && s.Value.HasValue).Select(s => s.Value).FirstOrDefault();
            d.FanPct = _gpu.Sensors.Where(s => s.SensorType == SensorType.Control && s.Value.HasValue).Select(s => s.Value).FirstOrDefault();
            return d;
        }

        public List<DiskSensor> ReadDisks()
        {
            var list = new List<DiskSensor>();
            foreach (var hw in _storage)
            {
                UpdateTree(hw);
                list.Add(new DiskSensor
                {
                    Name = hw.Name,
                    Temp = hw.Sensors.Where(s => s.SensorType == SensorType.Temperature && s.Value > 0).Select(s => s.Value).FirstOrDefault(),
                    Activity = Find(hw, SensorType.Load, "Total Activity"),
                    ReadBps = Find(hw, SensorType.Throughput, "Read Rate"),
                    WriteBps = Find(hw, SensorType.Throughput, "Write Rate"),
                });
            }
            return list;
        }

        /// <summary>Motherboard temperatures and fans (needs admin + PawnIO).</summary>
        public List<NamedValue> ReadBoard()
        {
            var list = new List<NamedValue>();
            if (_board == null) return list;
            UpdateTree(_board);
            foreach (var sub in _board.SubHardware)
            {
                foreach (var s in sub.Sensors)
                {
                    if (!s.Value.HasValue) continue;
                    if (s.SensorType == SensorType.Temperature && s.Value > 0 && s.Value < 125)
                        list.Add(new NamedValue { Name = s.Name, Value = Math.Round(s.Value.Value) + " °C", Kind = "temp" });
                    else if (s.SensorType == SensorType.Fan && s.Value > 0)
                        list.Add(new NamedValue { Name = s.Name, Value = Math.Round(s.Value.Value) + " RPM", Kind = "fan" });
                }
            }
            return list;
        }

        /// <summary>Text dump of every sensor (for "--dump-sensors" and troubleshooting).</summary>
        public string Dump()
        {
            var sb = new StringBuilder();
            if (_pc == null) return "not opened";
            foreach (var hw in _pc.Hardware)
            {
                UpdateTree(hw);
                sb.AppendLine("== " + hw.HardwareType + " | " + hw.Name);
                foreach (var s in hw.Sensors) sb.AppendLine("   " + s.SensorType + " | " + s.Name + " | " + s.Value);
                foreach (var sub in hw.SubHardware)
                {
                    sb.AppendLine("  -- " + sub.HardwareType + " | " + sub.Name);
                    foreach (var s in sub.Sensors) sb.AppendLine("     " + s.SensorType + " | " + s.Name + " | " + s.Value);
                }
            }
            return sb.ToString();
        }

        static string CleanCpuName(string n)
        {
            if (string.IsNullOrEmpty(n)) return "CPU";
            foreach (var junk in new[] { "(R)", "(TM)", "(tm)", " CPU", " Processor" }) n = n.Replace(junk, "");
            int at = n.IndexOf(" @", StringComparison.Ordinal);
            if (at > 0) n = n.Substring(0, at);
            n = System.Text.RegularExpressions.Regex.Replace(n, @"\s+\d+-Core$", "");
            return n.Trim();
        }

        public void Dispose()
        {
            try { _pc?.Close(); } catch { }
        }
    }

    // ------------------------------------------------------------------
    //  Windows-only readers (no admin needed)
    // ------------------------------------------------------------------
    public static class SystemReaders
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        public struct Mem { public double Total, Used, CommitTotal, CommitUsed; }

        public static Mem ReadMemory()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref m)) return default;
            return new Mem
            {
                Total = m.ullTotalPhys,
                Used = m.ullTotalPhys - m.ullAvailPhys,
                CommitTotal = m.ullTotalPageFile,
                CommitUsed = m.ullTotalPageFile - m.ullAvailPageFile,
            };
        }

        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        static long _pIdle, _pKernel, _pUser;

        /// <summary>CPU usage without LHM (fallback when LHM gives nothing).</summary>
        public static float? CpuLoadFallback()
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
            long di = idle - _pIdle, dk = kernel - _pKernel, du = user - _pUser;
            bool first = _pKernel == 0;
            _pIdle = idle; _pKernel = kernel; _pUser = user;
            long total = dk + du;
            if (first || total <= 0) return null;
            return (float)Math.Max(0, Math.Min(100, (total - di) * 100.0 / total));
        }
    }

    /// <summary>RAM modules name and the memory used by Windows itself (same as the Rainmeter collector).</summary>
    public static class RamInfo
    {
        /// <summary>Last failure (shown by --selftest, written once to the log).</summary>
        public static string LastError;

        static void Fail(string what, Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            string msg = what + ": " + ex.GetType().Name + " " + ex.Message;
            if (msg != LastError) Log.Write("RAM " + msg);
            LastError = msg;
        }

        /// <summary>"Patriot 2x16 GB DDR5 6000 MT/s".</summary>
        public static string ModulesName()
        {
            try
            {
                using var s = new System.Management.ManagementObjectSearcher("SELECT Manufacturer, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory");
                var mods = s.Get().Cast<System.Management.ManagementObject>().ToList();
                if (mods.Count == 0) return "RAM";
                string maker = (mods[0]["Manufacturer"] as string ?? "").Trim();
                if (maker.Length > 1 && maker.All(char.IsUpper)) maker = maker[0] + maker.Substring(1).ToLowerInvariant();
                if (maker.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || maker.StartsWith("0x")) maker = "";
                double gb = Convert.ToDouble(mods[0]["Capacity"] ?? 0d) / 1073741824d;
                int type = Convert.ToInt32(mods[0]["SMBIOSMemoryType"] ?? 0);
                string ddr = type switch { 34 => "DDR5", 26 => "DDR4", 24 => "DDR3", 35 => "LPDDR5", 30 => "LPDDR4", _ => "" };
                int speed = Convert.ToInt32(mods[0]["ConfiguredClockSpeed"] ?? mods[0]["Speed"] ?? 0);
                string name = (maker + " " + mods.Count + "x" + Math.Round(gb) + " GB " + ddr + (speed > 0 ? " " + speed + " MT/s" : "")).Trim();
                return System.Text.RegularExpressions.Regex.Replace(name, @"\s+", " ");
            }
            catch (Exception ex) { Fail("name", ex); return "RAM"; }
        }

        static readonly HashSet<string> WinProcNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "fontdrvhost", "dwm",
            "memcompression", "secure system", "msmpeng", "nissrv", "securityhealthservice", "sgrmbroker", "spoolsv", "searchindexer",
            "searchprotocolhost", "searchfilterhost", "crossdeviceresume", "shellhost", "aggregatorhost", "ngciso"
        };
        static readonly HashSet<string> UserTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "powershell", "pwsh", "cmd", "conhost", "openconsole", "windowsterminal", "wscript", "cscript", "taskmgr", "notepad",
            "mspaint", "regedit", "mmc", "perfmon", "resmon", "msinfo32", "write", "wordpad", "charmap", "snippingtool", "calc"
        };

        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>Kernel (pools + drivers) + private memory of the Windows processes
        /// (in C:\Windows or protected system ones), without the tools you start yourself.</summary>
        public static string WindowsUsage()
        {
            try
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
                double sum = 0;
                using (var s = new System.Management.ManagementObjectSearcher("SELECT Name, IDProcess, WorkingSetPrivate FROM Win32_PerfFormattedData_PerfProc_Process"))
                    foreach (System.Management.ManagementObject p in s.Get())
                    {
                        string name = System.Text.RegularExpressions.Regex.Replace(p["Name"] as string ?? "", @"#\d+$", "");
                        if (name == "_Total" || name == "Idle" || name == "Memory Compression" || UserTools.Contains(name)) continue;
                        string path = ImagePath(Convert.ToInt32(p["IDProcess"]));
                        bool isWin = path != null
                            ? path.StartsWith(win, StringComparison.OrdinalIgnoreCase) || path.Contains("Windows Defender", StringComparison.OrdinalIgnoreCase)
                            : WinProcNames.Contains(name);
                        if (isWin) sum += Convert.ToDouble(p["WorkingSetPrivate"]);
                    }
                using (var s = new System.Management.ManagementObjectSearcher("SELECT PoolNonpagedBytes, PoolPagedResidentBytes, SystemDriverResidentBytes, SystemCodeResidentBytes FROM Win32_PerfFormattedData_PerfOS_Memory"))
                    foreach (System.Management.ManagementObject m in s.Get())
                        sum += Convert.ToDouble(m["PoolNonpagedBytes"]) + Convert.ToDouble(m["PoolPagedResidentBytes"])
                             + Convert.ToDouble(m["SystemDriverResidentBytes"]) + Convert.ToDouble(m["SystemCodeResidentBytes"]);
                return (sum / 1073741824d).ToString("0.0") + " GB";
            }
            catch (Exception ex) { Fail("windows", ex); return "n/a"; }
        }
    }

    public class DriveData
    {
        public string Letter, Label;
        public double Total, Free;
        public bool Removable;
    }

    public static class DriveReader
    {
        public static List<DriveData> Read()
        {
            var list = new List<DriveData>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    // type first: IsReady on a disconnected network drive (mapped only in the
                    // non-elevated session) blocks the engine thread for minutes
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    if (!d.IsReady) continue;
                    if (d.TotalSize <= 0) continue;
                    list.Add(new DriveData
                    {
                        Letter = d.Name.TrimEnd('\\'),
                        Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? Loc.T(d.DriveType == DriveType.Removable ? "Drv.Removable" : "Drv.Local") : d.VolumeLabel,
                        Total = d.TotalSize,
                        Free = d.AvailableFreeSpace,
                        Removable = d.DriveType == DriveType.Removable,
                    });
                }
                catch { }
            }
            return list;
        }
    }

    public sealed class NetReader
    {
        NetworkInterface _nic;
        DateTime _pick = DateTime.MinValue;
        long _rx, _tx;
        DateTime _t;
        public long SessionRx, SessionTx;
        public string Adapter = "";

        void Pick()
        {
            _pick = DateTime.UtcNow;
            try
            {
                var best = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up
                                && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                                && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .Select(n =>
                    {
                        bool gw = false;
                        try { gw = n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any)); } catch { }
                        long bytes = 0;
                        try { var s = n.GetIPStatistics(); bytes = s.BytesReceived + s.BytesSent; } catch { }
                        return (n, gw, bytes);
                    })
                    .OrderByDescending(x => x.gw).ThenByDescending(x => x.bytes)
                    .Select(x => x.n).FirstOrDefault();
                if (best?.Id != _nic?.Id) { _nic = best; _rx = 0; _tx = 0; }
                Adapter = _nic?.Name ?? "";
            }
            catch { }
        }

        /// <summary>Returns (down, up) in bytes per second.</summary>
        public (double down, double up) Read()
        {
            if (_nic == null || (DateTime.UtcNow - _pick).TotalSeconds > 30) Pick();
            if (_nic == null) return (0, 0);
            try
            {
                var s = _nic.GetIPStatistics();
                var now = DateTime.UtcNow;
                double down = 0, up = 0;
                if (_rx > 0)
                {
                    double dt = Math.Max(0.2, (now - _t).TotalSeconds);
                    long drx = Math.Max(0, s.BytesReceived - _rx), dtx = Math.Max(0, s.BytesSent - _tx);
                    down = drx / dt; up = dtx / dt;
                    SessionRx += drx; SessionTx += dtx;
                }
                _rx = s.BytesReceived; _tx = s.BytesSent; _t = now;
                return (down, up);
            }
            catch { _nic = null; return (0, 0); }
        }
    }

    public class ProcData
    {
        public string Name { get; set; }
        public string Value { get; set; }
        public double Pct { get; set; }
    }

    /// <summary>Top processes by CPU and by memory, grouped by name.</summary>
    public sealed class ProcessReader
    {
        Dictionary<int, TimeSpan> _prev = new Dictionary<int, TimeSpan>();
        DateTime _prevT;
        static readonly int Cores = Environment.ProcessorCount;

        public (List<ProcData> cpu, List<ProcData> ram) Read(double totalRam)
        {
            var now = DateTime.UtcNow;
            double dt = (now - _prevT).TotalMilliseconds;
            var next = new Dictionary<int, TimeSpan>();
            var cpu = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var ram = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    if (p.Id == 0) continue;
                    string name = p.ProcessName;
                    if (name == "Idle" || name == "Memory Compression") continue;
                    ram[name] = (ram.TryGetValue(name, out var r) ? r : 0) + p.WorkingSet64;
                    TimeSpan t;
                    try { t = p.TotalProcessorTime; } catch { continue; }
                    next[p.Id] = t;
                    if (_prev.TryGetValue(p.Id, out var old) && dt > 0)
                        cpu[name] = (cpu.TryGetValue(name, out var c) ? c : 0) + (t - old).TotalMilliseconds / dt * 100.0 / Cores;
                }
                catch { }
                finally { p.Dispose(); }
            }
            _prev = next; _prevT = now;
            var topCpu = cpu.OrderByDescending(k => k.Value).Take(5)
                .Select(k => new ProcData { Name = k.Key, Value = k.Value.ToString(k.Value >= 10 ? "0" : "0.0") + " %", Pct = Math.Min(100, k.Value) }).ToList();
            var topRam = ram.OrderByDescending(k => k.Value).Take(5)
                .Select(k => new ProcData { Name = k.Key, Value = Fmt.Bytes(k.Value), Pct = totalRam > 0 ? k.Value / totalRam * 100 : 0 }).ToList();
            return (topCpu, topRam);
        }
    }
}
