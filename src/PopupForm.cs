using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SoundPicker
{
    class Palette
    {
        public Color Back, Header, Text, SubText, Hover, Accent, Communication, Bluetooth, BadgeGlyph, Border, CloseHover, Track, Meter;
        public bool Light;

        // Follows the taskbar theme, like the Windows flyouts next to it; the accent can follow Windows too
        public static Palette Current(string force, bool windowsAccent)
        {
            bool light = true;
            if (force == "dark" || force == "light") light = force == "light";
            else
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    {
                        object value = key == null ? null : key.GetValue("SystemUsesLightTheme");
                        if (value is int) light = (int)value != 0;
                    }
                }
                catch (Exception) { }
            }
            var p = light
                ? new Palette { Back = C(0xFFFFFF), Header = C(0xF3F3F3), Text = C(0x1B1B1B), SubText = C(0x6B6B6B), Hover = C(0xE8F0FA),
                                Accent = C(0x0F7B0F), Communication = C(0x005FB8), Bluetooth = C(0x0082FC), BadgeGlyph = Color.White, Border = C(0xCCCCCC),
                                CloseHover = C(0xC42B1C), Track = C(0xC4C4C4) }
                : new Palette { Back = C(0x202020), Header = C(0x2C2C2C), Text = C(0xF0F0F0), SubText = C(0xA6A6A6), Hover = C(0x383838),
                                Accent = C(0x6CCB5F), Communication = C(0x60CDFF), Bluetooth = C(0x4CB8FF), BadgeGlyph = C(0x101010), Border = C(0x454545),
                                CloseHover = C(0xC42B1C), Track = C(0x5C5C5C) };
            p.Light = light;
            if (windowsAccent)
            {
                Color? accent = WindowsAccent(light);
                if (accent.HasValue) p.Accent = accent.Value;
            }
            p.Meter = Color.FromArgb(light ? 150 : 170, p.Accent);
            return p;
        }

        // AccentPalette holds 8 RGBA shades from lightest to darkest; Windows uses a darker one on light
        // backgrounds and a lighter one on dark backgrounds
        public static Color? WindowsAccent(bool light)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    var bytes = key == null ? null : key.GetValue("AccentPalette") as byte[];
                    if (bytes == null || bytes.Length < 32) return null;
                    int i = (light ? 4 : 1) * 4;
                    return Color.FromArgb(255, bytes[i], bytes[i + 1], bytes[i + 2]);
                }
            }
            catch (Exception) { return null; }
        }

        static Color C(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }
    }

    class PopupForm : Form
    {
        const int HeaderHeight = 36, GroupHeight = 24, MinWidth = 280, MinVolumeWidth = 320, MaxWidth = 460;
        const int VolumeLineHeight = 26, MeterLineHeight = 8, AppRowHeight = 30, AppNameWidth = 104;
        const string GlyphSpeaker = "", GlyphSpeakerMuted = "", GlyphMic = "", GlyphMicMuted = "";
        const string GlyphPhone = "", GlyphBluetooth = "";

        class Row
        {
            public AudioDevice Device;
            public string Name, Detail;
            public int Top, Height;
            public Rectangle Icon, Text, VolumeLine, Mute, Track, Percent, Meter, Bluetooth;
            public DeviceAudio Audio;     // device rows
            public AppGroup App;          // app rows: a program playing through Device
            public IVolume Control;       // what the slider and mute button change
            public int NameWidth, NameOffset;
            public bool NameMoves, IsOnly;   // IsOnly: the one program that may be heard while everything else is muted
            public float Volume, Peak, Limit = 1f;
            public bool Muted, IsBluetooth;
            public bool IsApp { get { return App != null; } }
            public bool HasVolume { get { return Control != null && Control.HasVolume && VolumeLine.Height > 0; } }
        }
        class GroupLabel { public string Text; public int Top; }

        readonly TrayApp app;
        readonly List<Row> rows = new List<Row>();
        readonly List<GroupLabel> groups = new List<GroupLabel>();
        readonly Timer meterTimer = new Timer { Interval = 40 };
        // Program names that don't fit pass by slowly from right to left, with a rest at the start of each round
        readonly Timer nameTimer = new Timer { Interval = 15 };
        readonly System.Diagnostics.Stopwatch nameClock = new System.Diagnostics.Stopwatch();
        const double NameRest = 1.5, NameSpeed = 28;   // seconds; pixels a second at 100 %
        double nameTime;                               // seconds the names have been moving
        Font titleFont, nameFont, nameBoldFont, detailFont, groupFont, glyphFont, volumeGlyphFont, percentFont;
        float fontFactor;
        readonly float scale;
        Palette palette;
        int hoverRow = -1, ticks;
        string appSignature;
        static readonly Dictionary<string, Bitmap> exeIcons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Bitmap> badges = new Dictionary<string, Bitmap>();
        bool hoverGear, hoverClose, menuOpen;
        string emptyText;
        Rectangle gearRect, closeRect;
        public DateTime LastHidden = DateTime.MinValue;
        int layoutIconSize, layoutPad;
        bool userSizing;
        // A list taller than the screen scrolls: by the pointer resting on the strip with an arrow at the top or bottom,
        // by the wheel over a strip or a heading, and along with the Up/Down keys. The rows are moved, so everything else
        // keeps working in window coordinates.
        const int ScrollStripHeight = 20;
        int scrolled, scrollMax, scrollDirection;
        bool reloadAfterMenu;
        readonly WheelNotches wheel = new WheelNotches();
        int wheelRow = -1;

        // Mouse gestures in progress: dragging a volume slider, pressing a mute button, or dragging a row to a new place
        Row slidingRow, muteRow;
        int pressRow = -1, dropSlot = -1;
        Point pressPoint;
        bool reordering;

        // The settings dialog's preview: the dialog's unsaved settings, and made-up levels instead of live audio
        readonly AppSettings previewSettings;
        readonly List<AudioDevice> previewDevices;

        AppSettings Settings { get { return previewSettings ?? app.Settings; } }

        public PopupForm(TrayApp app) : this(app, null, null) { }

        PopupForm(TrayApp app, AppSettings previewSettings, List<AudioDevice> previewDevices)
        {
            this.app = app;
            this.previewSettings = previewSettings;
            this.previewDevices = previewDevices;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            Text = "SoundPicker";
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            palette = Palette.Current(null, Settings.UseAccentColor);
            meterTimer.Tick += delegate { UpdateMeters(); };
            nameTimer.Tick += delegate { MoveNames(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                cp.ExStyle |= 0x80;         // WS_EX_TOOLWINDOW: no taskbar button, not in Alt+Tab
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int round = NativeMethods.DWMWCP_ROUND;
                NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
            catch (Exception) { }
        }

        int S(int value) { return (int)Math.Round(value * scale); }
        int SF(int value) { return (int)Math.Round(value * scale * fontFactor); }

        void ApplyStyle(string theme)
        {
            palette = Palette.Current(theme, Settings.UseAccentColor);
            float factor = Settings.TextSize == TextSize.Small ? 0.9f : Settings.TextSize == TextSize.Large ? 1.15f : 1f;
            if (factor == fontFactor && titleFont != null) return;
            DisposeFonts();
            fontFactor = factor;
            titleFont = new Font("Segoe UI", 9.5f * factor);
            nameFont = new Font("Segoe UI", 10f * factor);
            nameBoldFont = new Font("Segoe UI", 10f * factor, FontStyle.Bold);
            detailFont = new Font("Segoe UI", 9f * factor);
            groupFont = new Font("Segoe UI", 8.25f * factor);
            percentFont = new Font("Segoe UI", 8.5f * factor);
            glyphFont = new Font("Segoe MDL2 Assets", 9f);
            volumeGlyphFont = new Font("Segoe MDL2 Assets", 10f * factor);
        }

        public void ShowPopup()
        {
            if (Visible) { Activate(); return; }
            ApplyStyle(null);
            scrolled = scrollDirection = 0;
            reloadAfterMenu = false;
            BuildRows();
            Location = app.PopupLocation(Size);
            Opacity = Settings.Opacity / 100.0;
            hoverRow = -1;
            Show();
            Activate();
            NativeMethods.SetForegroundWindow(Handle);
            meterTimer.Start();
            nameClock.Restart();
            nameTime = 0;
            MoveNames();
        }

        public void HidePopup()
        {
            if (!Visible) return;
            Hide();
            meterTimer.Stop();
            nameTimer.Stop();
            ReleaseAudio();
            LastHidden = DateTime.Now;
        }

        // Rebuilds the list in place; a popup in the lower half of the screen keeps its bottom edge
        public void Reload()
        {
            if (!Visible) return;
            // The open menu belongs to one of the rows, so the list waits until it is closed
            if (menuOpen) { reloadAfterMenu = true; return; }
            int bottom = Bottom;
            var area = Screen.FromControl(this).WorkingArea;
            bool keepBottom = Top + Height / 2 > area.Top + area.Height / 2;
            BuildRows();
            if (keepBottom) Top = bottom - Height;
            Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
            hoverRow = Math.Min(hoverRow, rows.Count - 1);
            MoveNames();
            Invalidate();
        }

        // How far each long name has come; between rounds there is a gap before the name follows itself
        int NameGap { get { return S(36); } }

        void MoveNames()
        {
            // When Windows holds the program up for a moment, the names wait too instead of jumping ahead
            nameTime += Math.Min(nameClock.Elapsed.TotalSeconds, 0.04);
            nameClock.Restart();
            bool any = false;
            foreach (var row in rows)
            {
                if (!row.NameMoves) continue;
                any = true;
                double way = row.NameWidth + NameGap, speed = NameSpeed * scale;
                double at = nameTime % (NameRest + way / speed) - NameRest;
                int offset = at <= 0 ? 0 : (int)(at * speed);
                if (offset == row.NameOffset) continue;
                row.NameOffset = offset;
                Invalidate(row.Text);
            }
            nameTimer.Enabled = any && Visible;
        }

        public void RenderTo(string path, string theme)
        {
            ApplyStyle(theme);
            BuildRows();
            IntPtr unused = Handle;
            using (var bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
                bitmap.Save(path, ImageFormat.Png);
            }
            ReleaseAudio();
        }

        // The popup as it looks with these settings, over the given devices (only connected ones are shown);
        // with no devices at all it shows made-up ones
        public static Bitmap RenderPreview(AppSettings settings, List<AudioDevice> devices)
        {
            using (var form = new PopupForm(null, settings, devices))
            {
                form.ApplyStyle(null);
                form.BuildRows();
                var bitmap = new Bitmap(form.Width, form.Height);
                using (var g = Graphics.FromImage(bitmap)) form.DrawPopup(g);
                return bitmap;
            }
        }

        static List<AudioDevice> SampleDevices()
        {
            const string icons = @"%windir%\system32\mmres.dll,";
            return new List<AudioDevice>
            {
                SampleDevice("sample-speakers", EDataFlow.Render, "Speakers", "Realtek(R) Audio", icons + "-3010", true, false),
                SampleDevice("sample-headphones", EDataFlow.Render, "Headphones", "Wireless Headset", icons + "-3011", false, true),
                SampleDevice("sample-microphone", EDataFlow.Capture, "Microphone", "USB Headset", icons + "-3014", true, true),
            };
        }

        static AudioDevice SampleDevice(string id, EDataFlow flow, string name, string detail, string icon, bool isDefault, bool communication)
        {
            return new AudioDevice
            {
                Id = id, Flow = flow, State = AudioDevices.StateActive, Name = name, Detail = detail, FullName = name + " (" + detail + ")",
                IconPath = icon, Format = "48 kHz, 24-bit", IsDefault = isDefault, IsDefaultCommunication = communication,
            };
        }

        // Programs shown under the default playback device in the preview
        static List<AppGroup> SampleApps(AudioDevice d)
        {
            var apps = new List<AppGroup>();
            if (d.Flow != EDataFlow.Render || !d.IsDefault) return apps;
            string player = Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\Windows Media Player\wmplayer.exe");
            if (System.IO.File.Exists(player))
                apps.Add(new AppGroup(new AppSession { Key = "sample-player", Name = "Media player", ExePath = player }));
            apps.Add(new AppGroup(new AppSession { Key = "system", Name = "System sounds", IsSystem = true,
                                                   IconPath = @"%SystemRoot%\System32\AudioSrv.Dll,-203" }));
            return apps;
        }

        // Fixed levels for the preview; it never changes anything
        class SampleVolume : IVolume
        {
            readonly float volume, peak;
            public SampleVolume(float volume, float peak) { this.volume = volume; this.peak = peak; }
            public bool HasVolume { get { return true; } }
            public float Volume { get { return volume; } set { } }
            public bool Muted { get { return false; } set { } }
            public float Peak { get { return peak; } }
        }

        void ReleaseAudio()
        {
            foreach (var row in rows)
            {
                if (row.App != null) row.App.Release();
                if (row.Audio != null) row.Audio.Dispose();
                row.Audio = null;
                row.Control = null;
            }
        }

        // The title bar with the settings and close buttons; Settings.ShowHeader can leave it out
        int HeaderBottom { get { return Settings.ShowHeader ? S(HeaderHeight) : 0; } }

        void BuildRows()
        {
            ReleaseAudio();
            rows.Clear();
            groups.Clear();
            slidingRow = muteRow = null;
            pressRow = dropSlot = -1;
            reordering = false;
            emptyText = null;
            List<AudioDevice> devices;
            bool preview = previewSettings != null;
            if (preview)
            {
                devices = previewDevices == null ? new List<AudioDevice>() : previewDevices.Where(d => d.IsActive).ToList();
                if (devices.Count == 0) devices = SampleDevices();
            }
            else
            {
                try
                {
                    devices = app.Devices.List(AudioDevices.StateActive | (Settings.ShowBluetoothToConnect ? AudioDevices.StateUnplugged : 0));
                    devices = devices.Where(d => d.IsActive || d.Flow == EDataFlow.Render && app.Devices.IsBluetooth(d.Id) && !app.Devices.IsBluetoothHandsFree(d.Id)).ToList();
                }
                catch (Exception ex)
                {
                    devices = new List<AudioDevice>();
                    emptyText = "Could not read audio devices: " + ex.Message;
                }
            }

            var settings = Settings;
            bool compact = settings.Compact;
            int iconSize = SF(compact ? 20 : 32);
            int pad = S(compact ? 5 : 8);
            int y = HeaderBottom + S(Settings.ShowHeader ? 4 : 6);
            int textWidth = 0;
            foreach (EDataFlow flow in new[] { EDataFlow.Render, EDataFlow.Capture })
            {
                if (flow == EDataFlow.Capture && !settings.ShowRecording) continue;
                var shown = settings.Sort(devices.Where(d => d.Flow == flow && !settings.Hidden.Contains(d.Id)));
                if (shown.Count == 0) continue;
                groups.Add(new GroupLabel { Text = flow == EDataFlow.Render ? "Playback" : "Recording", Top = y });
                y += S(GroupHeight);
                foreach (var d in shown)
                {
                    var row = new Row { Device = d, Top = y, Name = settings.NameOf(d) };
                    if (preview) row.IsBluetooth = d.Id == "sample-headphones";
                    else try { row.IsBluetooth = app.Devices.IsBluetooth(d.Id); } catch (Exception) { }
                    var parts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(d.Detail)) parts.Add(d.Detail.Trim());
                    if (settings.ShowFormat && !string.IsNullOrEmpty(d.Format)) parts.Add(d.Format);
                    if (d.IsActive && !d.IsDefault && d.Id == settings.AlsoPlayOn) parts.Insert(0, "Plays too (beta)");
                    row.Detail = compact ? null : string.Join("  ·  ", parts);
                    if (!d.IsActive)
                    {
                        if (compact) row.Name += "  (click to connect)";
                        else row.Detail = "Not connected  ·  click to connect";
                    }
                    if (d.IsActive && (settings.ShowVolume || settings.ShowMeters))
                    {
                        if (preview)
                            row.Control = d.Flow == EDataFlow.Capture ? new SampleVolume(0.8f, d.IsDefault ? 0.3f : 0f)
                                        : new SampleVolume(d.IsDefault ? 0.62f : 0.4f, d.IsDefault ? 0.55f : 0f);
                        else
                        {
                            try { row.Audio = app.Devices.OpenAudio(d.Id); } catch (Exception) { row.Audio = null; }
                            row.Control = row.Audio;
                        }
                    }
                    row.Limit = settings.LimitOf(d.Id);
                    if (row.Control != null && row.Control.HasVolume)
                    {
                        row.Volume = row.Control.Volume;
                        row.Muted = row.Control.Muted;
                        if (preview) row.Peak = row.Control.Peak;
                    }

                    int nameHeight = (d.IsDefault ? nameBoldFont : nameFont).Height;
                    int textHeight = nameHeight + (string.IsNullOrEmpty(row.Detail) ? 0 : detailFont.Height);
                    int lineHeight = settings.ShowVolume && row.Control != null && row.Control.HasVolume ? S(VolumeLineHeight)
                                   : settings.ShowMeters && row.Control != null ? S(MeterLineHeight) : 0;
                    row.Height = pad + textHeight + lineHeight + pad;
                    if (row.Height < iconSize + 2 * pad) row.Height = iconSize + 2 * pad;
                    rows.Add(row);
                    y += row.Height;
                    textWidth = Math.Max(textWidth, TextRenderer.MeasureText(row.Name, nameBoldFont).Width);
                    if (!string.IsNullOrEmpty(row.Detail)) textWidth = Math.Max(textWidth, TextRenderer.MeasureText(row.Detail, detailFont).Width);

                    // Programs playing through this device, each with its own slider
                    if (!settings.ShowApps || !settings.ShowVolume || row.Control == null) continue;
                    List<AppGroup> apps;
                    if (preview) apps = SampleApps(d);
                    else try { apps = row.Audio.Apps(); } catch (Exception) { apps = new List<AppGroup>(); }
                    string only = preview ? null : app.OnlyProgram;
                    foreach (var group in apps)
                    {
                        var appRow = new Row { Device = d, App = group, Name = group.Name, Top = y, Height = SF(AppRowHeight) };
                        appRow.IsOnly = only != null && flow == EDataFlow.Render && group.Exe == only;
                        appRow.NameWidth = TextRenderer.MeasureText(group.Name, detailFont, Size.Empty, NameFlags).Width;
                        appRow.Control = preview ? new SampleVolume(group.IsSystem ? 0.5f : 1f, group.IsSystem ? 0f : 0.5f) : (IVolume)group;
                        try
                        {
                            appRow.Volume = appRow.Control.Volume;
                            appRow.Muted = appRow.Control.Muted;
                            if (preview) appRow.Peak = appRow.Control.Peak;
                        }
                        catch (Exception) { }
                        rows.Add(appRow);
                        y += appRow.Height;
                    }
                }
            }
            if (rows.Count == 0)
            {
                if (emptyText == null)
                    emptyText = devices.Count == 0 ? "No audio devices found." : "All devices are hidden.\nOpen settings to show them again.";
                y += S(52) + S(GroupHeight);
            }
            y += S(6);

            int width = S(14) + iconSize + S(12) + textWidth + S(24);
            int minWidth = settings.ShowVolume ? S(MinVolumeWidth) : S(MinWidth);
            // A fixed width wins over the names, but not below what the sliders need
            width = settings.PopupWidth > 0 ? Math.Max(minWidth, S(settings.PopupWidth)) : Math.Max(minWidth, Math.Min(S(MaxWidth), width));
            int height = y;
            if (!preview)
            {
                var area = (Visible ? Screen.FromControl(this) : Screen.FromPoint(app.PopupLocation(new Size(1, 1)))).WorkingArea;
                width = Math.Min(width, area.Width);
                height = Math.Min(height, area.Height - 2 * S(8));
            }
            FitHeight(y, height);
            Size = new Size(width, height);
            layoutIconSize = iconSize;
            layoutPad = pad;
            LayoutRows(width);
            appSignature = AppSignature();
        }

        // After the rows were placed from the top: how far the list can scroll in this height, and back to where it was
        void FitHeight(int content, int height)
        {
            int before = scrolled;
            scrollMax = Math.Max(0, content - height);
            scrolled = 0;
            MoveRows(Math.Min(before, scrollMax));
        }

        void MoveRows(int by)
        {
            scrolled += by;
            foreach (var row in rows) row.Top -= by;
            foreach (var group in groups) group.Top -= by;
        }

        void ScrollList(int by)
        {
            by = Math.Max(-scrolled, Math.Min(scrollMax - scrolled, by));
            if (by == 0) return;
            MoveRows(by);
            LayoutRows(ClientSize.Width);
            Invalidate();
        }

        void ShowRow(Row row)
        {
            int top = HeaderBottom + S(ScrollStripHeight), bottom = ClientSize.Height - S(ScrollStripHeight);
            if (row.Top < top) ScrollList(row.Top - top);
            else if (row.Top + row.Height > bottom) ScrollList(row.Top + row.Height - bottom);
        }

        // -1 over the strip at the top, 1 over the one at the bottom; a strip is there while the list goes on beyond it
        int ScrollStripAt(Point point)
        {
            if (point.X < 0 || point.X >= ClientSize.Width || point.Y < HeaderBottom || point.Y >= ClientSize.Height) return 0;
            if (scrolled > 0 && point.Y < HeaderBottom + S(ScrollStripHeight)) return -1;
            return scrolled < scrollMax && point.Y >= ClientSize.Height - S(ScrollStripHeight) ? 1 : 0;
        }

        void DrawScrollStrip(Graphics g, bool atTop)
        {
            var strip = new Rectangle(0, atTop ? HeaderBottom : ClientSize.Height - S(ScrollStripHeight), ClientSize.Width, S(ScrollStripHeight));
            using (var brush = new SolidBrush(palette.Header)) g.FillRectangle(brush, strip);
            float x = strip.Left + strip.Width / 2f, y = strip.Top + strip.Height / 2f, w = S(5), h = atTop ? -S(5) / 2f : S(5) / 2f;
            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(palette.Text, 1.5f * scale)) g.DrawLines(pen, new[] { new PointF(x - w, y - h), new PointF(x, y + h), new PointF(x + w, y - h) });
            g.SmoothingMode = oldMode;
        }

        void LayoutRows(int width)
        {
            var settings = Settings;
            closeRect = settings.ShowHeader ? new Rectangle(width - S(44), 0, S(44), S(HeaderHeight)) : Rectangle.Empty;
            gearRect = settings.ShowHeader ? new Rectangle(closeRect.Left - S(40), 0, S(40), S(HeaderHeight)) : Rectangle.Empty;
            foreach (var row in rows)
            {
                if (row.IsApp) LayoutAppRow(row, width, layoutIconSize);
                else LayoutRow(row, width, layoutIconSize, layoutPad);
            }
        }

        int MinimumWidth { get { return Settings.ShowVolume ? S(MinVolumeWidth) : S(MinWidth); } }

        // The left and right edges can be dragged to make the popup wider or narrower; the width is kept (PopupWidth)
        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, WM_SIZING = 0x214, WM_EXITSIZEMOVE = 0x232, HTLEFT = 10, HTRIGHT = 11, WMSZ_LEFT = 1;
            if (m.Msg == WM_NCHITTEST && app != null && !app.SettingsOpen)
            {
                base.WndProc(ref m);
                long l = m.LParam.ToInt64();
                var point = PointToClient(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
                int grip = Math.Max(4, S(5));
                if (point.Y >= HeaderBottom && point.X < grip) m.Result = (IntPtr)HTLEFT;
                else if (point.Y >= HeaderBottom && point.X >= ClientSize.Width - grip) m.Result = (IntPtr)HTRIGHT;
                return;
            }
            if (m.Msg == WM_SIZING)
            {
                var r = (NativeRect)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
                int min = MinimumWidth, max = Math.Max(min, Math.Min(Screen.FromControl(this).WorkingArea.Width, S(1200)));   // 1200 is the most the settings keep
                int width = Math.Max(min, Math.Min(max, r.Right - r.Left));
                if (m.WParam.ToInt32() == WMSZ_LEFT) r.Left = r.Right - width; else r.Right = r.Left + width;
                r.Bottom = r.Top + Height;
                System.Runtime.InteropServices.Marshal.StructureToPtr(r, m.LParam, false);
                userSizing = true;
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == WM_EXITSIZEMOVE && userSizing)
            {
                userSizing = false;
                app.OnPopupResized((int)Math.Round(Width / scale));
            }
            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!userSizing || rows.Count == 0 && emptyText == null) return;
            LayoutRows(ClientSize.Width);
            Invalidate();
        }

        // App rows are indented under their device: a small icon, the program name, then the same slider as the device
        void LayoutAppRow(Row row, int width, int deviceIconSize)
        {
            var settings = Settings;
            int textLeft = S(14) + deviceIconSize + S(12);
            int iconSize = SF(16);
            row.Icon = new Rectangle(textLeft, row.Top + (row.Height - iconSize) / 2, iconSize, iconSize);
            int nameLeft = row.Icon.Right + S(6);
            row.Text = new Rectangle(nameLeft, row.Top, SF(AppNameWidth), row.Height);
            row.NameMoves = settings.ScrollNames && previewSettings == null && row.NameWidth > row.Text.Width;
            if (!row.NameMoves) row.NameOffset = 0;
            row.VolumeLine = new Rectangle(row.Text.Right, row.Top, width - S(14) - row.Text.Right, row.Height);
            row.Mute = new Rectangle(row.VolumeLine.Left, row.Top + (row.Height - S(24)) / 2, S(24), S(24));
            row.Percent = new Rectangle(row.VolumeLine.Right - SF(34), row.Top, SF(34), row.Height);
            int trackLeft = row.Mute.Right + S(6), trackRight = row.Percent.Left - S(10);
            int trackY = row.Top + row.Height / 2 - (settings.ShowMeters ? S(2) : 0);
            row.Track = new Rectangle(trackLeft, trackY - S(2), Math.Max(S(20), trackRight - trackLeft), S(4));
            row.Meter = settings.ShowMeters ? new Rectangle(trackLeft, row.Track.Bottom + S(5), row.Track.Width, S(3)) : Rectangle.Empty;
        }

        // Which programs are listed and how many sessions each has (a program can open several, and the mute button must
        // reach all of them); when this changes while the popup is open, the list is rebuilt
        string AppSignature()
        {
            return string.Join(";", rows.Select(r => r.IsApp ? AppSignature(r.Device, r.App) : r.Device.Id));
        }

        static string AppSignature(AudioDevice d, AppGroup group) { return d.Id + ">" + group.Key + "*" + group.Sessions.Count; }

        string CurrentAppSignature()
        {
            var parts = new List<string>();
            foreach (var row in rows.Where(r => !r.IsApp))
            {
                parts.Add(row.Device.Id);
                if (row.Audio == null || !Settings.ShowApps || !Settings.ShowVolume) continue;
                var apps = row.Audio.Apps();
                parts.AddRange(apps.Select(a => AppSignature(row.Device, a)));
                foreach (var a in apps) a.Release();
            }
            return string.Join(";", parts);
        }

        void LayoutRow(Row row, int width, int iconSize, int pad)
        {
            var settings = Settings;
            int nameHeight = (row.Device.IsDefault ? nameBoldFont : nameFont).Height;
            int textHeight = nameHeight + (string.IsNullOrEmpty(row.Detail) ? 0 : detailFont.Height);
            int textLeft = S(14) + iconSize + S(12);
            row.Text = new Rectangle(textLeft, row.Top + pad, width - textLeft - S(14), textHeight);
            int lineTop = row.Text.Bottom;
            // Icons sit beside the name and detail; with no detail line they sit in the middle of the row
            int iconTop = string.IsNullOrEmpty(row.Detail) ? row.Top + (row.Height - iconSize) / 2 : row.Text.Top + (textHeight - iconSize) / 2;
            row.Icon = new Rectangle(S(14), iconTop, iconSize, iconSize);
            int badge = BadgeSize(row.Icon);
            row.Bluetooth = new Rectangle(row.Text.Right - badge, row.Text.Top + (nameHeight - badge) / 2, badge, badge);
            row.VolumeLine = row.Mute = row.Track = row.Percent = row.Meter = Rectangle.Empty;
            if (row.Control == null) return;
            if (settings.ShowVolume && row.Control.HasVolume)
            {
                row.VolumeLine = new Rectangle(textLeft - S(5), lineTop, row.Text.Right - textLeft + S(5), S(VolumeLineHeight));
                row.Mute = new Rectangle(row.VolumeLine.Left, lineTop + S(1), S(24), S(24));
                row.Percent = new Rectangle(row.VolumeLine.Right - SF(34), lineTop, SF(34), S(VolumeLineHeight));
                int trackLeft = row.Mute.Right + S(10), trackRight = row.Percent.Left - S(10);
                int trackY = row.Mute.Top + row.Mute.Height / 2 - (settings.ShowMeters ? S(2) : 0);
                row.Track = new Rectangle(trackLeft, trackY - S(2), Math.Max(S(20), trackRight - trackLeft), S(4));
                if (settings.ShowMeters) row.Meter = new Rectangle(trackLeft, row.Track.Bottom + S(5), row.Track.Width, S(3));
            }
            else if (settings.ShowMeters)
                row.Meter = new Rectangle(textLeft, lineTop + S(3), row.Text.Width, S(3));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            DrawPopup(e.Graphics);
        }

        void DrawPopup(Graphics g)
        {
            var p = palette;
            int width = ClientSize.Width;
            g.Clear(p.Back);

            var header = new Rectangle(0, 0, width, HeaderBottom);
            DrawList(g, width, header);
            if (scrolled > 0) DrawScrollStrip(g, true);
            if (scrolled < scrollMax) DrawScrollStrip(g, false);
            // After the rows, which can be scrolled up behind it
            if (Settings.ShowHeader)
            {
                using (var brush = new SolidBrush(p.Header)) g.FillRectangle(brush, header);
                TextRenderer.DrawText(g, "Audio devices", titleFont, new Rectangle(S(14), 0, gearRect.Left - S(14), header.Height), p.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                DrawHeaderButton(g, gearRect, "", hoverGear ? p.Hover : Color.Empty, p.Text);
                DrawHeaderButton(g, closeRect, "", hoverClose ? p.CloseHover : Color.Empty, hoverClose ? Color.White : p.Text);
            }

            using (var pen = new Pen(p.Border)) g.DrawRectangle(pen, 0, 0, width - 1, ClientSize.Height - 1);
        }

        void DrawList(Graphics g, int width, Rectangle header)
        {
            var p = palette;
            foreach (var group in groups)
                TextRenderer.DrawText(g, group.Text, groupFont, new Rectangle(S(14), group.Top, width - S(28), S(GroupHeight)), p.SubText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            for (int i = 0; i < rows.Count; i++) DrawRow(g, rows[i], i == hoverRow && !reordering || reordering && i == pressRow);
            if (reordering && dropSlot >= 0)
            {
                int lineY = DropLineY();
                using (var brush = new SolidBrush(p.Accent)) g.FillRectangle(brush, S(10), lineY - S(1), width - S(20), Math.Max(2, S(2)));
            }
            if (rows.Count == 0 && emptyText != null)
                TextRenderer.DrawText(g, emptyText, detailFont, new Rectangle(S(14), header.Bottom, width - S(28), ClientSize.Height - header.Bottom), p.SubText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        void DrawHeaderButton(Graphics g, Rectangle rect, string glyph, Color back, Color fore)
        {
            if (back != Color.Empty)
                using (var brush = new SolidBrush(back)) g.FillRectangle(brush, rect);
            TextRenderer.DrawText(g, glyph, glyphFont, rect, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        void DrawAppRow(Graphics g, Row row, bool hovered)
        {
            var p = palette;
            if (hovered) FillRounded(g, new Rectangle(row.Icon.Left - S(6), row.Top + S(1), ClientSize.Width - row.Icon.Left, row.Height - S(2)), S(5), p.Hover);
            var image = AppIcon(row.App, row.Icon.Width);
            if (image != null) g.DrawImage(image, row.Icon);
            Color color = row.IsOnly ? p.Accent : p.Text;
            if (row.NameMoves) DrawMovingName(g, row, color, hovered ? p.Hover : p.Back);
            else TextRenderer.DrawText(g, row.Name, detailFont, row.Text, color, NameFlags | TextFormatFlags.EndEllipsis);
            if (row.HasVolume) DrawVolume(g, row);
            if (!row.Meter.IsEmpty) DrawMeter(g, row);
        }

        const TextFormatFlags NameFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        // Cut off at the edges of its place, where it fades into the background
        void DrawMovingName(Graphics g, Row row, Color color, Color back)
        {
            var state = g.Save();
            g.SetClip(row.Text, CombineMode.Intersect);
            const TextFormatFlags flags = NameFlags | TextFormatFlags.PreserveGraphicsClipping;
            var place = new Rectangle(row.Text.Left - row.NameOffset, row.Text.Top, row.NameWidth + S(4), row.Text.Height);
            TextRenderer.DrawText(g, row.Name, detailFont, place, color, flags);
            place.X += row.NameWidth + NameGap;
            if (place.X < row.Text.Right) TextRenderer.DrawText(g, row.Name, detailFont, place, color, flags);
            int fade = S(12);
            var right = new Rectangle(row.Text.Right - fade, row.Text.Top, fade, row.Text.Height);
            using (var brush = new LinearGradientBrush(Rectangle.Inflate(right, 1, 0), Color.FromArgb(0, back), back, 0f)) g.FillRectangle(brush, right);
            var left = new Rectangle(row.Text.Left, row.Text.Top, fade, row.Text.Height);
            if (row.NameOffset > 0)
                using (var brush = new LinearGradientBrush(Rectangle.Inflate(left, 1, 0), back, Color.FromArgb(0, back), 0f)) g.FillRectangle(brush, left);
            g.Restore(state);
        }

        // The program's own icon, or the one its audio session names (System sounds)
        Bitmap AppIcon(AppGroup group, int size)
        {
            if (group.IconPath != null) return IconLoader.Load(group.IconPath, size);
            if (group.ExePath == null) return null;
            string key = group.ExePath + "|" + size;
            Bitmap bitmap;
            if (exeIcons.TryGetValue(key, out bitmap)) return bitmap;
            try
            {
                using (var icon = Icon.ExtractAssociatedIcon(group.ExePath))
                using (var large = icon.ToBitmap())
                {
                    bitmap = new Bitmap(size, size);
                    using (var g = Graphics.FromImage(bitmap))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(large, 0, 0, size, size);
                    }
                }
            }
            catch (Exception) { bitmap = null; }
            exeIcons[key] = bitmap;
            return bitmap;
        }

        void DrawRow(Graphics g, Row row, bool hovered)
        {
            if (row.IsApp) { DrawAppRow(g, row, hovered); return; }
            var p = palette;
            var d = row.Device;
            int width = ClientSize.Width;
            if (hovered) FillRounded(g, new Rectangle(S(6), row.Top + S(1), width - S(12), row.Height - S(2)), S(5), p.Hover);

            var image = IconLoader.Load(d.IconPath, row.Icon.Width);
            if (image != null && d.IsActive) g.DrawImage(image, row.Icon);
            else if (image != null)
                using (var faded = new ImageAttributes())
                {
                    faded.SetColorMatrix(new ColorMatrix { Matrix33 = 0.45f });
                    g.DrawImage(image, row.Icon, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, faded);
                }
            Color ring = hovered ? p.Hover : p.Back;
            if (d.IsDefault) DrawBadge(g, row.Icon, p.Accent, ring, null);
            else if (d.IsDefaultCommunication) DrawBadge(g, row.Icon, p.Communication, ring, GlyphPhone);
            if (row.IsBluetooth) DrawBluetoothBadge(g, row.Bluetooth, d.IsActive);

            var font = d.IsDefault ? nameBoldFont : nameFont;
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine |
                                          TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            int nameWidth = row.Text.Width - (row.IsBluetooth ? row.Bluetooth.Width + S(8) : 0);
            TextRenderer.DrawText(g, row.Name, font, new Rectangle(row.Text.Left, row.Text.Top, nameWidth, font.Height),
                d.IsDefault ? p.Accent : d.IsActive ? p.Text : p.SubText, flags);
            if (!string.IsNullOrEmpty(row.Detail))
                TextRenderer.DrawText(g, row.Detail, detailFont, new Rectangle(row.Text.Left, row.Text.Top + font.Height, row.Text.Width, detailFont.Height),
                    p.SubText, flags);

            if (row.HasVolume) DrawVolume(g, row);
            if (!row.Meter.IsEmpty) DrawMeter(g, row);
        }

        void DrawVolume(Graphics g, Row row)
        {
            var p = palette;
            bool capture = row.Device.Flow == EDataFlow.Capture;   // a program under a microphone: what it records
            string glyph = row.Muted ? (capture ? GlyphMicMuted : GlyphSpeakerMuted) : (capture ? GlyphMic : GlyphSpeaker);
            TextRenderer.DrawText(g, glyph, volumeGlyphFont, row.Mute, row.Muted ? p.SubText : p.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

            Color fill = row.Muted ? p.SubText : p.Accent;
            var track = row.Track;
            int filled = (int)Math.Round(track.Width * row.Volume);
            FillRounded(g, track, track.Height / 2, p.Track);
            if (filled > 0) FillRounded(g, new Rectangle(track.Left, track.Top, Math.Max(track.Height, filled), track.Height), track.Height / 2, fill);
            int radius = S(7);
            var thumb = new Rectangle(track.Left + filled - radius, track.Top + track.Height / 2 - radius, radius * 2, radius * 2);
            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(p.Light ? Color.White : p.Header)) g.FillEllipse(brush, thumb);
            using (var pen = new Pen(p.Border)) g.DrawEllipse(pen, thumb);
            using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, Rectangle.Inflate(thumb, -S(3), -S(3)));
            g.SmoothingMode = oldMode;
            // The volume limit: a short mark across the track that the slider cannot pass
            if (row.Limit < 1f)
            {
                int x = track.Left + (int)Math.Round(track.Width * row.Limit);
                using (var brush = new SolidBrush(p.SubText)) g.FillRectangle(brush, x - Math.Max(1, S(1)), track.Top - S(4), Math.Max(2, S(2)), track.Height + S(8));
            }

            TextRenderer.DrawText(g, ((int)Math.Round(row.Volume * 100)).ToString(), percentFont, row.Percent, p.SubText,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        void DrawMeter(Graphics g, Row row)
        {
            int level = (int)Math.Round(row.Meter.Width * Math.Min(1f, row.Peak));
            if (level <= 0) return;
            using (var brush = new SolidBrush(palette.Meter))
                g.FillRectangle(brush, row.Meter.Left, row.Meter.Top, level, row.Meter.Height);
        }

        // Green check for the default device, a phone for the default communication device, in the lower right corner
        void DrawBadge(Graphics g, Rectangle icon, Color fill, Color ring, string glyph)
        {
            int size = BadgeSize(icon);
            var badge = Badge(size, S(2), ring, fill, Color.Empty, palette.BadgeGlyph, glyph);
            g.DrawImage(badge, icon.Right - size + S(4) - S(2), icon.Bottom - size + S(4) - S(2), badge.Width, badge.Height);
        }

        // A Bluetooth rune at the right end of the name line: blue while the device is connected, grey when it is not
        void DrawBluetoothBadge(Graphics g, Rectangle rect, bool connected)
        {
            var badge = Badge(rect.Width, 0, Color.Transparent, palette.Light ? Color.White : palette.Header, palette.Border,
                connected ? palette.Bluetooth : palette.SubText, GlyphBluetooth);
            g.DrawImage(badge, rect.X, rect.Y, badge.Width, badge.Height);
        }

        int BadgeSize(Rectangle icon) { return Math.Min(S(16), Math.Max(S(12), icon.Width / 2)); }

        // The badge with its ring, drawn at 4x and scaled down so the small glyph comes out smooth; glyph null is a
        // check mark. Kept, because the popup repaints many times a second while the meters move.
        static Bitmap Badge(int size, int ringWidth, Color ring, Color fill, Color border, Color ink, string glyph)
        {
            string key = string.Join("|", size, ringWidth, ring.ToArgb(), fill.ToArgb(), border.ToArgb(), ink.ToArgb(), glyph);
            Bitmap badge;
            if (badges.TryGetValue(key, out badge)) return badge;
            const int Super = 4;
            int outer = size + 2 * ringWidth;
            float s = size * Super, r = ringWidth * Super;
            using (var big = new Bitmap(outer * Super, outer * Super))
            {
                using (var g = Graphics.FromImage(big))
                using (var ringBrush = new SolidBrush(ring))
                using (var fillBrush = new SolidBrush(fill))
                using (var inkBrush = new SolidBrush(ink))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.FillEllipse(ringBrush, 0, 0, s + 2 * r, s + 2 * r);
                    g.FillEllipse(fillBrush, r, r, s, s);
                    if (border != Color.Empty)
                        using (var pen = new Pen(border, Super)) g.DrawEllipse(pen, r + Super / 2f, r + Super / 2f, s - Super, s - Super);
                    if (glyph == null)
                        using (var pen = new Pen(ink, s * 0.12f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawLines(pen, new[]
                            {
                                new PointF(r + s * 0.29f, r + s * 0.52f),
                                new PointF(r + s * 0.44f, r + s * 0.67f),
                                new PointF(r + s * 0.72f, r + s * 0.36f),
                            });
                    else if (glyph == GlyphBluetooth)
                    {
                        // The rune drawn as one line: the font's version is too fine for a badge this small
                        float h = s * 0.62f, w = h * 0.26f, cx = r + s / 2, top = r + (s - h) / 2;
                        using (var pen = new Pen(ink, s * 0.08f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawLines(pen, new[]
                            {
                                new PointF(cx - w, top + h * 0.27f), new PointF(cx + w, top + h * 0.73f), new PointF(cx, top + h),
                                new PointF(cx, top), new PointF(cx + w, top + h * 0.27f), new PointF(cx - w, top + h * 0.73f),
                            });
                    }
                    else
                    {
                        // The phone is an outline in the icon font; filled in, like Windows' own badge, it reads at this size
                        bool phone = glyph == GlyphPhone;
                        float box = s * (phone ? 0.52f : 0.6f);
                        using (var outline = TrayIconPainter.GlyphPath(glyph, new RectangleF(r + (s - box) / 2, r + (s - box) / 2, box, box)))
                        using (var path = phone ? OuterContours(outline) : (GraphicsPath)outline.Clone())
                        using (var pen = new Pen(ink, s * 0.02f) { LineJoin = LineJoin.Round })
                        {
                            g.FillPath(inkBrush, path);
                            g.DrawPath(pen, path);
                        }
                    }
                }
                badge = new Bitmap(outer, outer);
                using (var g = Graphics.FromImage(badge))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.DrawImage(big, new Rectangle(0, 0, outer, outer));
                }
            }
            badges[key] = badge;
            return badge;
        }

        // The path without its holes: the contours that lie inside another one are left out
        static GraphicsPath OuterContours(GraphicsPath path)
        {
            var contours = new List<GraphicsPath>();
            using (var iterator = new GraphicsPathIterator(path))
            {
                bool closed;
                var contour = new GraphicsPath();
                while (iterator.NextSubpath(contour, out closed) > 0)
                {
                    contours.Add(contour);
                    contour = new GraphicsPath();
                }
                contour.Dispose();
            }
            var result = new GraphicsPath();
            foreach (var contour in contours)
            {
                var box = contour.GetBounds();
                if (!contours.Any(other => other != contour && other.GetBounds().Contains(box))) result.AddPath(contour, false);
            }
            foreach (var contour in contours) contour.Dispose();
            return result;
        }

        static void FillRounded(Graphics g, Rectangle r, int radius, Color color)
        {
            radius = Math.Max(1, Math.Min(radius, Math.Min(r.Width, r.Height) / 2));
            using (var path = new GraphicsPath())
            using (var brush = new SolidBrush(color))
            {
                int d = radius * 2;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                var oldMode = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(brush, path);
                g.SmoothingMode = oldMode;
            }
        }

        // Levels while the popup is open; volume and mute are re-read now and then in case another program changed them
        void UpdateMeters()
        {
            if (!Visible) { meterTimer.Stop(); return; }
            ticks++;
            if (scrollDirection != 0 && slidingRow == null && muteRow == null && !menuOpen)
            {
                ScrollList(scrollDirection * S(8));
                var pointer = PointToClient(Cursor.Position);
                if (reordering) dropSlot = SlotAt(rows[pressRow], pointer.Y);
                scrollDirection = ScrollStripAt(pointer);   // the end of the list was reached
            }
            bool readVolume = ticks % 5 == 0;
            foreach (var row in rows)
            {
                if (row.Control == null) continue;
                try
                {
                    if (!row.Meter.IsEmpty)
                    {
                        float peak = Math.Max(row.Control.Peak, row.Peak * 0.8f);
                        if (peak < 0.005f) peak = 0f;
                        if (Math.Abs(peak - row.Peak) > 0.003f)
                        {
                            row.Peak = peak;
                            Invalidate(Rectangle.Inflate(row.Meter, 0, 1));
                        }
                    }
                    if (readVolume && row.HasVolume && row != slidingRow)
                    {
                        float volume = row.Control.Volume;
                        bool muted = row.Control.Muted;
                        if (Math.Abs(volume - row.Volume) > 0.001f || muted != row.Muted)
                        {
                            row.Volume = volume;
                            row.Muted = muted;
                            Invalidate(row.VolumeLine);
                        }
                    }
                }
                catch (Exception) { }
            }
            // New programs that start playing, or ones that stop, show up within two seconds
            if (ticks % 50 == 0 && slidingRow == null && muteRow == null && !reordering && !menuOpen)
            {
                try { if (CurrentAppSignature() != appSignature) Reload(); }
                catch (Exception) { }
            }
        }

        void SetVolume(Row row, float volume)
        {
            volume = Math.Max(0f, Math.Min(row.Limit, volume));
            try
            {
                row.Control.Volume = volume;
                if (row.Muted) row.Control.Muted = false;
                row.Volume = volume;
                row.Muted = false;
                if (row.IsApp) app.OnProgramChanged(row.Device, row.App, true);
            }
            catch (Exception) { }
            Invalidate(row.VolumeLine);
        }

        // Negative steps turn it down
        void StepVolume(Row row, int steps)
        {
            if (!row.HasVolume) return;
            float step = Settings.VolumeStep / 100f;
            // Snap to the step grid like the Windows volume keys, so 2 % steps land on even numbers
            float target = (float)(Math.Round(row.Volume / step) + steps) * step;
            SetVolume(row, target);
        }

        void ToggleMute(Row row)
        {
            if (!row.HasVolume) return;
            try
            {
                row.Control.Muted = !row.Muted;
                row.Muted = !row.Muted;
                if (row.IsApp) app.OnProgramChanged(row.Device, row.App, false);
            }
            catch (Exception) { }
            Invalidate(row.VolumeLine);
        }

        float VolumeAt(Row row, int x)
        {
            return (x - row.Track.Left) / (float)Math.Max(1, row.Track.Width);
        }

        int RowAt(Point point)
        {
            if (point.X < 0 || point.X >= ClientSize.Width || point.Y < HeaderBottom || ScrollStripAt(point) != 0) return -1;
            for (int i = 0; i < rows.Count; i++)
                if (point.Y >= rows[i].Top && point.Y < rows[i].Top + rows[i].Height) return i;
            return -1;
        }

        static bool OnSlider(Row row, Point point)
        {
            if (!row.HasVolume) return false;
            var area = Rectangle.FromLTRB(row.Track.Left - 8, row.VolumeLine.Top, row.Track.Right + 8, row.VolumeLine.Bottom);
            return area.Contains(point);
        }

        // Where a dragged row would land among the rows of its own group (playback or recording)
        List<Row> FlowRows(Row row)
        {
            return rows.Where(r => !r.IsApp && r.Device.Flow == row.Device.Flow).ToList();
        }

        int SlotAt(Row dragged, int y)
        {
            int slot = 0;
            foreach (var r in FlowRows(dragged))
            {
                if (r == dragged) continue;
                if (y > r.Top + r.Height / 2) slot++;
            }
            return slot;
        }

        int DropLineY()
        {
            var dragged = rows[pressRow];
            var others = FlowRows(dragged).Where(r => r != dragged).ToList();
            if (others.Count == 0) return dragged.Top;
            if (dropSlot == 0) return others[0].Top;
            var above = others[Math.Min(dropSlot, others.Count) - 1];
            var block = rows.Where(r => r.Device == above.Device).ToList();
            return block[block.Count - 1].Top + block[block.Count - 1].Height;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (slidingRow != null)
            {
                SetVolume(slidingRow, VolumeAt(slidingRow, e.X));
                return;
            }
            scrollDirection = ScrollStripAt(e.Location);
            if (pressRow >= 0 && e.Button == MouseButtons.Left && muteRow == null)
            {
                if (!reordering && !app.SettingsOpen && Math.Abs(e.Y - pressPoint.Y) > S(6) && FlowRows(rows[pressRow]).Count > 1) reordering = true;
                if (reordering)
                {
                    int slot = SlotAt(rows[pressRow], e.Y);
                    if (slot != dropSlot) { dropSlot = slot; Invalidate(); }
                    Cursor = Cursors.SizeNS;
                    return;
                }
            }
            int row = RowAt(e.Location);
            bool gear = gearRect.Contains(e.Location), close = closeRect.Contains(e.Location);
            Cursor = row >= 0 && rows[row].HasVolume && (rows[row].Mute.Contains(e.Location) || OnSlider(rows[row], e.Location)) ? Cursors.Hand : Cursors.Default;
            if (row == hoverRow && gear == hoverGear && close == hoverClose) return;
            hoverRow = row;
            hoverGear = gear;
            hoverClose = close;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            scrollDirection = 0;
            if (hoverRow == -1 && !hoverGear && !hoverClose) return;
            hoverRow = -1;
            hoverGear = hoverClose = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            // Dragging the header moves the popup; the new spot becomes its fixed position
            if (e.Y < HeaderBottom)
            {
                if (gearRect.Contains(e.Location) || closeRect.Contains(e.Location) || app.SettingsOpen) return;
                Point before = Location;
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, (IntPtr)NativeMethods.HTCAPTION, IntPtr.Zero);
                if (Location != before) app.OnPopupMoved(Location);
                return;
            }
            int i = RowAt(e.Location);
            if (i < 0) return;
            var row = rows[i];
            if (row.HasVolume && row.Mute.Contains(e.Location)) muteRow = row;
            else if (OnSlider(row, e.Location))
            {
                slidingRow = row;
                SetVolume(row, VolumeAt(row, e.X));
            }
            else if (!row.IsApp)
            {
                pressRow = i;
                pressPoint = e.Location;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                var pressedMute = muteRow;
                int pressed = pressRow;
                bool wasSliding = slidingRow != null, wasReordering = reordering;
                int slot = dropSlot;
                slidingRow = muteRow = null;
                pressRow = dropSlot = -1;
                reordering = false;
                Cursor = Cursors.Default;
                if (wasSliding) return;
                if (pressedMute != null)
                {
                    if (pressedMute.Mute.Contains(e.Location)) ToggleMute(pressedMute);
                    return;
                }
                if (wasReordering)
                {
                    FinishReorder(rows[pressed], slot);
                    return;
                }
                if (closeRect.Contains(e.Location)) HidePopup();
                else if (gearRect.Contains(e.Location)) app.ShowSettings();
                else
                {
                    int i = RowAt(e.Location);
                    if (i >= 0 && i == pressed) ChooseRow(rows[i]);
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                int i = RowAt(e.Location);
                if (i >= 0) ShowRowMenu(rows[i], e.Location);
            }
        }

        void ChooseRow(Row row)
        {
            if (row.Device.IsActive) app.Choose(row.Device, true, Settings.ClickSetsCommunication);
            else app.ConnectBluetooth(row.Device, true);
        }

        void FinishReorder(Row dragged, int slot)
        {
            var ids = FlowRows(dragged).Where(r => r != dragged).Select(r => r.Device.Id).ToList();
            ids.Insert(Math.Max(0, Math.Min(slot, ids.Count)), dragged.Device.Id);
            app.ReorderDevices(ids);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int i = RowAt(e.Location);
            if (i != wheelRow) wheel.Reset();
            wheelRow = i;
            int notches = wheel.Add(e.Delta);
            if (notches == 0) return;
            if (i >= 0) StepVolume(rows[i], notches);
            else ScrollList(-notches * S(60));
        }

        void ShowRowMenu(Row row, Point at)
        {
            var d = row.Device;
            var menu = new ContextMenuStrip();
            if (row.IsApp)
            {
                if (row.HasVolume)
                {
                    menu.Items.Add((row.Muted ? "Unmute " : "Mute ") + row.Name.Replace("&", "&&"), null, delegate { ToggleMute(row); });
                    menu.Items.Add("Set to 100 %", null, delegate { SetVolume(row, 1f); });
                    if (d.Flow == EDataFlow.Render && !row.App.IsSystem)
                    {
                        bool only = app.OnlyProgram == row.App.Exe;
                        var others = (ToolStripMenuItem)menu.Items.Add("Mute everything else", null, delegate { app.MuteOthers(only ? null : row.App); });
                        others.Checked = only;
                        if (!only) MarkNew(others, "1.6.0");
                    }
                    if (Settings.RememberApps && Settings.FindAppVolume(d.Id, row.App.Exe) != null)
                        MarkNew(menu.Items.Add("Forget its volume", null, delegate { app.ForgetProgram(d, row.App); }), "1.6.0");
                }
                if (d.Flow == EDataFlow.Render && row.App.ProcessIds.Any()) menu.Items.Add(PlayThroughMenu(row.App));
                if (menu.Items.Count == 0) menu.Items.Add("No settings for " + row.Name.Replace("&", "&&")).Enabled = false;
                OpenMenu(menu, at);
                return;
            }
            if (!d.IsActive)
            {
                menu.Items.Add("Connect", null, delegate { app.ConnectBluetooth(d, true); }).Font = new Font(menu.Font, FontStyle.Bold);
                menu.Items.Add(new ToolStripSeparator());
                if (!app.SettingsOpen) menu.Items.Add("Hide from this list", null, delegate { app.HideDevice(d); });
                menu.Items.Add("Settings…", null, delegate { app.ShowSettings(1); });
                OpenMenu(menu, at);
                return;
            }
            menu.Items.Add("Make default device", null, delegate { app.Choose(d, true, false); }).Enabled = !d.IsDefault;
            menu.Items.Add("Make default communication device", null, delegate { app.Choose(d, false, true); }).Enabled = !d.IsDefaultCommunication;
            if (row.HasVolume) menu.Items.Add(row.Muted ? "Unmute" : "Mute", null, delegate { ToggleMute(row); });
            if (d.Flow == EDataFlow.Render) menu.Items.Add("Play test sound", null, delegate { app.PlayTestSound(d); });
            // With the settings dialog open, it is set there
            if (d.Flow == EDataFlow.Render && !app.SettingsOpen)
            {
                bool on = Settings.AlsoPlayOn == d.Id;
                var too = (ToolStripMenuItem)menu.Items.Add("Play the same as the default device (beta)", null, delegate { app.ToggleAlsoPlay(d); });
                too.Checked = on;
                too.Enabled = on || !d.IsDefault;
                if (!on) MarkNew(too, "1.6.0");
            }
            int channels = 0;
            try { if (row.Audio != null) channels = row.Audio.ChannelCount; } catch (Exception) { }
            // With the settings dialog open, renaming and hiding are done there
            if (channels == 2 && !app.SettingsOpen) menu.Items.Add("Balance…", null, delegate { app.ShowBalance(d); });
            menu.Items.Add(FormatMenu(d));
            bool bluetooth = false;
            try { bluetooth = app.Devices.IsBluetooth(d.Id); } catch (Exception) { }
            if (bluetooth) menu.Items.Add("Disconnect", null, delegate { app.ConnectBluetooth(d, false); });
            menu.Items.Add("Turn off…", null, delegate { HidePopup(); app.TurnOffDevice(d); });
            menu.Items.Add(new ToolStripSeparator());
            if (!app.SettingsOpen)
            {
                menu.Items.Add("Rename…", null, delegate { app.RenameDevice(d); });
                menu.Items.Add("Hide from this list", null, delegate { app.HideDevice(d); });
            }
            menu.Items.Add("Settings…", null, delegate { app.ShowSettings(); });
            OpenMenu(menu, at);
        }

        // A green dot beside what came with this version
        void MarkNew(ToolStripItem item, string since)
        {
            if (Settings.IsNew(since)) item.Image = NewDot.Image;
        }

        // The formats the device takes, as on its Advanced tab; checked when the device's list opens
        ToolStripMenuItem FormatMenu(AudioDevice d)
        {
            var item = new ToolStripMenuItem("Format");
            item.DropDownItems.Add("…");
            item.DropDownOpening += delegate
            {
                item.DropDownItems.Clear();
                try
                {
                    var current = app.Devices.CurrentFormat(d.Id);
                    var formats = app.Devices.SupportedFormats(d.Id);
                    foreach (var format in formats)
                    {
                        var chosen = format;
                        var entry = (ToolStripMenuItem)item.DropDownItems.Add(format.ToString(), null, delegate { app.SetDeviceFormat(d, chosen); });
                        entry.Checked = format.SameAs(current);
                    }
                    if (formats.Count == 0) item.DropDownItems.Add("The device doesn't list its formats").Enabled = false;
                }
                catch (Exception ex) { item.DropDownItems.Add(Shorten(ex.Message)).Enabled = false; }
            };
            return item;
        }

        // Which playback device a program uses; Windows remembers the choice for that program
        ToolStripMenuItem PlayThroughMenu(AppGroup group)
        {
            var item = new ToolStripMenuItem("Play through");
            item.DropDownItems.Add("…");
            item.DropDownOpening += delegate
            {
                item.DropDownItems.Clear();
                string current = null;
                try { current = AppRouting.Get(group.ProcessIds.First(), EDataFlow.Render); } catch (Exception) { }
                var standard = (ToolStripMenuItem)item.DropDownItems.Add("Default device", null, delegate { app.SetAppDevice(group, null); });
                standard.Checked = current == null;
                item.DropDownItems.Add(new ToolStripSeparator());
                try
                {
                    foreach (var device in Settings.Sort(app.Devices.List(AudioDevices.StateActive).Where(x => x.Flow == EDataFlow.Render)))
                    {
                        var target = device;
                        var entry = (ToolStripMenuItem)item.DropDownItems.Add(Settings.NameOf(device).Replace("&", "&&"), null, delegate { app.SetAppDevice(group, target); });
                        entry.Checked = string.Equals(current, device.Id, StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch (Exception ex) { item.DropDownItems.Add(Shorten(ex.Message)).Enabled = false; }
            };
            return item;
        }

        static string Shorten(string text)
        {
            text = (text ?? "").Replace("\r", " ").Replace("\n", " ");
            return text.Length > 90 ? text.Substring(0, 87) + "…" : text;
        }

        void OpenMenu(ContextMenuStrip menu, Point at)
        {
            menuOpen = true;
            menu.Closed += delegate
            {
                menuOpen = false;
                if (!IsHandleCreated) return;   // SoundPicker is closing
                BeginInvoke(new Action(delegate
                {
                    menu.Dispose();
                    if (Visible && Form.ActiveForm != this) HidePopup();
                    if (reloadAfterMenu) { reloadAfterMenu = false; Reload(); }
                }));
            };
            menu.Show(this, at);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!menuOpen) HidePopup();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Row hovered = hoverRow >= 0 && hoverRow < rows.Count ? rows[hoverRow] : null;
            switch (keyData)
            {
                case Keys.Escape:
                    HidePopup();
                    return true;
                case Keys.Down:
                case Keys.Up:
                    if (rows.Count > 0)
                    {
                        int step = keyData == Keys.Down ? 1 : -1;
                        hoverRow = hoverRow < 0 ? (step > 0 ? 0 : rows.Count - 1) : (hoverRow + step + rows.Count) % rows.Count;
                        ShowRow(rows[hoverRow]);
                        Invalidate();
                    }
                    return true;
                case Keys.Left:
                case Keys.Right:
                    if (hovered != null) StepVolume(hovered, keyData == Keys.Right ? 1 : -1);
                    return true;
                case Keys.M:
                    if (hovered != null) ToggleMute(hovered);
                    return true;
                case Keys.F2:
                    if (hovered != null && !hovered.IsApp) app.RenameDevice(hovered.Device);
                    return true;
                case Keys.Enter:
                case Keys.Space:
                    if (hovered != null && !hovered.IsApp) ChooseRow(hovered);
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void DisposeFonts()
        {
            foreach (var font in new[] { titleFont, nameFont, nameBoldFont, detailFont, groupFont, glyphFont, volumeGlyphFont, percentFont })
                if (font != null) font.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                meterTimer.Dispose();
                nameTimer.Dispose();
                ReleaseAudio();
                DisposeFonts();
            }
            base.Dispose(disposing);
        }
    }
}
