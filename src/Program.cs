using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("SoundPicker")]
[assembly: AssemblyDescription("Tray audio device switcher")]
[assembly: AssemblyProduct("SoundPicker")]
[assembly: AssemblyVersion("1.6.2.0")]
[assembly: AssemblyFileVersion("1.6.2.0")]

namespace SoundPicker
{
    static class Program
    {
        // "1.6.2", from the assembly version above
        public static string Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            NativeMethods.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Diagnostics: write the device list, or render the windows to PNG, without starting the tray app
            if (args.Length >= 2 && args[0] == "--dump") return Dump(args[1]);
            if (args.Length >= 2 && args[0] == "--render") return RenderPopup(args[1], args.Length > 2 ? args[2] : null);
            if (args.Length >= 2 && args[0] == "--render-settings") { if (args.Length > 3) Fluent.Force = args[3]; return RenderSettings(args[1], args.Length > 2 ? int.Parse(args[2]) : 0); }
            if (args.Length >= 2 && args[0] == "--render-osd") return RenderOsd(args[1]);
            // Scripting: switch, mute or change the volume, then exit
            if (args.Length >= 1 && Cli.IsCommand(args[0])) return Cli.Run(args);

            bool firstInstance;
            using (var mutex = new Mutex(true, @"Local\SoundPicker.Instance", out firstInstance))
            using (var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SoundPicker.Show"))
            {
                // After an update the old version is just ending
                if (!firstInstance && args.Length > 0 && args[0] == Updater.AfterUpdate)
                {
                    try { firstInstance = mutex.WaitOne(15000); }
                    catch (AbandonedMutexException) { firstInstance = true; }
                }
                // Starting it again opens the popup of the copy that is already running
                if (!firstInstance)
                {
                    NativeMethods.AllowSetForegroundWindow(0xFFFFFFFF);
                    showSignal.Set();
                    return 0;
                }
                Updater.RemoveOldFile();
                Application.Run(new TrayApp(showSignal, true, args.Length > 0 && args[0] == Updater.AfterUpdate));
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        static int Dump(string path)
        {
            var text = new StringBuilder();
            try
            {
                var devices = new AudioDevices();
                foreach (var d in devices.List(AudioDevices.StateActive | AudioDevices.StateDisabled | AudioDevices.StateUnplugged))
                    text.AppendLine(string.Format("{0,-7} state={1} default={2,-5} comm={3,-5} | {4} | {5} | {6}",
                        d.Flow, d.State, d.IsDefault, d.IsDefaultCommunication, d.Name, d.Detail, d.IconPath));
            }
            catch (Exception ex) { text.AppendLine("ERROR " + ex); }
            File.WriteAllText(path, text.ToString(), Encoding.UTF8);
            return 0;
        }

        static int RenderPopup(string path, string theme)
        {
            var app = new TrayApp(null, false);
            app.Popup.RenderTo(path, theme);
            app.Popup.Dispose();
            return 0;
        }

        static int RenderOsd(string path)
        {
            using (var osd = new OsdForm())
            {
                osd.ShowNotice(null, "", "Speakers", "65 %", 0.65f, false, AppSettings.Load().UseAccentColor);
                Application.DoEvents();
                using (var bitmap = new Bitmap(osd.Width, osd.Height))
                {
                    osd.DrawToBitmap(bitmap, new Rectangle(Point.Empty, osd.Size));
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            return 0;
        }

        static int RenderSettings(string path, int tab)
        {
            var settings = AppSettings.Load();
            List<AudioDevice> devices;
            try { devices = new AudioDevices().List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled); }
            catch (Exception) { devices = new List<AudioDevice>(); }
            using (var form = new SettingsForm(settings, devices, null))
            {
                form.SelectedTab = tab;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-10000, -10000);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents();
                using (var bitmap = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Close();
            }
            return 0;
        }
    }
}
