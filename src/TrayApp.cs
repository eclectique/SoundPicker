using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SoundPicker
{
    class TrayApp : ApplicationContext
    {
        const int HotkeyOpen = 1, HotkeyNext = 2, HotkeyMicMute = 3, HotkeyPushToTalk = 4, HotkeyDeviceBase = 100, HotkeyProfileBase = 200;
        const string GlyphSpeaker = "", GlyphSpeakerMuted = "", GlyphMic = "", GlyphMicMuted = "", GlyphWarning = "";

        public AppSettings Settings { get; private set; }
        public readonly AudioDevices Devices = new AudioDevices();
        readonly PopupForm popup;
        readonly OsdForm osd = new OsdForm();
        readonly NotifyIcon tray;
        readonly DeviceWatcher watcher;
        readonly VolumeWatcher volumeWatcher, micWatcher;
        readonly HotkeyWindow hotkeys;
        readonly Dictionary<int, string> deviceHotkeyIds = new Dictionary<int, string>();
        readonly Dictionary<int, string> profileHotkeyIds = new Dictionary<int, string>();
        ToolStripMenuItem openItem, profilesItem;
        readonly NotifyIcon micTray;
        DeviceAudio micAudio;           // the default recording device, watched for mute and volume changes
        string micAudioId;
        IntPtr micIconHandle = IntPtr.Zero;
        readonly System.Windows.Forms.Timer micTimer = new System.Windows.Forms.Timer { Interval = 100 };
        readonly System.Windows.Forms.Timer pushToTalkTimer = new System.Windows.Forms.Timer { Interval = 30 };
        readonly System.Windows.Forms.Timer appRuleTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        readonly System.Windows.Forms.Timer scheduleTimer = new System.Windows.Forms.Timer { Interval = 15000 };
        DateTime lastScheduleCheck = DateTime.Now;
        string connectingId;            // a Bluetooth headset asked to connect; it becomes the default once it is there
        DateTime connectingSince;
        AppRule activeRule;             // the app rule in force, and the devices from before it
        string ruleSavedPlayback, ruleSavedRecording, ruleSavedPlaybackCall, ruleSavedRecordingCall;   // ...Call: for communication
        readonly List<string> lockMuted = new List<string>();   // devices muted because the PC was locked
        bool locked;
        bool dialogOpen, importing;
        readonly WheelNotches trayWheel = new WheelNotches();
        readonly System.Windows.Forms.Timer refreshTimer = new System.Windows.Forms.Timer { Interval = 250 };
        readonly System.Windows.Forms.Timer trayTimer = new System.Windows.Forms.Timer { Interval = 100 };
        readonly Icon appIcon, appIconSmall;
        readonly float scale;
        RegisteredWaitHandle showWait;
        IntPtr trayIconHandle = IntPtr.Zero;
        SettingsForm settingsForm;
        bool renaming;
        WheelHook wheelHook;
        DeviceAudio trayAudio;          // the default playback device, watched for volume changes
        string trayAudioId;
        Rectangle trayBounds;
        DateTime trayBoundsTime;
        readonly AppMixer mixer;        // the programs' volumes
        readonly Mirror mirror;         // beta: the second device
        readonly System.Windows.Forms.Timer saveTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 60000 };
        UpdateInfo update;              // a newer version on GitHub
        bool checkingUpdate, updateOpen, updateBalloon;
        ToolStripMenuItem updateItem, unmuteItem;
        HashSet<string> knownActive;    // connected devices at the last check, to notice new ones
        readonly Dictionary<EDataFlow, string> lastDefault = new Dictionary<EDataFlow, string>();

        public TrayApp(EventWaitHandle showSignal, bool showTray) : this(showSignal, showTray, false) { }

        public TrayApp(EventWaitHandle showSignal, bool showTray, bool updated)
        {
            Settings = AppSettings.Load();
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            appIcon = LoadAppIcon();
            appIconSmall = new Icon(appIcon, SystemInformation.SmallIconSize);
            popup = new PopupForm(this);
            IntPtr unused = popup.Handle;   // BeginInvoke target for the audio callbacks

            tray = new NotifyIcon { Icon = appIconSmall, Text = "SoundPicker", ContextMenuStrip = BuildMenu() };
            tray.MouseClick += (sender, e) =>
            {
                if (e.Button == MouseButtons.Left) TogglePopup();
                else if (e.Button == MouseButtons.Middle && Settings.MiddleClickMute) ToggleMute(EDataFlow.Render);
            };
            tray.BalloonTipClicked += delegate { if (updateBalloon && update != null) ShowUpdate(null); };
            refreshTimer.Tick += delegate
            {
                refreshTimer.Stop();
                CheckDeviceChanges();
                MuteNewMics();
                if (!locked) UnmuteAfterLock();
                UpdateTray();
                UpdateMicTray();
                popup.Reload();
                if (mixer != null) mixer.Wake();
                if (mirror != null) mirror.DevicesChanged();
            };
            trayTimer.Tick += delegate
            {
                trayTimer.Stop();
                UpdateTray();
            };
            watcher = new DeviceWatcher(() => Post(delegate { refreshTimer.Stop(); refreshTimer.Start(); }));
            // Not started over by further changes: the volume limit has to hold while a volume key is kept down
            volumeWatcher = new VolumeWatcher(() => Post(delegate { trayTimer.Start(); }));
            micWatcher = new VolumeWatcher(() => Post(delegate { micTimer.Start(); }));
            micTimer.Tick += delegate
            {
                micTimer.Stop();
                UpdateMicTray();
            };
            micTray = new NotifyIcon { Text = "Microphone" };
            micTray.MouseClick += (sender, e) => { if (e.Button == MouseButtons.Left) ToggleMute(EDataFlow.Capture); };
            micTray.ContextMenuStrip = tray.ContextMenuStrip;
            pushToTalkTimer.Tick += delegate { CheckPushToTalkRelease(); };
            appRuleTimer.Tick += delegate { CheckAppRules(); };
            scheduleTimer.Tick += delegate { CheckSchedules(); };
            saveTimer.Tick += delegate { saveTimer.Stop(); Settings.Save(); };
            // A minute after the start, then every hour a look whether a day has passed
            updateTimer.Tick += delegate { updateTimer.Interval = 3600000; if (UpdateCheckDue()) CheckForUpdates(null); };
            if (!showTray) return;

            try { Devices.Watch(watcher); } catch (Exception) { }
            try { Startup.Repair(); } catch (Exception) { }
            CheckDeviceChanges();
            UpdateTray();
            tray.Visible = true;
            hotkeys = new HotkeyWindow(OnHotkey);
            var failed = ApplyHotkeys();
            if (failed.Count > 0)
                tray.ShowBalloonTip(8000, "Shortcut not available",
                    string.Join(", ", failed) + (failed.Count == 1 ? " is" : " are") + " already used by another program. Choose another shortcut in SoundPicker's settings.",
                    ToolTipIcon.Warning);
            ApplyWheelHook();
            ApplyMicOptions(false);
            ApplyAppRules();
            scheduleTimer.Start();
            mixer = new AppMixer((title, detail) => Post(delegate { Notice(null, GlyphSpeaker, title, detail, -1, false); popup.Reload(); }));
            mixer.Start(Settings);
            mirror = new Mirror(error => Post(delegate { Notice(null, GlyphWarning, "Second device (beta)", error, -1, false); }));
            mirror.Set(Settings.AlsoPlayOn, Settings.AlsoPlayDelay);
            updateTimer.Start();
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.SessionEnded += OnSessionEnded;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            if (showSignal != null)
                showWait = ThreadPool.RegisterWaitForSingleObject(showSignal, delegate { Post(ShowPopup); }, null, Timeout.Infinite, false);
            if (Settings.FirstRun)
            {
                tray.ShowBalloonTip(8000, "SoundPicker is running",
                    "Click this icon" + (Settings.Hotkey.IsEmpty || failed.Contains(Settings.Hotkey.ToString()) ? "" : " or press " + Settings.Hotkey) +
                    " to choose an audio device. Right-click it for settings.", ToolTipIcon.Info);
                Settings.Save();
            }
            else if (updated)
                tray.ShowBalloonTip(6000, "SoundPicker is now " + Program.Version, "What is new has a green dot in the settings.", ToolTipIcon.Info);
        }

        public PopupForm Popup { get { return popup; } }

        int S(int value) { return (int)Math.Round(value * scale); }

        ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();
            openItem = (ToolStripMenuItem)menu.Items.Add("Open", null, delegate { ShowPopup(); });
            openItem.Font = new Font(openItem.Font, FontStyle.Bold);
            profilesItem = new ToolStripMenuItem("Profiles");
            menu.Items.Add(profilesItem);
            unmuteItem = (ToolStripMenuItem)menu.Items.Add("Unmute everything else", null, delegate { MuteOthers(null); });
            menu.Items.Add("Settings…", null, delegate { ShowSettings(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Windows sound settings", null, delegate { Launch("ms-settings:sound", null); });
            menu.Items.Add("Sound control panel", null, delegate { Launch("control.exe", "mmsys.cpl"); });
            var backup = new ToolStripMenuItem("Backup");
            backup.DropDownItems.Add("Export settings…", null, delegate { ExportSettings(); });
            backup.DropDownItems.Add("Import settings…", null, delegate { ImportSettings(); });
            menu.Items.Add(backup);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("SoundPicker " + Program.Version).Enabled = false;
            updateItem = (ToolStripMenuItem)menu.Items.Add("Check for updates…", null, delegate { if (update != null) ShowUpdate(null); else CheckForUpdates(this); });
            menu.Items.Add("Exit", null, delegate { Exit(); });
            menu.Opening += delegate
            {
                FillProfilesMenu();
                string only = mixer == null ? null : mixer.OnlyName;
                unmuteItem.Visible = mixer != null && mixer.Only != null;
                unmuteItem.Text = "Unmute everything but " + (only ?? "").Replace("&", "&&");
                updateItem.Text = update == null ? "Check for updates…" : "Update to " + update.VersionText + "…";
                updateItem.Font = new Font(updateItem.Font, update == null ? FontStyle.Regular : FontStyle.Bold);
            };
            return menu;
        }

        void Post(Action action)
        {
            try { if (popup.IsHandleCreated) popup.BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        // True while the settings dialog is open; the popup then leaves the settings it would save alone,
        // because OK in the dialog would overwrite them
        public bool SettingsOpen { get { return settingsForm != null; } }

        void TogglePopup()
        {
            if (popup.Visible) popup.HidePopup();
            // The click that just closed the popup by taking focus away must not reopen it
            else if ((DateTime.Now - popup.LastHidden).TotalMilliseconds > 400) ShowPopup();
        }

        // Registers every shortcut from the settings; returns the ones another program already owns
        List<string> ApplyHotkeys()
        {
            var failed = new List<string>();
            hotkeys.UnregisterAll();
            deviceHotkeyIds.Clear();
            bool openOk = hotkeys.Register(HotkeyOpen, Settings.Hotkey);
            if (!openOk) failed.Add(Settings.Hotkey.ToString());
            if (!hotkeys.Register(HotkeyNext, Settings.NextHotkey)) failed.Add(Settings.NextHotkey.ToString());
            if (!hotkeys.Register(HotkeyMicMute, Settings.MicMuteHotkey)) failed.Add(Settings.MicMuteHotkey.ToString());
            if (Settings.PushToTalk && !hotkeys.Register(HotkeyPushToTalk, Settings.PushToTalkHotkey)) failed.Add(Settings.PushToTalkHotkey.ToString());
            int id = HotkeyDeviceBase;
            foreach (var pair in Settings.DeviceHotkeys)
            {
                deviceHotkeyIds[id] = pair.Key;
                if (!hotkeys.Register(id, pair.Value)) failed.Add(pair.Value.ToString());
                id++;
            }
            profileHotkeyIds.Clear();
            id = HotkeyProfileBase;
            foreach (var profile in Settings.Profiles)
            {
                if (profile.Hotkey.IsEmpty) continue;
                profileHotkeyIds[id] = profile.Name;
                if (!hotkeys.Register(id, profile.Hotkey)) failed.Add(profile.Hotkey.ToString());
                id++;
            }
            openItem.ShortcutKeyDisplayString = openOk && !Settings.Hotkey.IsEmpty ? Settings.Hotkey.ToString() : null;
            return failed;
        }

        void OnHotkey(int id)
        {
            string deviceId;
            if (id == HotkeyOpen) TogglePopup();
            else if (id == HotkeyNext) SwitchToNext();
            else if (id == HotkeyMicMute) ToggleMute(EDataFlow.Capture);
            else if (id == HotkeyPushToTalk) StartPushToTalk();
            else if (deviceHotkeyIds.TryGetValue(id, out deviceId)) SwitchTo(deviceId);
            else if (profileHotkeyIds.TryGetValue(id, out deviceId)) ApplyProfile(Settings.FindProfile(deviceId), null);
        }

        void ApplyWheelHook()
        {
            if (Settings.WheelVolume && wheelHook == null) wheelHook = new WheelHook(OnWheel);
            else if (!Settings.WheelVolume && wheelHook != null) { wheelHook.Dispose(); wheelHook = null; }
        }

        // Called from the mouse hook for every wheel turn anywhere; the check runs afterwards so the hook returns at once
        void OnWheel(Point point, int delta)
        {
            Post(delegate
            {
                if (!TrayIconBounds().Contains(point)) { trayWheel.Reset(); return; }
                int notches = trayWheel.Add(delta);
                if (notches != 0) ChangeVolume(notches);
            });
        }

        // NotifyIcon keeps its window and id private; Windows needs both to say where the icon is.
        // Cached briefly because a wheel turn sends many events.
        static readonly FieldInfo trayIdField = typeof(NotifyIcon).GetField("id", BindingFlags.NonPublic | BindingFlags.Instance);
        static readonly FieldInfo trayWindowField = typeof(NotifyIcon).GetField("window", BindingFlags.NonPublic | BindingFlags.Instance);

        public Rectangle TrayIconBounds()
        {
            if ((DateTime.Now - trayBoundsTime).TotalMilliseconds < 1000) return trayBounds;
            trayBounds = Rectangle.Empty;
            trayBoundsTime = DateTime.Now;
            try
            {
                var window = trayWindowField == null ? null : trayWindowField.GetValue(tray) as NativeWindow;
                if (window == null || trayIdField == null) return trayBounds;
                var identifier = new NotifyIconIdentifier
                {
                    Size = (uint)Marshal.SizeOf(typeof(NotifyIconIdentifier)),
                    Window = window.Handle,
                    Id = (uint)(int)trayIdField.GetValue(tray),
                };
                NativeRect rect;
                if (NativeMethods.Shell_NotifyIconGetRect(ref identifier, out rect) == 0)
                    trayBounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            }
            catch (Exception) { }
            return trayBounds;
        }

        void ShowPopup()
        {
            if (renaming || dialogOpen) return;
            popup.ShowPopup();
        }

        public void ShowSettings() { ShowSettings(0); }

        public void ShowSettings(int tab)
        {
            if (settingsForm != null) { settingsForm.Activate(); return; }
            if (importing) return;   // it is about to replace the settings
            popup.HidePopup();
            List<AudioDevice> devices;
            try { devices = Devices.List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled); }
            catch (Exception) { devices = new List<AudioDevice>(); }
            DialogResult result;
            try
            {
                using (settingsForm = new SettingsForm(Settings, devices, appIcon))
                {
                    settingsForm.SelectedTab = tab;
                    // The shortcuts keep working while the dialog is open, except while one of its shortcut boxes records a combination
                    settingsForm.CapturingKeysChanged += capturing =>
                    {
                        if (hotkeys == null) return;
                        if (capturing) hotkeys.UnregisterAll();
                        else ApplyHotkeys();
                    };
                    settingsForm.Applied += delegate { OnSettingsApplied(settingsForm); };
                    settingsForm.UpdateCheckAsked += delegate { CheckForUpdates(settingsForm); };
                    result = settingsForm.ShowDialog();
                }
            }
            finally { settingsForm = null; }
            if (result == DialogResult.OK) OnSettingsApplied(null);
            else
            {
                Settings.Save();   // the window size; everything else in Settings was saved by OK or Apply already
                if (hotkeys != null) ApplyHotkeys();
            }
        }

        // After OK, or Apply while the dialog stays open: save, and put everything into effect at once
        void OnSettingsApplied(IWin32Window owner)
        {
            Settings.Save();
            UpdateTray();
            if (hotkeys == null) return;
            ApplyOptions();
            var failed = ApplyHotkeys();
            if (failed.Count > 0)
                MessageBox.Show(owner, string.Join(", ", failed) + (failed.Count == 1 ? " is" : " are") +
                    " already used by another program. Choose another shortcut in the settings.",
                    "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // After the settings changed: everything that depends on them outside the popup
        void ApplyOptions()
        {
            ApplyWheelHook();
            ApplyMicOptions(true);
            ApplyAppRules();
            mixer.Configure(Settings);
            mirror.Set(Settings.AlsoPlayOn, Settings.AlsoPlayDelay);
            UpdateTray();
        }

        // The user changed a program's volume or mute in the popup
        public void OnProgramChanged(AudioDevice device, AppGroup group, bool volumeToo)
        {
            if (mixer == null) return;
            var level = mixer.UserChanged(device.Id, group, volumeToo);
            if (!Settings.RememberApps) return;
            Settings.RememberApp(level);
            mixer.Configure(Settings);
            // Dragging a slider changes it many times a second
            saveTimer.Stop();
            saveTimer.Start();
        }

        public void ForgetProgram(AudioDevice device, AppGroup group)
        {
            Settings.AppVolumes.RemoveAll(v => v.DeviceId == device.Id && v.Exe == group.Exe);
            Settings.Save();
            mixer.Configure(Settings);
        }

        // The exe of the program everything else is muted for, or null
        public string OnlyProgram { get { return mixer == null ? null : mixer.Only; } }

        // Mutes everything but this program; null unmutes the others again
        public void MuteOthers(AppGroup group)
        {
            string name = group == null ? mixer.OnlyName : group.Name;
            mixer.MuteOthers(group == null ? null : group.Exe, name);
            if (group == null) Notice(null, GlyphSpeaker, "Everything is on again", "Not only " + name, -1, false);
            else Notice(null, GlyphSpeakerMuted, "Only " + name, "Everything else is muted", -1, true);
            popup.Reload();
        }

        // Beta: this device plays the same as the default one, or no longer
        public void ToggleAlsoPlay(AudioDevice device)
        {
            bool on = Settings.AlsoPlayOn != device.Id;
            Settings.AlsoPlayOn = on ? device.Id : null;
            Settings.Save();
            mirror.Set(Settings.AlsoPlayOn, Settings.AlsoPlayDelay);
            Notice(IconLoader.Load(device.IconPath, S(36)), null, Settings.NameOf(device), on ? "Plays the same as the default device (beta)" : "No longer plays too", -1, false);
            popup.Reload();
        }

        // Once a day; also right after a start when an update was found before
        bool UpdateCheckDue()
        {
            if (!Settings.CheckUpdates || update != null) return false;
            Version known;
            return Version.TryParse(Settings.UpdateNotified, out known) && known > new Version(Program.Version) ||
                   Math.Abs((DateTime.UtcNow - Settings.LastUpdateCheck).TotalHours) >= 24;
        }

        // asker: what the user clicked on (the tray menu or the settings), who then gets an answer in any case; null for the
        // daily check, which only speaks up when there is something new
        public void CheckForUpdates(object asker)
        {
            if (checkingUpdate) return;
            checkingUpdate = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateInfo latest = null;
                string error = null;
                try { latest = Updater.Latest(); }
                catch (Exception ex) { error = ex.Message; }
                Post(delegate
                {
                    checkingUpdate = false;
                    if (settingsForm != null) settingsForm.UpdateChecked();
                    var owner = settingsForm;
                    if (error != null)
                    {
                        if (asker != null) Tell("Could not check for updates.\n\n" + error, MessageBoxIcon.Warning);
                        return;
                    }
                    Settings.LastUpdateCheck = DateTime.UtcNow;
                    update = latest.IsNewer ? latest : null;
                    bool told = Settings.UpdateNotified == latest.VersionText;
                    if (update != null) Settings.UpdateNotified = latest.VersionText;
                    Settings.Save();
                    if (asker != null)
                    {
                        if (update != null) ShowUpdate(owner);
                        else Tell("SoundPicker " + Program.Version + " is the latest version.", MessageBoxIcon.Information);
                    }
                    else if (update != null && !told)
                    {
                        updateBalloon = true;
                        tray.ShowBalloonTip(8000, "SoundPicker " + update.VersionText + " is available", "Click here, or right-click this icon and choose Update.", ToolTipIcon.Info);
                    }
                });
            });
        }

        void Tell(string text, MessageBoxIcon icon)
        {
            if (settingsForm != null) MessageBox.Show(settingsForm, text, "SoundPicker", MessageBoxButtons.OK, icon);
            else MessageBox.Show(text, "SoundPicker", MessageBoxButtons.OK, icon);
        }

        void ShowUpdate(IWin32Window owner)
        {
            if (updateOpen) return;
            updateOpen = true;
            try
            {
                bool unsaved = settingsForm != null && settingsForm.HasChanges;
                using (var form = new UpdateForm(update, appIcon, unsaved ? "Changes in the settings that you haven't applied are lost." : null))
                {
                    if ((owner == null ? form.ShowDialog() : form.ShowDialog(owner)) != DialogResult.OK) return;
                    Updater.Install(form.NewExe);
                }
                // The new version is waiting for this one to end
                if (settingsForm != null) settingsForm.Close();
                Post(Exit);
            }
            catch (Exception ex) { Tell("Could not update.\n\n" + ex.Message, MessageBoxIcon.Warning); }
            finally { updateOpen = false; }
        }

        public void Choose(AudioDevice device, bool asDefault, bool asCommunication)
        {
            try { Commands.MakeDefault(device, asDefault, asCommunication); }
            catch (Exception ex)
            {
                MessageBox.Show("Could not switch to " + device.FullName + ".\n\n" + ex.Message, "SoundPicker",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            UpdateTray();
            if (Settings.CloseAfterChoosing) popup.HidePopup();
            else popup.Reload();
        }

        void SwitchToNext()
        {
            try
            {
                var device = Commands.Next(Devices, Settings, EDataFlow.Render);
                if (device == null) Notice(null, GlyphWarning, "No playback device", "There is no connected device to switch to.", -1, false);
                else NoticeDevice(device, "Default playback device");
            }
            catch (Exception ex) { Notice(null, GlyphWarning, "Could not switch", ex.Message, -1, false); }
            UpdateTray();
            popup.Reload();
        }

        // A device's own shortcut; a device that is not connected just says so
        void SwitchTo(string id)
        {
            try
            {
                var all = Devices.List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled);
                var device = all.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
                if (device == null || !device.IsActive)
                {
                    Notice(device == null ? null : IconLoader.Load(device.IconPath, S(36)), device == null ? GlyphWarning : null,
                        device == null ? "Device not found" : Settings.NameOf(device), "Not connected", -1, false);
                    return;
                }
                Commands.MakeDefault(device, true, Settings.ClickSetsCommunication);
                NoticeDevice(device, device.Flow == EDataFlow.Render ? "Default playback device" : "Default recording device");
            }
            catch (Exception ex) { Notice(null, GlyphWarning, "Could not switch", ex.Message, -1, false); }
            UpdateTray();
            popup.Reload();
        }

        void ToggleMute(EDataFlow flow)
        {
            if (flow == EDataFlow.Capture) { ToggleMicMute(); return; }
            try
            {
                var device = Devices.List(AudioDevices.StateActive).FirstOrDefault(d => d.Flow == flow && d.IsDefault);
                using (var audio = device == null ? null : Devices.OpenAudio(device.Id))
                {
                    if (audio == null || !audio.HasVolume)
                    {
                        Notice(null, GlyphWarning, flow == EDataFlow.Render ? "No playback device" : "No microphone", "Nothing to mute", -1, false);
                        return;
                    }
                    bool muted = !audio.Muted;
                    audio.Muted = muted;
                    if (flow == EDataFlow.Capture)
                        Notice(null, muted ? GlyphMicMuted : GlyphMic, muted ? "Microphone muted" : "Microphone on", Settings.NameOf(device), -1, muted);
                    else
                        Notice(null, muted ? GlyphSpeakerMuted : GlyphSpeaker, muted ? "Sound muted" : "Sound on", Settings.NameOf(device), audio.Volume, muted);
                }
            }
            catch (Exception ex) { Notice(null, GlyphWarning, "Could not change mute", ex.Message, -1, false); }
            UpdateTray();
        }

        void ToggleMicMute()
        {
            try
            {
                var device = Devices.List(AudioDevices.StateActive).FirstOrDefault(d => d.Flow == EDataFlow.Capture && d.IsDefault);
                bool muted;
                using (var audio = device == null ? null : Devices.OpenAudio(device.Id))
                {
                    if (audio == null || !audio.HasVolume)
                    {
                        Notice(null, GlyphWarning, "No microphone", "Nothing to mute", -1, false);
                        return;
                    }
                    muted = !audio.Muted;
                }
                Commands.SetMicMuted(Devices, muted);
                Notice(null, muted ? GlyphMicMuted : GlyphMic, muted ? "Microphone muted" : "Microphone on", Settings.NameOf(device), -1, muted);
            }
            catch (Exception ex) { Notice(null, GlyphWarning, "Could not change mute", ex.Message, -1, false); }
            UpdateMicTray();
        }

        // Push-to-talk: the shortcut unmutes the microphone; letting go of its key mutes it again.
        // Windows reports only the press, so the key is watched until it is released.
        void StartPushToTalk()
        {
            if (!Settings.PushToTalk || pushToTalkTimer.Enabled) return;
            pushToTalkSeesDesktop = NativeMethods.InputDesktopAvailable();
            try
            {
                Commands.SetMicMuted(Devices, false);
                // On from now; if another one is the default by the time the key is let go, this one is muted when it comes back
                pushToTalkMuted.ExceptWith(Commands.MicIds(Devices));
            }
            catch (Exception) { }
            UpdateMicTray();
            pushToTalkTimer.Start();
        }

        bool pushToTalkSeesDesktop;

        void CheckPushToTalkRelease()
        {
            // Behind the lock screen or an administrator prompt the key-up would be missed and the microphone stay on,
            // so that counts as letting go; still holding the key afterwards turns it on again
            if (pushToTalkSeesDesktop && hotkeys != null && !NativeMethods.InputDesktopAvailable()) hotkeys.ReleaseKeys();
            if (hotkeys != null && hotkeys.IsHeld(HotkeyPushToTalk)) return;
            if ((NativeMethods.GetAsyncKeyState((int)Settings.PushToTalkHotkey.Key) & 0x8000) != 0) return;
            pushToTalkTimer.Stop();
            MuteForPushToTalk(false);
            UpdateMicTray();
        }

        // The microphones push-to-talk has muted; turning it off (or exiting) unmutes them all
        readonly HashSet<string> pushToTalkMuted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void MuteForPushToTalk(bool onlyNew)
        {
            try
            {
                foreach (string id in Commands.MicIds(Devices))
                {
                    if (onlyNew && pushToTalkMuted.Contains(id)) continue;
                    if (SetMuted(id, true)) pushToTalkMuted.Add(id);
                }
            }
            catch (Exception) { }
        }

        // Another microphone became the default, e.g. a headset was plugged in: push-to-talk covers it too
        void MuteNewMics()
        {
            if (pushToTalkWasOn && !pushToTalkTimer.Enabled) MuteForPushToTalk(true);
        }

        void UnmuteAfterPushToTalk()
        {
            try { pushToTalkMuted.UnionWith(Commands.MicIds(Devices)); } catch (Exception) { }
            foreach (string id in pushToTalkMuted) SetMuted(id, false);
            pushToTalkMuted.Clear();
        }

        // False when the device isn't there (or can't be muted)
        bool SetMuted(string id, bool muted)
        {
            try
            {
                using (var audio = Devices.OpenAudio(id))
                {
                    if (audio == null || !audio.HasVolume) return false;
                    audio.Muted = muted;
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        // Called at start and after the settings changed; turning push-to-talk on mutes the microphone,
        // turning it off (or exiting) leaves the microphone on
        bool pushToTalkWasOn;

        void ApplyMicOptions(bool changed)
        {
            if (Settings.PushToTalk && !Settings.PushToTalkHotkey.IsEmpty) MuteForPushToTalk(false);
            else if (changed && pushToTalkWasOn) UnmuteAfterPushToTalk();
            pushToTalkWasOn = Settings.PushToTalk && !Settings.PushToTalkHotkey.IsEmpty;
            UpdateMicTray();
        }

        // The microphone's own tray icon: crossed out and red while muted; a click mutes or unmutes
        void UpdateMicTray()
        {
            AudioDevice mic = null;
            try { mic = Devices.List(AudioDevices.StateActive).FirstOrDefault(d => d.Flow == EDataFlow.Capture && d.IsDefault); }
            catch (Exception) { }
            string id = mic == null ? null : mic.Id;
            if (id != micAudioId || micAudio == null && id != null || micAudio != null && !micAudio.IsAlive)
            {
                if (micAudio != null) micAudio.Dispose();
                micAudio = null;
                micAudioId = id;
                try
                {
                    micAudio = Devices.OpenAudio(id);
                    if (micAudio != null) micAudio.Watch(micWatcher);
                }
                catch (Exception) { micAudio = null; }
            }
            bool muted = false;
            float volume = 0;
            try
            {
                if (micAudio != null)
                {
                    muted = micAudio.Muted;
                    volume = micAudio.Volume;
                    float limit = Settings.LimitOf(id);
                    if (volume > limit + 0.005f) micAudio.Volume = volume = limit;
                }
            }
            catch (Exception) { }
            if (!Settings.ShowMicIcon || micTray == null || hotkeys == null)
            {
                if (micTray != null) micTray.Visible = false;
                return;
            }
            IntPtr handle = MicIcon(mic == null ? (bool?)null : muted, SystemInformation.SmallIconSize.Width);
            micTray.Icon = Icon.FromHandle(handle);
            if (micIconHandle != IntPtr.Zero) NativeMethods.DestroyIcon(micIconHandle);
            micIconHandle = handle;
            string text = mic == null ? "No microphone" : Settings.NameOf(mic) + (muted ? " – muted" : " – on, " + (int)Math.Round(volume * 100) + " %");
            micTray.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;
            micTray.Visible = true;
        }

        // A microphone glyph in the taskbar's text colour; red and crossed out when muted, grey with no microphone
        IntPtr MicIcon(bool? muted, int size)
        {
            bool lightTaskbar = Palette.Current(null, false).Light;
            Color color = muted == null ? Color.Gray : muted.Value ? Color.FromArgb(0xE8, 0x11, 0x23) : lightTaskbar ? Color.Black : Color.White;
            using (var bitmap = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bitmap))
                using (var font = TrayIconPainter.IconFont(size * 0.62f))
                using (var brush = new SolidBrush(color))
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(muted == true ? GlyphMicMuted : GlyphMic, font, brush, new RectangleF(0, 0, size, size + 1), format);
                }
                return bitmap.GetHicon();
            }
        }

        // Profiles: from the tray menu, a shortcut, an app rule or the command line
        void FillProfilesMenu()
        {
            profilesItem.DropDownItems.Clear();
            foreach (var profile in Settings.Profiles)
            {
                var item = new ToolStripMenuItem(profile.Name.Replace("&", "&&"), null, (sender, e) => ApplyProfile(Settings.FindProfile(((ToolStripMenuItem)sender).Tag as string), null));
                item.Tag = profile.Name;
                if (!profile.Hotkey.IsEmpty) item.ShortcutKeyDisplayString = profile.Hotkey.ToString();
                if (activeRule != null && activeRule.ProfileName == profile.Name) item.Checked = true;
                profilesItem.DropDownItems.Add(item);
            }
            if (Settings.Profiles.Count > 0) profilesItem.DropDownItems.Add(new ToolStripSeparator());
            profilesItem.DropDownItems.Add("Edit profiles…", null, delegate { ShowSettings(2); });
        }

        void ApplyProfile(Profile profile, string reason)
        {
            if (profile == null) return;
            List<string> problems;
            try { problems = Commands.ApplyProfile(Devices, Settings, profile); }
            catch (Exception ex) { problems = new List<string> { ex.Message }; }
            Notice(null, problems.Count == 0 ? "\uE8F1" : GlyphWarning, profile.Name,
                problems.Count == 0 ? (reason ?? "Profile applied") : problems[0], -1, false);
            UpdateTray();
            UpdateMicTray();
            popup.Reload();
        }

        // App rules: while one of the programs runs, its profile is in use; afterwards the devices from before come back
        void ApplyAppRules()
        {
            appRuleTimer.Enabled = Settings.AppRules.Count > 0;
            if (Settings.AppRules.Count == 0) activeRule = null;
            else CheckAppRules();
        }

        void CheckAppRules()
        {
            HashSet<string> running;
            try
            {
                running = new HashSet<string>(System.Diagnostics.Process.GetProcesses().Select(p =>
                {
                    try { return p.ProcessName.ToLowerInvariant() + ".exe"; }
                    catch (Exception) { return ""; }
                    finally { p.Dispose(); }
                }));
            }
            catch (Exception) { return; }
            var rule = Settings.AppRules.FirstOrDefault(r => running.Contains(r.Exe) && Settings.FindProfile(r.ProfileName) != null);
            if (rule == activeRule || rule != null && activeRule != null && rule.Exe == activeRule.Exe && rule.ProfileName == activeRule.ProfileName) return;
            if (rule != null)
            {
                if (activeRule == null)
                {
                    ruleSavedPlayback = Devices.DefaultId(EDataFlow.Render, ERole.Console);
                    ruleSavedRecording = Devices.DefaultId(EDataFlow.Capture, ERole.Console);
                    ruleSavedPlaybackCall = Devices.DefaultId(EDataFlow.Render, ERole.Communications);
                    ruleSavedRecordingCall = Devices.DefaultId(EDataFlow.Capture, ERole.Communications);
                }
                activeRule = rule;
                ApplyProfile(Settings.FindProfile(rule.ProfileName), rule.Exe + " is running");
                return;
            }
            string closed = activeRule.Exe;
            activeRule = null;
            try
            {
                var active = Devices.List(AudioDevices.StateActive);
                AudioDevice restored = null;
                foreach (var saved in new[] { new[] { ruleSavedPlayback, ruleSavedPlaybackCall }, new[] { ruleSavedRecording, ruleSavedRecordingCall } })
                {
                    var device = active.FirstOrDefault(d => d.Id == saved[0]);
                    // The communication device can be another one than the default; it is put back separately
                    var call = active.FirstOrDefault(d => d.Id == saved[1]);
                    if (device != null) Commands.MakeDefault(device, true, call == null && Settings.ClickSetsCommunication);
                    if (call != null) Commands.MakeDefault(call, false, true);
                    if (restored == null) restored = device;
                }
                if (restored != null) Notice(IconLoader.Load(restored.IconPath, S(36)), null, Settings.NameOf(restored), closed + " closed, devices restored", -1, false);
            }
            catch (Exception) { }
            UpdateTray();
            popup.Reload();
        }

        // Scheduled profiles: each one runs once when its time of day comes. After sleep only the latest missed one runs,
        // since it is the one that should be in force now.
        void CheckSchedules()
        {
            var now = DateTime.Now;
            var due = ScheduleRule.Due(Settings.Schedules.Where(rule => Settings.FindProfile(rule.ProfileName) != null), lastScheduleCheck, now);
            lastScheduleCheck = now;
            if (due != null) ApplyProfile(Settings.FindProfile(due.ProfileName), "Scheduled at " + due.TimeText);
        }

        // Locking the PC can mute the sound and the microphone; unlocking unmutes what was muted that way
        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock)
            {
                locked = true;
                var ids = new List<string>();
                if (Settings.MuteOnLock) { string id = Devices.DefaultId(EDataFlow.Render, ERole.Console); if (id != null) ids.Add(id); }
                if (Settings.MuteMicOnLock) ids.AddRange(Commands.MicIds(Devices));
                foreach (string id in ids)
                {
                    try
                    {
                        using (var audio = Devices.OpenAudio(id))
                            if (audio != null && audio.HasVolume && !audio.Muted)
                            {
                                audio.Muted = true;
                                if (!lockMuted.Contains(id)) lockMuted.Add(id);
                            }
                    }
                    catch (Exception) { }
                }
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                locked = false;
                UnmuteAfterLock();
            }
            Post(delegate { UpdateTray(); UpdateMicTray(); });
        }

        // A device that went away in the meantime (e.g. a headset switched off) stays on the list and is unmuted when it is back,
        // because Windows remembers that it was muted
        void UnmuteAfterLock()
        {
            // Push-to-talk keeps its microphones muted
            lockMuted.RemoveAll(id => pushToTalkWasOn && pushToTalkMuted.Contains(id) || SetMuted(id, false));
        }

        // Signing out or shutting down ends the program without Exit; don't leave the sound or the microphone muted for good
        void OnSessionEnded(object sender, SessionEndedEventArgs e)
        {
            if (pushToTalkWasOn) UnmuteAfterPushToTalk();
            pushToTalkWasOn = false;
            UnmuteAfterLock();
            if (mixer != null) mixer.Dispose();
            if (saveTimer.Enabled) { saveTimer.Stop(); Settings.Save(); }
        }

        // Windows was switched between light and dark: the glyphs in the tray follow the taskbar's text colour
        void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            Post(delegate { trayTimer.Start(); micTimer.Start(); });
        }

        public void PlayTestSound(AudioDevice device)
        {
            string id = device.Id, name = Settings.NameOf(device);
            // On its own thread: the tone takes about a second, and Windows audio objects there need no UI thread
            var thread = new Thread(() =>
            {
                try
                {
                    using (var audio = new AudioDevices().OpenAudio(id))
                        if (audio != null) audio.PlayTestTone();
                }
                catch (Exception ex)
                {
                    Post(delegate
                    {
                        MessageBox.Show("Could not play a test sound on " + name + ".\n\n" + ex.Message, "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        public void ShowBalance(AudioDevice device)
        {
            if (dialogOpen || settingsForm != null) return;
            dialogOpen = true;
            popup.HidePopup();
            try
            {
                using (var audio = Devices.OpenAudio(device.Id))
                {
                    if (audio == null || audio.ChannelCount != 2) return;
                    using (var form = new BalanceForm(audio, Settings.NameOf(device), appIcon)) form.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not change the balance.\n\n" + ex.Message, "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { dialogOpen = false; }
            ShowPopup();
        }

        void ExportSettings()
        {
            using (var dialog = new SaveFileDialog { Title = "Export SoundPicker settings", FileName = "SoundPicker-settings.ini", Filter = "Settings (*.ini)|*.ini|All files|*.*" })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                try
                {
                    Settings.Export(dialog.FileName, Devices.List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled));
                    updateBalloon = false;
                    tray.ShowBalloonTip(4000, "Settings exported", dialog.FileName, ToolTipIcon.Info);
                }
                catch (Exception ex) { MessageBox.Show("Could not export the settings.\n\n" + ex.Message, "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        void ImportSettings()
        {
            if (settingsForm != null) { settingsForm.Activate(); return; }
            if (importing) return;
            importing = true;
            try { ChooseAndImport(); }
            finally { importing = false; }
        }

        void ChooseAndImport()
        {
            using (var dialog = new OpenFileDialog { Title = "Import SoundPicker settings", Filter = "Settings (*.ini)|*.ini|All files|*.*" })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                if (MessageBox.Show("Replace all your SoundPicker settings with the ones in this file?", "SoundPicker",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                try
                {
                    int unmatched;
                    var imported = AppSettings.Import(dialog.FileName,
                        Devices.List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled), out unmatched);
                    Settings = imported;
                    Settings.Save();
                    try { Startup.Set(Startup.IsEnabled()); } catch (Exception) { }
                    var failed = ApplyHotkeys();
                    ApplyOptions();
                    string message = "Settings imported.";
                    if (unmatched > 0) message += "\n\n" + unmatched + " device(s) in the file were not found on this PC; their names, shortcuts and other device settings are kept in case they are connected later.";
                    if (failed.Count > 0) message += "\n\n" + string.Join(", ", failed) + " already used by another program.";
                    MessageBox.Show(message, "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex) { MessageBox.Show("Could not import the settings.\n\n" + ex.Message, "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        // Steps the default playback device's volume, snapped to the step like the Windows volume keys; negative is down
        void ChangeVolume(int steps)
        {
            try
            {
                var device = Devices.List(AudioDevices.StateActive).FirstOrDefault(d => d.Flow == EDataFlow.Render && d.IsDefault);
                using (var audio = device == null ? null : Devices.OpenAudio(device.Id))
                {
                    if (audio == null || !audio.HasVolume) return;
                    float step = Settings.VolumeStep / 100f;
                    float level = Math.Max(0f, Math.Min(Settings.LimitOf(device.Id), (float)(Math.Round(audio.Volume / step) + steps) * step));
                    audio.Volume = level;
                    if (audio.Muted && steps > 0) audio.Muted = false;
                    bool muted = audio.Muted;
                    Notice(null, muted ? GlyphSpeakerMuted : GlyphSpeaker, Settings.NameOf(device),
                        muted ? "Muted" : (int)Math.Round(level * 100) + " %", level, muted);
                }
            }
            catch (Exception) { }
            UpdateTray();
        }

        void NoticeDevice(AudioDevice device, string caption)
        {
            Notice(IconLoader.Load(device.IconPath, S(36)), null, Settings.NameOf(device), caption, -1, false);
        }

        void Notice(Bitmap image, string glyph, string title, string detail, float level, bool muted)
        {
            if (!Settings.ShowOsd || tray == null || !tray.Visible) return;
            try { osd.ShowNotice(image, glyph, title, detail, level, muted, Settings.UseAccentColor); }
            catch (Exception) { }
        }

        // Automatic switching: to a newly connected device marked for it, or away from a default device that went away
        void CheckDeviceChanges()
        {
            List<AudioDevice> active;
            try { active = Devices.List(AudioDevices.StateActive); }
            catch (Exception) { return; }
            var ids = new HashSet<string>(active.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
            foreach (EDataFlow flow in new[] { EDataFlow.Render, EDataFlow.Capture })
            {
                var flowDevices = Settings.Sort(active.Where(d => d.Flow == flow));
                var current = flowDevices.FirstOrDefault(d => d.IsDefault);
                if (knownActive != null)
                {
                    string previous;
                    lastDefault.TryGetValue(flow, out previous);
                    var target = flowDevices.FirstOrDefault(d => !knownActive.Contains(d.Id) && Settings.AutoSwitch.Contains(d.Id));
                    string caption = "Connected, now the default device";
                    if (target == null && Settings.FallbackSwitch && previous != null && !ids.Contains(previous))
                    {
                        target = flowDevices.FirstOrDefault(d => !Settings.Hidden.Contains(d.Id));
                        caption = "The previous device was disconnected";
                    }
                    if (target != null && !target.IsDefault)
                    {
                        try
                        {
                            Commands.MakeDefault(target, true, Settings.ClickSetsCommunication);
                            NoticeDevice(target, caption);
                            current = target;
                        }
                        catch (Exception) { }
                    }
                }
                lastDefault[flow] = current == null ? null : current.Id;
            }
            if (knownActive != null)
                foreach (var d in active.Where(x => !knownActive.Contains(x.Id)))
                {
                    int volume;
                    if (!Settings.ConnectVolumes.TryGetValue(d.Id, out volume)) continue;
                    try { using (var audio = Devices.OpenAudio(d.Id)) if (audio != null && audio.HasVolume) audio.Volume = Math.Min(volume / 100f, Settings.LimitOf(d.Id)); }
                    catch (Exception) { }
                }
            // The Bluetooth headset that was asked to connect has arrived: use it, unless that was long ago
            if ((DateTime.Now - connectingSince).TotalSeconds > 30) connectingId = null;
            if (connectingId != null)
            {
                var arrived = active.FirstOrDefault(d => string.Equals(d.Id, connectingId, StringComparison.OrdinalIgnoreCase));
                if (arrived != null)
                {
                    connectingId = null;
                    try { Commands.MakeDefault(arrived, true, Settings.ClickSetsCommunication); NoticeDevice(arrived, "Connected, now the default device"); }
                    catch (Exception) { }
                }
            }
            knownActive = ids;
        }

        // Asks a paired Bluetooth headset to connect (or disconnect); the driver answers within a few seconds
        public void ConnectBluetooth(AudioDevice device, bool connect)
        {
            string id = device.Id, name = Settings.NameOf(device);
            var image = IconLoader.Load(device.IconPath, S(36));
            Notice(image, null, name, connect ? "Connecting…" : "Disconnecting…", -1, false);
            if (connect) { connectingId = id; connectingSince = DateTime.Now; }
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = null;
                try { new AudioDevices().BluetoothConnect(id, connect); }
                catch (Exception ex) { error = ex.Message; }
                Post(delegate
                {
                    if (error != null)
                    {
                        if (connectingId == id) connectingId = null;
                        Notice(image, GlyphWarning, name, error, -1, false);
                    }
                    else if (!connect) Notice(image, null, name, "Disconnected", -1, false);
                    refreshTimer.Stop();
                    refreshTimer.Start();
                });
            });
        }

        // Turned off devices disappear from Windows' lists; the settings' Devices page turns them on again
        public void TurnOffDevice(AudioDevice device)
        {
            if (MessageBox.Show(Settings.NameOf(device) + " will be turned off, as with Disable in the Sound control panel. " +
                                "Turn it on again in SoundPicker's settings (Devices).", "SoundPicker", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            try { AudioDevices.SetEnabled(device.Id, false); }
            catch (Exception ex) { MessageBox.Show("Could not turn off " + Settings.NameOf(device) + ".\n\n" + ex.Message, "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        public void SetDeviceFormat(AudioDevice device, DeviceFormat format)
        {
            try
            {
                Devices.SetFormat(device.Id, format);
                Notice(IconLoader.Load(device.IconPath, S(36)), null, Settings.NameOf(device), format.ToString(), -1, false);
            }
            catch (Exception ex) { Notice(null, GlyphWarning, Settings.NameOf(device), "Could not change the format: " + ex.Message, -1, false); }
            popup.Reload();
        }

        // Moves a program to another playback device (null: back to the Windows default); Windows remembers it for that program
        public void SetAppDevice(AppGroup app, AudioDevice device)
        {
            try
            {
                AppRouting.Set(app.ProcessIds.ToList(), EDataFlow.Render, device == null ? null : device.Id);
                Notice(null, "", app.Name, device == null ? "Plays through the default device" : "Plays through " + Settings.NameOf(device), -1, false);
            }
            catch (Exception ex) { Notice(null, GlyphWarning, app.Name, ex.Message, -1, false); }
            // The program's sound moves over within a moment; the list follows
            var later = new System.Windows.Forms.Timer { Interval = 600 };
            later.Tick += delegate { later.Dispose(); popup.Reload(); };
            later.Start();
        }

        // Dragging the popup's side edge sets a fixed width
        public void OnPopupResized(int width)
        {
            if (SettingsOpen) return;
            Settings.PopupWidth = width;
            Settings.Save();
        }

        public void HideDevice(AudioDevice device)
        {
            if (SettingsOpen) return;
            Settings.Hidden.Add(device.Id);
            Settings.Save();
            popup.Reload();
        }

        public void RenameDevice(AudioDevice device)
        {
            if (renaming || settingsForm != null) return;
            renaming = true;
            popup.HidePopup();
            try
            {
                using (var form = new RenameForm(device, Settings.NameOf(device), appIcon))
                {
                    if (form.ShowDialog() == DialogResult.OK)
                    {
                        string name = form.Value;
                        if (name.Length == 0 || name == device.Name) Settings.Names.Remove(device.Id);
                        else Settings.Names[device.Id] = name;
                        Settings.Save();
                        UpdateTray();
                    }
                }
            }
            finally { renaming = false; }
            ShowPopup();
        }

        public void ReorderDevices(List<string> ids)
        {
            if (SettingsOpen) return;
            Settings.Reorder(ids);
            Settings.Save();
            popup.Reload();
        }

        public void OnPopupMoved(Point location)
        {
            if (SettingsOpen) return;
            Settings.Position = PositionMode.Fixed;
            Settings.FixedX = location.X;
            Settings.FixedY = location.Y;
            Settings.Save();
        }

        public Point PopupLocation(Size size)
        {
            Point cursor = Cursor.Position;
            int margin = S(8);
            switch (Settings.Position)
            {
                case PositionMode.NearCursor:
                {
                    var area = Screen.FromPoint(cursor).WorkingArea;
                    var p = new Point(cursor.X - size.Width / 2, cursor.Y - size.Height - margin);
                    if (p.Y < area.Top) p.Y = cursor.Y + margin;
                    return Clamp(p, size, area);
                }
                case PositionMode.ScreenCorner:
                {
                    var area = Screen.FromPoint(cursor).WorkingArea;
                    int ox = Settings.OffsetX, oy = Settings.OffsetY, x, y;
                    switch (Settings.Corner)
                    {
                        case Corner.TopLeft: x = area.Left + ox; y = area.Top + oy; break;
                        case Corner.TopRight: x = area.Right - size.Width - ox; y = area.Top + oy; break;
                        case Corner.BottomLeft: x = area.Left + ox; y = area.Bottom - size.Height - oy; break;
                        case Corner.Center: x = area.Left + (area.Width - size.Width) / 2 + ox; y = area.Top + (area.Height - size.Height) / 2 + oy; break;
                        default: x = area.Right - size.Width - ox; y = area.Bottom - size.Height - oy; break;
                    }
                    return Clamp(new Point(x, y), size, area);
                }
                case PositionMode.Fixed:
                {
                    var p = new Point(Settings.FixedX, Settings.FixedY);
                    var area = Screen.FromPoint(new Point(p.X + size.Width / 2, p.Y + size.Height / 2)).WorkingArea;
                    return Clamp(p, size, area);
                }
                default:
                    return NearTray(size, cursor, margin);
            }
        }

        // Opens beside the taskbar edge the user just clicked; otherwise at the tray corner of the main screen
        static Point NearTray(Size size, Point cursor, int margin)
        {
            var screen = Screen.FromPoint(cursor);
            if (screen.WorkingArea.Contains(cursor))
            {
                screen = Screen.PrimaryScreen;
                cursor = new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom);
            }
            Rectangle area = screen.WorkingArea, bounds = screen.Bounds;
            Point p;
            if (area.Top > bounds.Top) p = new Point(cursor.X - size.Width / 2, area.Top + margin);
            else if (area.Left > bounds.Left) p = new Point(area.Left + margin, cursor.Y - size.Height / 2);
            else if (area.Right < bounds.Right) p = new Point(area.Right - size.Width - margin, cursor.Y - size.Height / 2);
            else p = new Point(cursor.X - size.Width / 2, area.Bottom - size.Height - margin);
            return Clamp(p, size, area);
        }

        static Point Clamp(Point p, Size size, Rectangle area)
        {
            return new Point(
                Math.Max(area.Left, Math.Min(p.X, area.Right - size.Width)),
                Math.Max(area.Top, Math.Min(p.Y, area.Bottom - size.Height)));
        }

        // The tray icon shows the current playback device (headphones, speakers, …), crossed out in red when muted.
        // The tooltip gives its name and volume.
        void UpdateTray()
        {
            AudioDevice current = null;
            try { current = Devices.List(AudioDevices.StateActive).FirstOrDefault(d => d.Flow == EDataFlow.Render && d.IsDefault); }
            catch (Exception) { }
            WatchVolume(current);
            float volume = 0;
            bool muted = false, hasVolume = false;
            try
            {
                if (trayAudio != null && trayAudio.HasVolume)
                {
                    volume = trayAudio.Volume;
                    muted = trayAudio.Muted;
                    hasVolume = true;
                    float limit = current == null ? 1f : Settings.LimitOf(current.Id);
                    if (volume > limit + 0.005f) trayAudio.Volume = volume = limit;
                }
            }
            catch (Exception) { }

            bool bluetooth = false;
            try { bluetooth = current != null && Devices.IsBluetooth(current.Id); } catch (Exception) { }

            int size = SystemInformation.SmallIconSize.Width;
            IntPtr handle = IntPtr.Zero;
            if (Settings.TrayIcon == TrayIconStyle.Device)
            {
                if (current != null)
                    handle = muted || bluetooth ? BadgedIcon(current.IconPath, size, muted, bluetooth) : IconLoader.ExtractHandle(current.IconPath, size);
            }
            else
                try
                {
                    using (var image = TrayIconPainter.Draw(Settings.TrayIcon, current == null ? null : current.IconPath,
                                                            hasVolume ? volume : -1f, muted, size, Palette.Current(null, false).Light, appIcon, bluetooth))
                        handle = image.GetHicon();
                }
                catch (Exception) { handle = IntPtr.Zero; }
            tray.Icon = handle != IntPtr.Zero ? Icon.FromHandle(handle) : appIconSmall;
            if (trayIconHandle != IntPtr.Zero) NativeMethods.DestroyIcon(trayIconHandle);
            trayIconHandle = handle;

            if (current == null) { tray.Text = "SoundPicker: no playback device"; return; }
            string suffix = !hasVolume ? "" : muted ? " – muted" : " – " + (int)Math.Round(volume * 100) + " %";
            string name = Settings.NameOf(current);
            if (name.Length + suffix.Length > 63) name = name.Substring(0, Math.Max(1, 60 - suffix.Length)) + "...";
            tray.Text = name + suffix;
        }

        void WatchVolume(AudioDevice current)
        {
            string id = current == null ? null : current.Id;
            if (id == trayAudioId && (id == null || trayAudio != null && trayAudio.IsAlive)) return;
            if (trayAudio != null) { trayAudio.Dispose(); trayAudio = null; }
            trayAudioId = id;
            try
            {
                trayAudio = Devices.OpenAudio(id);
                if (trayAudio != null) trayAudio.Watch(volumeWatcher);
            }
            catch (Exception) { trayAudio = null; }
        }

        // The device's icon with the Bluetooth and muted badges
        static IntPtr BadgedIcon(string iconPath, int size, bool muted, bool bluetooth)
        {
            var image = IconLoader.Load(iconPath, size);
            using (var bitmap = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    if (image != null) g.DrawImage(image, 0, 0, size, size);
                    if (bluetooth) TrayIconPainter.DrawBluetoothBadge(g, size);
                    if (muted) TrayIconPainter.DrawMutedBadge(g, size);
                }
                return bitmap.GetHicon();
            }
        }

        public static Icon LoadAppIcon()
        {
            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SoundPicker.app.ico"))
                    if (stream != null) return new Icon(stream);
            }
            catch (Exception) { }
            return SystemIcons.Application;
        }

        static void Launch(string file, string arguments)
        {
            try { Process.Start(new ProcessStartInfo(file, arguments ?? "") { UseShellExecute = true }); }
            catch (Exception ex)
            {
                MessageBox.Show("Could not open " + file + ".\n\n" + ex.Message, "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void Exit()
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.SessionEnded -= OnSessionEnded;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            if (pushToTalkWasOn) UnmuteAfterPushToTalk();
            if (saveTimer.Enabled) { saveTimer.Stop(); Settings.Save(); }
            updateTimer.Stop();
            if (mirror != null) mirror.Dispose();
            if (mixer != null) mixer.Dispose();
            pushToTalkTimer.Stop();
            appRuleTimer.Stop();
            scheduleTimer.Stop();
            micTimer.Stop();
            if (micAudio != null) micAudio.Dispose();
            if (micTray != null) { micTray.Visible = false; micTray.Dispose(); }
            if (micIconHandle != IntPtr.Zero) NativeMethods.DestroyIcon(micIconHandle);
            if (showWait != null) showWait.Unregister(null);
            if (hotkeys != null) hotkeys.Dispose();
            if (wheelHook != null) wheelHook.Dispose();
            try { Devices.Unwatch(watcher); } catch (Exception) { }
            if (trayAudio != null) trayAudio.Dispose();
            refreshTimer.Stop();
            trayTimer.Stop();
            tray.Visible = false;
            tray.Dispose();
            popup.Dispose();
            osd.Dispose();
            if (trayIconHandle != IntPtr.Zero) NativeMethods.DestroyIcon(trayIconHandle);
            ExitThread();
        }
    }

    // Draws the tray icon styles; the settings dialog uses it for its preview too
    static class TrayIconPainter
    {
        const string GlyphMute = "";
        static readonly string[] GlyphLevels = { "", "", "", "" };   // speaker with 0 to 3 waves

        // volume is 0..1, or -1 when the device has no volume control
        public static Bitmap Draw(TrayIconStyle style, string deviceIconPath, float volume, bool muted, int size, bool lightTaskbar, Icon appIcon)
        {
            return Draw(style, deviceIconPath, volume, muted, size, lightTaskbar, appIcon, false);
        }

        // bluetooth adds a small Bluetooth badge in the upper left corner (the default device is a Bluetooth one)
        public static Bitmap Draw(TrayIconStyle style, string deviceIconPath, float volume, bool muted, int size, bool lightTaskbar, Icon appIcon, bool bluetooth)
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                Color ink = lightTaskbar ? Color.Black : Color.White;
                switch (style)
                {
                    case TrayIconStyle.Speaker:
                        int level = volume < 0 ? 3 : volume <= 0.005f ? 0 : volume < 0.34f ? 1 : volume < 0.67f ? 2 : 3;
                        if (muted) DrawGlyph(g, GlyphMute, ink, size);
                        else DrawSpeaker(g, level, ink, size);
                        break;
                    case TrayIconStyle.Number:
                        if (muted) DrawGlyph(g, GlyphMute, ink, size);
                        else if (volume < 0) DrawSpeaker(g, 3, ink, size);
                        else DrawNumber(g, ((int)Math.Round(volume * 100)).ToString(), ink, size);
                        break;
                    case TrayIconStyle.App:
                        if (appIcon != null) using (var icon = new Icon(appIcon, size, size)) g.DrawIcon(icon, new Rectangle(0, 0, size, size));
                        if (bluetooth) DrawBluetoothBadge(g, size);
                        if (muted) DrawMutedBadge(g, size);
                        break;
                    default:
                        var image = IconLoader.Load(deviceIconPath, size);
                        if (image != null) g.DrawImage(image, 0, 0, size, size);
                        else if (appIcon != null) using (var icon = new Icon(appIcon, size, size)) g.DrawIcon(icon, new Rectangle(0, 0, size, size));
                        if (bluetooth) DrawBluetoothBadge(g, size);
                        if (muted) DrawMutedBadge(g, size);
                        break;
                }
                if (bluetooth && (style == TrayIconStyle.Speaker || style == TrayIconStyle.Number)) DrawBluetoothBadge(g, size);
            }
            return bitmap;
        }

        // Windows 11 draws its own tray icons with Segoe Fluent Icons (rounder, heavier strokes); Windows 10 only has Segoe MDL2 Assets
        static string iconFontName;

        static string IconFontName
        {
            get
            {
                if (iconFontName != null) return iconFontName;
                iconFontName = "Segoe MDL2 Assets";
                try
                {
                    using (var fonts = new System.Drawing.Text.InstalledFontCollection())
                        if (fonts.Families.Any(f => f.Name == "Segoe Fluent Icons")) iconFontName = "Segoe Fluent Icons";
                }
                catch (Exception) { }
                return iconFontName;
            }
        }

        public static Font IconFont(float pixels)
        {
            return new Font(IconFontName, pixels, GraphicsUnit.Pixel);
        }

        // Like Windows 11's volume icon: all three waves, the ones above the level faded
        static void DrawSpeaker(Graphics g, int level, Color color, int size)
        {
            if (level >= 3) { DrawGlyph(g, GlyphLevels[3], color, size); return; }
            DrawGlyph(g, GlyphLevels[3], Color.FromArgb(0x66, color), size);
            DrawGlyph(g, GlyphLevels[level], color, size);
        }

        // The glyph as a shape: drawn at 4x with a slightly heavier outline and scaled down, which comes out smooth
        // like Windows' own icons instead of the jagged, grid-fitted text rendering. Every glyph is placed by the
        // bounds of the full speaker, so the speaker stays put whatever the level.
        static void DrawGlyph(Graphics g, string glyph, Color color, int size)
        {
            const int Super = 4;
            int big = size * Super;
            using (var bitmap = new Bitmap(big, big))
            {
                using (var bg = Graphics.FromImage(bitmap))
                using (var family = new FontFamily(IconFontName))
                using (var reference = new GraphicsPath())
                using (var path = new GraphicsPath())
                using (var brush = new SolidBrush(color))
                using (var pen = new Pen(color, big * 0.015f) { LineJoin = LineJoin.Round })
                {
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    bg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    reference.AddString(GlyphLevels[3], family, 0, 100f, PointF.Empty, StringFormat.GenericTypographic);
                    path.AddString(glyph, family, 0, 100f, PointF.Empty, StringFormat.GenericTypographic);
                    var box = reference.GetBounds();
                    float scale = big * 0.9f / Math.Max(box.Width, box.Height);
                    using (var matrix = new Matrix())
                    {
                        matrix.Translate(big / 2f, big / 2f);
                        matrix.Scale(scale, scale);
                        matrix.Translate(-(box.X + box.Width / 2), -(box.Y + box.Height / 2));
                        path.Transform(matrix);
                    }
                    bg.FillPath(brush, path);
                    bg.DrawPath(pen, path);
                }
                var state = g.Save();
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(bitmap, new Rectangle(0, 0, size, size));
                g.Restore(state);
            }
        }

        // The glyph's outline, centred in box and as large as fits
        public static GraphicsPath GlyphPath(string glyph, RectangleF box)
        {
            var path = new GraphicsPath();
            using (var family = new FontFamily(IconFontName))
                path.AddString(glyph, family, 0, 100f, PointF.Empty, StringFormat.GenericTypographic);
            var bounds = path.GetBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0) return path;
            float scale = Math.Min(box.Width / bounds.Width, box.Height / bounds.Height);
            using (var matrix = new Matrix())
            {
                matrix.Translate(box.X + box.Width / 2, box.Y + box.Height / 2);
                matrix.Scale(scale, scale);
                matrix.Translate(-(bounds.X + bounds.Width / 2), -(bounds.Y + bounds.Height / 2));
                path.Transform(matrix);
            }
            return path;
        }

        // The digits fill the icon's height; "100" is squeezed sideways rather than made smaller, so it stays readable
        static void DrawNumber(Graphics g, string text, Color color, int size)
        {
            using (var font = new Font("Segoe UI Semibold", size * 0.78f, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                float width = g.MeasureString(text, font, PointF.Empty, format).Width, room = size * 1.02f;
                var state = g.Save();
                if (width > room)
                {
                    g.TranslateTransform(size / 2f, 0);
                    g.ScaleTransform(room / width, 1f);
                    g.TranslateTransform(-size / 2f, 0);
                }
                g.DrawString(text, font, brush, new RectangleF(-size, 0, size * 3, size + 1), format);
                g.Restore(state);
            }
        }

        // A blue circle with the white Bluetooth rune in the upper left corner; drawn at 4x and scaled down,
        // because at tray size the rune is only a few pixels high
        public static void DrawBluetoothBadge(Graphics g, int size)
        {
            const int Super = 4;
            float badge = size * 0.56f;
            int big = (int)Math.Ceiling(badge * Super);
            using (var bitmap = new Bitmap(big, big))
            {
                using (var bg = Graphics.FromImage(bitmap))
                using (var brush = new SolidBrush(Color.FromArgb(0x00, 0x82, 0xFC)))
                using (var pen = new Pen(Color.White, big * 0.085f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    bg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    bg.FillEllipse(brush, 0, 0, big, big);
                    float h = big * 0.68f, w = h * 0.27f, cx = big / 2f, top = (big - h) / 2;
                    bg.DrawLines(pen, new[]
                    {
                        new PointF(cx - w, top + h * 0.27f), new PointF(cx + w, top + h * 0.73f), new PointF(cx, top + h),
                        new PointF(cx, top), new PointF(cx + w, top + h * 0.27f), new PointF(cx - w, top + h * 0.73f),
                    });
                }
                var state = g.Save();
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(bitmap, new RectangleF(0, 0, badge, badge));
                g.Restore(state);
            }
        }

        // A red circle with a white cross in the lower right corner
        public static void DrawMutedBadge(Graphics g, int size)
        {
            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float badge = size * 0.62f, x = size - badge, y = size - badge;
            using (var brush = new SolidBrush(Color.FromArgb(0xC4, 0x2B, 0x1C))) g.FillEllipse(brush, x, y, badge, badge);
            using (var pen = new Pen(Color.White, Math.Max(1.4f, size / 11f)))
            {
                float inset = badge * 0.3f;
                g.DrawLine(pen, x + inset, y + inset, x + badge - inset, y + badge - inset);
                g.DrawLine(pen, x + badge - inset, y + inset, x + inset, y + badge - inset);
            }
            g.SmoothingMode = oldMode;
        }
    }
}
