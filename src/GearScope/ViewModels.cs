using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GearScope.Monitoring;

namespace GearScope
{
    public sealed class History
    {
        readonly double[] _buf;
        int _count;
        public History(int size = 60) { _buf = new double[size]; }

        public double[] Push(double v)
        {
            Array.Copy(_buf, 1, _buf, 0, _buf.Length - 1);
            _buf[_buf.Length - 1] = v;
            _count = Math.Min(_buf.Length, _count + 1);
            return (double[])_buf.Clone();
        }
    }

    public class ValueVM : Bindable
    {
        double _v;
        public double Value { get => _v; set => Set(ref _v, value); }
    }

    public class CpuVM : Bindable
    {
        readonly History _h = new History();
        string _name = "CPU", _loadText = "-", _temp = "n/a", _clock = "-", _power = "-";
        double _load;
        double[] _hist;
        public string Name { get => _name; set => Set(ref _name, value); }
        public double Load { get => _load; set => Set(ref _load, value); }
        public string LoadText { get => _loadText; set => Set(ref _loadText, value); }
        public string Temp { get => _temp; set => Set(ref _temp, value); }
        public string Clock { get => _clock; set => Set(ref _clock, value); }
        public string Power { get => _power; set => Set(ref _power, value); }
        /// <summary>Temperature in °C (null = unknown), for the tray icon.</summary>
        public double? TempC { get; private set; }
        /// <summary>Last raw reading (overlay).</summary>
        public CpuData Raw { get; private set; }
        public double[] History { get => _hist; set => Set(ref _hist, value); }
        public ObservableCollection<ValueVM> Threads { get; } = new ObservableCollection<ValueVM>();
        string _tip;
        /// <summary>Tooltip body (like the Rainmeter skin).</summary>
        public string Tip { get => _tip; set => Set(ref _tip, value); }

        public void Apply(CpuData d)
        {
            Name = d.Name;
            double l = d.Load ?? 0;
            Load = l;
            LoadText = Math.Round(l) + "%";
            Temp = Fmt.Deg(d.Temp);
            TempC = d.Temp;
            Raw = d;
            Clock = d.ClockMHz > 0 ? (d.ClockMHz.Value / 1000).ToString("0.00") + " GHz" : "-";
            Power = d.PowerW > 0 ? Math.Round(d.PowerW.Value) + " W" : "-";
            History = _h.Push(l);
            Tip = Name + "\n" + Loc.F("Tip.Usage", LoadText) + "\n" + Loc.F("Tip.Temp", Temp);
            if (Threads.Count != d.Threads.Length)
            {
                Threads.Clear();
                foreach (var _ in d.Threads) Threads.Add(new ValueVM());
            }
            for (int i = 0; i < d.Threads.Length; i++) Threads[i].Value = d.Threads[i];
        }
    }

    public class GpuVM : Bindable
    {
        readonly History _h = new History();
        string _name = "GPU", _loadText = "-", _temp = "n/a", _hot = "n/a", _vram = "-", _clock = "-", _power = "-", _fan = "-";
        double _load, _vramPct;
        double[] _hist;
        public string Name { get => _name; set => Set(ref _name, value); }
        public double Load { get => _load; set => Set(ref _load, value); }
        public string LoadText { get => _loadText; set => Set(ref _loadText, value); }
        public string Temp { get => _temp; set => Set(ref _temp, value); }
        public string HotSpot { get => _hot; set => Set(ref _hot, value); }
        public string Vram { get => _vram; set => Set(ref _vram, value); }
        public double VramPct { get => _vramPct; set => Set(ref _vramPct, value); }
        public string Clock { get => _clock; set => Set(ref _clock, value); }
        public string Power { get => _power; set => Set(ref _power, value); }
        public string Fan { get => _fan; set => Set(ref _fan, value); }
        public double? TempC { get; private set; }
        public GpuData Raw { get; private set; }
        string _tip;
        public string Tip { get => _tip; set => Set(ref _tip, value); }
        public double[] History { get => _hist; set => Set(ref _hist, value); }

        public void Apply(GpuData d)
        {
            Name = string.IsNullOrEmpty(d.Name) ? "GPU" : d.Name.Replace("AMD ", "").Replace("NVIDIA ", "");
            double l = d.Load ?? 0;
            Load = l;
            LoadText = d.Load.HasValue ? Math.Round(l) + "%" : "N/A";
            Temp = Fmt.Deg(d.Temp);
            TempC = d.Temp;
            Raw = d;
            HotSpot = Fmt.Deg(d.HotSpot);
            if (d.MemUsedMB > 0 && d.MemTotalMB > 0)
            {
                Vram = (d.MemUsedMB.Value / 1024).ToString("0.0") + " / " + (d.MemTotalMB.Value / 1024).ToString("0") + " GB";
                VramPct = d.MemUsedMB.Value / d.MemTotalMB.Value * 100;
            }
            Clock = d.ClockMHz > 0 ? Math.Round(d.ClockMHz.Value) + " MHz" : "-";
            Power = d.PowerW > 0 ? Math.Round(d.PowerW.Value) + " W" : "-";
            Fan = d.FanRpm > 0 ? Math.Round(d.FanRpm.Value) + " RPM" : (d.FanPct.HasValue ? Math.Round(d.FanPct.Value) + " %" : "-");
            History = _h.Push(l);
            Tip = Name + "\n" + Loc.F("Tip.Usage", LoadText) + "\n" + Loc.F("Tip.Temp", Temp);
        }
    }

    public class RamVM : Bindable
    {
        readonly History _h = new History();
        double _pct;
        string _pctText = "-", _used = "-", _total = "-", _avail = "-", _commit = "-";
        double[] _hist;
        public double Pct { get => _pct; set => Set(ref _pct, value); }
        public string PctText { get => _pctText; set => Set(ref _pctText, value); }
        public string Used { get => _used; set => Set(ref _used, value); }
        public string Total { get => _total; set => Set(ref _total, value); }
        public string Available { get => _avail; set => Set(ref _avail, value); }
        public string Commit { get => _commit; set => Set(ref _commit, value); }
        public double[] History { get => _hist; set => Set(ref _hist, value); }
        public double TotalBytes, UsedBytes;
        string _tip, _modules = "RAM", _winUsage = "...";
        public string Tip { get => _tip; set => Set(ref _tip, value); }
        /// <summary>"Patriot 2x16 GB DDR5 6000 MT/s".</summary>
        public string ModulesName { get => _modules; set => Set(ref _modules, value); }
        /// <summary>Memory used by Windows itself.</summary>
        public string WindowsUsage { get => _winUsage; set => Set(ref _winUsage, value); }

        public void Apply(SystemReaders.Mem m)
        {
            if (m.Total <= 0) return;
            TotalBytes = m.Total;
            UsedBytes = m.Used;
            Pct = m.Used / m.Total * 100;
            PctText = Math.Round(Pct) + "%";
            Used = (m.Used / 1073741824d).ToString("0.0") + " GB";
            Total = (m.Total / 1073741824d).ToString("0.0") + " GB";
            Available = ((m.Total - m.Used) / 1073741824d).ToString("0.0") + " GB";
            Commit = (m.CommitUsed / 1073741824d).ToString("0.0") + " / " + (m.CommitTotal / 1073741824d).ToString("0") + " GB";
            History = _h.Push(Pct);
            Tip = ModulesName + "\n" + Loc.F("Tip.RamUse", Used, Total, PctText) + "\n" + Loc.F("Tip.Windows", WindowsUsage);
        }
    }

    public class DriveVM : Bindable
    {
        string _title, _free;
        double _pct;
        Brush _brush;
        public string Letter { get; set; }
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Free { get => _free; set => Set(ref _free, value); }
        public double Pct { get => _pct; set => Set(ref _pct, value); }
        public Brush Brush { get => _brush; set => Set(ref _brush, value); }
        string _short;
        /// <summary>Free space, short: "488G", "1.2T".</summary>
        public string Short { get => _short; set => Set(ref _short, value); }
        string _tip, _tipTitle;
        public string Tip { get => _tip; set => Set(ref _tip, value); }
        public string TipTitle { get => _tipTitle; set => Set(ref _tipTitle, value); }
    }

    public class NetVM : Bindable
    {
        readonly History _hd = new History(), _hu = new History();
        string _down = "-", _up = "-", _adapter = "", _session = "";
        double[] _histDown, _histUp;
        public string Down { get => _down; set => Set(ref _down, value); }
        public string Up { get => _up; set => Set(ref _up, value); }
        public string Adapter { get => _adapter; set => Set(ref _adapter, value); }
        public string Session { get => _session; set => Set(ref _session, value); }
        public double[] HistDown { get => _histDown; set => Set(ref _histDown, value); }
        public double[] HistUp { get => _histUp; set => Set(ref _histUp, value); }
        string _downShort = "0.0";
        /// <summary>Download in Mbit/s, short (desktop bar).</summary>
        public string DownShort { get => _downShort; set => Set(ref _downShort, value); }
        string _tip;
        public string Tip { get => _tip; set => Set(ref _tip, value); }
        double _downPct;
        public double DownPct { get => _downPct; set => Set(ref _downPct, value); }

        /// <summary>Last download / upload in Mbit/s (overlay).</summary>
        public double DownMbit, UpMbit;
        /// <summary>Last ping in ms, null = none / lost.</summary>
        public double? PingMs;

        public void Apply(double down, double up, NetReader r)
        {
            DownMbit = down * 8 / 1_000_000d;
            UpMbit = up * 8 / 1_000_000d;
            Down = Fmt.Rate(down);
            Up = Fmt.Rate(up);
            Adapter = r.Adapter;
            Session = Loc.F("Net.Session", Fmt.Bytes(r.SessionRx), Fmt.Bytes(r.SessionTx));
            double mbit = down * 8 / 1_000_000d;
            DownShort = mbit >= 100 ? Math.Round(mbit).ToString() : mbit.ToString("0.0");
            DownPct = Math.Min(100, mbit / 10);   // ring full at 1 Gbit/s
            Tip = r.Adapter + "\n" + Loc.F("Tip.Down", Down) + "\n" + Loc.F("Tip.Up", Up)
                  + (_pingStats.HasData ? "\n" + Loc.F("Tip.Ping", Ping) : "") + "\n" + Session;
            HistDown = _hd.Push(down * 8 / 1_000_000d);
            HistUp = _hu.Push(up * 8 / 1_000_000d);
        }

        // --- ping (latency) ---
        readonly History _hp = new History();
        PingReader.Stats _pingStats;
        string _ping = "--", _pingShort = "--", _pingTip = "";
        double _pingPct;
        double[] _histPing;
        Brush _pingBrush;
        /// <summary>"12 ms" / "--".</summary>
        public string Ping { get => _ping; set => Set(ref _ping, value); }
        public string PingShort { get => _pingShort; set => Set(ref _pingShort, value); }
        public string PingTip { get => _pingTip; set => Set(ref _pingTip, value); }
        /// <summary>Ring: full at 200 ms.</summary>
        public double PingPct { get => _pingPct; set => Set(ref _pingPct, value); }
        public double[] HistPing { get => _histPing; set => Set(ref _histPing, value); }
        public Brush PingBrush { get => _pingBrush ?? Theme.Brush("Net"); set => Set(ref _pingBrush, value); }

        public void ApplyPing(PingReader.Stats s)
        {
            _pingStats = s;
            if (!s.HasData) return;
            double? ms = s.Last;
            PingMs = ms;
            Ping = ms.HasValue ? Math.Round(ms.Value) + " ms" : Loc.T("Ping.Lost");
            PingShort = ms.HasValue ? Math.Round(ms.Value).ToString() : "--";
            PingPct = ms.HasValue ? Math.Min(100, Math.Max(3, ms.Value / 2)) : 100;
            PingBrush = Theme.Brush(!ms.HasValue || ms > 100 || s.Loss >= 10 ? "Low" : ms > 50 || s.Loss > 0 ? "Warn" : "Ok");
            PingTip = Loc.F("Ping.Detail", Math.Round(s.Avg) + " ms", Math.Round(s.Jitter) + " ms", Math.Round(s.Loss)) + "\n" + Loc.F("Ping.Host", s.Host);
            HistPing = _hp.Push(ms ?? 0);
        }
    }

    public class DeviceVM : Bindable
    {
        static readonly ImageSource MouseIcon = Load("mouse.png"), HeadIcon = Load("headset.png");
        static ImageSource Load(string n)
        {
            try { var b = new BitmapImage(new Uri("pack://application:,,,/Assets/" + n)); b.Freeze(); return b; }
            catch { return null; }
        }

        string _name, _status, _time, _pctText, _source, _glyph;
        double _pct;
        bool _charging, _online;
        Brush _brush;
        ImageSource _icon;
        public string Key { get; set; }
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Source { get => _source; set => Set(ref _source, value); }
        public string Status { get => _status; set => Set(ref _status, value); }
        public string Time { get => _time; set => Set(ref _time, value); }
        public string PctText { get => _pctText; set => Set(ref _pctText, value); }
        public double Pct { get => _pct; set => Set(ref _pct, value); }
        public bool Charging { get => _charging; set => Set(ref _charging, value); }
        public bool Online { get => _online; set => Set(ref _online, value); }
        public Brush Brush { get => _brush; set => Set(ref _brush, value); }
        public ImageSource Icon { get => _icon; set => Set(ref _icon, value); }
        public string Glyph { get => _glyph; set => Set(ref _glyph, value); }
        string _label, _life, _tip;
        public string Label { get => _label; set => Set(ref _label, value); }
        /// <summary>"Battery life ~ 95h  ·  1%/57min": full charge life and current speed, measured.</summary>
        public string Life { get => _life; set => Set(ref _life, value); }
        /// <summary>Full tooltip text.</summary>
        public string Tip { get => _tip; set => Set(ref _tip, value); }
        string _tipBody;
        public string TipBody { get => _tipBody; set => Set(ref _tipBody, value); }
        BatteryHistory.Sample[] _batHistory;
        /// <summary>Battery over the last 24 h (tooltip graph), refreshed every minute.</summary>
        public BatteryHistory.Sample[] BatHistory { get => _batHistory; set => Set(ref _batHistory, value); }
        public DateTime HistoryAt;

        public void Apply(DeviceState d, string time, string life)
        {
            Label = Loc.T("Kind." + (d.Kind ?? "other"));
            Name = string.IsNullOrEmpty(d.Name) ? "Device" : d.Name;
            Source = d.Source;
            Life = life;
            Online = d.Pct >= 0;
            Charging = d.Charging && Online;
            Pct = Math.Max(0, d.Pct);
            PctText = Online ? d.Pct + "%" : "--";
            Status = Loc.T(!Online ? "Dev.Offline" : Charging ? "Dev.Charging" : "Dev.OnBattery");
            Time = time;
            TipBody = Loc.F("Tip.Battery", Online ? PctText + (Charging ? " (" + Status.ToLowerInvariant() + ")" : "") : Status)
                  + (string.IsNullOrEmpty(time) ? "" : "\n" + time) + (string.IsNullOrEmpty(life) ? "" : "\n" + life);
            Tip = Name + "\n" + TipBody;
            string key = !Online ? "Off" : Charging ? "Charge" : d.Pct <= 15 ? "Low" : d.Pct <= 30 ? "Warn" : "Ok";
            Brush = Theme.Brush(key);
            Icon = d.Kind == "mouse" ? MouseIcon : d.Kind == "headset" ? HeadIcon : null;
            Glyph = d.Kind switch { "keyboard" => "", "controller" => "", _ => "" };
        }
    }

    public class MediaVM : Bindable
    {
        bool _has, _playing, _isSpotify, _showShuffle, _showRepeat, _shuffleOn, _repeatOn, _repeatOne, _liked;
        string _title = "", _artist = "", _source = "", _sourceName = "", _pos = "0:00", _len = "0:00";
        string _heartTip = "", _shufTip = "", _repTip = "", _openTip = "";
        double _pct;
        ImageSource _cover;
        Brush _accent, _onAccent;
        Color? _coverColor;
        int _likedState = -1;

        public bool HasSession { get => _has; set => Set(ref _has, value); }
        public bool Playing { get => _playing; set { if (Set(ref _playing, value)) Raise(nameof(PlayGlyph)); } }
        public string PlayGlyph => _playing ? "" : "";
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Artist { get => _artist; set => Set(ref _artist, value); }
        /// <summary>"Spotify" or "Spotify  -  PAUSED".</summary>
        public string Source { get => _source; set => Set(ref _source, value); }
        public string SourceName { get => _sourceName; set => Set(ref _sourceName, value); }
        public string Pos { get => _pos; set => Set(ref _pos, value); }
        public string Len { get => _len; set => Set(ref _len, value); }
        public double Pct { get => _pct; set => Set(ref _pct, value); }
        public ImageSource Cover { get => _cover; set => Set(ref _cover, value); }
        public bool IsSpotify { get => _isSpotify; set => Set(ref _isSpotify, value); }
        public bool Liked { get => _liked; set => Set(ref _liked, value); }
        public bool ShowShuffle { get => _showShuffle; set => Set(ref _showShuffle, value); }
        public bool ShowRepeat { get => _showRepeat; set => Set(ref _showRepeat, value); }
        public bool ShuffleOn { get => _shuffleOn; set => Set(ref _shuffleOn, value); }
        public bool RepeatOn { get => _repeatOn; set => Set(ref _repeatOn, value); }
        public bool RepeatOne { get => _repeatOne; set => Set(ref _repeatOne, value); }
        public string HeartTip { get => _heartTip; set => Set(ref _heartTip, value); }
        public string ShuffleTip { get => _shufTip; set => Set(ref _shufTip, value); }
        public string RepeatTip { get => _repTip; set => Set(ref _repTip, value); }
        public string OpenTip { get => _openTip; set => Set(ref _openTip, value); }
        /// <summary>Progress / hover color: the cover color (option) or the theme accent.</summary>
        public Brush Accent { get => _accent ?? Theme.Brush("Accent"); set => Set(ref _accent, value); }
        /// <summary>Icon color on top of the accent (white on dark accents).</summary>
        public Brush OnAccent { get => _onAccent ?? Theme.Brush("OnAccent"); set => Set(ref _onAccent, value); }

        static string T(TimeSpan t) => t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00")
                                                         : ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00");

        /// <summary>Recomputes the accent (cover color option or theme change).</summary>
        public void UpdateAccent()
        {
            if (Settings.Current.UseCoverColor && _coverColor.HasValue)
            {
                var c = _coverColor.Value;
                var b = new SolidColorBrush(c); b.Freeze();
                Accent = b;
                double l = (Math.Max(c.R, Math.Max(c.G, c.B)) + Math.Min(c.R, Math.Min(c.G, c.B))) / 510d;
                var on = new SolidColorBrush(l < 0.45 ? Color.FromRgb(0xF2, 0xF4, 0xF8) : Color.FromRgb(0x0D, 0x0F, 0x14)); on.Freeze();
                OnAccent = on;
            }
            else
            {
                Accent = Theme.Brush("Accent");
                OnAccent = Theme.Brush("OnAccent");
            }
        }

        public void Apply(MediaData d)
        {
            if (d == null) return;
            HasSession = d.HasSession;
            if (!d.HasSession)
            {
                Title = Loc.T("Med.Nothing"); Artist = ""; Source = Loc.T("Med.Idle"); SourceName = ""; Playing = false; Pct = 0;
                Pos = "0:00"; Len = "0:00"; Cover = null; IsSpotify = false; ShowShuffle = ShowRepeat = false; OpenTip = "";
                if (_coverColor != null) { _coverColor = null; UpdateAccent(); }
                return;
            }
            Title = string.IsNullOrEmpty(d.Title) ? Loc.T("Med.Unknown") : d.Title;
            Artist = d.Artist;
            SourceName = d.Source;
            Source = d.Source + (d.Playing ? "" : "  -  " + Loc.T("Med.Paused"));
            OpenTip = Loc.F("Pl.Open", d.Source);
            Playing = d.Playing;
            Pos = T(d.Position);
            Len = T(d.Length);
            Pct = d.Length.TotalSeconds > 0 ? d.Position.TotalSeconds / d.Length.TotalSeconds * 100 : 0;
            IsSpotify = d.IsSpotify;
            _likedState = d.Liked;
            Liked = d.Liked == 1;
            HeartTip = d.Liked switch
            {
                1 => Loc.T("Pl.Unlike"),
                -1 => Loc.T("Pl.Setup"),
                -2 => Loc.F("Pl.Limit", App.Engine?.Spotify.BackoffUntil.ToString("HH:mm")),
                _ => Loc.T("Pl.Like")
            };
            ShowShuffle = d.Shuffle >= 0;
            ShowRepeat = d.Repeat >= 0;
            ShuffleOn = d.Shuffle == 1;
            RepeatOn = d.Repeat >= 1;
            RepeatOne = d.Repeat == 2;
            ShuffleTip = Loc.T(d.Shuffle == 1 ? "Pl.ShuffleOn" : "Pl.ShuffleOff");
            RepeatTip = Loc.T(d.Repeat == 2 ? "Pl.RepeatOne" : d.Repeat == 1 ? "Pl.RepeatAll" : "Pl.RepeatOff");
            if (d.CoverChanged)
            {
                ImageSource img = null;
                if (d.Cover != null)
                {
                    try
                    {
                        var b = new BitmapImage();
                        b.BeginInit();
                        b.CacheOption = BitmapCacheOption.OnLoad;
                        b.DecodePixelWidth = 192;
                        b.StreamSource = new MemoryStream(d.Cover);
                        b.EndInit();
                        b.Freeze();
                        img = b;
                    }
                    catch { }
                }
                Cover = img;
                _coverColor = d.CoverColor;
                UpdateAccent();
            }
        }
    }

    public class SystemVM : Bindable
    {
        string _uptime = "", _board = "", _access = "", _os = "";
        List<NamedValue> _sensors = new List<NamedValue>();
        bool _noSensors;
        public string Os { get => _os; set => Set(ref _os, value); }
        public string Uptime { get => _uptime; set => Set(ref _uptime, value); }
        public string Board { get => _board; set => Set(ref _board, value); }
        public string Access { get => _access; set => Set(ref _access, value); }
        public List<NamedValue> Sensors { get => _sensors; set { Set(ref _sensors, value); NoSensors = value == null || value.Count == 0; } }
        public bool NoSensors { get => _noSensors; set => Set(ref _noSensors, value); }
        public string Version => "GearScope " + typeof(SystemVM).Assembly.GetName().Version?.ToString(3);
    }

    /// <summary>Per block: first data received (hides its loading screen).</summary>
    public class ReadyVM : Bindable
    {
        bool _cpu, _gpu, _ram, _devices, _disks, _net, _media, _procs, _sensors, _system;
        public bool cpu { get => _cpu; set => Set(ref _cpu, value); }
        public bool gpu { get => _gpu; set => Set(ref _gpu, value); }
        public bool ram { get => _ram; set => Set(ref _ram, value); }
        public bool devices { get => _devices; set => Set(ref _devices, value); }
        public bool disks { get => _disks; set => Set(ref _disks, value); }
        public bool net { get => _net; set => Set(ref _net, value); }
        public bool media { get => _media; set => Set(ref _media, value); }
        public bool procs { get => _procs; set => Set(ref _procs, value); }
        public bool sensors { get => _sensors; set => Set(ref _sensors, value); }
        public bool system { get => _system; set => Set(ref _system, value); }
    }

    public class MainVM : Bindable
    {
        public ReadyVM Ready { get; } = new ReadyVM();
        public CpuVM Cpu { get; } = new CpuVM();
        public GpuVM Gpu { get; } = new GpuVM();
        public RamVM Ram { get; } = new RamVM();
        public NetVM Net { get; } = new NetVM();
        public MediaVM Media { get; } = new MediaVM();
        public SystemVM Sys { get; } = new SystemVM();
        public ObservableCollection<DeviceVM> Devices { get; } = new ObservableCollection<DeviceVM>();
        public ObservableCollection<DriveVM> Drives { get; } = new ObservableCollection<DriveVM>();
        List<DiskSensor> _disks = new List<DiskSensor>();
        List<ProcData> _topCpu = new List<ProcData>(), _topRam = new List<ProcData>();
        bool _noDevices = true, _isAdmin;
        string _devicesHint = "";
        public List<DiskSensor> Disks { get => _disks; set => Set(ref _disks, value); }
        public List<ProcData> TopCpu { get => _topCpu; set => Set(ref _topCpu, value); }
        public List<ProcData> TopRam { get => _topRam; set => Set(ref _topRam, value); }
        public bool NoDevices { get => _noDevices; set => Set(ref _noDevices, value); }
        public string DevicesHint { get => _devicesHint; set => Set(ref _devicesHint, value); }
        public bool IsAdmin { get => _isAdmin; set => Set(ref _isAdmin, value); }

        /// <summary>Main drive (C:) for the compact bar.</summary>
        public DriveVM MainDrive => Drives.FirstOrDefault();

        public void ApplyDevices(List<(DeviceState dev, string time, string life)> list)
        {
            var keys = list.Select(x => x.dev.Key).ToHashSet();
            for (int i = Devices.Count - 1; i >= 0; i--) if (!keys.Contains(Devices[i].Key)) Devices.RemoveAt(i);
            for (int i = 0; i < list.Count; i++)
            {
                var (d, t, l) = list[i];
                var vm = Devices.FirstOrDefault(x => x.Key == d.Key);
                if (vm == null) { vm = new DeviceVM { Key = d.Key }; Devices.Insert(Math.Min(i, Devices.Count), vm); }
                vm.Apply(d, t, l);
                if ((DateTime.UtcNow - vm.HistoryAt).TotalSeconds >= 60)
                {
                    vm.HistoryAt = DateTime.UtcNow;
                    vm.BatHistory = BatteryHistory.Instance.Get(vm.Name, TimeSpan.FromHours(24));
                }
            }
            NoDevices = Devices.Count == 0;
        }

        public void ApplyDrives(List<DriveData> list)
        {
            var keys = list.Select(d => d.Letter).ToHashSet();
            for (int i = Drives.Count - 1; i >= 0; i--) if (!keys.Contains(Drives[i].Letter)) Drives.RemoveAt(i);
            foreach (var d in list)
            {
                var vm = Drives.FirstOrDefault(x => x.Letter == d.Letter);
                if (vm == null) { vm = new DriveVM { Letter = d.Letter }; Drives.Add(vm); }
                vm.Title = d.Letter + "  " + d.Label;
                vm.Pct = (1 - d.Free / d.Total) * 100;
                vm.Free = Loc.F("Drv.Free", Fmt.Bytes(d.Free), Fmt.Bytes(d.Total));
                double gb = d.Free / 1073741824d;
                vm.Short = gb >= 1000 ? (gb / 1024).ToString("0.0") + "T" : Math.Round(gb) + "G";
                vm.Brush = Theme.Brush(vm.Pct >= 95 ? "Low" : vm.Pct >= 90 ? "Warn" : "Disk");
                vm.TipTitle = Loc.F("T.Disk", d.Letter);
                vm.Tip = d.Label + "\n" + Loc.F("Tip.Free", Fmt.Bytes(d.Free), Fmt.Bytes(d.Total)) + "\n" + Loc.F("Tip.UsedPct", Math.Round(vm.Pct));
            }
            Raise(nameof(MainDrive));
        }
    }
}
