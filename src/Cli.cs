using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SoundPicker
{
    // Actions shared by the tray app and the command line
    static class Commands
    {
        // Connected devices of one kind that are not hidden, in the user's order
        public static List<AudioDevice> Shown(List<AudioDevice> active, AppSettings settings, EDataFlow flow)
        {
            return settings.Sort(active.Where(d => d.Flow == flow && !settings.Hidden.Contains(d.Id)));
        }

        // Makes the device the default (and the communication device if the setting says so); roles it already has are skipped
        public static void MakeDefault(AudioDevice device, bool asDefault, bool asCommunication)
        {
            asDefault &= !device.IsDefault;
            asCommunication &= !device.IsDefaultCommunication;
            if (asDefault || asCommunication) AudioDevices.SetDefault(device.Id, asDefault, asCommunication);
        }

        // Steps to the device after the current default, wrapping around; null when there is none
        public static AudioDevice Next(AudioDevices devices, AppSettings settings, EDataFlow flow)
        {
            var list = Shown(devices.List(AudioDevices.StateActive), settings, flow);
            if (list.Count == 0) return null;
            int current = list.FindIndex(d => d.IsDefault);
            var next = list[(current + 1) % list.Count];
            MakeDefault(next, true, settings.ClickSetsCommunication);
            return next;
        }

        // The microphones programs record from: the default and the default communication recording device
        public static List<string> MicIds(AudioDevices devices)
        {
            var ids = new List<string>();
            foreach (var role in new[] { ERole.Console, ERole.Communications })
            {
                string id = devices.DefaultId(EDataFlow.Capture, role);
                if (id != null && !ids.Contains(id)) ids.Add(id);
            }
            return ids;
        }

        public static void SetMicMuted(AudioDevices devices, bool muted)
        {
            foreach (string id in MicIds(devices))
                using (var audio = devices.OpenAudio(id))
                    if (audio != null) audio.Muted = muted;
        }

        // Sets a device's volume, kept under its limit; a playback device is also unmuted
        public static void SetVolume(AudioDevices devices, AppSettings settings, string id, int percent, bool unmute)
        {
            using (var audio = devices.OpenAudio(id))
            {
                if (audio == null || !audio.HasVolume) return;
                audio.Volume = Math.Min(percent / 100f, settings.LimitOf(id));
                if (unmute && percent > 0 && audio.Muted) audio.Muted = false;
            }
        }

        // Applies what the profile sets and leaves the rest; returns what could not be done
        public static List<string> ApplyProfile(AudioDevices devices, AppSettings settings, Profile profile)
        {
            var problems = new List<string>();
            var all = devices.List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled);
            foreach (EDataFlow flow in new[] { EDataFlow.Render, EDataFlow.Capture })
            {
                string id = flow == EDataFlow.Render ? profile.PlaybackId : profile.RecordingId;
                int volume = flow == EDataFlow.Render ? profile.PlaybackVolume : profile.RecordingVolume;
                if (id != null)
                {
                    var device = all.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (device == null || !device.IsActive)
                    {
                        problems.Add((device == null ? "A device of this profile" : settings.NameOf(device)) + " is not connected");
                        id = null;
                        volume = -1;
                    }
                    else
                    {
                        try { MakeDefault(device, true, settings.ClickSetsCommunication); }
                        catch (Exception ex) { problems.Add("Could not switch to " + settings.NameOf(device) + ": " + ex.Message); }
                    }
                }
                if (volume >= 0)
                {
                    try { SetVolume(devices, settings, id ?? devices.DefaultId(flow, ERole.Console), volume, flow == EDataFlow.Render); }
                    catch (Exception ex) { problems.Add("Could not set the volume: " + ex.Message); }
                }
            }
            if (profile.MicMuted.HasValue)
            {
                try { SetMicMuted(devices, profile.MicMuted.Value); }
                catch (Exception ex) { problems.Add("Could not change the microphone: " + ex.Message); }
            }
            return problems;
        }

        // Exact name first (the custom name, the Windows name, the full name or the id), then part of a name
        public static AudioDevice Find(List<AudioDevice> devices, AppSettings settings, string query, out string error)
        {
            error = null;
            query = (query ?? "").Trim();
            Func<string, bool> exact = text => string.Equals(text, query, StringComparison.OrdinalIgnoreCase);
            var matches = devices.Where(d => exact(settings.NameOf(d)) || exact(d.Name) || exact(d.FullName) || exact(d.Id)).ToList();
            if (matches.Count == 0)
                matches = devices.Where(d => Contains(settings.NameOf(d), query) || Contains(d.FullName, query)).ToList();
            if (matches.Count == 1) return matches[0];
            if (matches.Count == 0) error = "No connected device matches \"" + query + "\". Use --list to see the names.";
            else error = "\"" + query + "\" matches more than one device:\n  " + string.Join("\n  ", matches.Select(d => Describe(d, settings)));
            return null;
        }

        public static string Describe(AudioDevice d, AppSettings settings)
        {
            string name = settings.NameOf(d);
            return name == d.Name ? d.FullName : name + " (" + d.FullName + ")";
        }

        static bool Contains(string text, string part)
        {
            return text != null && part.Length > 0 && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    static class Cli
    {
        static readonly string[] Names = { "--list", "--set", "--set-communication", "--next", "--next-recording", "--volume", "--mute", "--mic-mute",
                                           "--profile", "--test-sound", "--export", "--import", "--version", "--help", "-h", "/?" };

        public static bool IsCommand(string arg)
        {
            return Names.Contains(arg, StringComparer.OrdinalIgnoreCase);
        }

        const string Help =
@"Without arguments SoundPicker starts in the tray.

  --list                          List connected devices (* default, c communication) and the programs using them
  --set <name>                    Make a device the default
  --set-communication <name>      Make a device the default communication device
  --next                          Switch to the next playback device in your list order
  --next-recording                Switch to the next recording device
  --volume <n|+n|-n> [name]       Set or change the volume in %; default playback device if no name
  --mute [on|off|toggle] [name]   Mute the default playback device or the named one (toggle if omitted)
  --mic-mute [on|off|toggle]      Mute the microphone (default and communication recording devices)
  --profile <name>                Apply a profile from the settings
  --test-sound [name]             Play a short tone left, then right, on a playback device
  --export <file>                 Save the settings to a file, e.g. to move them to another PC
  --import <file>                 Replace the settings with an exported file (close SoundPicker first)
  --version                       Print the version

A name can be the name you gave a device, its Windows name, or part of it.
Hidden devices and the list order from the settings are used by --next.
Exit code 0 = done, 1 = failed, 2 = wrong arguments.";

        public static int Run(string[] args)
        {
            // Print to the console that started us, if any, on a fresh line after its prompt
            if (NativeMethods.AttachConsole(-1) && !Console.IsOutputRedirected) Console.WriteLine();
            try { return Execute(args); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        static int Execute(string[] args)
        {
            string command = args[0].ToLowerInvariant();
            if (command == "--version")
            {
                Console.WriteLine("SoundPicker " + Program.Version);
                return 0;
            }
            var settings = AppSettings.Load();
            var devices = new AudioDevices();
            var active = devices.List(AudioDevices.StateActive);
            string error;
            switch (command)
            {
                case "--list":
                    foreach (var d in settings.Sort(active))
                    {
                        string volume = "";
                        var apps = new List<AppGroup>();
                        using (var audio = devices.OpenAudio(d.Id))
                            if (audio != null && audio.HasVolume)
                            {
                                volume = audio.Muted ? "  muted" : "  " + (int)Math.Round(audio.Volume * 100) + " %";
                                apps = audio.Apps();
                            }
                        Console.WriteLine("{0,-10}{1}{2} {3}{4}{5}", d.Flow == EDataFlow.Render ? "Playback" : "Recording",
                            d.IsDefault ? "*" : " ", d.IsDefaultCommunication ? "c" : " ", Commands.Describe(d, settings), volume,
                            settings.Hidden.Contains(d.Id) ? "  (hidden)" : "");
                        // Programs that have sound open on the device
                        foreach (var app in apps)
                        {
                            Console.WriteLine("             - {0}  {1}", app.Name, !app.HasVolume ? "(no volume control)" : app.Muted ? "muted" : (int)Math.Round(app.Volume * 100) + " %");
                            app.Release();
                        }
                    }
                    return 0;

                case "--set":
                case "--set-communication":
                {
                    if (args.Length < 2) return Usage();
                    var device = Commands.Find(active, settings, args[1], out error);
                    if (device == null) return Fail(error);
                    bool asDefault = command == "--set";
                    Commands.MakeDefault(device, asDefault, asDefault ? settings.ClickSetsCommunication : true);
                    Console.WriteLine((asDefault ? "Default device: " : "Default communication device: ") + Commands.Describe(device, settings));
                    return 0;
                }

                case "--next":
                case "--next-recording":
                {
                    var device = Commands.Next(devices, settings, command == "--next" ? EDataFlow.Render : EDataFlow.Capture);
                    if (device == null) return Fail("There is no connected device to switch to.");
                    Console.WriteLine("Default device: " + Commands.Describe(device, settings));
                    return 0;
                }

                case "--volume":
                {
                    if (args.Length < 2) return Usage();
                    string text = args[1].Trim();
                    bool relative = text.StartsWith("+") || text.StartsWith("-");
                    int amount;
                    if (!int.TryParse(text.TrimEnd('%'), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount)) return Usage();
                    var device = args.Length > 2 ? Commands.Find(active, settings, args[2], out error) : DefaultOf(active, EDataFlow.Render, out error);
                    if (device == null) return Fail(error);
                    using (var audio = devices.OpenAudio(device.Id))
                    {
                        if (audio == null || !audio.HasVolume) return Fail(Commands.Describe(device, settings) + " has no volume control.");
                        float level = relative ? audio.Volume + amount / 100f : amount / 100f;
                        audio.Volume = Math.Min(level, settings.LimitOf(device.Id));
                        if (audio.Muted && (!relative || amount > 0)) audio.Muted = false;
                        Console.WriteLine(Commands.Describe(device, settings) + ": " + (int)Math.Round(audio.Volume * 100) + " %");
                    }
                    return 0;
                }

                case "--profile":
                {
                    if (args.Length < 2) return Usage();
                    var profile = settings.FindProfile(args[1].Trim());
                    if (profile == null)
                        return Fail("There is no profile called \"" + args[1] + "\"." +
                            (settings.Profiles.Count > 0 ? " Profiles: " + string.Join(", ", settings.Profiles.Select(p => p.Name)) : ""));
                    var problems = Commands.ApplyProfile(devices, settings, profile);
                    foreach (string problem in problems) Console.Error.WriteLine(problem);
                    Console.WriteLine("Profile " + profile.Name + (problems.Count == 0 ? " applied" : " applied in part"));
                    return problems.Count == 0 ? 0 : 1;
                }

                case "--test-sound":
                {
                    var device = args.Length > 1 ? Commands.Find(active.Where(d => d.Flow == EDataFlow.Render).ToList(), settings, args[1], out error)
                                                 : DefaultOf(active, EDataFlow.Render, out error);
                    if (device == null) return Fail(error);
                    using (var audio = devices.OpenAudio(device.Id))
                    {
                        if (audio == null) return Fail(Commands.Describe(device, settings) + " is not available.");
                        audio.PlayTestTone();
                    }
                    Console.WriteLine("Played a test sound on " + Commands.Describe(device, settings));
                    return 0;
                }

                case "--export":
                {
                    if (args.Length < 2) return Usage();
                    settings.Export(args[1], devices.List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled));
                    Console.WriteLine("Settings saved to " + System.IO.Path.GetFullPath(args[1]));
                    return 0;
                }

                case "--import":
                {
                    if (args.Length < 2) return Usage();
                    if (IsRunning()) return Fail("SoundPicker is running. Close it first, or use Import settings in its tray menu.");
                    int unmatched;
                    var imported = AppSettings.Import(args[1], devices.List(AudioDevices.StateActive | AudioDevices.StateUnplugged | AudioDevices.StateDisabled), out unmatched);
                    imported.Save();
                    Console.WriteLine("Settings imported." + (unmatched > 0 ? " " + unmatched + " device(s) from the file were not found on this PC." : ""));
                    return 0;
                }

                case "--mute":
                case "--mic-mute":
                {
                    int next = 1;
                    string mode = "toggle";
                    if (args.Length > 1 && new[] { "on", "off", "toggle" }.Contains(args[1].ToLowerInvariant())) { mode = args[1].ToLowerInvariant(); next = 2; }
                    var flow = command == "--mute" ? EDataFlow.Render : EDataFlow.Capture;
                    if (command == "--mic-mute")
                    {
                        var mics = Commands.MicIds(devices);
                        if (mics.Count == 0) return Fail("There is no default recording device.");
                        bool muted;
                        using (var first = devices.OpenAudio(mics[0])) muted = mode == "on" || mode == "toggle" && first != null && !first.Muted;
                        Commands.SetMicMuted(devices, muted);
                        Console.WriteLine("Microphone " + (muted ? "muted" : "on"));
                        return 0;
                    }
                    var device = command == "--mute" && args.Length > next ? Commands.Find(active, settings, args[next], out error) : DefaultOf(active, flow, out error);
                    if (device == null) return Fail(error);
                    using (var audio = devices.OpenAudio(device.Id))
                    {
                        if (audio == null || !audio.HasVolume) return Fail(Commands.Describe(device, settings) + " cannot be muted.");
                        audio.Muted = mode == "on" || mode == "toggle" && !audio.Muted;
                        Console.WriteLine(Commands.Describe(device, settings) + (audio.Muted ? ": muted" : ": on"));
                    }
                    return 0;
                }

                default:
                    Console.WriteLine("SoundPicker " + Program.Version + " command line. " + Help);
                    return 0;
            }
        }

        static bool IsRunning()
        {
            System.Threading.Mutex mutex;
            if (!System.Threading.Mutex.TryOpenExisting(@"Local\SoundPicker.Instance", out mutex)) return false;
            mutex.Dispose();
            return true;
        }

        static AudioDevice DefaultOf(List<AudioDevice> active, EDataFlow flow, out string error)
        {
            var device = active.FirstOrDefault(d => d.Flow == flow && d.IsDefault);
            error = device == null ? "There is no default " + (flow == EDataFlow.Render ? "playback" : "recording") + " device." : null;
            return device;
        }

        static int Fail(string message)
        {
            Console.Error.WriteLine(message);
            return 1;
        }

        static int Usage()
        {
            Console.Error.WriteLine("Wrong arguments. SoundPicker.exe --help shows how to use it.");
            return 2;
        }
    }
}
