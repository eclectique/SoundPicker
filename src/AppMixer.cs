using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SoundPicker
{
    // A program's volume and mute on one device, as set in the popup
    class AppVolume
    {
        public string DeviceId, Exe;
        public int Percent = 100;
        public bool Muted;
    }

    [ComVisible(true)]
    public class SessionWatcher : IAudioSessionNotification
    {
        readonly Action created;

        public SessionWatcher(Action created) { this.created = created; }

        // Called on a Windows audio thread
        public int OnSessionCreated(IntPtr session) { created(); return 0; }
    }

    // Looks after the volumes of the programs, on its own thread:
    // - puts back the volume and mute set in the popup when a program starts playing again,
    // - "mute everything else": all programs but one are muted until it is turned off or that program is closed,
    // - during a call the other programs are lowered.
    // What it changes for a while is written down in restore.ini until it is put back, because Windows remembers the volume
    // of a program that is closed in the meantime, and SoundPicker itself could be ended.
    class AppMixer : IDisposable
    {
        const float Near = 0.015f;

        // A program's own level, from before it was lowered or muted here
        class Original
        {
            public float Volume, LoweredTo = -1f;   // -1 = not lowered
            public bool Muted, MutedHere;
        }

        class Playing
        {
            public string DeviceId, Exe;
            public AppSession Session;
        }

        class OpenDevice
        {
            public EDataFlow Flow;
            public DeviceAudio Audio;
        }

        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly SessionWatcher watcher;
        readonly Thread thread;
        readonly Action<string, string> notice;   // title, detail
        readonly string restorePath = Path.Combine(AppSettings.Folder, "restore.ini");
        readonly uint ownProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        // Guarded by gate
        bool remember, lower, stopping;
        float lowerTo = 0.2f;
        HashSet<string> callApps = new HashSet<string>();
        List<AppVolume> saved = new List<AppVolume>();
        string only, onlyName;   // the program that may be heard, while everything else is muted
        readonly Dictionary<string, Original> originals = new Dictionary<string, Original>();
        readonly HashSet<string> keepLevel = new HashSet<string>(), keepOn = new HashSet<string>();   // changed by the user meanwhile

        // Only used on the thread
        AudioDevices devices;
        readonly Dictionary<string, OpenDevice> open = new Dictionary<string, OpenDevice>();
        Dictionary<string, int> seen = new Dictionary<string, int>();   // session instance -> 1 lowered, 2 muted
        enum Phase { Start, Resumed, Running }
        Phase phase = Phase.Start;
        HashSet<string> callers = new HashSet<string>();
        bool inCall;
        int lastCall;

        public AppMixer(Action<string, string> notice)
        {
            this.notice = notice;
            watcher = new SessionWatcher(Wake);
            LoadOriginals();
            thread = new Thread(Run) { IsBackground = true, Name = "Program volumes" };
            thread.SetApartmentState(ApartmentState.MTA);
        }

        public void Start(AppSettings settings)
        {
            Configure(settings);
            thread.Start();
        }

        public void Wake()
        {
            try { wake.Set(); } catch (ObjectDisposedException) { }
        }

        public void Configure(AppSettings settings)
        {
            lock (gate)
            {
                remember = settings.RememberApps;
                lower = settings.LowerDuringCalls;
                lowerTo = Math.Max(0, Math.Min(100, settings.LowerTo)) / 100f;
                callApps = new HashSet<string>(settings.CallAppList());
                saved = settings.AppVolumes.ToList();
            }
            Wake();
        }

        // The program everything else is muted for ("firefox.exe"), or null
        public string Only { get { lock (gate) return only; } }
        public string OnlyName { get { lock (gate) return onlyName; } }

        public void MuteOthers(string exe, string name)
        {
            lock (gate)
            {
                only = exe;
                onlyName = name;
                keepOn.Clear();
            }
            Wake();
        }

        // The user changed a program in the popup: from now on that is its level. Returns what to remember, which leaves out
        // the lowering during a call.
        public AppVolume UserChanged(string deviceId, AppGroup group, bool volumeToo)
        {
            var level = new AppVolume { DeviceId = deviceId, Exe = group.Exe, Muted = group.Muted };
            float volume = group.Volume;
            lock (gate)
                foreach (var s in group.Sessions)
                {
                    Original o;
                    if (!originals.TryGetValue(s.Id, out o)) continue;
                    if (volumeToo)
                    {
                        o.Volume = s.GetVolume();
                        o.LoweredTo = -1f;
                        keepLevel.Add(s.Id);
                    }
                    o.Muted = s.GetMuted();
                    if (o.MutedHere && !o.Muted)
                    {
                        o.MutedHere = false;
                        keepOn.Add(s.Id);
                    }
                    volume = o.Volume;
                }
            level.Percent = (int)Math.Round(volume * 100);
            return level;
        }

        // Puts everything back and ends
        public void Dispose()
        {
            lock (gate)
            {
                if (stopping) return;
                stopping = true;
                lower = false;
                only = null;
            }
            Wake();
            if (thread.IsAlive) thread.Join(3000);
        }

        void Run()
        {
            while (true)
            {
                bool last, needed, fast;
                lock (gate)
                {
                    last = stopping;
                    fast = lower || only != null || inCall;
                    needed = fast || remember && saved.Count > 0 || originals.Count > 0;
                }
                if (needed || last)
                {
                    // Audio errors, e.g. while the Windows audio service restarts: the next turn tries again
                    try
                    {
                        if (devices == null) devices = new AudioDevices();
                        Step(last);
                    }
                    catch (Exception) { }
                }
                if (last) { CloseDevices(); return; }
                if (!needed)
                {
                    CloseDevices();
                    seen.Clear();
                    phase = Phase.Resumed;
                }
                // New sessions are reported at once; looking regularly finds calls, and what a report missed
                wake.WaitOne(!needed ? Timeout.Infinite : fast ? 1000 : 3000);
            }
        }

        void Step(bool last)
        {
            OpenDevices(devices.List(AudioDevices.StateActive));
            var groups = new List<AppGroup>();
            var playing = new List<Playing>();
            var calling = new HashSet<string>();
            try
            {
                foreach (var pair in open)
                    foreach (var group in pair.Value.Audio.Apps())
                    {
                        groups.Add(group);
                        string exe = group.Exe;
                        if (pair.Value.Flow == EDataFlow.Capture) { if (group.Sessions.Any(s => s.Active)) calling.Add(exe); }
                        else playing.AddRange(group.Sessions.Where(s => s.HasVolume).Select(s => new Playing { DeviceId = pair.Key, Exe = exe, Session = s }));
                    }
                string title = null, detail = null;
                lock (gate)
                {
                    calling.IntersectWith(callApps);
                    if (lower && calling.Count > 0)
                    {
                        callers = calling;
                        lastCall = Environment.TickCount;
                        if (!inCall)
                        {
                            inCall = true;
                            keepLevel.Clear();
                            title = "Call started";
                            detail = "Other sound lowered to " + (int)Math.Round(lowerTo * 100) + " %";
                        }
                    }
                    // Programs let go of the microphone for a moment, e.g. when another one is chosen
                    else if (inCall && (!lower || unchecked(Environment.TickCount - lastCall) >= 2000))
                    {
                        inCall = false;
                        if (lower) { title = "Call ended"; detail = "Other sound is back"; }
                    }
                    if (only != null && playing.All(p => p.Exe != only) && !IsRunning(only))
                    {
                        title = onlyName + " was closed";
                        detail = "Everything else is on again";
                        only = null;
                    }
                    Adjust(playing);
                }
                if (title != null) notice(title, detail);
            }
            finally { foreach (var group in groups) group.Release(); }
        }

        void Adjust(List<Playing> playing)
        {
            bool changed = false;
            var now = new Dictionary<string, int>();
            var states = new Dictionary<string, int>();
            foreach (var p in playing)
            {
                var s = p.Session;
                int was;
                bool known = seen.TryGetValue(s.Instance, out was), own = s.ProcessId == ownProcess;
                // The voices of a call can come from the browser component a call program is built on
                bool lowered = inCall && !own && !callers.Contains(p.Exe) && p.Exe != "msedgewebview2.exe" && !keepLevel.Contains(s.Id);
                bool muted = only != null && !own && p.Exe != only && !keepOn.Contains(s.Id);
                Original o;
                bool has = originals.TryGetValue(s.Id, out o);
                if (!known && !has && remember) PutBack(p);
                if (!has && (lowered || muted))
                {
                    originals[s.Id] = o = new Original { Volume = s.GetVolume(), Muted = s.GetMuted() };
                    has = changed = true;
                }
                if (has)
                {
                    if (lowered && (was & 1) == 0)
                    {
                        o.LoweredTo = o.Volume * lowerTo;
                        s.SetVolume(o.LoweredTo);
                        changed = true;
                    }
                    // Only what is still as it was left; a volume changed elsewhere in the meantime stays
                    else if (!lowered && o.LoweredTo >= 0 && Math.Abs(s.GetVolume() - o.LoweredTo) < Near) s.SetVolume(o.Volume);
                    if (muted && (was & 2) == 0)
                    {
                        o.MutedHere = true;
                        s.SetMuted(true);
                        changed = true;
                    }
                    else if (!muted && o.MutedHere && s.GetMuted()) s.SetMuted(o.Muted);
                }
                states[s.Id] = now[s.Instance] = (lowered ? 1 : 0) | (muted ? 2 : 0);
            }
            // What was put back is done with; programs that aren't there any more stay on the list until they return
            foreach (var pair in states)
            {
                Original o;
                if (!originals.TryGetValue(pair.Key, out o)) continue;
                if ((pair.Value & 1) == 0) o.LoweredTo = -1f;
                if ((pair.Value & 2) == 0) o.MutedHere = false;
                if (pair.Value == 0) { originals.Remove(pair.Key); changed = true; }
            }
            seen = now;
            phase = Phase.Running;
            if (changed) SaveOriginals();
        }

        // The level set in the popup before. On a device the program wasn't set on yet it starts with the volume from the last
        // one, but not muted. Programs that were already playing only get the level that was set for just that device.
        void PutBack(Playing p)
        {
            if (phase == Phase.Resumed) return;
            var level = saved.LastOrDefault(v => v.Exe == p.Exe && v.DeviceId == p.DeviceId);
            if (level != null)
            {
                p.Session.SetVolume(level.Percent / 100f);
                p.Session.SetMuted(level.Muted);
                return;
            }
            if (phase == Phase.Start) return;
            level = saved.LastOrDefault(v => v.Exe == p.Exe);
            if (level != null) p.Session.SetVolume(level.Percent / 100f);
        }

        static bool IsRunning(string exe)
        {
            try
            {
                var processes = System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
                foreach (var process in processes) process.Dispose();
                return processes.Length > 0;
            }
            catch (Exception) { return true; }
        }

        void OpenDevices(List<AudioDevice> active)
        {
            foreach (string id in open.Keys.ToList())
                if (!active.Any(d => d.Id == id) || !open[id].Audio.IsAlive) { open[id].Audio.Dispose(); open.Remove(id); }
            foreach (var d in active)
            {
                if (open.ContainsKey(d.Id)) continue;
                var audio = devices.OpenAudio(d.Id);
                if (audio == null) continue;
                audio.WatchSessions(watcher);
                open[d.Id] = new OpenDevice { Flow = d.Flow, Audio = audio };
            }
        }

        void CloseDevices()
        {
            foreach (var device in open.Values) try { device.Audio.Dispose(); } catch (Exception) { }
            open.Clear();
        }

        // volume|lowered to|muted|muted here|session id (which has '|' in it itself)
        void LoadOriginals()
        {
            try
            {
                if (!File.Exists(restorePath)) return;
                foreach (string line in File.ReadAllLines(restorePath, Encoding.UTF8))
                {
                    var parts = line.Split(new[] { '|' }, 5);
                    float volume, loweredTo;
                    if (parts.Length < 5 || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out volume) ||
                        !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out loweredTo)) continue;
                    originals[parts[4]] = new Original { Volume = volume, LoweredTo = loweredTo, Muted = parts[2] == "True", MutedHere = parts[3] == "True" };
                }
            }
            catch (Exception) { }
        }

        void SaveOriginals()
        {
            try
            {
                if (originals.Count == 0) { File.Delete(restorePath); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(restorePath));
                File.WriteAllLines(restorePath, originals.Select(pair => string.Join("|", pair.Value.Volume.ToString("0.####", CultureInfo.InvariantCulture),
                    pair.Value.LoweredTo.ToString("0.####", CultureInfo.InvariantCulture), pair.Value.Muted, pair.Value.MutedHere, pair.Key)), Encoding.UTF8);
            }
            catch (Exception) { }
        }
    }
}
