using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace GearScope.Monitoring
{
    /// <summary>Frame numbers of the last second (CPU / wait: null when the game's events do not give them).</summary>
    public sealed class FrameStats
    {
        public double Fps, FrameMs, Low1, Low01;
        /// <summary>Frame times (ms) of the last 2 s, oldest first (frame time graph).</summary>
        public double[] Frames = Array.Empty<double>();
        /// <summary>CPU time per frame: from the end of a Present call to the start of the next one (PresentMon "CPU busy").</summary>
        public double? CpuMs;
        /// <summary>Time the game waits inside Present (frames queued for the GPU).</summary>
        public double? WaitMs;
    }

    /// <summary>
    /// Frames per second of one game, from the Windows event tracing (ETW) that DirectX
    /// writes for every Present call (the way PresentMon works). Nothing is injected in the
    /// game: anti-cheats see nothing. The session only receives the game's own DirectX events
    /// (process filter), so it costs almost nothing. Needs administrator rights.
    /// Covers DirectX 9 to 12 games; Vulkan / OpenGL games that do not present through DXGI
    /// show no frames.
    /// </summary>
    public sealed class FpsMeter : IDisposable
    {
        const string SessionName = "GearScope FPS";
        static Guid DxgiProvider = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
        static Guid D3D9Provider = new Guid("783ACA0A-790E-4D7F-8451-AA850511C6B9");
        const ushort DxgiPresentStart = 42, DxgiPresentStop = 43, DxgiPresentMpoStart = 55, DxgiPresentMpoStop = 56,
                     D3D9PresentStart = 1, D3D9PresentStop = 2;

        public uint Pid { get; }
        /// <summary>Error code when the session could not start (5 = not administrator), 0 = running.</summary>
        public int Error { get; private set; }

        ulong _session, _trace = ulong.MaxValue;
        Thread _thread;
        EventRecordCallback _callback;   // kept alive while the native side calls it
        IntPtr _loggerName;
        readonly object _lock = new object();
        // present times (seconds) of the last 10 s
        readonly Queue<double> _frames = new Queue<double>();
        static readonly double TickToSec = 1.0 / Stopwatch.Frequency;

        public FpsMeter(uint pid) { Pid = pid; }

        public bool Start()
        {
            try
            {
                Error = StartSession();
                if (Error != 0) { Log.Write("fps: trace session not started, error " + Error); return false; }
                Error = EnableProvider(DxgiProvider);
                if (Error == 0) EnableProvider(D3D9Provider);
                _started = Stopwatch.GetTimestamp() * TickToSec;
                if (Error != 0) { Log.Write("fps: provider not enabled, error " + Error); Stop(); return false; }

                _callback = OnEvent;
                _loggerName = Marshal.StringToHGlobalUni(SessionName);
                var lf = new EventTraceLogfile
                {
                    LoggerName = _loggerName,
                    ProcessTraceMode = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD | PROCESS_TRACE_MODE_RAW_TIMESTAMP,
                    EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_callback)
                };
                _trace = OpenTraceW(ref lf);
                if (_trace == ulong.MaxValue) { Error = Marshal.GetLastWin32Error(); Log.Write("fps: open trace failed " + Error); Stop(); return false; }
                _thread = new Thread(() =>
                {
                    try { ProcessTrace(new[] { _trace }, 1, IntPtr.Zero, IntPtr.Zero); }
                    catch (Exception ex) { Log.Error("fps", ex); }
                }) { IsBackground = true, Name = "fps", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
                return true;
            }
            catch (Exception ex) { Log.Error("fps start", ex); Error = -1; return false; }
        }

        void OnEvent(IntPtr rec)
        {
            // EVENT_RECORD: ProcessId at 12, TimeStamp at 16, ProviderId at 24, EventDescriptor.Id at 40
            if ((uint)Marshal.ReadInt32(rec, 12) != Pid) return;
            ushort id = (ushort)Marshal.ReadInt16(rec, 40);
            var provider = new Guid(Marshal.ReadInt32(rec, 24), Marshal.ReadInt16(rec, 28), Marshal.ReadInt16(rec, 30),
                Marshal.ReadByte(rec, 32), Marshal.ReadByte(rec, 33), Marshal.ReadByte(rec, 34), Marshal.ReadByte(rec, 35),
                Marshal.ReadByte(rec, 36), Marshal.ReadByte(rec, 37), Marshal.ReadByte(rec, 38), Marshal.ReadByte(rec, 39));
            if (!_idsLogged) CountId(provider == DxgiProvider ? "dxgi" : "d3d9", id);
            bool dxgi = provider == DxgiProvider;
            bool start = dxgi ? id == DxgiPresentStart || id == DxgiPresentMpoStart : provider == D3D9Provider && id == D3D9PresentStart;
            bool stop = dxgi ? id == DxgiPresentStop || id == DxgiPresentMpoStop : provider == D3D9Provider && id == D3D9PresentStop;
            if (!start && !stop) return;
            double t = Marshal.ReadInt64(rec, 16) * TickToSec;
            int tid = Marshal.ReadInt32(rec, 8);
            lock (_lock)
            {
                if (start)
                {
                    _frames.Enqueue(t);
                    while (_frames.Count > 0 && t - _frames.Peek() > 10) _frames.Dequeue();
                    _startAt[tid] = t;
                    // CPU busy: end of the previous Present on this thread -> start of this one
                    _cpuNext = _lastStop.TryGetValue(tid, out double ls) && t - ls < 1 ? t - ls : -1;
                }
                else if (_startAt.TryGetValue(tid, out double st) && t >= st && t - st < 1)
                {
                    _startAt.Remove(tid);
                    _lastStop[tid] = t;
                    _calls.Enqueue((t, _cpuNext, t - st));
                    while (_calls.Count > 0 && t - _calls.Peek().t > 3) _calls.Dequeue();
                }
            }
        }

        readonly Dictionary<int, double> _startAt = new Dictionary<int, double>(), _lastStop = new Dictionary<int, double>();
        // per Present call: end time, CPU busy before it (-1 unknown), time spent inside it
        readonly Queue<(double t, double cpu, double wait)> _calls = new Queue<(double, double, double)>();
        double _cpuNext = -1;

        // first 5 s: which events the game sends (written once to the log, to check the ids)
        double _started;
        static bool _idsLogged;   // once per run (ids confirmed: DXGI 42 / 43 = Present start / stop)
        readonly Dictionary<string, int> _ids = new Dictionary<string, int>();

        void CountId(string provider, ushort id)
        {
            string k = provider + ":" + id;
            lock (_ids)
            {
                _ids[k] = _ids.TryGetValue(k, out int n) ? n + 1 : 1;
                if (Stopwatch.GetTimestamp() * TickToSec - _started < 5) return;
                _idsLogged = true;
                var parts = new List<string>();
                foreach (var kv in _ids) parts.Add(kv.Key + "x" + kv.Value);
                Log.Write("fps: events of pid " + Pid + " in 5 s: " + string.Join(" ", parts));
            }
        }

        /// <summary>FPS over the last second, average frame time (ms), the 1 % low FPS over
        /// the last 10 s, CPU time and Present wait per frame. null when no frame was seen for 2 s.</summary>
        public FrameStats Stats()
        {
            double now = Stopwatch.GetTimestamp() * TickToSec;
            double[] f;
            (double t, double cpu, double wait)[] calls;
            lock (_lock) { f = _frames.ToArray(); calls = _calls.ToArray(); }
            // Windows hands the events over about once a second: measure the last second
            // received (ending at the newest frame), not the last second of the clock
            if (f.Length < 2 || now - f[f.Length - 1] > 3) return null;
            double last = f[f.Length - 1];
            int n = 0;
            for (int i = f.Length - 1; i >= 0 && last - f[i] < 1.0; i--) n++;
            // frame times of the last 10 s, slowest 1 % -> "1 % low"
            var gaps = new double[f.Length - 1];
            for (int i = 1; i < f.Length; i++) gaps[i - 1] = f[i] - f[i - 1];
            Array.Sort(gaps);
            double slow = gaps[Math.Min(gaps.Length - 1, (int)(gaps.Length * 0.99))];
            double recent = n >= 2 ? n : Math.Max(1, f.Length / 10.0);
            double slow01 = gaps[Math.Min(gaps.Length - 1, (int)(gaps.Length * 0.999))];
            var r = new FrameStats { Fps = recent, FrameMs = 1000.0 / recent, Low1 = slow > 0 ? 1.0 / slow : 0, Low01 = slow01 > 0 ? 1.0 / slow01 : 0 };
            var recentGaps = new List<double>();
            for (int i = 1; i < f.Length; i++) if (last - f[i] < 2.0) recentGaps.Add((f[i] - f[i - 1]) * 1000);
            r.Frames = recentGaps.ToArray();
            double cpu = 0, wait = 0; int nc = 0, nw = 0;
            double lastCall = calls.Length > 0 ? calls[calls.Length - 1].t : 0;
            foreach (var c in calls)
            {
                if (lastCall - c.t >= 1) continue;
                wait += c.wait; nw++;
                if (c.cpu >= 0) { cpu += c.cpu; nc++; }
            }
            if (nc > 0) r.CpuMs = cpu / nc * 1000;
            if (nw > 0) r.WaitMs = wait / nw * 1000;
            return r;
        }

        public void Stop()
        {
            try
            {
                if (_session != 0 || _trace != ulong.MaxValue) ControlStop();
                if (_trace != ulong.MaxValue) { CloseTrace(_trace); _trace = ulong.MaxValue; }
                _session = 0;
                if (_loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(_loggerName); _loggerName = IntPtr.Zero; }
            }
            catch (Exception ex) { Log.Error("fps stop", ex); }
        }

        public void Dispose() => Stop();

        // ---------------- session ----------------
        int StartSession()
        {
            int size = Marshal.SizeOf<EventTraceProperties>() + 1024;
            IntPtr buf = Props(size);
            try
            {
                int rc = StartTraceW(out _session, SessionName, buf);
                if (rc == 183)   // ERROR_ALREADY_EXISTS: left over by a crash, stop it and retry
                {
                    ControlStop();
                    Marshal.FreeHGlobal(buf);
                    buf = Props(size);
                    rc = StartTraceW(out _session, SessionName, buf);
                }
                return rc;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static IntPtr Props(int size)
        {
            IntPtr buf = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i++) Marshal.WriteByte(buf, i, 0);
            var p = new EventTraceProperties
            {
                Wnode = new WnodeHeader { BufferSize = (uint)size, Flags = 0x00020000, ClientContext = 1 },   // WNODE_FLAG_TRACED_GUID, QPC clock
                BufferSize = 16, MinimumBuffers = 2, MaximumBuffers = 8, FlushTimer = 1,
                LogFileMode = 0x00000100,   // EVENT_TRACE_REAL_TIME_MODE
                LoggerNameOffset = (uint)Marshal.SizeOf<EventTraceProperties>()
            };
            Marshal.StructureToPtr(p, buf, false);
            return buf;
        }

        static void ControlStop()
        {
            int size = Marshal.SizeOf<EventTraceProperties>() + 1024;
            IntPtr buf = Props(size);
            try { ControlTraceW(0, SessionName, buf, 1); }   // EVENT_TRACE_CONTROL_STOP
            finally { Marshal.FreeHGlobal(buf); }
        }

        int EnableProvider(Guid provider)
        {
            // only the game's process (EVENT_FILTER_TYPE_PID)
            IntPtr pid = Marshal.AllocHGlobal(4);
            Marshal.WriteInt32(pid, (int)Pid);
            var filters = new[] { new EventFilterDescriptor { Ptr = (ulong)pid.ToInt64(), Size = 4, Type = 0x80000004 } };
            var handle = GCHandle.Alloc(filters, GCHandleType.Pinned);
            try
            {
                var prm = new EnableTraceParameters { Version = 2, EnableFilterDesc = handle.AddrOfPinnedObject(), FilterDescCount = 1 };
                return EnableTraceEx2(_session, ref provider, 1, 4, ulong.MaxValue, 0, 0, ref prm);   // ENABLE_PROVIDER, TRACE_LEVEL_INFORMATION
            }
            finally
            {
                handle.Free();
                Marshal.FreeHGlobal(pid);
            }
        }

        // ---------------- native ----------------
        const uint PROCESS_TRACE_MODE_REAL_TIME = 0x100, PROCESS_TRACE_MODE_RAW_TIMESTAMP = 0x1000, PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void EventRecordCallback(IntPtr eventRecord);

        [StructLayout(LayoutKind.Sequential)]
        struct WnodeHeader
        {
            public uint BufferSize, ProviderId;
            public ulong HistoricalContext;
            public long TimeStamp;
            public Guid Guid;
            public uint ClientContext, Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct EventTraceProperties
        {
            public WnodeHeader Wnode;
            public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
            public int AgeLimit;
            public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
            public IntPtr LoggerThreadId;
            public uint LogFileNameOffset, LoggerNameOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct EventFilterDescriptor { public ulong Ptr; public uint Size, Type; }

        [StructLayout(LayoutKind.Sequential)]
        struct EnableTraceParameters
        {
            public uint Version, EnableProperty, ControlFlags;
            public Guid SourceId;
            public IntPtr EnableFilterDesc;
            public uint FilterDescCount;
        }

        // EVENT_TRACE_LOGFILEW, x64 layout (448 bytes)
        [StructLayout(LayoutKind.Explicit, Size = 448)]
        struct EventTraceLogfile
        {
            [FieldOffset(0)] public IntPtr LogFileName;
            [FieldOffset(8)] public IntPtr LoggerName;
            [FieldOffset(28)] public uint ProcessTraceMode;
            [FieldOffset(424)] public IntPtr EventRecordCallback;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out ulong handle, string name, IntPtr properties);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(ulong handle, string name, IntPtr properties, uint code);
        [DllImport("advapi32.dll")]
        static extern int EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong matchAny, ulong matchAll, uint timeout, ref EnableTraceParameters prm);
        [DllImport("advapi32.dll", SetLastError = true)] static extern ulong OpenTraceW(ref EventTraceLogfile logfile);
        [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern int CloseTrace(ulong handle);
    }
}
