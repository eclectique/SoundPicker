using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SoundPicker
{
    enum PositionMode { NearTray, NearCursor, ScreenCorner, Fixed }

    enum Corner { BottomRight, BottomLeft, TopRight, TopLeft, Center }

    enum TextSize { Small, Normal, Large }

    // What the tray icon shows: the default playback device's own icon (the original look), a speaker with the
    // level like Windows' volume icon, the volume as a number, or SoundPicker's icon
    enum TrayIconStyle { Device, Speaker, Number, App }

    // A set of devices and levels applied together, e.g. "Calls" or "Music"
    class Profile
    {
        public string Name = "";
        public string PlaybackId, RecordingId;                  // null = leave as it is
        public int PlaybackVolume = -1, RecordingVolume = -1;   // -1 = leave as it is
        public bool? MicMuted;                                  // null = leave as it is
        public Hotkey Hotkey = Hotkey.None;

        public Profile Clone() { return (Profile)MemberwiseClone(); }

        // Name|playback id|recording id|playback %|recording %|mic|shortcut
        public override string ToString()
        {
            return string.Join("|", Name.Replace("|", "/"), PlaybackId ?? "", RecordingId ?? "", PlaybackVolume, RecordingVolume,
                MicMuted == null ? "" : MicMuted.Value ? "muted" : "on", Hotkey.IsEmpty ? "" : Hotkey.ToString());
        }

        public static Profile Parse(string text)
        {
            var parts = text.Split('|');
            if (parts.Length < 7 || parts[0].Trim().Length == 0) return null;
            int playback, recording;
            return new Profile
            {
                Name = parts[0].Trim(),
                PlaybackId = parts[1].Trim().Length > 0 ? parts[1].Trim() : null,
                RecordingId = parts[2].Trim().Length > 0 ? parts[2].Trim() : null,
                PlaybackVolume = int.TryParse(parts[3], out playback) ? Math.Max(-1, Math.Min(100, playback)) : -1,
                RecordingVolume = int.TryParse(parts[4], out recording) ? Math.Max(-1, Math.Min(100, recording)) : -1,
                MicMuted = parts[5] == "muted" ? true : parts[5] == "on" ? (bool?)false : null,
                Hotkey = Hotkey.Parse(parts[6]),
            };
        }
    }

    // While Exe is running, the profile called ProfileName is in use
    class AppRule
    {
        public string Exe = "", ProfileName = "";

        public override string ToString() { return Exe + "   uses   " + ProfileName; }

        // "Zoom.exe", "zoom" and a full path to Zoom.exe all mean zoom.exe; "" when it can't be a file name
        public static string Normalize(string exe)
        {
            exe = (exe ?? "").Trim().Trim('"');
            exe = exe.Substring(exe.LastIndexOfAny(new[] { '\\', '/' }) + 1).Trim().ToLowerInvariant();
            if (exe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "";
            return exe.Length == 0 || exe.EndsWith(".exe") ? exe : exe + ".exe";
        }
    }

    // Every day at Minutes after midnight, the profile called ProfileName is applied
    class ScheduleRule
    {
        public int Minutes;
        public string ProfileName = "";

        public string TimeText { get { return (Minutes / 60).ToString("00") + ":" + (Minutes % 60).ToString("00"); } }

        // The rule whose time came after last and up to now; with several, the latest, since that one should be in force
        public static ScheduleRule Due(IEnumerable<ScheduleRule> rules, DateTime last, DateTime now)
        {
            ScheduleRule due = null;
            DateTime dueAt = DateTime.MinValue;
            foreach (var rule in rules)
            {
                var at = now.Date.AddMinutes(rule.Minutes);
                if (at > now) at = at.AddDays(-1);
                if (at > last && at >= dueAt) { due = rule; dueAt = at; }
            }
            return due;
        }

        // "22:00", "7:30", "730"; -1 when it isn't a time
        public static int ParseTime(string text)
        {
            text = (text ?? "").Trim().Replace('.', ':');
            int hours, minutes = 0;
            int colon = text.IndexOf(':');
            if (colon >= 0)
            {
                if (!int.TryParse(text.Substring(0, colon), out hours) || !int.TryParse(text.Substring(colon + 1), out minutes)) return -1;
            }
            else if (!int.TryParse(text, out hours)) return -1;
            else if (text.Length > 2) { minutes = hours % 100; hours /= 100; }
            return hours >= 0 && hours < 24 && minutes >= 0 && minutes < 60 ? hours * 60 + minutes : -1;
        }
    }

    class AppSettings
    {
        public PositionMode Position = PositionMode.NearTray;
        public Corner Corner = Corner.BottomRight;
        public int OffsetX = 12, OffsetY = 12;
        public int FixedX = 200, FixedY = 200;
        public int Opacity = 100;
        public TextSize TextSize = TextSize.Normal;
        public bool Compact;
        public bool ShowHeader = true;
        public TrayIconStyle TrayIcon = TrayIconStyle.Device;
        public int PopupWidth;   // 0 = as wide as the names need
        public int SettingsWidth, SettingsHeight;   // the settings window at 100 % scaling; 0 = its smallest size
        public bool UseAccentColor;
        public bool ShowVolume = true;
        public bool ShowMeters = true;
        public bool ShowFormat = true;
        public bool ShowRecording = true;
        public bool ClickSetsCommunication = true;
        public bool CloseAfterChoosing = true;
        public bool WheelVolume = true;
        public bool MiddleClickMute = true;
        public int VolumeStep = 2;
        public bool ShowOsd = true;
        public bool FallbackSwitch;
        public bool ShowApps = true;
        public bool ShowMicIcon;
        public bool PushToTalk;
        public Hotkey PushToTalkHotkey = Hotkey.None;
        public bool MuteOnLock, MuteMicOnLock;
        // Alt+Space opens the list on a new install; a saved file keeps whatever was chosen, including none
        public Hotkey Hotkey = new Hotkey(Hotkey.ModAlt, Keys.Space);
        public Hotkey NextHotkey = Hotkey.None;
        public Hotkey MicMuteHotkey = Hotkey.None;
        public readonly HashSet<string> Hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Hotkey> DeviceHotkeys = new Dictionary<string, Hotkey>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> AutoSwitch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Order = new List<string>();
        public readonly Dictionary<string, int> Limits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Profile> Profiles = new List<Profile>();
        public readonly List<AppRule> AppRules = new List<AppRule>();
        public readonly List<ScheduleRule> Schedules = new List<ScheduleRule>();
        public readonly Dictionary<string, int> ConnectVolumes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public bool ShowAllDevices;                 // the settings' device list also shows devices that aren't connected or are turned off
        public bool ShowBluetoothToConnect = true;  // the popup lists Bluetooth headsets that aren't connected, to connect them with a click
        // Programs: the volumes set in the popup come back when the program starts again; during a call the others are lowered
        public bool RememberApps = true, ScrollNames = true;
        public readonly List<AppVolume> AppVolumes = new List<AppVolume>();   // the one changed last at the end
        public bool LowerDuringCalls;
        public int LowerTo = 20;
        public const string DefaultCallApps = "ms-teams, teams, zoom, discord, slack, skype, whatsapp, telegram, signal, viber, webex, firefox, chrome, msedge, msedgewebview2, brave, opera";
        public string CallApps = DefaultCallApps;
        // Beta: a second playback device that plays the same as the default one, null = off
        public string AlsoPlayOn;
        public int AlsoPlayDelay;   // ms
        public bool CheckUpdates = true;
        public DateTime LastUpdateCheck = DateTime.MinValue;   // UTC
        public string UpdateNotified = "";                     // the newest version the user was told about
        public string DotsCleared = "";                        // the version whose green dots the user cleared
        public bool FirstRun;
        bool unreadable;   // there is a settings file, but it couldn't be read; saving keeps a copy of it

        static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SoundPicker", "settings.ini");

        // Whether what came with that version gets a green dot: only while it is the current one, until the user clears the dots
        public bool IsNew(string since) { return since == Program.Version && DotsCleared != Program.Version; }

        public static string Folder { get { return Path.GetDirectoryName(FilePath); } }

        // "zoom, ms-teams.exe" as exe names
        public List<string> CallAppList()
        {
            return CallApps.Split(',', ';').Select(AppRule.Normalize).Where(exe => exe.Length > 0).Distinct().ToList();
        }

        public AppVolume FindAppVolume(string deviceId, string exe)
        {
            return AppVolumes.FirstOrDefault(v => v.DeviceId == deviceId && v.Exe == exe);
        }

        public void RememberApp(AppVolume level)
        {
            AppVolumes.RemoveAll(v => v.DeviceId == level.DeviceId && v.Exe == level.Exe);
            AppVolumes.Add(level);
        }

        // The name chosen in the settings, otherwise the one Windows uses
        public string NameOf(AudioDevice d)
        {
            string name;
            return Names.TryGetValue(d.Id, out name) && name.Length > 0 ? name : d.Name;
        }

        // The highest volume allowed for a device, 0..1
        public float LimitOf(string id)
        {
            int limit;
            return id != null && Limits.TryGetValue(id, out limit) ? Math.Max(1, Math.Min(100, limit)) / 100f : 1f;
        }

        public Profile FindProfile(string name)
        {
            return Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));
        }

        // Playback first, then recording; within each, the user's order, then the rest as Windows lists them
        public List<AudioDevice> Sort(IEnumerable<AudioDevice> devices)
        {
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Order.Count; i++) if (!index.ContainsKey(Order[i])) index[Order[i]] = i;
            return devices.OrderBy(d => d.Flow).ThenBy(d =>
            {
                int i;
                return index.TryGetValue(d.Id, out i) ? i : int.MaxValue;
            }).ToList();
        }

        // Puts these devices in this order, where the first of them used to be
        public void Reorder(List<string> ids)
        {
            var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            int at = Order.Count;
            for (int i = 0; i < Order.Count; i++) if (set.Contains(Order[i])) { at = i; break; }
            Order.RemoveAll(set.Contains);
            Order.InsertRange(Math.Min(at, Order.Count), ids);
        }

        // Another program (a backup, a virus scanner) can hold the file for a moment, so it is tried for up to a second
        public static AppSettings Load()
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (!File.Exists(FilePath)) return new AppSettings { FirstRun = true };
                    return Parse(File.ReadAllLines(FilePath, Encoding.UTF8));
                }
                catch (Exception) { if (attempt == 10) return new AppSettings { unreadable = true }; }
                System.Threading.Thread.Sleep(100);
            }
        }

        const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

        static AppSettings Parse(IEnumerable<string> fileLines)
        {
            var s = new AppSettings();
            foreach (string line in fileLines)
            {
                // A line that can't be read costs only itself
                try
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    string id, rest;
                    switch (key)
                    {
                        case "Position": s.Position = ParseEnum(value, s.Position); break;
                        case "Corner": s.Corner = ParseEnum(value, s.Corner); break;
                        case "OffsetX": s.OffsetX = ParseInt(value, s.OffsetX); break;
                        case "OffsetY": s.OffsetY = ParseInt(value, s.OffsetY); break;
                        case "FixedX": s.FixedX = ParseInt(value, s.FixedX); break;
                        case "FixedY": s.FixedY = ParseInt(value, s.FixedY); break;
                        case "Opacity": s.Opacity = Math.Max(20, Math.Min(100, ParseInt(value, s.Opacity))); break;
                        case "TextSize": s.TextSize = ParseEnum(value, s.TextSize); break;
                        case "Compact": s.Compact = ParseBool(value, s.Compact); break;
                        case "ShowHeader": s.ShowHeader = ParseBool(value, s.ShowHeader); break;
                        case "TrayIcon": s.TrayIcon = ParseEnum(value, s.TrayIcon); break;
                        case "PopupWidth": s.PopupWidth = Math.Max(0, Math.Min(1200, ParseInt(value, s.PopupWidth))); break;
                        case "SettingsWidth": s.SettingsWidth = Math.Max(0, ParseInt(value, s.SettingsWidth)); break;
                        case "SettingsHeight": s.SettingsHeight = Math.Max(0, ParseInt(value, s.SettingsHeight)); break;
                        case "UseAccentColor": s.UseAccentColor = ParseBool(value, s.UseAccentColor); break;
                        case "ShowVolume": s.ShowVolume = ParseBool(value, s.ShowVolume); break;
                        case "ShowMeters": s.ShowMeters = ParseBool(value, s.ShowMeters); break;
                        case "ShowFormat": s.ShowFormat = ParseBool(value, s.ShowFormat); break;
                        case "ShowRecording": s.ShowRecording = ParseBool(value, s.ShowRecording); break;
                        case "ClickSetsCommunication": s.ClickSetsCommunication = ParseBool(value, s.ClickSetsCommunication); break;
                        case "CloseAfterChoosing": s.CloseAfterChoosing = ParseBool(value, s.CloseAfterChoosing); break;
                        case "WheelVolume": s.WheelVolume = ParseBool(value, s.WheelVolume); break;
                        case "MiddleClickMute": s.MiddleClickMute = ParseBool(value, s.MiddleClickMute); break;
                        case "VolumeStep": s.VolumeStep = Math.Max(1, Math.Min(20, ParseInt(value, s.VolumeStep))); break;
                        case "ShowOsd": s.ShowOsd = ParseBool(value, s.ShowOsd); break;
                        case "FallbackSwitch": s.FallbackSwitch = ParseBool(value, s.FallbackSwitch); break;
                        case "Hotkey": s.Hotkey = Hotkey.Parse(value); break;
                        case "NextHotkey": s.NextHotkey = Hotkey.Parse(value); break;
                        case "MicMuteHotkey": s.MicMuteHotkey = Hotkey.Parse(value); break;
                        case "ShowApps": s.ShowApps = ParseBool(value, s.ShowApps); break;
                        case "ShowMicIcon": s.ShowMicIcon = ParseBool(value, s.ShowMicIcon); break;
                        case "PushToTalk": s.PushToTalk = ParseBool(value, s.PushToTalk); break;
                        case "PushToTalkHotkey": s.PushToTalkHotkey = Hotkey.Parse(value); break;
                        case "MuteOnLock": s.MuteOnLock = ParseBool(value, s.MuteOnLock); break;
                        case "MuteMicOnLock": s.MuteMicOnLock = ParseBool(value, s.MuteMicOnLock); break;
                        case "ShowAllDevices": s.ShowAllDevices = ParseBool(value, s.ShowAllDevices); break;
                        case "ShowBluetoothToConnect": s.ShowBluetoothToConnect = ParseBool(value, s.ShowBluetoothToConnect); break;
                        case "RememberApps": s.RememberApps = ParseBool(value, s.RememberApps); break;
                        case "ScrollNames": s.ScrollNames = ParseBool(value, s.ScrollNames); break;
                        case "LowerDuringCalls": s.LowerDuringCalls = ParseBool(value, s.LowerDuringCalls); break;
                        case "LowerTo": s.LowerTo = Math.Max(0, Math.Min(90, ParseInt(value, s.LowerTo))); break;
                        case "CallApps": s.CallApps = value; break;
                        case "AlsoPlayOn": s.AlsoPlayOn = value.Length > 0 ? value : null; break;
                        case "AlsoPlayDelay": s.AlsoPlayDelay = Math.Max(0, Math.Min(500, ParseInt(value, s.AlsoPlayDelay))); break;
                        case "CheckUpdates": s.CheckUpdates = ParseBool(value, s.CheckUpdates); break;
                        case "LastUpdateCheck": s.LastUpdateCheck = DateTime.ParseExact(value, TimeFormat, System.Globalization.CultureInfo.InvariantCulture); break;
                        case "UpdateNotified": s.UpdateNotified = value; break;
                        case "DotsCleared": s.DotsCleared = value; break;
                        case "AppVolume":
                            var app = value.Split('|');   // device id|exe|%|muted
                            int percent;
                            if (app.Length == 4 && app[0].Length > 0 && app[1].Length > 0 && int.TryParse(app[2], out percent) && percent >= 0 && percent <= 100)
                                s.RememberApp(new AppVolume { DeviceId = app[0], Exe = app[1], Percent = percent, Muted = ParseBool(app[3], false) });
                            break;
                        case "ConnectVolume":
                            int volume;
                            if (SplitPair(value, out id, out rest) && int.TryParse(rest, out volume) && volume >= 0 && volume <= 100) s.ConnectVolumes[id] = volume;
                            break;
                        case "Schedule":
                            int minutes = SplitPair(value, out id, out rest) ? ScheduleRule.ParseTime(id) : -1;
                            if (minutes >= 0 && rest.Length > 0) s.Schedules.Add(new ScheduleRule { Minutes = minutes, ProfileName = rest });
                            break;
                        case "Limit":
                            int limit;
                            if (SplitPair(value, out id, out rest) && int.TryParse(rest, out limit) && limit >= 1 && limit < 100) s.Limits[id] = limit;
                            break;
                        case "Profile":
                            var profile = Profile.Parse(value);
                            if (profile != null && s.FindProfile(profile.Name) == null) s.Profiles.Add(profile);
                            break;
                        case "AppRule":
                            if (SplitPair(value, out id, out rest) && rest.Length > 0 && AppRule.Normalize(id).Length > 0)
                                s.AppRules.Add(new AppRule { Exe = AppRule.Normalize(id), ProfileName = rest });
                            break;
                        case "Hide": if (value.Length > 0) s.Hidden.Add(value); break;
                        case "AutoSwitch": if (value.Length > 0) s.AutoSwitch.Add(value); break;
                        case "Order": if (value.Length > 0 && !s.Order.Contains(value)) s.Order.Add(value); break;
                        case "Name": if (SplitPair(value, out id, out rest) && rest.Length > 0) s.Names[id] = rest; break;
                        case "DeviceHotkey":
                            if (SplitPair(value, out id, out rest))
                            {
                                var hotkey = Hotkey.Parse(rest);
                                if (!hotkey.IsEmpty) s.DeviceHotkeys[id] = hotkey;
                            }
                            break;
                    }
                }
                catch (Exception) { }
            }
            return s;
        }

        // Written to a second file that then takes the place of the old one, so a crash or power cut while saving
        // can't leave half a file behind
        public void Save()
        {
            string fresh = FilePath + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                using (var stream = new FileStream(fresh, FileMode.Create, FileAccess.Write))
                using (var writer = new StreamWriter(stream, Encoding.UTF8))
                {
                    foreach (string line in Lines()) writer.WriteLine(line);
                    writer.Flush();
                    stream.Flush(true);
                }
                if (unreadable && File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", true);
                try
                {
                    if (File.Exists(FilePath)) File.Replace(fresh, FilePath, null);
                    else File.Move(fresh, FilePath);
                }
                catch (IOException)
                {
                    // Some drives can't swap files
                    File.Copy(fresh, FilePath, true);
                    File.Delete(fresh);
                }
                FirstRun = unreadable = false;
            }
            catch (Exception) { }
        }

        // A copy for another PC. Device ids differ between PCs, so each device's full name goes along to find it there.
        public void Export(string path, IEnumerable<AudioDevice> devices)
        {
            var lines = new List<string> { "# SoundPicker settings, exported " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
            lines.AddRange(Lines());
            foreach (var d in devices) lines.Add("Device=" + d.Id + "|" + d.FullName);
            File.WriteAllLines(path, lines, Encoding.UTF8);
        }

        // Reads an exported file; devices are matched by id, otherwise by a unique full name on this PC.
        // unmatched counts the devices from the file that were not found here.
        public static AppSettings Import(string path, List<AudioDevice> localDevices, out int unmatched)
        {
            var lines = File.ReadAllLines(path, Encoding.UTF8).ToList();
            if (!lines.Any(l => l.StartsWith("Position=") || l.StartsWith("Hotkey=")))
                throw new InvalidDataException("This is not a SoundPicker settings file.");
            unmatched = 0;
            var map = new Dictionary<string, string>();
            foreach (string line in lines.Where(l => l.StartsWith("Device=")))
            {
                string id, fullName;
                if (!SplitPair(line.Substring(7), out id, out fullName)) continue;
                if (localDevices.Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))) continue;
                var same = localDevices.Where(d => string.Equals(d.FullName, fullName, StringComparison.OrdinalIgnoreCase)).ToList();
                if (same.Count == 1) map[id] = same[0].Id;
                else unmatched++;
            }
            var mapped = lines.Where(l => !l.StartsWith("Device=")).Select(l =>
            {
                foreach (var pair in map) l = l.Replace(pair.Key, pair.Value);
                return l;
            }).ToList();
            var settings = Parse(mapped);
            settings.FirstRun = false;
            return settings;
        }

        List<string> Lines()
        {
            var lines = new List<string>
            {
                "Position=" + Position,
                "Corner=" + Corner,
                "OffsetX=" + OffsetX,
                "OffsetY=" + OffsetY,
                "FixedX=" + FixedX,
                "FixedY=" + FixedY,
                "Opacity=" + Opacity,
                "TextSize=" + TextSize,
                "Compact=" + Compact,
                "ShowHeader=" + ShowHeader,
                "TrayIcon=" + TrayIcon,
                "PopupWidth=" + PopupWidth,
                "SettingsWidth=" + SettingsWidth,
                "SettingsHeight=" + SettingsHeight,
                "UseAccentColor=" + UseAccentColor,
                "ShowVolume=" + ShowVolume,
                "ShowMeters=" + ShowMeters,
                "ShowFormat=" + ShowFormat,
                "ShowRecording=" + ShowRecording,
                "ClickSetsCommunication=" + ClickSetsCommunication,
                "CloseAfterChoosing=" + CloseAfterChoosing,
                "WheelVolume=" + WheelVolume,
                "MiddleClickMute=" + MiddleClickMute,
                "VolumeStep=" + VolumeStep,
                "ShowOsd=" + ShowOsd,
                "FallbackSwitch=" + FallbackSwitch,
                "Hotkey=" + HotkeyText(Hotkey),
                "NextHotkey=" + HotkeyText(NextHotkey),
                "MicMuteHotkey=" + HotkeyText(MicMuteHotkey),
                "ShowApps=" + ShowApps,
                "ShowMicIcon=" + ShowMicIcon,
                "PushToTalk=" + PushToTalk,
                "PushToTalkHotkey=" + HotkeyText(PushToTalkHotkey),
                "MuteOnLock=" + MuteOnLock,
                "MuteMicOnLock=" + MuteMicOnLock,
                "ShowAllDevices=" + ShowAllDevices,
                "ShowBluetoothToConnect=" + ShowBluetoothToConnect,
                "RememberApps=" + RememberApps,
                "ScrollNames=" + ScrollNames,
                "LowerDuringCalls=" + LowerDuringCalls,
                "LowerTo=" + LowerTo,
                "CallApps=" + CallApps,
                "AlsoPlayOn=" + AlsoPlayOn,
                "AlsoPlayDelay=" + AlsoPlayDelay,
                "CheckUpdates=" + CheckUpdates,
                "LastUpdateCheck=" + LastUpdateCheck.ToString(TimeFormat, System.Globalization.CultureInfo.InvariantCulture),
                "UpdateNotified=" + UpdateNotified,
                "DotsCleared=" + DotsCleared,
            };
            foreach (string id in Hidden) lines.Add("Hide=" + id);
            foreach (string id in AutoSwitch) lines.Add("AutoSwitch=" + id);
            foreach (string id in Order) lines.Add("Order=" + id);
            foreach (var pair in Names) lines.Add("Name=" + pair.Key + "|" + pair.Value);
            foreach (var pair in DeviceHotkeys) lines.Add("DeviceHotkey=" + pair.Key + "|" + pair.Value);
            foreach (var pair in Limits) lines.Add("Limit=" + pair.Key + "|" + pair.Value);
            foreach (var profile in Profiles) lines.Add("Profile=" + profile);
            foreach (var rule in AppRules) lines.Add("AppRule=" + rule.Exe + "|" + rule.ProfileName);
            foreach (var pair in ConnectVolumes) lines.Add("ConnectVolume=" + pair.Key + "|" + pair.Value);
            foreach (var rule in Schedules) lines.Add("Schedule=" + rule.TimeText + "|" + rule.ProfileName);
            foreach (var v in AppVolumes) lines.Add("AppVolume=" + string.Join("|", v.DeviceId, v.Exe, v.Percent, v.Muted));
            return lines;
        }

        static string HotkeyText(Hotkey hotkey)
        {
            return hotkey.IsEmpty ? "" : hotkey.ToString();
        }

        // Device ids never contain '|', so "id|value" splits at the first one
        static bool SplitPair(string value, out string id, out string rest)
        {
            int bar = value.IndexOf('|');
            id = bar > 0 ? value.Substring(0, bar).Trim() : null;
            rest = bar > 0 ? value.Substring(bar + 1).Trim() : null;
            return bar > 0;
        }

        static T ParseEnum<T>(string value, T fallback) where T : struct
        {
            T result;
            return Enum.TryParse(value, true, out result) && Enum.IsDefined(typeof(T), result) ? result : fallback;
        }

        static int ParseInt(string value, int fallback)
        {
            int result;
            return int.TryParse(value, out result) ? result : fallback;
        }

        static bool ParseBool(string value, bool fallback)
        {
            bool result;
            return bool.TryParse(value, out result) ? result : fallback;
        }
    }

    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";   // on or off in Task Manager
        const string ValueName = "SoundPicker";

        static string Command { get { return "\"" + Application.ExecutablePath + "\""; } }

        static string Value()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key == null ? null : key.GetValue(ValueName) as string;
        }

        // On whenever the entry exists, also when it starts SoundPicker from another folder; turning it on (again)
        // points it at this copy. Off when it was turned off in Task Manager, because Windows then skips the entry.
        public static bool IsEnabled()
        {
            return !string.IsNullOrWhiteSpace(Value()) && !TurnedOffInTaskManager();
        }

        // The first byte is even for on, odd for off; there is no value until someone switches it
        static bool TurnedOffInTaskManager()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(ApprovedKey))
            {
                var state = key == null ? null : key.GetValue(ValueName) as byte[];
                return state != null && state.Length > 0 && (state[0] & 1) != 0;
            }
        }

        // After the exe was moved, the entry still names the old place; when nothing is there any more, it is moved along
        public static void Repair()
        {
            string value = Value();
            if (string.IsNullOrWhiteSpace(value) || string.Equals(value, Command, StringComparison.OrdinalIgnoreCase)) return;
            string path = value.Trim();
            if (path.StartsWith("\"")) path = path.Substring(1, Math.Max(0, path.IndexOf('"', 1) - 1));
            if (File.Exists(path)) return;
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) key.SetValue(ValueName, Command);
        }

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command);
                else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName);
            }
            if (enabled && TurnedOffInTaskManager())
                using (var key = Registry.CurrentUser.OpenSubKey(ApprovedKey, true)) key.DeleteValue(ValueName, false);
        }
    }
}
