using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace SoundPicker
{
    class SettingsForm : Form
    {
        static readonly string[] CornerNames = { "Bottom right", "Bottom left", "Top right", "Top left", "Center" };
        static readonly string[] TextSizeNames = { "Small", "Normal", "Large" };

        // A device with the changes made to it in this dialog; they are saved only on OK
        class DeviceItem
        {
            public AudioDevice Device;
            public string CustomName = "";
            public Hotkey Hotkey = Hotkey.None;
            public bool AutoSwitch;
            public int Limit = 100;
            public int ConnectVolume = -1;   // -1 = leave the volume alone when it connects
            public bool Shown;               // ticked: listed in the popup

            public override string ToString()
            {
                string text = (Device.Flow == EDataFlow.Render ? "Playback:  " : "Recording:  ") +
                              (CustomName.Length > 0 ? CustomName + "  (" + Device.FullName + ")" : Device.FullName);
                if (!Device.IsActive) text += Device.IsTurnedOff ? "  (turned off)" : "  (not connected)";
                if (ConnectVolume >= 0) text += "   [starts at " + ConnectVolume + " %]";
                if (!Hotkey.IsEmpty) text += "   [" + Hotkey + "]";
                if (AutoSwitch) text += "   [auto]";
                if (Limit < 100) text += "   [max " + Limit + " %]";
                return text;
            }
        }

        class Choice
        {
            public string Id, Text;
            public override string ToString() { return Text; }
        }

        // A list box whose entries get their text from the Format event, and that can show one entry anew after its text changed
        class RefreshingListBox : ListBox
        {
            // Without this, Windows Forms never raises Format and shows the entry's ToString
            public RefreshingListBox() { FormattingEnabled = true; }

            // RefreshItem would miss a change from "calls" to "Calls"
            public void RefreshAt(int index)
            {
                if (index < 0 || index >= Items.Count) return;
                object item = Items[index];
                bool selected = SelectedIndex == index;
                int top = TopIndex;
                BeginUpdate();
                Items.RemoveAt(index);
                Items.Insert(index, item);
                if (selected) SelectedIndex = index;
                TopIndex = top;
                EndUpdate();
            }
        }

        readonly AppSettings settings;
        readonly List<AudioDevice> allDevices;
        // Page names over a white card that shows the chosen page
        readonly PageHeader pageHeader = new PageHeader { Font = new Font("Segoe UI", 10f), Margin = new Padding(0, 0, 0, 6) };
        readonly Card pageCard = new Card { Margin = new Padding(0) };
        readonly List<TableLayoutPanel> pages = new List<TableLayoutPanel>();
        TableLayoutPanel layout;
        // Sizes at the smallest window; growing the window adds to them
        Size baseClient, baseCard, baseDevices, baseRules;
        int basePreviewHeight;
        readonly RadioButton rbTray = Radio("Above the notification area, next to the tray icon");
        readonly RadioButton rbCursor = Radio("Next to the mouse pointer");
        readonly RadioButton rbCorner = Radio("Screen corner:");
        readonly RadioButton rbFixed = Radio("Fixed position:   X");
        readonly ComboBox cbCorner = Combo(110);
        readonly NumericUpDown nOffsetX = Number(-2000, 2000), nOffsetY = Number(-2000, 2000);
        readonly NumericUpDown nFixedX = Number(-20000, 20000), nFixedY = Number(-20000, 20000);
        readonly TrackBar tbOpacity = new TrackBar
        {
            Minimum = 20, Maximum = 100, TickFrequency = 10, SmallChange = 5, LargeChange = 10,
            AutoSize = false, Width = 260, Height = 30, Margin = new Padding(3, 0, 3, 0),
        };
        readonly Label lblOpacity = Caption("100 %");
        readonly ComboBox cbTextSize = Combo(110);
        readonly CheckBox chkCompact = Check("Compact rows (smaller icons, no second line)");
        readonly CheckBox chkHeader = Check("Show the title bar (Audio devices, with the settings and close buttons)");
        readonly CheckBox chkFixedWidth = Check("Fixed width:");
        readonly NumericUpDown nPopupWidth = Number(240, 1200);
        readonly CheckBox chkAccent = Check("Use the Windows accent colour");
        readonly CheckBox chkVolume = Check("Show a volume slider and mute button for each device");
        readonly CheckBox chkApps = Check("Show the programs playing through each device, with their own volume");
        readonly CheckBox chkMeters = Check("Show activity meters");
        readonly CheckBox chkFormat = Check("Show the sample rate and format, e.g. 48 kHz, 24-bit");

        readonly CheckedListBox clbDevices = new BoxOnlyCheckedListBox
        {
            CheckOnClick = true, IntegralHeight = false, Width = 470, Height = 170, Margin = new Padding(14, 4, 3, 4),
        };
        readonly Button btnUp = SmallButton("Move up"), btnDown = SmallButton("Move down"), btnPower = SmallButton("Turn off");
        readonly List<DeviceItem> deviceItems = new List<DeviceItem>();   // every device in order; the list shows some of them
        bool fillingDevices;
        readonly CheckBox chkConnectVolume = Check("When it connects, set its volume to");
        readonly NumericUpDown nConnectVolume = Number(0, 100);
        readonly CheckBox chkShowAllDevices = Check("List devices that aren't connected or are turned off");
        readonly CheckBox chkBluetoothToConnect = Check("Show Bluetooth headsets that aren't connected in the popup; click one there to connect it");
        readonly TextBox txtName = new TextBox { Width = 230, Margin = new Padding(3, 2, 3, 2) };
        readonly Button btnResetName = new FluentButton { Text = "Original name", Subtle = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        readonly HotkeyBox deviceHotkeyBox = new HotkeyBox { Width = 170, Margin = new Padding(3, 2, 3, 2) };
        readonly CheckBox chkAutoSwitch = Check("Switch to this device automatically when it is connected");
        readonly NumericUpDown nLimit = Number(1, 100);
        readonly CheckBox chkRecording = Check("Show recording devices (microphones)");
        readonly CheckBox chkFallback = Check("When the default device is disconnected, switch to the first device in this list");
        readonly Label lblSelected = Note("");

        readonly HotkeyBox hotkeyBox = new HotkeyBox { Width = 170, Margin = new Padding(3, 2, 3, 2) };
        readonly HotkeyBox nextHotkeyBox = new HotkeyBox { Width = 170, Margin = new Padding(3, 2, 3, 2) };
        readonly HotkeyBox micHotkeyBox = new HotkeyBox { Width = 170, Margin = new Padding(3, 2, 3, 2) };
        readonly CheckBox chkMicIcon = Check("Show a microphone icon in the tray; click it to mute or unmute");
        readonly CheckBox chkPushToTalk = Check("Push-to-talk: keep the microphone muted except while holding");
        readonly HotkeyBox pushToTalkBox = new HotkeyBox { Width = 170, Margin = new Padding(3, 2, 3, 2) };
        readonly CheckBox chkOsd = Check("Show an on-screen notice for shortcuts, tray scrolling and automatic switching");

        readonly CheckBox chkCommunication = Check("Clicking a device also makes it the default communication device");
        readonly CheckBox chkClose = Check("Close the popup after choosing a device");
        readonly CheckBox chkWheel = Check("Scroll over the tray icon to change the volume");
        static readonly string[] TrayIconNames = { "The current device's icon (default)", "A speaker showing the volume level", "The volume as a number", "The SoundPicker icon" };
        readonly ComboBox cbTrayIcon = Combo(250);
        readonly TrayIconPreview trayIconPreview = new TrayIconPreview { Size = new Size(84, 30), Margin = new Padding(10, 3, 3, 3) };
        readonly NumericUpDown nStep = Number(1, 20);
        readonly CheckBox chkMiddle = Check("Middle-click the tray icon to mute or unmute");
        readonly CheckBox chkStartup = Check("Start with Windows");
        readonly CheckBox chkMuteOnLock = Check("Mute the sound while the PC is locked");
        readonly CheckBox chkMuteMicOnLock = Check("Mute the microphone while the PC is locked");

        // Profiles tab: edited copies, saved on OK
        readonly List<Profile> profiles = new List<Profile>();
        readonly List<AppRule> rules = new List<AppRule>();
        // The profile each app rule and schedule belongs to. While a profile is being renamed its name can be the same as
        // another one's for a moment ("Call" on the way to "Calls"), so the name alone doesn't tell.
        readonly Dictionary<object, Profile> ruleOwners = new Dictionary<object, Profile>();
        readonly RefreshingListBox lbProfiles = new RefreshingListBox { Width = 200, Height = 130, IntegralHeight = false, Margin = new Padding(14, 4, 3, 4) };
        readonly Button btnNewProfile = SmallButton("New"), btnCurrentProfile = SmallButton("From current setup"), btnDeleteProfile = SmallButton("Delete");
        readonly TextBox txtProfileName = new TextBox { Width = 200, Margin = new Padding(3, 2, 3, 2) };
        readonly ComboBox cbProfilePlayback = Combo(250), cbProfileRecording = Combo(250), cbProfileMic = Combo(140);
        readonly CheckBox chkProfilePlaybackVolume = InlineCheck("volume"), chkProfileRecordingVolume = InlineCheck("volume");
        readonly NumericUpDown nProfilePlaybackVolume = Number(0, 100), nProfileRecordingVolume = Number(0, 100);
        readonly HotkeyBox profileHotkeyBox = new HotkeyBox { Width = 170, Margin = new Padding(3, 2, 3, 2) };
        readonly RefreshingListBox lbRules = new RefreshingListBox { Width = 380, Height = 70, IntegralHeight = false, Margin = new Padding(14, 4, 3, 4) };
        readonly ComboBox cbRuleExe = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 160, Margin = new Padding(3, 2, 3, 2) };
        readonly ComboBox cbRuleProfile = Combo(150);
        readonly Button btnAddRule = SmallButton("Add"), btnRemoveRule = SmallButton("Remove");
        readonly List<ScheduleRule> schedules = new List<ScheduleRule>();
        readonly RefreshingListBox lbSchedules = new RefreshingListBox { Width = 380, Height = 70, IntegralHeight = false, Margin = new Padding(14, 4, 3, 4) };
        readonly ComboBox cbScheduleTime = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 80, MaxDropDownItems = 12, Margin = new Padding(3, 2, 3, 2) };
        readonly ComboBox cbScheduleProfile = Combo(150);
        readonly Button btnAddSchedule = SmallButton("Add"), btnRemoveSchedule = SmallButton("Remove");
        bool loadingProfile, renamingProfile;
        bool loadingDevice;

        // Programs page, and the second device on the Devices page
        readonly CheckBox chkRememberApps = Check("Remember each program's volume and mute, and put them back when it starts again");
        readonly CheckBox chkScrollNames = Check("Let program names that don't fit move slowly from right to left");
        readonly CheckBox chkLower = Check("Lower the other programs to");
        readonly NumericUpDown nLowerTo = Number(0, 90);
        readonly TextBox txtCallApps = new TextBox { Width = 500, Multiline = true, Height = 58, ScrollBars = ScrollBars.Vertical, Margin = new Padding(14, 2, 3, 2) };
        readonly ComboBox cbAlsoPlay = Combo(200);
        readonly NumericUpDown nAlsoPlayDelay = Number(0, 500);
        readonly CheckBox chkUpdates = Check("Check once a day whether there is a new version on GitHub");
        readonly Button btnCheckUpdate = SmallButton("Check now");
        readonly Button btnClearDots = SmallButton("Clear dots");
        readonly Button btnClearDotsBelow = new FluentButton { Text = "Clear", Subtle = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(3, 0, 3, 0) };
        readonly List<Control> dots = new List<Control>();   // the green dots, and what explains them at the bottom
        readonly ToolTip tips = new ToolTip();

        // "Check now" was clicked; UpdateChecked is called when the answer is there
        public event EventHandler UpdateCheckAsked;
        public void UpdateChecked() { btnCheckUpdate.Enabled = true; }
        public bool HasChanges { get { return btnApply.Enabled; } }

        // The popup with the settings as they are in the dialog, redrawn on every change
        readonly Label previewHeading = Heading("Preview");
        readonly PopupPreview preview = new PopupPreview { Size = new Size(380, 300), Margin = new Padding(0, 0, 0, 4) };
        readonly Label previewNote = Note("Sample volume levels. Light or dark follows the Windows taskbar.");
        bool previewReady;

        // True while a shortcut box has the focus in the active dialog: the global shortcuts pause then,
        // so the box can record a combination that is already in use, such as Alt+Space
        public event Action<bool> CapturingKeysChanged;
        bool capturingKeys;

        // Apply saves without closing; it is enabled by the first change after loading or after the last Apply
        public event EventHandler Applied;
        readonly Button btnApply = DialogButton("Apply");

        public SettingsForm(AppSettings settings, List<AudioDevice> devices, Icon icon)
        {
            this.settings = settings;
            allDevices = devices;
            Fluent.Refresh();
            SuspendLayout();
            Text = "SoundPicker settings";
            if (icon != null) Icon = icon;
            Font = new Font("Segoe UI", 9f);
            BackColor = Fluent.Window;
            // Resizable: the smallest size fits every page, and more room goes to the lists and the preview
            FormBorderStyle = FormBorderStyle.Sizable;
            SizeGripStyle = SizeGripStyle.Hide;
            MaximizeBox = true;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            btnApply.Enabled = false;

            var general = Page("General");
            general.Controls.Add(Heading("Popup position"));
            general.Controls.Add(rbTray);
            general.Controls.Add(rbCursor);
            general.Controls.Add(Line(rbCorner, cbCorner, Caption("offset X"), nOffsetX, Caption("Y"), nOffsetY));
            general.Controls.Add(Line(rbFixed, nFixedX, Caption("Y"), nFixedY));
            general.Controls.Add(Note("Tip: drag the popup by its title bar to move it. It then stays there (Fixed position)."));
            general.Controls.Add(Heading("Appearance"));
            general.Controls.Add(Line(Caption("Opacity"), tbOpacity, lblOpacity));
            general.Controls.Add(Line(Caption("Text size"), cbTextSize));
            general.Controls.Add(Line(chkFixedWidth, nPopupWidth, Caption("px; otherwise as wide as the device names need")));
            general.Controls.Add(chkHeader);
            general.Controls.Add(Note("Without the title bar, open the settings from the tray icon's menu; the popup can't be dragged then."));
            general.Controls.Add(chkCompact);
            general.Controls.Add(chkAccent);
            general.Controls.Add(chkVolume);
            general.Controls.Add(chkApps);
            general.Controls.Add(chkMeters);
            general.Controls.Add(chkFormat);
            general.Controls.Add(Note("Meters move while a program plays through the device or records from it."));

            var devicePage = Page("Devices");
            devicePage.Controls.Add(Note("Untick the devices you don't want in the popup. Select a device to rename it, move it or give it a shortcut. " +
                                         "You can also drag devices into order in the popup."));
            devicePage.Controls.Add(Line(clbDevices, ButtonColumn(btnUp, btnDown, btnPower)));
            devicePage.Controls.Add(lblSelected);
            devicePage.Controls.Add(Line(Caption("Name", 60), txtName, btnResetName));
            devicePage.Controls.Add(Line(Caption("Shortcut", 60), deviceHotkeyBox, Caption("switches straight to this device")));
            devicePage.Controls.Add(Line(Caption("Volume limit", 90), nLimit, Caption("% at most (100 = no limit); keeps headphones from getting too loud")));
            devicePage.Controls.Add(Line(chkConnectVolume, nConnectVolume, Caption("%")));
            devicePage.Controls.Add(chkAutoSwitch);
            devicePage.Controls.Add(Heading("All devices"));
            devicePage.Controls.Add(chkShowAllDevices);
            devicePage.Controls.Add(chkRecording);
            devicePage.Controls.Add(chkBluetoothToConnect);
            devicePage.Controls.Add(chkFallback);
            devicePage.Controls.Add(New("1.6.0", Caption("Also play everything on (beta)"), cbAlsoPlay, Caption("later by"), nAlsoPlayDelay, Caption("ms")));

            var profilePage = Page("Profiles");
            profilePage.Controls.Add(Note("A profile sets devices and levels in one go. Use it from the tray menu (Profiles), its shortcut, " +
                                          "an automation rule, or SoundPicker.exe --profile \"name\"."));
            profilePage.Controls.Add(Line(lbProfiles, ButtonColumn(btnNewProfile, btnCurrentProfile, btnDeleteProfile)));
            profilePage.Controls.Add(Line(Caption("Name", 110), txtProfileName));
            profilePage.Controls.Add(Line(Caption("Playback device", 110), cbProfilePlayback, chkProfilePlaybackVolume, nProfilePlaybackVolume, Caption("%")));
            profilePage.Controls.Add(Line(Caption("Recording device", 110), cbProfileRecording, chkProfileRecordingVolume, nProfileRecordingVolume, Caption("%")));
            profilePage.Controls.Add(Line(Caption("Microphone", 110), cbProfileMic));
            profilePage.Controls.Add(Line(Caption("Shortcut", 110), profileHotkeyBox));
            profilePage.Controls.Add(Note("The Automation page uses profiles while an app runs or at a set time."));

            var automation = Page("Automation");
            automation.Controls.Add(Heading("Use a profile while an app runs"));
            automation.Controls.Add(Line(lbRules, btnRemoveRule));
            automation.Controls.Add(Line(Caption("When"), cbRuleExe, Caption("is running, use"), cbRuleProfile, btnAddRule));
            automation.Controls.Add(Note("The first rule in the list whose app is running wins. When the app closes, the playback and recording " +
                                         "devices from before come back."));
            automation.Controls.Add(Heading("Use a profile at a set time"));
            automation.Controls.Add(Line(lbSchedules, btnRemoveSchedule));
            automation.Controls.Add(Line(Caption("Every day at"), cbScheduleTime, Caption("use"), cbScheduleProfile, btnAddSchedule));
            automation.Controls.Add(Note("For example a quieter Night profile at 22:00 and Day at 8:00. It runs once at that time while SoundPicker is running; " +
                                         "after sleep, the last one missed runs."));

            var programs = Page("Programs");
            programs.Controls.Add(Heading("In the popup"));
            programs.Controls.Add(New("1.6.0", chkRememberApps));
            programs.Controls.Add(Note("Remembered is what you set in the popup, for each device. Right-click a program there to forget its volume, " +
                                       "or to mute everything else."));
            programs.Controls.Add(New("1.6.0", chkScrollNames));
            programs.Controls.Add(Heading("During a call"));
            programs.Controls.Add(New("1.6.0", chkLower, nLowerTo, Caption("% of their volume")));
            programs.Controls.Add(Note("A call is when one of these programs uses a microphone. Its own sound stays as it is, and afterwards the others " +
                                       "are as loud as before:"));
            programs.Controls.Add(txtCallApps);
            programs.Controls.Add(Note("Windows can lower other sound during calls too. If it gets too quiet, choose \"Do nothing\" on the Communications tab " +
                                       "of the Sound control panel (in the tray icon's menu)."));

            var shortcuts = Page("Shortcuts");
            shortcuts.Controls.Add(Note("Click a box and press a combination such as Alt+Space or Ctrl+Alt+S. Backspace removes it. " +
                                        "Shortcuts work everywhere while SoundPicker is running."));
            shortcuts.Controls.Add(Line(Caption("Open or close the device list", 230), hotkeyBox));
            shortcuts.Controls.Add(Line(Caption("Switch to the next playback device", 230), nextHotkeyBox));
            shortcuts.Controls.Add(Line(Caption("Mute or unmute the microphone", 230), micHotkeyBox));
            shortcuts.Controls.Add(Note("Each device can have its own shortcut too: see the Devices tab. SoundPicker catches its shortcuts " +
                                        "before other programs do, so Alt+Space opens SoundPicker instead of a window's system menu, even if " +
                                        "another program (e.g. PowerToys Run) also uses it."));
            shortcuts.Controls.Add(chkOsd);
            shortcuts.Controls.Add(Heading("Microphone"));
            shortcuts.Controls.Add(chkMicIcon);
            shortcuts.Controls.Add(Line(chkPushToTalk, pushToTalkBox));
            shortcuts.Controls.Add(Heading("In the popup"));
            shortcuts.Controls.Add(Note("Up/Down select a device, Enter makes it the default, Left/Right change its volume, M mutes it, " +
                                        "F2 renames it, Esc closes the popup. The mouse wheel over a device changes its volume."));

            var behaviour = Page("Behaviour");
            behaviour.Controls.Add(Heading("Choosing a device"));
            behaviour.Controls.Add(chkCommunication);
            behaviour.Controls.Add(chkClose);
            behaviour.Controls.Add(Heading("Tray icon"));
            behaviour.Controls.Add(Line(Caption("Shows", 90), cbTrayIcon, trayIconPreview));
            behaviour.Controls.Add(chkWheel);
            behaviour.Controls.Add(Line(Caption("Volume step", 90), nStep, Caption("% for each wheel notch or arrow key")));
            behaviour.Controls.Add(chkMiddle);
            behaviour.Controls.Add(Heading("Locking the PC"));
            behaviour.Controls.Add(chkMuteOnLock);
            behaviour.Controls.Add(chkMuteMicOnLock);
            behaviour.Controls.Add(Note("Unlocking unmutes what was muted this way."));
            behaviour.Controls.Add(Heading("Windows"));
            behaviour.Controls.Add(chkStartup);
            behaviour.Controls.Add(Heading("Updates"));
            behaviour.Controls.Add(New("1.6.0", chkUpdates, btnCheckUpdate));
            behaviour.Controls.Add(Note("Nothing is installed without your click. The download is checked before it replaces this version."));
            behaviour.Controls.Add(New("1.6.1", Caption("Green dots mark what is new in this version"), btnClearDots));

            var ok = DialogButton("OK");
            ok.DialogResult = DialogResult.OK;
            ((FluentButton)ok).Primary = true;
            var cancel = DialogButton("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Right, Margin = new Padding(0, 14, 0, 0),
            };
            buttons.Controls.Add(btnApply);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            btnApply.Margin = new Padding(8, 0, 0, 0);
            previewHeading.Anchor = AnchorStyles.Left;
            previewHeading.Margin = new Padding(18, 0, 3, 12);
            previewNote.Margin = new Padding(2, 8, 0, 0);
            previewNote.MaximumSize = new Size(preview.Width, 0);
            var previewPanel = new TableLayoutPanel
            {
                ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(16, 0, 0, 0),
            };
            previewPanel.Controls.Add(preview);
            previewPanel.Controls.Add(previewNote);
            var version = new Label
            {
                Text = "SoundPicker " + Program.Version, AutoSize = true, Tag = Fluent.SubTextTag,
                Anchor = AnchorStyles.Left, Margin = new Padding(2, 14, 3, 0),
            };
            Control footer = version;
            if (pageHeader.HasNew)
            {
                var dot = new NewDot { Margin = new Padding(12, 0, 0, 0) };
                var legend = new Label { Text = "new in this version", AutoSize = true, Tag = Fluent.SubTextTag, Margin = new Padding(3, 0, 3, 0) };
                dots.AddRange(new Control[] { dot, legend, btnClearDotsBelow });
                var line = Line(version, dot, legend, btnClearDotsBelow);
                line.Anchor = AnchorStyles.Left;
                line.Margin = new Padding(0, 14, 3, 0);
                version.Margin = new Padding(2, 3, 3, 3);
                footer = line;
            }
            layout = new TableLayoutPanel
            {
                ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = Point.Empty, Padding = new Padding(16, 12, 16, 14),
            };
            layout.Controls.Add(pageHeader);
            layout.Controls.Add(previewHeading);
            layout.Controls.Add(pageCard);
            layout.Controls.Add(previewPanel);
            layout.Controls.Add(footer);
            layout.Controls.Add(buttons);
            Controls.Add(layout);
            AcceptButton = ok;
            CancelButton = cancel;
            ok.Click += delegate { if (!Apply()) DialogResult = DialogResult.None; };
            btnApply.Click += delegate
            {
                if (!Apply()) return;
                btnApply.Enabled = false;
                if (Applied != null) Applied(this, EventArgs.Empty);
            };

            foreach (var rb in PositionButtons) rb.CheckedChanged += OnPositionChanged;
            tbOpacity.ValueChanged += delegate
            {
                lblOpacity.Text = tbOpacity.Value + " %";
                preview.Opacity = tbOpacity.Value;
            };
            cbCorner.Items.AddRange(CornerNames);
            cbTrayIcon.Items.AddRange(TrayIconNames);
            cbTrayIcon.SelectedIndexChanged += delegate { trayIconPreview.Style = (TrayIconStyle)Math.Max(0, cbTrayIcon.SelectedIndex); };
            var defaultDevice = devices.FirstOrDefault(d => d.Flow == EDataFlow.Render && d.IsDefault && d.IsActive);
            trayIconPreview.DeviceIcon = defaultDevice != null ? defaultDevice.IconPath : @"%windir%\system32\mmres.dll,-3010";
            trayIconPreview.AppIcon = icon ?? TrayApp.LoadAppIcon();
            cbTextSize.Items.AddRange(TextSizeNames);
            clbDevices.SelectedIndexChanged += delegate { LoadSelectedDevice(); };
            txtName.TextChanged += delegate { EditSelected(item => item.CustomName = txtName.Text.Trim() == item.Device.Name ? "" : txtName.Text.Trim()); };
            btnResetName.Click += delegate { txtName.Text = SelectedItem == null ? "" : SelectedItem.Device.Name; };
            deviceHotkeyBox.ValueChanged += delegate { EditSelected(item => item.Hotkey = deviceHotkeyBox.Value); };
            chkAutoSwitch.CheckedChanged += delegate { EditSelected(item => item.AutoSwitch = chkAutoSwitch.Checked); };
            nLimit.ValueChanged += delegate { EditSelected(item => item.Limit = (int)nLimit.Value); };
            lbProfiles.Format += (sender, e) => e.Value = ((Profile)e.ListItem).Name;
            lbRules.Format += (sender, e) => e.Value = "When " + ((AppRule)e.ListItem).Exe + " is running:  " + ((AppRule)e.ListItem).ProfileName;
            lbProfiles.SelectedIndexChanged += delegate { LoadSelectedProfile(); };
            txtProfileName.TextChanged += delegate { RenameSelectedProfile(); };
            cbProfilePlayback.SelectedIndexChanged += delegate { EditProfile(pr => pr.PlaybackId = ((Choice)cbProfilePlayback.SelectedItem).Id); };
            cbProfileRecording.SelectedIndexChanged += delegate { EditProfile(pr => pr.RecordingId = ((Choice)cbProfileRecording.SelectedItem).Id); };
            chkProfilePlaybackVolume.CheckedChanged += delegate { EditProfile(pr => pr.PlaybackVolume = chkProfilePlaybackVolume.Checked ? (int)nProfilePlaybackVolume.Value : -1); };
            nProfilePlaybackVolume.ValueChanged += delegate { EditProfile(pr => pr.PlaybackVolume = chkProfilePlaybackVolume.Checked ? (int)nProfilePlaybackVolume.Value : -1); };
            chkProfileRecordingVolume.CheckedChanged += delegate { EditProfile(pr => pr.RecordingVolume = chkProfileRecordingVolume.Checked ? (int)nProfileRecordingVolume.Value : -1); };
            nProfileRecordingVolume.ValueChanged += delegate { EditProfile(pr => pr.RecordingVolume = chkProfileRecordingVolume.Checked ? (int)nProfileRecordingVolume.Value : -1); };
            cbProfileMic.SelectedIndexChanged += delegate { EditProfile(pr => pr.MicMuted = cbProfileMic.SelectedIndex == 1 ? false : cbProfileMic.SelectedIndex == 2 ? (bool?)true : null); };
            profileHotkeyBox.ValueChanged += delegate { EditProfile(pr => pr.Hotkey = profileHotkeyBox.Value); };
            btnNewProfile.Click += delegate { AddProfile(new Profile()); };
            btnCurrentProfile.Click += delegate { AddProfile(CurrentSetup()); };
            btnDeleteProfile.Click += delegate { DeleteProfile(); };
            btnAddRule.Click += delegate { AddRule(); };
            btnRemoveRule.Click += delegate { if (lbRules.SelectedIndex >= 0) { rules.RemoveAt(lbRules.SelectedIndex); lbRules.Items.RemoveAt(lbRules.SelectedIndex); } };
            btnUp.Click += delegate { MoveSelected(-1); };
            btnDown.Click += delegate { MoveSelected(1); };
            btnPower.Click += delegate { TogglePower(); };
            chkConnectVolume.CheckedChanged += delegate
            {
                nConnectVolume.Enabled = chkConnectVolume.Checked && chkConnectVolume.Enabled;
                EditSelected(item => item.ConnectVolume = chkConnectVolume.Checked ? (int)nConnectVolume.Value : -1);
            };
            nConnectVolume.ValueChanged += delegate { EditSelected(item => item.ConnectVolume = chkConnectVolume.Checked ? (int)nConnectVolume.Value : -1); };
            clbDevices.ItemCheck += (sender, e) => { if (!fillingDevices) ((DeviceItem)clbDevices.Items[e.Index]).Shown = e.NewValue == CheckState.Checked; };
            lbSchedules.Format += (sender, e) => e.Value = "Every day at " + ((ScheduleRule)e.ListItem).TimeText + ":  " + ((ScheduleRule)e.ListItem).ProfileName;
            btnAddSchedule.Click += delegate { AddSchedule(); };
            btnRemoveSchedule.Click += delegate { if (lbSchedules.SelectedIndex >= 0) { schedules.RemoveAt(lbSchedules.SelectedIndex); FillSchedules(); } };
            btnCheckUpdate.Click += delegate
            {
                if (UpdateCheckAsked == null) return;
                btnCheckUpdate.Enabled = false;
                UpdateCheckAsked(this, EventArgs.Empty);
            };
            btnClearDots.Enabled = pageHeader.HasNew;
            btnClearDots.Click += delegate { ClearDots(); };
            btnClearDotsBelow.Click += delegate { ClearDots(); };
            chkLower.CheckedChanged += delegate { nLowerTo.Enabled = txtCallApps.Enabled = chkLower.Checked; };
            cbAlsoPlay.SelectedIndexChanged += delegate { nAlsoPlayDelay.Enabled = cbAlsoPlay.SelectedIndex > 0; };
            LoadValues(devices);
            chkShowAllDevices.CheckedChanged += delegate { FillDeviceList(); };
            // Hooked up after loading, so filling the dialog doesn't redraw the preview for every value
            foreach (var box in new[] { chkCompact, chkHeader, chkFixedWidth, chkAccent, chkVolume, chkApps, chkMeters, chkFormat, chkRecording })
                box.CheckedChanged += delegate { UpdatePreview(); };
            chkFixedWidth.CheckedChanged += delegate { nPopupWidth.Enabled = chkFixedWidth.Checked; };
            nPopupWidth.ValueChanged += delegate { UpdatePreview(); };
            cbTextSize.SelectedIndexChanged += delegate { UpdatePreview(); };
            // ItemCheck comes before the tick changes
            clbDevices.ItemCheck += delegate { if (IsHandleCreated) BeginInvoke(new Action(UpdatePreview)); };
            previewReady = true;
            UpdatePreview();
            foreach (var box in new[] { hotkeyBox, nextHotkeyBox, micHotkeyBox, pushToTalkBox, deviceHotkeyBox, profileHotkeyBox })
            {
                box.Enter += delegate { UpdateCapturingKeys(true); };
                box.Leave += delegate { UpdateCapturingKeys(true); };
            }
            WatchChanges(pageCard);
            pageHeader.SelectedIndexChanged += delegate { ShowPage(pageHeader.SelectedIndex); };
            ShowPage(0);
            Fluent.Apply(this);
            Activated += delegate { UpdateCapturingKeys(true); };
            Deactivate += delegate { UpdateCapturingKeys(false); };
            FormClosed += delegate { UpdateCapturingKeys(false); };
            Load += delegate { FitPages(); FitWindow(Screen.FromPoint(Cursor.Position).WorkingArea); };
            Resize += delegate { GrowToWindow(); };
            FormClosed += delegate { RememberSize(); };
            Shown += delegate { Activate(); };

            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
        }

        public int SelectedTab { set { pageHeader.SelectedIndex = value; } }

        void ShowPage(int index)
        {
            pageCard.AutoScrollPosition = Point.Empty;
            for (int i = 0; i < pages.Count; i++) pages[i].Visible = i == index;
        }

        // Ctrl+Tab and Ctrl+Shift+Tab step through the pages, as in a tab control
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
            {
                int step = (keyData & Keys.Shift) != 0 ? -1 : 1;
                pageHeader.SelectedIndex = (pageHeader.SelectedIndex + step + pages.Count) % pages.Count;
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Every edit enables Apply; values that a list selection loads into the controls don't count
        void WatchChanges(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                // Only the Add buttons change the rules; turning a device on or off is not a setting, it happens at once
                if (c == cbRuleExe || c == cbRuleProfile || c == cbScheduleTime || c == cbScheduleProfile || c == btnPower || c == btnCheckUpdate || c == btnClearDots) continue;
                if (c is CheckedListBox) ((CheckedListBox)c).ItemCheck += OnEdited;
                else if (c is CheckBox) ((CheckBox)c).CheckedChanged += OnEdited;
                else if (c is RadioButton) ((RadioButton)c).CheckedChanged += OnEdited;
                else if (c is ComboBox) ((ComboBox)c).SelectedIndexChanged += OnEdited;
                else if (c is NumericUpDown) { ((NumericUpDown)c).ValueChanged += OnEdited; continue; }
                else if (c is TrackBar) ((TrackBar)c).ValueChanged += OnEdited;
                else if (c is HotkeyBox) ((HotkeyBox)c).ValueChanged += OnEdited;
                else if (c is TextBox) ((TextBox)c).TextChanged += OnEdited;
                else if (c is Button) ((Button)c).Click += OnEdited;
                WatchChanges(c);
            }
        }

        void OnEdited(object sender, EventArgs e)
        {
            if (!loadingDevice && !loadingProfile) btnApply.Enabled = true;
        }

        // Leave runs before the next control takes the focus, so the check waits until the focus has settled
        void UpdateCapturingKeys(bool active)
        {
            if (!active) { SetCapturingKeys(false); return; }
            if (IsHandleCreated) BeginInvoke(new Action(delegate { SetCapturingKeys(!IsDisposed && ActiveForm == this && ActiveControl is HotkeyBox); }));
        }

        void SetCapturingKeys(bool capturing)
        {
            if (capturing == capturingKeys) return;
            capturingKeys = capturing;
            if (CapturingKeysChanged != null) CapturingKeysChanged(capturing);
        }

        // An option that came with this version: a green dot after it and on its page's name. In the next version the dot is
        // gone by itself, because since is no longer the current version.
        Control New(string since, params Control[] controls)
        {
            if (!settings.IsNew(since)) return controls.Length == 1 ? controls[0] : Line(controls);
            pageHeader.MarkNew(pages.Count - 1);
            var dot = new NewDot();
            dots.Add(dot);
            tips.SetToolTip(dot, "New in version " + since);
            return Line(controls.Concat(new Control[] { dot }).ToArray());
        }

        // At once, also in the popup's menus; Cancel doesn't bring them back. What the next version adds gets new dots.
        void ClearDots()
        {
            settings.DotsCleared = Program.Version;
            settings.Save();
            foreach (var dot in dots) dot.Visible = false;
            pageHeader.ClearNew();
            btnClearDots.Enabled = false;
        }

        TableLayoutPanel Page(string title)
        {
            var panel = new TableLayoutPanel
            {
                ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = Point.Empty, Padding = new Padding(12, 8, 18, 14),
            };
            pageCard.Controls.Add(panel);
            pageHeader.Add(title);
            pages.Add(panel);
            return panel;
        }

        // The card does not size itself, so it is made as large as its largest page once the dialog is scaled
        void FitPages()
        {
            var largest = Size.Empty;
            foreach (var page in pages)
            {
                var size = page.GetPreferredSize(Size.Empty);
                largest = new Size(Math.Max(largest.Width, size.Width), Math.Max(largest.Height, size.Height));
                page.Location = new Point(pageCard.Padding.Left, pageCard.Padding.Top);
            }
            pageCard.Size = largest + pageCard.Padding.Size;
            pageHeader.Size = new Size(pageCard.Width, pageHeader.PreferredHeight);
            // The preview runs down to the bottom of the card
            int besides = preview.Margin.Vertical + previewNote.GetPreferredSize(new Size(preview.Width, 0)).Height + previewNote.Margin.Vertical;
            preview.Height = Math.Max(preview.Height, pageCard.Height - besides);
        }

        // The smallest window holds everything; a size from last time is used when it is larger
        void FitWindow(Rectangle screen)
        {
            FitScreen(screen.Size - (Size - ClientSize));
            ClientSize = layout.PreferredSize;
            baseClient = ClientSize;
            baseCard = pageCard.Size;
            baseDevices = clbDevices.Size;
            baseRules = lbRules.Size;
            basePreviewHeight = preview.Height;
            MinimumSize = Size;
            float scale = CurrentAutoScaleDimensions.Width / 96f;
            if (settings.SettingsWidth > 0 && settings.SettingsHeight > 0)
            {
                Size = new Size(Math.Max(MinimumSize.Width, (int)Math.Round(settings.SettingsWidth * scale)),
                                Math.Max(MinimumSize.Height, (int)Math.Round(settings.SettingsHeight * scale)));
                Size = new Size(Math.Min(Width, Math.Max(MinimumSize.Width, screen.Width)), Math.Min(Height, Math.Max(MinimumSize.Height, screen.Height)));
            }
            // Windows placed the window by the size it had before this
            if (StartPosition == FormStartPosition.CenterScreen) CenterToScreen();
        }

        // On a small or highly scaled screen the pages scroll and the preview shrinks, so that OK and Cancel stay on the screen
        void FitScreen(Size room)
        {
            bool scroll = layout.PreferredSize.Height > room.Height;
            if (scroll)
            {
                pageCard.AutoScroll = true;
                pageCard.Width += SystemInformation.VerticalScrollBarWidth;
                pageHeader.Width = pageCard.Width;
            }
            // The width first: the note under a narrower preview takes more lines
            int tooWide = layout.PreferredSize.Width - room.Width;
            if (tooWide > 0)
            {
                preview.Width = Math.Max(preview.Width / 4, preview.Width - tooWide);
                previewNote.MaximumSize = new Size(preview.Width, 0);
            }
            int tooHigh = layout.PreferredSize.Height - room.Height;
            if (tooHigh <= 0) return;
            if (scroll) pageCard.Height = Math.Max(pageCard.Height / 4, pageCard.Height - tooHigh);
            preview.Height = Math.Max(preview.Height / 4, preview.Height - tooHigh);
        }

        // Extra room goes to the card and its lists, and to the height of the preview
        void GrowToWindow()
        {
            if (baseClient.IsEmpty || WindowState == FormWindowState.Minimized) return;
            int dw = Math.Max(0, ClientSize.Width - baseClient.Width), dh = Math.Max(0, ClientSize.Height - baseClient.Height);
            layout.SuspendLayout();
            pageCard.Size = new Size(baseCard.Width + dw, baseCard.Height + dh);
            pageHeader.Width = pageCard.Width;
            preview.Height = basePreviewHeight + dh;
            clbDevices.Size = new Size(baseDevices.Width + dw, baseDevices.Height + dh);
            lbRules.Size = new Size(baseRules.Width + dw, baseRules.Height + dh);
            lbSchedules.Width = baseRules.Width + dw;
            layout.ResumeLayout(true);
        }

        // Kept at 100 % scaling, so it fits the same on a screen with other scaling; saved with the other settings
        void RememberSize()
        {
            if (baseClient.IsEmpty) return;
            var size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
            float scale = CurrentAutoScaleDimensions.Width / 96f;
            bool smallest = size.Width <= MinimumSize.Width && size.Height <= MinimumSize.Height;
            settings.SettingsWidth = smallest ? 0 : (int)Math.Round(size.Width / scale);
            settings.SettingsHeight = smallest ? 0 : (int)Math.Round(size.Height / scale);
        }

        // Settings of the General tab that change how the popup looks
        void CopyAppearance(AppSettings target)
        {
            target.Opacity = tbOpacity.Value;
            target.TextSize = (TextSize)Math.Max(0, cbTextSize.SelectedIndex);
            target.Compact = chkCompact.Checked;
            target.ShowHeader = chkHeader.Checked;
            target.PopupWidth = chkFixedWidth.Checked ? (int)nPopupWidth.Value : 0;
            target.UseAccentColor = chkAccent.Checked;
            target.ShowVolume = chkVolume.Checked;
            target.ShowApps = chkApps.Checked;
            target.ShowMeters = chkMeters.Checked;
            target.ShowFormat = chkFormat.Checked;
        }

        // The popup drawn from the dialog's values, including the names, order, hidden devices and limits of the Devices tab
        void UpdatePreview()
        {
            if (!previewReady) return;
            var snapshot = new AppSettings { ShowRecording = chkRecording.Checked };
            CopyAppearance(snapshot);
            foreach (var item in deviceItems)
            {
                string id = item.Device.Id;
                snapshot.Order.Add(id);
                if (!item.Shown) snapshot.Hidden.Add(id);
                if (item.CustomName.Length > 0) snapshot.Names[id] = item.CustomName;
                if (item.Limit < 100) snapshot.Limits[id] = item.Limit;
            }
            Bitmap image;
            try { image = PopupForm.RenderPreview(snapshot, allDevices); }
            catch (Exception) { image = null; }
            preview.Opacity = tbOpacity.Value;
            preview.SetImage(image);
        }

        RadioButton[] PositionButtons { get { return new[] { rbTray, rbCursor, rbCorner, rbFixed }; } }

        void LoadValues(List<AudioDevice> devices)
        {
            switch (settings.Position)
            {
                case PositionMode.NearCursor: rbCursor.Checked = true; break;
                case PositionMode.ScreenCorner: rbCorner.Checked = true; break;
                case PositionMode.Fixed: rbFixed.Checked = true; break;
                default: rbTray.Checked = true; break;
            }
            cbCorner.SelectedIndex = Math.Max(0, Math.Min(CornerNames.Length - 1, (int)settings.Corner));
            SetValue(nOffsetX, settings.OffsetX);
            SetValue(nOffsetY, settings.OffsetY);
            SetValue(nFixedX, settings.FixedX);
            SetValue(nFixedY, settings.FixedY);
            tbOpacity.Value = Math.Max(tbOpacity.Minimum, Math.Min(tbOpacity.Maximum, settings.Opacity));
            lblOpacity.Text = tbOpacity.Value + " %";
            cbTextSize.SelectedIndex = (int)settings.TextSize;
            chkCompact.Checked = settings.Compact;
            chkHeader.Checked = settings.ShowHeader;
            chkFixedWidth.Checked = settings.PopupWidth > 0;
            SetValue(nPopupWidth, settings.PopupWidth > 0 ? settings.PopupWidth : 360);
            nPopupWidth.Enabled = chkFixedWidth.Checked;
            chkAccent.Checked = settings.UseAccentColor;
            chkVolume.Checked = settings.ShowVolume;
            chkApps.Checked = settings.ShowApps;
            chkMeters.Checked = settings.ShowMeters;
            chkFormat.Checked = settings.ShowFormat;

            foreach (var d in settings.Sort(devices))
            {
                string name;
                Hotkey hotkey;
                int connectVolume;
                var item = new DeviceItem
                {
                    Device = d,
                    CustomName = settings.Names.TryGetValue(d.Id, out name) ? name : "",
                    Hotkey = settings.DeviceHotkeys.TryGetValue(d.Id, out hotkey) ? hotkey : Hotkey.None,
                    AutoSwitch = settings.AutoSwitch.Contains(d.Id),
                    Limit = (int)Math.Round(settings.LimitOf(d.Id) * 100),
                    ConnectVolume = settings.ConnectVolumes.TryGetValue(d.Id, out connectVolume) ? connectVolume : -1,
                    Shown = !settings.Hidden.Contains(d.Id),
                };
                deviceItems.Add(item);
            }
            chkShowAllDevices.Checked = settings.ShowAllDevices;
            chkBluetoothToConnect.Checked = settings.ShowBluetoothToConnect;
            FillDeviceList();
            chkRecording.Checked = settings.ShowRecording;
            chkFallback.Checked = settings.FallbackSwitch;

            hotkeyBox.Value = settings.Hotkey;
            nextHotkeyBox.Value = settings.NextHotkey;
            micHotkeyBox.Value = settings.MicMuteHotkey;
            chkOsd.Checked = settings.ShowOsd;
            chkMicIcon.Checked = settings.ShowMicIcon;
            chkPushToTalk.Checked = settings.PushToTalk;
            pushToTalkBox.Value = settings.PushToTalkHotkey;
            chkMuteOnLock.Checked = settings.MuteOnLock;
            chkMuteMicOnLock.Checked = settings.MuteMicOnLock;
            chkRememberApps.Checked = settings.RememberApps;
            chkScrollNames.Checked = settings.ScrollNames;
            chkLower.Checked = settings.LowerDuringCalls;
            SetValue(nLowerTo, settings.LowerTo);
            txtCallApps.Text = settings.CallApps;
            nLowerTo.Enabled = txtCallApps.Enabled = chkLower.Checked;
            FillDeviceChoices(cbAlsoPlay, EDataFlow.Render, settings.AlsoPlayOn, "Off");
            SetValue(nAlsoPlayDelay, settings.AlsoPlayDelay);
            nAlsoPlayDelay.Enabled = cbAlsoPlay.SelectedIndex > 0;
            chkUpdates.Checked = settings.CheckUpdates;
            LoadProfiles();

            chkCommunication.Checked = settings.ClickSetsCommunication;
            chkClose.Checked = settings.CloseAfterChoosing;
            chkWheel.Checked = settings.WheelVolume;
            cbTrayIcon.SelectedIndex = Math.Max(0, Math.Min(TrayIconNames.Length - 1, (int)settings.TrayIcon));
            SetValue(nStep, settings.VolumeStep);
            chkMiddle.Checked = settings.MiddleClickMute;
            try { chkStartup.Checked = Startup.IsEnabled(); } catch (Exception) { }
            UpdateEnabled();
        }

        DeviceItem SelectedItem { get { return clbDevices.SelectedItem as DeviceItem; } }

        // The list shows connected devices, or all of them; the selection stays where it can
        void FillDeviceList()
        {
            var selected = SelectedItem;
            fillingDevices = true;
            clbDevices.BeginUpdate();
            clbDevices.Items.Clear();
            foreach (var item in deviceItems)
            {
                if (!item.Device.IsActive && !chkShowAllDevices.Checked) continue;
                int index = clbDevices.Items.Add(item);
                clbDevices.SetItemChecked(index, item.Shown);
            }
            clbDevices.EndUpdate();
            fillingDevices = false;
            int at = selected == null ? -1 : clbDevices.Items.IndexOf(selected);
            clbDevices.SelectedIndex = at >= 0 ? at : clbDevices.Items.Count > 0 ? 0 : -1;
            LoadSelectedDevice();
        }

        // Turning off works like Disable in the Sound control panel and happens at once, not on OK
        void TogglePower()
        {
            var item = SelectedItem;
            if (item == null) return;
            bool turnOn = item.Device.IsTurnedOff;
            string name = item.CustomName.Length > 0 ? item.CustomName : item.Device.FullName;
            if (!turnOn && MessageBox.Show(this, name + " will be turned off now, as with Disable in the Sound control panel. Windows and other programs " +
                                                 "won't see it until you turn it on again here.", "SoundPicker", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            try
            {
                AudioDevices.SetEnabled(item.Device.Id, turnOn);
                var now = new AudioDevices().List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled)
                                            .FirstOrDefault(d => d.Id == item.Device.Id);
                item.Device.State = now != null ? now.State : turnOn ? AudioDevices.StateActive : AudioDevices.StateDisabled;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not turn " + (turnOn ? "on " : "off ") + name + ".\n\n" + ex.Message, "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            clbDevices.Invalidate();
            LoadSelectedDevice();
            UpdatePreview();
        }

        void LoadSelectedDevice()
        {
            var item = SelectedItem;
            loadingDevice = true;
            txtName.Text = item == null ? "" : item.CustomName.Length > 0 ? item.CustomName : item.Device.Name;
            deviceHotkeyBox.Value = item == null ? Hotkey.None : item.Hotkey;
            chkAutoSwitch.Checked = item != null && item.AutoSwitch;
            nLimit.Value = item == null ? 100 : Math.Max(1, Math.Min(100, item.Limit));
            chkConnectVolume.Checked = item != null && item.ConnectVolume >= 0;
            nConnectVolume.Value = item != null && item.ConnectVolume >= 0 ? item.ConnectVolume : 30;
            lblSelected.Text = item == null ? "No device selected." : "Selected: " + item.Device.FullName;
            foreach (Control c in new Control[] { txtName, btnResetName, deviceHotkeyBox, chkAutoSwitch, nLimit, btnUp, btnDown, chkConnectVolume }) c.Enabled = item != null;
            nConnectVolume.Enabled = item != null && chkConnectVolume.Checked;
            btnPower.Text = item != null && item.Device.IsTurnedOff ? "Turn on" : "Turn off";
            btnPower.Enabled = item != null && (item.Device.IsActive || item.Device.IsTurnedOff);
            loadingDevice = false;
        }

        void EditSelected(Action<DeviceItem> change)
        {
            var item = SelectedItem;
            if (loadingDevice || item == null) return;
            change(item);
            int index = clbDevices.SelectedIndex;
            clbDevices.Invalidate(clbDevices.GetItemRectangle(index));
            UpdatePreview();
        }

        void LoadProfiles()
        {
            cbProfileMic.Items.AddRange(new object[] { "Leave as it is", "On", "Muted" });
            foreach (var profile in settings.Profiles) profiles.Add(profile.Clone());
            foreach (var rule in settings.AppRules) rules.Add(new AppRule { Exe = rule.Exe, ProfileName = rule.ProfileName });
            foreach (var profile in profiles) lbProfiles.Items.Add(profile);
            foreach (var rule in rules) lbRules.Items.Add(rule);
            foreach (var rule in settings.Schedules) schedules.Add(new ScheduleRule { Minutes = rule.Minutes, ProfileName = rule.ProfileName });
            FillSchedules();
            for (int m = 0; m < 24 * 60; m += 30) cbScheduleTime.Items.Add(new ScheduleRule { Minutes = m }.TimeText);
            cbScheduleTime.Text = "22:00";
            foreach (var rule in rules) SetOwner(rule, rule.ProfileName);
            foreach (var rule in schedules) SetOwner(rule, rule.ProfileName);
            // Programs with a window, as suggestions; any exe name can be typed
            try
            {
                var names = System.Diagnostics.Process.GetProcesses()
                    .Where(pr => { try { return pr.MainWindowHandle != IntPtr.Zero; } catch (Exception) { return false; } })
                    .Select(pr => pr.ProcessName.ToLowerInvariant() + ".exe").Distinct().OrderBy(n => n).ToArray();
                cbRuleExe.Items.AddRange(names);
            }
            catch (Exception) { }
            if (profiles.Count > 0) lbProfiles.SelectedIndex = 0;
            LoadSelectedProfile();
            UpdateRuleProfiles();
        }

        void SetOwner(object rule, string profileName)
        {
            var owner = profiles.FirstOrDefault(p => string.Equals(p.Name, profileName, StringComparison.CurrentCultureIgnoreCase));
            if (owner != null) ruleOwners[rule] = owner;
        }

        bool BelongsTo(object rule, Profile profile)
        {
            Profile owner;
            return ruleOwners.TryGetValue(rule, out owner) && owner == profile;
        }

        Profile SelectedProfile { get { return lbProfiles.SelectedItem as Profile; } }

        // The device lists of the Profiles tab; a device that is not here keeps its place as "not connected"
        void FillDeviceChoices(ComboBox box, EDataFlow flow, string selectedId, string none)
        {
            box.Items.Clear();
            box.Items.Add(new Choice { Id = null, Text = none });
            foreach (var d in settings.Sort(allDevices.Where(x => x.Flow == flow)))
            {
                var item = deviceItems.FirstOrDefault(i => i.Device.Id == d.Id);
                string name = item != null && item.CustomName.Length > 0 ? item.CustomName : d.FullName;
                box.Items.Add(new Choice { Id = d.Id, Text = name + (d.IsActive ? "" : "  (not connected)") });
            }
            if (selectedId != null && !box.Items.Cast<Choice>().Any(c => c.Id == selectedId))
                box.Items.Add(new Choice { Id = selectedId, Text = "A device that is not connected" });
            box.SelectedItem = box.Items.Cast<Choice>().First(c => c.Id == selectedId || c.Id == null && selectedId == null);
        }

        void LoadSelectedProfile()
        {
            // Refreshing the renamed entry selects it again; loading it then would disturb the name being typed
            if (renamingProfile) return;
            var profile = SelectedProfile;
            loadingProfile = true;
            txtProfileName.Text = profile == null ? "" : profile.Name;
            FillDeviceChoices(cbProfilePlayback, EDataFlow.Render, profile == null ? null : profile.PlaybackId, "Leave as it is");
            FillDeviceChoices(cbProfileRecording, EDataFlow.Capture, profile == null ? null : profile.RecordingId, "Leave as it is");
            chkProfilePlaybackVolume.Checked = profile != null && profile.PlaybackVolume >= 0;
            nProfilePlaybackVolume.Value = profile != null && profile.PlaybackVolume >= 0 ? profile.PlaybackVolume : 50;
            chkProfileRecordingVolume.Checked = profile != null && profile.RecordingVolume >= 0;
            nProfileRecordingVolume.Value = profile != null && profile.RecordingVolume >= 0 ? profile.RecordingVolume : 80;
            cbProfileMic.SelectedIndex = profile == null || profile.MicMuted == null ? 0 : profile.MicMuted.Value ? 2 : 1;
            profileHotkeyBox.Value = profile == null ? Hotkey.None : profile.Hotkey;
            foreach (Control c in new Control[] { txtProfileName, cbProfilePlayback, cbProfileRecording, chkProfilePlaybackVolume, nProfilePlaybackVolume,
                                                  chkProfileRecordingVolume, nProfileRecordingVolume, cbProfileMic, profileHotkeyBox, btnDeleteProfile })
                c.Enabled = profile != null;
            loadingProfile = false;
        }

        void EditProfile(Action<Profile> change)
        {
            if (loadingProfile || SelectedProfile == null) return;
            change(SelectedProfile);
        }

        // A renamed profile keeps its app rules
        void RenameSelectedProfile()
        {
            var profile = SelectedProfile;
            if (loadingProfile || profile == null) return;
            string name = txtProfileName.Text.Trim().Replace("|", "/");
            for (int i = 0; i < rules.Count; i++)
                if (BelongsTo(rules[i], profile)) { rules[i].ProfileName = name; lbRules.RefreshAt(i); }
            for (int i = 0; i < schedules.Count; i++)
                if (BelongsTo(schedules[i], profile)) { schedules[i].ProfileName = name; lbSchedules.RefreshAt(i); }
            profile.Name = name;
            renamingProfile = true;
            lbProfiles.RefreshAt(lbProfiles.SelectedIndex);
            renamingProfile = false;
            UpdateRuleProfiles();
        }

        void AddProfile(Profile profile)
        {
            int n = profiles.Count + 1;
            while (profiles.Any(x => x.Name == "Profile " + n)) n++;
            profile.Name = "Profile " + n;
            profiles.Add(profile);
            lbProfiles.Items.Add(profile);
            lbProfiles.SelectedIndex = lbProfiles.Items.Count - 1;
            UpdateRuleProfiles();
            txtProfileName.Focus();
            txtProfileName.SelectAll();
        }

        // The devices, volumes and microphone state in use right now
        static Profile CurrentSetup()
        {
            var profile = new Profile();
            try
            {
                var devices = new AudioDevices();
                profile.PlaybackId = devices.DefaultId(EDataFlow.Render, ERole.Console);
                profile.RecordingId = devices.DefaultId(EDataFlow.Capture, ERole.Console);
                using (var audio = devices.OpenAudio(profile.PlaybackId))
                    if (audio != null && audio.HasVolume) profile.PlaybackVolume = (int)Math.Round(audio.Volume * 100);
                using (var audio = devices.OpenAudio(profile.RecordingId))
                    if (audio != null && audio.HasVolume)
                    {
                        profile.RecordingVolume = (int)Math.Round(audio.Volume * 100);
                        profile.MicMuted = audio.Muted;
                    }
            }
            catch (Exception) { }
            return profile;
        }

        void DeleteProfile()
        {
            var profile = SelectedProfile;
            if (profile == null) return;
            int index = lbProfiles.SelectedIndex;
            profiles.Remove(profile);
            lbProfiles.Items.RemoveAt(index);
            for (int i = rules.Count - 1; i >= 0; i--)
                if (BelongsTo(rules[i], profile)) { rules.RemoveAt(i); lbRules.Items.RemoveAt(i); }
            schedules.RemoveAll(rule => BelongsTo(rule, profile));
            FillSchedules();
            if (lbProfiles.Items.Count > 0) lbProfiles.SelectedIndex = Math.Min(index, lbProfiles.Items.Count - 1);
            else LoadSelectedProfile();
            UpdateRuleProfiles();
        }

        void UpdateRuleProfiles()
        {
            foreach (var box in new[] { cbRuleProfile, cbScheduleProfile })
            {
                object selected = box.SelectedItem;
                box.Items.Clear();
                foreach (var profile in profiles.Where(x => x.Name.Length > 0)) box.Items.Add(profile.Name);
                if (selected != null && box.Items.Contains(selected)) box.SelectedItem = selected;
                else if (box.Items.Count > 0) box.SelectedIndex = 0;
            }
            btnAddRule.Enabled = cbRuleProfile.Items.Count > 0;
            btnAddSchedule.Enabled = cbScheduleProfile.Items.Count > 0;
        }

        void AddSchedule()
        {
            int minutes = ScheduleRule.ParseTime(cbScheduleTime.Text);
            if (minutes < 0)
            {
                MessageBox.Show(this, "Type a time such as 22:00 or 7:30.", "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                cbScheduleTime.Focus();
                return;
            }
            if (cbScheduleProfile.SelectedItem == null) return;
            var rule = new ScheduleRule { Minutes = minutes, ProfileName = (string)cbScheduleProfile.SelectedItem };
            schedules.Add(rule);
            SetOwner(rule, rule.ProfileName);
            FillSchedules();
        }

        // In time order
        void FillSchedules()
        {
            schedules.Sort((a, b) => a.Minutes.CompareTo(b.Minutes));
            lbSchedules.Items.Clear();
            foreach (var rule in schedules) lbSchedules.Items.Add(rule);
        }

        void AddRule()
        {
            string exe = AppRule.Normalize(cbRuleExe.Text);
            if (exe.Length == 0)
            {
                MessageBox.Show(this, "Type the file name of a program, such as zoom.exe.", "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                cbRuleExe.Focus();
                return;
            }
            if (cbRuleProfile.SelectedItem == null) return;
            var rule = new AppRule { Exe = exe, ProfileName = (string)cbRuleProfile.SelectedItem };
            rules.Add(rule);
            SetOwner(rule, rule.ProfileName);
            lbRules.Items.Add(rule);
            cbRuleExe.Text = "";
        }

        // Devices move within their own group; playback stays above recording
        void MoveSelected(int direction)
        {
            int index = clbDevices.SelectedIndex, target = index + direction;
            if (index < 0 || target < 0 || target >= clbDevices.Items.Count) return;
            var item = (DeviceItem)clbDevices.Items[index];
            var other = (DeviceItem)clbDevices.Items[target];
            if (item.Device.Flow != other.Device.Flow) return;
            int a = deviceItems.IndexOf(item), b = deviceItems.IndexOf(other);
            deviceItems[a] = other;
            deviceItems[b] = item;
            fillingDevices = true;
            clbDevices.BeginUpdate();
            clbDevices.Items[index] = other;
            clbDevices.Items[target] = item;
            clbDevices.SetItemChecked(index, other.Shown);
            clbDevices.SetItemChecked(target, item.Shown);
            clbDevices.SelectedIndex = target;
            clbDevices.EndUpdate();
            fillingDevices = false;
            UpdatePreview();
        }

        bool Apply()
        {
            // The same combination can only do one thing
            var used = new Dictionary<string, string>();
            var assigned = new List<KeyValuePair<Hotkey, string>>
            {
                new KeyValuePair<Hotkey, string>(hotkeyBox.Value, "opening the device list"),
                new KeyValuePair<Hotkey, string>(nextHotkeyBox.Value, "switching to the next device"),
                new KeyValuePair<Hotkey, string>(micHotkeyBox.Value, "muting the microphone"),
            };
            if (chkPushToTalk.Checked) assigned.Add(new KeyValuePair<Hotkey, string>(pushToTalkBox.Value, "push-to-talk"));
            foreach (var item in deviceItems)
                assigned.Add(new KeyValuePair<Hotkey, string>(item.Hotkey, item.CustomName.Length > 0 ? item.CustomName : item.Device.FullName));
            foreach (var profile in profiles)
                assigned.Add(new KeyValuePair<Hotkey, string>(profile.Hotkey, "the profile " + profile.Name));
            if (chkPushToTalk.Checked && pushToTalkBox.Value.IsEmpty)
            {
                MessageBox.Show(this, "Choose the key to hold for push-to-talk, or turn push-to-talk off.", "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var profile in profiles)
            {
                if (profile.Name.Length == 0 || !names.Add(profile.Name))
                {
                    pageHeader.SelectedIndex = 2;
                    lbProfiles.SelectedItem = profile;
                    MessageBox.Show(this, profile.Name.Length == 0 ? "Each profile needs a name." : "There are two profiles called " + profile.Name + ".",
                        "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            foreach (var pair in assigned)
            {
                if (pair.Key.IsEmpty) continue;
                string key = pair.Key.ToString(), first;
                if (used.TryGetValue(key, out first))
                {
                    MessageBox.Show(this, key + " is set for both " + first + " and " + pair.Value + ". Choose a different shortcut for one of them.",
                        "SoundPicker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                used[key] = pair.Value;
            }

            settings.Position = rbCursor.Checked ? PositionMode.NearCursor
                : rbCorner.Checked ? PositionMode.ScreenCorner
                : rbFixed.Checked ? PositionMode.Fixed
                : PositionMode.NearTray;
            settings.Corner = (Corner)Math.Max(0, cbCorner.SelectedIndex);
            settings.OffsetX = (int)nOffsetX.Value;
            settings.OffsetY = (int)nOffsetY.Value;
            settings.FixedX = (int)nFixedX.Value;
            settings.FixedY = (int)nFixedY.Value;
            CopyAppearance(settings);

            // Devices not listed right now (e.g. long disconnected) keep what they had
            var listedIds = new List<string>();
            foreach (var item in deviceItems)
            {
                string id = item.Device.Id;
                listedIds.Add(id);
                if (item.Shown) settings.Hidden.Remove(id);
                else settings.Hidden.Add(id);
                if (item.ConnectVolume >= 0) settings.ConnectVolumes[id] = item.ConnectVolume;
                else settings.ConnectVolumes.Remove(id);
                if (item.CustomName.Length > 0) settings.Names[id] = item.CustomName;
                else settings.Names.Remove(id);
                if (item.Hotkey.IsEmpty) settings.DeviceHotkeys.Remove(id);
                else settings.DeviceHotkeys[id] = item.Hotkey;
                if (item.AutoSwitch) settings.AutoSwitch.Add(id);
                else settings.AutoSwitch.Remove(id);
                if (item.Limit < 100) settings.Limits[id] = item.Limit;
                else settings.Limits.Remove(id);
            }
            // One of those gives up its shortcut when something else has it now; otherwise the key could still go to it
            foreach (string id in settings.DeviceHotkeys.Where(pair => used.ContainsKey(pair.Value.ToString()) && !listedIds.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                                                        .Select(pair => pair.Key).ToList())
                settings.DeviceHotkeys.Remove(id);
            var order = new List<string>(listedIds);
            order.AddRange(settings.Order.Where(id => !listedIds.Contains(id, StringComparer.OrdinalIgnoreCase)));
            settings.Order.Clear();
            settings.Order.AddRange(order);
            settings.ShowRecording = chkRecording.Checked;
            settings.FallbackSwitch = chkFallback.Checked;
            settings.ShowAllDevices = chkShowAllDevices.Checked;
            settings.ShowBluetoothToConnect = chkBluetoothToConnect.Checked;

            settings.Hotkey = hotkeyBox.Value;
            settings.NextHotkey = nextHotkeyBox.Value;
            settings.MicMuteHotkey = micHotkeyBox.Value;
            settings.ShowOsd = chkOsd.Checked;
            settings.ShowMicIcon = chkMicIcon.Checked;
            settings.PushToTalk = chkPushToTalk.Checked;
            settings.PushToTalkHotkey = pushToTalkBox.Value;
            settings.MuteOnLock = chkMuteOnLock.Checked;
            settings.MuteMicOnLock = chkMuteMicOnLock.Checked;
            settings.RememberApps = chkRememberApps.Checked;
            settings.ScrollNames = chkScrollNames.Checked;
            settings.LowerDuringCalls = chkLower.Checked;
            settings.LowerTo = (int)nLowerTo.Value;
            settings.CallApps = txtCallApps.Text.Replace("\r", " ").Replace("\n", " ").Trim();
            settings.AlsoPlayOn = ((Choice)cbAlsoPlay.SelectedItem).Id;
            settings.AlsoPlayDelay = (int)nAlsoPlayDelay.Value;
            settings.CheckUpdates = chkUpdates.Checked;
            settings.Profiles.Clear();
            // Copies, so edits after Apply stay in the dialog until the next Apply or OK
            settings.Profiles.AddRange(profiles.Select(p => p.Clone()));
            settings.AppRules.Clear();
            settings.AppRules.AddRange(rules.Where(r => settings.FindProfile(r.ProfileName) != null)
                                            .Select(r => new AppRule { Exe = r.Exe, ProfileName = r.ProfileName }));
            settings.Schedules.Clear();
            settings.Schedules.AddRange(schedules.Where(r => settings.FindProfile(r.ProfileName) != null)
                                                 .Select(r => new ScheduleRule { Minutes = r.Minutes, ProfileName = r.ProfileName }));

            settings.ClickSetsCommunication = chkCommunication.Checked;
            settings.CloseAfterChoosing = chkClose.Checked;
            settings.WheelVolume = chkWheel.Checked;
            settings.TrayIcon = (TrayIconStyle)Math.Max(0, cbTrayIcon.SelectedIndex);
            settings.VolumeStep = (int)nStep.Value;
            settings.MiddleClickMute = chkMiddle.Checked;
            try { Startup.Set(chkStartup.Checked); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not change the Start with Windows setting.\n\n" + ex.Message, "SoundPicker",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return true;
        }

        // The radio buttons sit in different panels, so WinForms doesn't group them by itself
        void OnPositionChanged(object sender, EventArgs e)
        {
            var checkedButton = (RadioButton)sender;
            if (!checkedButton.Checked) return;
            foreach (var rb in PositionButtons)
                if (rb != checkedButton) rb.Checked = false;
            UpdateEnabled();
        }

        void UpdateEnabled()
        {
            cbCorner.Enabled = nOffsetX.Enabled = nOffsetY.Enabled = rbCorner.Checked;
            nFixedX.Enabled = nFixedY.Enabled = rbFixed.Checked;
        }

        static void SetValue(NumericUpDown control, int value)
        {
            control.Value = Math.Max(control.Minimum, Math.Min(control.Maximum, value));
        }

        static RadioButton Radio(string text)
        {
            return new RadioButton { Text = text, AutoSize = true, Margin = new Padding(14, 4, 3, 2) };
        }

        static CheckBox Check(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, Margin = new Padding(14, 3, 3, 3) };
        }

        static CheckBox InlineCheck(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, Margin = new Padding(10, 5, 0, 0) };
        }

        static ComboBox Combo(int width)
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Margin = new Padding(3, 2, 3, 2) };
        }

        static NumericUpDown Number(int min, int max)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Width = 64, Margin = new Padding(3, 2, 3, 2) };
        }

        static Button SmallButton(string text)
        {
            return new FluentButton { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 0), Margin = new Padding(3, 1, 3, 3) };
        }

        static Button DialogButton(string text)
        {
            return new FluentButton { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(100, 0), Margin = new Padding(8, 0, 0, 0) };
        }

        // Buttons stacked beside a list, all as wide as the widest
        static FlowLayoutPanel ButtonColumn(params Button[] buttons)
        {
            var column = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(8, 4, 0, 0),
            };
            foreach (var button in buttons)
            {
                button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                button.Margin = new Padding(0, 0, 0, 6);
                column.Controls.Add(button);
            }
            return column;
        }

        static Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
        }

        static Label Caption(string text, int width)
        {
            var label = Caption(text);
            label.MinimumSize = new Size(width, 0);
            return label;
        }

        static Label Heading(string text)
        {
            return new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(0, 10, 3, 2) };
        }

        static Label Note(string text)
        {
            return new Label { Text = text, AutoSize = true, MaximumSize = new Size(560, 0), Tag = Fluent.SubTextTag, Margin = new Padding(14, 4, 3, 2) };
        }

        static FlowLayoutPanel Line(params Control[] controls)
        {
            var line = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
            // A list and the buttons beside it line up at the top; other lines centre their controls on one line
            bool list = controls.Any(c => c is ListBox);
            foreach (var control in controls)
            {
                bool first = line.Controls.Count == 0;
                if (list)
                {
                    if (control is Button) control.Margin = new Padding(8, 4, 3, 0);
                }
                else
                {
                    // The first control keeps its own indent, the rest sit tight next to it
                    control.Anchor = AnchorStyles.Left;
                    control.Margin = new Padding(first ? 14 : control.Margin.Left, 3, control.Margin.Right, 3);
                }
                line.Controls.Add(control);
            }
            return line;
        }
    }

    // A checked list where only the box ticks an entry; a click on the text just selects it. The space bar still ticks.
    class BoxOnlyCheckedListBox : CheckedListBox
    {
        const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203;
        bool clickBesideBox;

        // The tick comes with the selection change the list box sends while it handles the click,
        // so where the button went down counts until it is released
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK)
                clickBesideBox = (short)((long)m.LParam & 0xFFFF) > ItemHeight + 2;
            base.WndProc(ref m);
            if (m.Msg == WM_LBUTTONUP) clickBesideBox = false;
        }

        // Not raising ItemCheck either, so a click on the text doesn't count as a change
        protected override void OnItemCheck(ItemCheckEventArgs ice)
        {
            if (clickBesideBox) { ice.NewValue = ice.CurrentValue; return; }
            base.OnItemCheck(ice);
        }
    }

    // The green dot that marks what is new in this version
    class NewDot : Control
    {
        static Bitmap image;

        public NewDot()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Size = new Size(12, 12);
            Margin = new Padding(4, 0, 3, 0);
            AccessibleName = "New";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Fluent.Card);
            float size = Math.Min(Width, Height) * 0.66f;
            Draw(e.Graphics, new RectangleF((Width - size) / 2, (Height - size) / 2, size, size), Fluent.Dark);
        }

        public static void Draw(Graphics g, RectangleF place, bool dark)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(dark ? Color.FromArgb(0x6C, 0xCB, 0x5F) : Color.FromArgb(0x10, 0x9C, 0x10))) g.FillEllipse(brush, place);
            g.SmoothingMode = mode;
        }

        // For the popup's menus, which are light
        public static Bitmap Image
        {
            get
            {
                if (image != null) return image;
                image = new Bitmap(16, 16);
                using (var g = Graphics.FromImage(image)) Draw(g, new RectangleF(4, 4, 8, 8), false);
                return image;
            }
        }
    }

    // Colours and shapes of the Windows 11 light theme, for the settings dialogs
    static class Fluent
    {
        public const string SubTextTag = "subtext";   // labels drawn in the secondary text colour
        public static bool Dark, HighContrast;
        public static string Force;   // "light" or "dark" for --render-settings; null follows Windows
        public static Color Window, Card, CardBorder, Text, SubText, Disabled, Input;
        public static Color ButtonFill, ButtonHover, ButtonPressed, ButtonBorder, ButtonBorderBottom, Accent, AccentText;

        static Fluent() { Refresh(); }

        // Light or dark like Windows apps (Settings > Personalization > Colors), or the high-contrast theme's own colours.
        // The accent is the shade Windows uses for that background; Windows blue when there is none.
        public static void Refresh()
        {
            HighContrast = Force == null && SystemInformation.HighContrast;
            Dark = Force == "dark";
            if (!HighContrast && Force == null)
                try
                {
                    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    {
                        object value = key == null ? null : key.GetValue("AppsUseLightTheme");
                        Dark = value is int && (int)value == 0;
                    }
                }
                catch (Exception) { }
            if (HighContrast)
            {
                Window = Card = Input = SystemColors.Window;
                CardBorder = Text = SubText = SystemColors.WindowText;
                Disabled = SystemColors.GrayText;
                ButtonFill = ButtonPressed = SystemColors.ButtonFace;
                ButtonHover = SystemColors.Highlight;
                ButtonBorder = ButtonBorderBottom = SystemColors.ControlText;
                Accent = SystemColors.Highlight;
                AccentText = SystemColors.HighlightText;
                return;
            }
            if (Dark)
            {
                Window = C(0x202020); Card = C(0x2B2B2B); CardBorder = C(0x3A3A3A); Input = C(0x1F1F1F);
                Text = C(0xFFFFFF); SubText = C(0xC5C5C5); Disabled = C(0x7A7A7A);
                ButtonFill = C(0x373737); ButtonHover = C(0x3D3D3D); ButtonPressed = C(0x323232); ButtonBorder = C(0x454545); ButtonBorderBottom = C(0x3A3A3A);
                Accent = Palette.WindowsAccent(false) ?? C(0x60CDFF);
                AccentText = Color.Black;
            }
            else
            {
                Window = C(0xF3F3F3); Card = C(0xFFFFFF); CardBorder = C(0xE5E5E5); Input = C(0xFFFFFF);
                Text = C(0x1B1B1B); SubText = C(0x5D5D5D); Disabled = C(0xA0A0A0);
                ButtonFill = C(0xFDFDFD); ButtonHover = C(0xF6F6F6); ButtonPressed = C(0xF5F5F5); ButtonBorder = C(0xE0E0E0); ButtonBorderBottom = C(0xC4C4C4);
                Accent = Palette.WindowsAccent(true) ?? C(0x005FB8);
                AccentText = Color.White;
            }
        }

        static Color C(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        // Colours a dialog and everything in it; in dark mode also its title bar, lists and scroll bars
        public static void Apply(Form form)
        {
            form.BackColor = Window;
            form.ForeColor = Text;
            ApplyTo(form);
            if (!Dark) return;
            if (form.IsHandleCreated) DarkTitleBar(form);
            else form.HandleCreated += delegate { DarkTitleBar(form); };
        }

        static void ApplyTo(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is Card) c.BackColor = Card;
                else if (c is TextBox || c is ListBox || c is ComboBox || c is NumericUpDown)
                {
                    c.BackColor = Input;
                    c.ForeColor = Text;
                    if (Dark)
                    {
                        // The sunken 3D border is drawn white on dark; a single line suits it
                        if (c is TextBox) ((TextBox)c).BorderStyle = BorderStyle.FixedSingle;
                        if (c is ListBox) ((ListBox)c).BorderStyle = BorderStyle.FixedSingle;
                        string theme = c is ComboBox ? "DarkMode_CFD" : "DarkMode_Explorer";
                        if (c.IsHandleCreated) NativeMethods.SetWindowTheme(c.Handle, theme, null);
                        else c.HandleCreated += delegate { NativeMethods.SetWindowTheme(c.Handle, theme, null); };
                    }
                }
                else if (c is Label && (c.Tag as string) == SubTextTag) c.ForeColor = SubText;
                ApplyTo(c);
            }
        }

        static void DarkTitleBar(Form form)
        {
            try
            {
                int on = 1;
                NativeMethods.DwmSetWindowAttribute(form.Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
            }
            catch (Exception) { }
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color Mix(Color a, Color b, float amountOfB)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * amountOfB), (int)(a.G + (b.G - a.G) * amountOfB), (int)(a.B + (b.B - a.B) * amountOfB));
        }
    }

    // A flat button with rounded corners: light grey with a thin border, accent-coloured for the main action (Primary),
    // or text only until the mouse is over it (Subtle)
    class FluentButton : Button
    {
        bool hover, pressed;
        public bool Primary, Subtle;

        public FluentButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        // About 32 px high at 100 %, with room on both sides of the text
        public override Size GetPreferredSize(Size proposedSize)
        {
            int unit = Font.Height;
            var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return new Size(Math.Max(MinimumSize.Width, text.Width + 2 * unit), Math.Max(MinimumSize.Height, (int)Math.Round(unit * 1.9)));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { hover = pressed = false; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float scale = g.DpiX / 96f;
            Color back = Parent != null ? Parent.BackColor : Fluent.Window;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color fill, border, borderBottom, text;
            Color shade = Fluent.Dark ? Color.White : Color.Black;
            if (Fluent.HighContrast)
            {
                bool lit = Enabled && (hover || pressed || Primary && !Subtle);
                fill = lit ? SystemColors.Highlight : Subtle ? back : SystemColors.ButtonFace;
                border = borderBottom = Subtle && !lit ? back : Enabled ? SystemColors.ControlText : SystemColors.GrayText;
                text = !Enabled ? SystemColors.GrayText : lit ? SystemColors.HighlightText : Subtle ? SystemColors.HotTrack : SystemColors.ControlText;
            }
            else if (Primary && Enabled)
            {
                fill = pressed ? Fluent.Mix(Fluent.Accent, back, 0.2f) : hover ? Fluent.Mix(Fluent.Accent, back, 0.1f) : Fluent.Accent;
                border = borderBottom = fill;
                text = pressed ? Fluent.Mix(Fluent.AccentText, fill, 0.15f) : Fluent.AccentText;
            }
            else if (Subtle)
            {
                fill = !Enabled ? back : pressed ? Fluent.Mix(back, shade, 0.06f) : hover ? Fluent.Mix(back, shade, 0.04f) : back;
                border = borderBottom = fill;
                text = Enabled ? Fluent.Accent : Fluent.Disabled;
            }
            else
            {
                fill = !Enabled ? Fluent.Mix(Fluent.ButtonPressed, back, 0.5f) : pressed ? Fluent.ButtonPressed : hover ? Fluent.ButtonHover : Fluent.ButtonFill;
                border = Enabled ? Fluent.ButtonBorder : Fluent.CardBorder;
                borderBottom = Enabled && !pressed ? Fluent.ButtonBorderBottom : border;
                text = !Enabled ? Fluent.Disabled : pressed ? Fluent.SubText : Fluent.Text;
            }

            var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var shape = Fluent.Round(rect, 4 * scale))
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, shape);
                using (var brush = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), border, borderBottom, 90f))
                {
                    // The darker edge only along the bottom, as Windows draws it
                    brush.Blend = new Blend { Positions = new[] { 0f, 0.85f, 1f }, Factors = new[] { 0f, 0f, 1f } };
                    using (var pen = new Pen(brush, 1f)) g.DrawPath(pen, shape);
                }
            }
            if (Focused && ShowFocusCues)
            {
                float inset = 1.5f * scale;
                using (var ring = Fluent.Round(new RectangleF(inset, inset, Width - 2 * inset - 1, Height - 2 * inset - 1), 3 * scale))
                using (var pen = new Pen(Primary && Enabled && !Fluent.HighContrast ? Fluent.AccentText : Fluent.Text, 1.5f * scale))
                    g.DrawPath(pen, ring);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    // A white panel with rounded corners on the grey window background. Its padding keeps the children inside the corners.
    class Card : Panel
    {
        public Card()
        {
            BackColor = Color.White;
            Padding = new Padding(4);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        // Scrolling moves what is drawn; the border and the corners have to stay
        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); if (VScroll) Invalidate(); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Fluent.Window);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = Fluent.Round(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 8 * g.DpiX / 96f))
            using (var brush = new SolidBrush(BackColor))
            using (var pen = new Pen(Fluent.CardBorder))
            {
                g.FillPath(brush, shape);
                g.DrawPath(pen, shape);
            }
        }
    }

    // The page names of the settings dialog, Windows 11 style: the chosen one in semibold with a short accent bar under it
    class PageHeader : Control
    {
        readonly List<string> items = new List<string>();
        readonly HashSet<int> marked = new HashSet<int>();   // pages with something new, shown with a green dot
        int selected, hover = -1;
        bool keyboardFocus;   // the focus ring shows only once the keyboard is used here, not when the dialog opens
        Font bold;
        public event EventHandler SelectedIndexChanged;

        public PageHeader()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.PageTabList;
        }

        public void Add(string title) { items.Add(title); Invalidate(); }

        public void MarkNew(int index) { marked.Add(index); Invalidate(); }

        public void ClearNew() { marked.Clear(); Invalidate(); }

        public bool HasNew { get { return marked.Count > 0; } }

        public int SelectedIndex
        {
            get { return selected; }
            set
            {
                value = Math.Max(0, Math.Min(items.Count - 1, value));
                if (value == selected) return;
                selected = value;
                AccessibleName = items[selected];
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public int PreferredHeight { get { return (int)Math.Round(Font.Height * 2.4); } }

        Font Bold { get { if (bold == null) bold = new Font("Segoe UI Semibold", Font.Size); return bold; } }

        protected override void OnFontChanged(EventArgs e)
        {
            if (bold != null) { bold.Dispose(); bold = null; }
            base.OnFontChanged(e);
        }

        // Each name measured in semibold, so the names don't shift when another one is chosen
        Rectangle[] ItemRects()
        {
            var rects = new Rectangle[items.Count];
            int pad = Font.Height * 5 / 8, gap = Font.Height / 4, x = 0;
            for (int i = 0; i < items.Count; i++)
            {
                int w = TextRenderer.MeasureText(items[i], Bold, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + 2 * pad;
                rects[i] = new Rectangle(x, 1, w, Height - 2);
                x += w + gap;
            }
            return rects;
        }

        int HitTest(Point point)
        {
            var rects = ItemRects();
            for (int i = 0; i < rects.Length; i++) if (rects[i].Contains(point)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int index = HitTest(e.Location);
            if (index != hover) { hover = index; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int index = HitTest(e.Location);
            if (e.Button == MouseButtons.Left && index >= 0) SelectedIndex = index;
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Home || keyData == Keys.End || base.IsInputKey(keyData);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (!keyboardFocus) { keyboardFocus = true; Invalidate(); }
            base.OnKeyUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            keyboardFocus = true;
            if (e.KeyCode == Keys.Left) SelectedIndex = selected - 1;
            else if (e.KeyCode == Keys.Right) SelectedIndex = selected + 1;
            else if (e.KeyCode == Keys.Home) SelectedIndex = 0;
            else if (e.KeyCode == Keys.End) SelectedIndex = items.Count - 1;
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { keyboardFocus = false; Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float scale = g.DpiX / 96f;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rects = ItemRects();
            int barSpace = (int)Math.Round(6 * scale);
            for (int i = 0; i < rects.Length; i++)
            {
                var r = rects[i];
                if (i == hover && i != selected)
                    using (var shape = Fluent.Round(r, 4 * scale))
                    using (var brush = new SolidBrush(Fluent.Mix(BackColor, Fluent.Text, 0.06f)))
                        g.FillPath(brush, shape);
                var textArea = new Rectangle(r.X, r.Y, r.Width, r.Height - barSpace);
                TextRenderer.DrawText(g, items[i], i == selected ? Bold : Font, textArea, i == selected || i == hover ? Fluent.Text : Fluent.SubText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                if (marked.Contains(i)) NewDot.Draw(g, new RectangleF(r.Right - 10 * scale, r.Y + 5 * scale, 6 * scale, 6 * scale), Fluent.Dark);
                if (i == selected)
                {
                    float w = 18 * scale, h = 3 * scale;
                    using (var bar = Fluent.Round(new RectangleF(r.X + (r.Width - w) / 2, r.Bottom - barSpace + (barSpace - h) / 2 - scale, w, h), h / 2))
                    using (var brush = new SolidBrush(Fluent.Accent))
                        g.FillPath(brush, bar);
                    if (Focused && keyboardFocus)
                        using (var ring = Fluent.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 4 * scale))
                        using (var pen = new Pen(Fluent.Text, 1.5f * scale))
                            g.DrawPath(pen, ring);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && bold != null) { bold.Dispose(); bold = null; }
            base.Dispose(disposing);
        }
    }

    // The chosen tray icon on a piece of taskbar, at the size Windows shows it: at 62 % and muted
    class TrayIconPreview : Control
    {
        TrayIconStyle style;
        public string DeviceIcon;
        public Icon AppIcon;

        public TrayIconPreview()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public TrayIconStyle Style { set { style = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            bool light = Palette.Current(null, false).Light;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = Fluent.Round(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 4 * g.DpiX / 96f))
            using (var brush = new SolidBrush(light ? Color.FromArgb(0xEE, 0xEE, 0xEE) : Color.FromArgb(0x1C, 0x1C, 0x1C)))
            using (var pen = new Pen(Fluent.CardBorder))
            {
                g.FillPath(brush, shape);
                g.DrawPath(pen, shape);
            }
            int size = SystemInformation.SmallIconSize.Width;
            for (int i = 0; i < 2; i++)
                using (var image = TrayIconPainter.Draw(style, DeviceIcon, 0.62f, i == 1, size, light, AppIcon))
                    g.DrawImageUnscaled(image, Width * (1 + 2 * i) / 4 - size / 2, (Height - size) / 2);
        }
    }

    // The popup preview of the settings dialog, over a wallpaper-like background so the opacity shows
    class PopupPreview : Control
    {
        Bitmap image;
        int opacity = 100;

        public PopupPreview()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public int Opacity
        {
            set
            {
                if (value == opacity) return;
                opacity = value;
                Invalidate();
            }
        }

        // Takes over the bitmap
        public void SetImage(Bitmap popup)
        {
            if (image != null) image.Dispose();
            image = popup;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var area = ClientRectangle;
            if (area.Width <= 0 || area.Height <= 0) return;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = Fluent.Round(new RectangleF(0, 0, area.Width, area.Height), 8 * g.DpiX / 96f))
            {
                using (var brush = new LinearGradientBrush(area, Color.FromArgb(0x1F, 0x4E, 0x79), Color.FromArgb(0xB0, 0x5A, 0x7A), 60f))
                    g.FillPath(brush, shape);
                g.SetClip(shape);
            }
            using (var brush = new SolidBrush(Color.FromArgb(50, 255, 255, 255)))
            {
                g.FillEllipse(brush, area.Width * 0.45f, area.Height * 0.04f, area.Width * 0.8f, area.Width * 0.8f);
                g.FillEllipse(brush, -area.Width * 0.3f, area.Height * 0.55f, area.Width * 0.75f, area.Width * 0.75f);
            }
            g.SmoothingMode = SmoothingMode.None;
            if (image == null) return;

            // Shown at its real size; scaled down only if it doesn't fit
            int margin = (int)Math.Round(12 * g.DpiX / 96f);
            float fit = Math.Min(1f, Math.Min((area.Width - 2 * margin) / (float)image.Width, (area.Height - 2 * margin) / (float)image.Height));
            int w = (int)(image.Width * fit), h = (int)(image.Height * fit);
            var dest = new Rectangle((area.Width - w) / 2, Math.Max(margin, (area.Height - h) / 2), w, h);
            using (var brush = new SolidBrush(Color.FromArgb(opacity * 60 / 100, 0, 0, 0)))
                g.FillRectangle(brush, dest.X + 2, dest.Y + 3, w, h);
            using (var attributes = new ImageAttributes())
            {
                attributes.SetColorMatrix(new ColorMatrix { Matrix33 = opacity / 100f });
                g.InterpolationMode = fit < 1f ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(image, dest, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && image != null) { image.Dispose(); image = null; }
            base.Dispose(disposing);
        }
    }

    // Left/right balance of a stereo device, applied while the slider moves
    class BalanceForm : Form
    {
        readonly TrackBar slider = new TrackBar { Minimum = -100, Maximum = 100, TickFrequency = 25, SmallChange = 5, LargeChange = 20, AutoSize = false, Width = 300, Height = 34 };
        readonly Label value = new Label { AutoSize = true, Margin = new Padding(14, 0, 14, 4) };

        public BalanceForm(DeviceAudio audio, string name, Icon icon)
        {
            SuspendLayout();
            Text = "Balance – " + name;
            if (icon != null) Icon = icon;
            Font = new Font("Segoe UI", 9f);
            Fluent.Refresh();
            BackColor = Fluent.Window;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 10, 0, 10) };
            var ends = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(14, 0, 14, 0), Width = 300 };
            ends.Controls.Add(new Label { Text = "Left", AutoSize = true, Anchor = AnchorStyles.Left });
            ends.Controls.Add(new Label { Text = "Right", AutoSize = true, Anchor = AnchorStyles.Right });
            ends.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            ends.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            slider.Margin = new Padding(14, 0, 14, 0);
            layout.Controls.Add(ends);
            layout.Controls.Add(slider);
            layout.Controls.Add(value);
            var center = new FluentButton { Text = "Centre", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 0) };
            var close = new FluentButton { Text = "Close", Primary = true, DialogResult = DialogResult.OK, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 0) };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 4, 10, 0) };
            buttons.Controls.Add(close);
            buttons.Controls.Add(center);
            layout.Controls.Add(buttons);
            Controls.Add(layout);
            AcceptButton = close;
            CancelButton = close;

            slider.Value = (int)Math.Round(audio.Balance * 100);
            ShowValue(audio);
            slider.ValueChanged += delegate
            {
                try { audio.Balance = slider.Value / 100f; } catch (Exception) { }
                ShowValue(audio);
            };
            center.Click += delegate { slider.Value = 0; };
            Shown += delegate { Activate(); slider.Focus(); };

            Fluent.Apply(this);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
        }

        void ShowValue(DeviceAudio audio)
        {
            int b = slider.Value;
            value.Text = "Left " + (b > 0 ? 100 - b : 100) + " %   ·   Right " + (b < 0 ? 100 + b : 100) + " %   of the volume";
        }
    }

    // Asks for a new name for one device; an empty name brings back the Windows name
    class RenameForm : Form
    {
        readonly TextBox box = new TextBox { Width = 300, Margin = new Padding(14, 4, 14, 4) };

        public RenameForm(AudioDevice device, string current, Icon icon)
        {
            SuspendLayout();
            Text = "Rename device";
            if (icon != null) Icon = icon;
            Font = new Font("Segoe UI", 9f);
            Fluent.Refresh();
            BackColor = Fluent.Window;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 10, 0, 10) };
            layout.Controls.Add(new Label { Text = "Name shown for " + device.FullName + ":", AutoSize = true, MaximumSize = new Size(320, 0), Margin = new Padding(14, 0, 14, 2) });
            box.Text = current;
            layout.Controls.Add(box);
            layout.Controls.Add(new Label { Text = "Leave it empty to use the Windows name (" + device.Name + ").", AutoSize = true, MaximumSize = new Size(320, 0),
                                            Tag = Fluent.SubTextTag, Margin = new Padding(14, 0, 14, 6) });
            var ok = new FluentButton { Text = "OK", Primary = true, DialogResult = DialogResult.OK, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 0) };
            var cancel = new FluentButton { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(96, 0) };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 4, 10, 0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            layout.Controls.Add(buttons);
            Controls.Add(layout);
            AcceptButton = ok;
            CancelButton = cancel;
            Shown += delegate { Activate(); box.Focus(); box.SelectAll(); };

            Fluent.Apply(this);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
        }

        public string Value { get { return box.Text.Trim(); } }
    }
}
