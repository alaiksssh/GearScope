using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GearScope.Monitoring;

namespace GearScope
{
    /// <summary>Battery level of one device over 24 h or 7 days (click on a device in the dashboard).</summary>
    public partial class BatteryWindow : Window
    {
        readonly DeviceVM _dev;
        readonly DispatcherTimer _timer;

        public BatteryWindow(DeviceVM dev)
        {
            InitializeComponent();
            _dev = dev;
            NameTxt.Text = dev.Name;
            Chart.Stroke = Theme.Brush("Ok");
            _timer = new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Background, (s, e) => Refresh(), Dispatcher);
            Closed += (s, e) => _timer.Stop();
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Refresh();
        }

        TimeSpan Span => WeekRb.IsChecked == true ? TimeSpan.FromDays(7) : TimeSpan.FromHours(24);

        void Refresh()
        {
            if (Chart == null) return;
            var span = Span;
            var all = BatteryHistory.Instance.Get(_dev.Name, span);
            var from = DateTime.UtcNow - span;
            var inSpan = all.Where(x => x.T >= from).ToArray();
            Chart.Hours = span.TotalHours;
            Chart.Samples = all;
            Chart.InvalidateVisual();

            NowTxt.Text = Loc.F("Bat.Now", _dev.Online ? _dev.PctText + (_dev.Charging ? " (" + _dev.Status.ToLowerInvariant() + ")" : "") : _dev.Status);
            // average use: drops while on battery, between samples close in time
            double drop = 0, hours = 0;
            for (int i = 1; i < all.Length; i++)
            {
                var a = all[i - 1];
                var b = all[i];
                if (b.T < from || a.Charging || b.Charging || b.T - a.T > BatteryHistory.GapAfter || b.Pct > a.Pct) continue;
                drop += a.Pct - b.Pct;
                hours += (b.T - a.T).TotalHours;
            }
            RateTxt.Text = hours >= 0.5 && drop > 0 ? Loc.F("Bat.Rate", (drop / hours).ToString("0.0", CultureInfo.CurrentUICulture)) : "";
            var lastCharge = inSpan.LastOrDefault(x => x.Charging);
            var culture = new CultureInfo(Loc.Current == "fr" ? "fr-FR" : "en-US");
            string when = lastCharge.T == default ? Loc.T("Bat.Never")
                        : lastCharge.T.ToLocalTime().Date == DateTime.Today ? lastCharge.T.ToLocalTime().ToString("HH:mm", culture)
                        : lastCharge.T.ToLocalTime().ToString("ddd d, HH:mm", culture);
            ChargeTxt.Text = Loc.F("Bat.LastCharge", when);
            MinTxt.Text = inSpan.Length > 0 ? Loc.F("Bat.Min", inSpan.Min(x => x.Pct)) : "";
        }

        void Span_Checked(object sender, RoutedEventArgs e) => Refresh();
        void Close_Click(object sender, RoutedEventArgs e) => Close();

        void Frame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { }
        }
    }
}
