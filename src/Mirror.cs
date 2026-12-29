using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundPicker
{
    // Sound on its way from one device to the other. The two run on their own clocks, which are never quite equal, so the
    // buffer slowly fills or empties; reading a little faster or slower than 1:1 (at most 0.5 %) keeps it level.
    class DriftBuffer
    {
        readonly float[] data;
        readonly int channels, capacity;
        int start, count;       // frames
        double fraction;        // how far the reading is between two frames

        public DriftBuffer(int channels, int capacity)
        {
            this.channels = channels;
            this.capacity = capacity;
            data = new float[channels * capacity];
        }

        public int Count { get { return count; } }

        // When it is full, the oldest sound goes
        public void Write(float[] frames, int length)
        {
            for (int i = 0; i < length; i++)
            {
                if (count == capacity) Drop(1);
                int at = (start + count) % capacity * channels;
                for (int c = 0; c < channels; c++) data[at + c] = frames[i * channels + c];
                count++;
            }
        }

        public void Drop(int frames)
        {
            frames = Math.Min(frames, count);
            start = (start + frames) % capacity;
            count -= frames;
        }

        public void Clear() { count = 0; fraction = 0; }

        // Fills up to length frames, reading speed frames for each one; returns how many there were
        public int Read(float[] frames, int length, double speed)
        {
            int done = 0;
            while (done < length && count >= 2)
            {
                int a = start * channels, b = (start + 1) % capacity * channels;
                for (int c = 0; c < channels; c++) frames[done * channels + c] = (float)(data[a + c] + (data[b + c] - data[a + c]) * fraction);
                done++;
                fraction += speed;
                int whole = (int)fraction;
                fraction -= whole;
                Drop(whole);
            }
            return done;
        }

        // error: how much more is waiting than there should be, in seconds
        public static double Speed(double error) { return 1 + Math.Max(-0.005, Math.Min(0.005, error * 0.2)); }
    }

    // Beta: everything the default playback device plays is played on a second device as well. Windows can't do that, so the
    // sound is read back from the first device (loopback) and played on the second one, a moment later.
    class Mirror : IDisposable
    {
        const uint Loopback = 0x20000, EventDriven = 0x40000, ConvertFormat = 0x80000000, GoodConversion = 0x08000000;
        static Guid clientIid = typeof(IAudioClient).GUID, renderIid = typeof(IAudioRenderClient).GUID, captureIid = typeof(IAudioCaptureClient).GUID;
        static Guid sessionIid = new Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD") /* IAudioSessionControl */, noContext = Guid.Empty;

        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Action<string> problem;
        readonly Thread thread;
        string targetId;
        int delay;
        bool stopping;
        volatile bool changed;
        bool started;

        // For the tests: how many frames went out, and how much sound is waiting (seconds) on average
        public long FramesPlayed;
        public double Waiting;

        public Mirror(Action<string> problem)
        {
            this.problem = problem;
            thread = new Thread(Run) { IsBackground = true, Name = "Second device", Priority = ThreadPriority.Highest };
            thread.SetApartmentState(ApartmentState.MTA);
        }

        // deviceId null = off; delayMs is added for a second device that is ahead of the first
        public void Set(string deviceId, int delayMs)
        {
            lock (gate)
            {
                if (deviceId == targetId && delayMs == delay) return;
                targetId = deviceId;
                delay = delayMs;
                if (!started && deviceId != null) { started = true; thread.Start(); }
            }
            DevicesChanged();
        }

        // Another default device, or one was connected or went away
        public void DevicesChanged()
        {
            changed = true;
            wake.Set();
        }

        public void Dispose()
        {
            lock (gate)
            {
                stopping = true;
                if (!started) return;
            }
            DevicesChanged();
            thread.Join(2000);
        }

        void Run()
        {
            AudioDevices devices = null;
            string reported = null;
            while (true)
            {
                string target;
                int delayMs;
                changed = false;   // before reading what is wanted, so that a change right after it isn't missed
                lock (gate)
                {
                    if (stopping) return;
                    target = targetId;
                    delayMs = delay;
                }
                bool tryAgain = false;
                if (target != null)
                    try
                    {
                        if (devices == null) devices = new AudioDevices();
                        string source = devices.DefaultId(EDataFlow.Render, ERole.Console);
                        // Nothing to do while the second device is the default itself; it isn't there: wait for it
                        if (source != null && !string.Equals(source, target, StringComparison.OrdinalIgnoreCase) && IsThere(devices, target))
                        {
                            Play(devices, source, target, delayMs);
                            reported = null;
                        }
                    }
                    catch (Exception ex)
                    {
                        // A device that was just unplugged, or an audio service restart, is over in a moment
                        tryAgain = true;
                        if (!changed && ex.Message != reported) { reported = ex.Message; problem(ex.Message); }
                    }
                if (!changed) wake.WaitOne(tryAgain ? 2000 : Timeout.Infinite);
            }
        }

        static bool IsThere(AudioDevices devices, string id)
        {
            var device = devices.Open(id);
            if (device == null) return false;
            uint state;
            bool there = device.GetState(out state) == 0 && state == AudioDevices.StateActive;
            Marshal.ReleaseComObject(device);
            return there;
        }

        // Until something changes
        void Play(AudioDevices devices, string sourceId, string targetId, int delayMs)
        {
            IMMDevice source = null, target = null;
            IAudioClient listen = null, play = null;
            IAudioCaptureClient capture = null;
            IAudioRenderClient render = null;
            IntPtr format = IntPtr.Zero, floats = IntPtr.Zero;
            var ready = new AutoResetEvent(false);
            try
            {
                source = devices.Open(sourceId);
                target = devices.Open(targetId);
                if (source == null || target == null) return;
                object instance;
                Check(source.Activate(ref clientIid, 0x17, IntPtr.Zero, out instance));
                listen = (IAudioClient)instance;
                Check(listen.GetMixFormat(out format));
                int tag = (ushort)Marshal.ReadInt16(format, 0), channels = (ushort)Marshal.ReadInt16(format, 2), rate = Marshal.ReadInt32(format, 4);
                int bits = (ushort)Marshal.ReadInt16(format, 14);
                uint mask = 0;
                bool isFloat = tag == 3;
                if (tag == 0xFFFE)
                {
                    mask = (uint)Marshal.ReadInt32(format, 20);
                    isFloat = Marshal.ReadInt32(format, 24) == 3;
                }
                if (isFloat ? bits != 32 : bits != 16) throw new NotSupportedException("The default device uses a format this can't read (" + bits + "-bit).");
                Check(listen.Initialize(0 /* shared */, Loopback, 2000000 /* 200 ms */, 0, format, IntPtr.Zero));
                Check(listen.GetService(ref captureIid, out instance));
                capture = (IAudioCaptureClient)instance;

                Check(target.Activate(ref clientIid, 0x17, IntPtr.Zero, out instance));
                play = (IAudioClient)instance;
                floats = Marshal.AllocCoTaskMem(40);
                Marshal.Copy(AudioDevices.FormatBytes(new DeviceFormat { Rate = rate, Bits = 32, Container = 32 }, channels, mask, true), 0, floats, 40);
                Check(play.Initialize(0, EventDriven | ConvertFormat | GoodConversion, 1000000 /* 100 ms */, 0, floats, IntPtr.Zero));
                Check(play.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
                uint size;
                Check(play.GetBufferSize(out size));
                Check(play.GetService(ref renderIid, out instance));
                render = (IAudioRenderClient)instance;
                NameSession(play);

                // Up to 30 ms in the device's own buffer, the rest here
                int inDevice = Math.Min((int)size, rate * 30 / 1000), wanted = rate * (50 + delayMs) / 1000;
                var buffer = new DriftBuffer(channels, wanted + rate);
                var frames = new float[channels * rate / 2];
                bool flowing = false;
                double error = 0;
                Check(listen.Start());
                Check(play.Start());
                while (!changed)
                {
                    ready.WaitOne(100);
                    ReadAll(capture, buffer, channels, isFloat, ref frames);
                    uint padding;
                    Check(play.GetCurrentPadding(out padding));
                    int waiting = buffer.Count + (int)padding;
                    // Silence in between: start again with the full distance, or the sound would stutter
                    if (!flowing)
                    {
                        if (waiting < wanted) continue;
                        flowing = true;
                        error = 0;
                    }
                    if (waiting > wanted + rate / 10) { buffer.Drop(waiting - wanted); waiting = wanted; }
                    error += ((waiting - wanted) / (double)rate - error) * 0.02;
                    int room = Math.Min(inDevice - (int)padding, frames.Length / channels);
                    if (room > 0)
                    {
                        int n = buffer.Read(frames, room, DriftBuffer.Speed(error));
                        if (n > 0)
                        {
                            IntPtr data;
                            Check(render.GetBuffer((uint)n, out data));
                            Marshal.Copy(frames, 0, data, n * channels);
                            Check(render.ReleaseBuffer((uint)n, 0));
                            FramesPlayed += n;
                        }
                        else if (padding == 0) { flowing = false; buffer.Clear(); }
                    }
                    Waiting = waiting / (double)rate;
                }
                play.Stop();
                listen.Stop();
            }
            finally
            {
                if (render != null) Marshal.ReleaseComObject(render);
                if (capture != null) Marshal.ReleaseComObject(capture);
                if (play != null) Marshal.ReleaseComObject(play);
                if (listen != null) Marshal.ReleaseComObject(listen);
                if (source != null) Marshal.ReleaseComObject(source);
                if (target != null) Marshal.ReleaseComObject(target);
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                if (floats != IntPtr.Zero) Marshal.FreeCoTaskMem(floats);
                ready.Dispose();
            }
        }

        static void ReadAll(IAudioCaptureClient capture, DriftBuffer buffer, int channels, bool isFloat, ref float[] frames)
        {
            uint next;
            Check(capture.GetNextPacketSize(out next));
            while (next > 0)
            {
                IntPtr data;
                uint count, flags;
                ulong position, time;
                Check(capture.GetBuffer(out data, out count, out flags, out position, out time));
                int samples = (int)count * channels;
                if (frames.Length < samples) frames = new float[samples];
                if ((flags & 2) != 0) Array.Clear(frames, 0, samples);   // silence: the data is not valid
                else if (isFloat) Marshal.Copy(data, frames, 0, samples);
                else for (int i = 0; i < samples; i++) frames[i] = Marshal.ReadInt16(data, i * 2) / 32768f;
                Check(capture.ReleaseBuffer(count));
                buffer.Write(frames, (int)count);
                Check(capture.GetNextPacketSize(out next));
            }
        }

        // What the popup and Windows' volume mixer call it
        static void NameSession(IAudioClient client)
        {
            try
            {
                object instance;
                if (client.GetService(ref sessionIid, out instance) != 0) return;
                ((IAudioSessionControl2)instance).SetDisplayName("Same sound (beta)", ref noContext);
                Marshal.ReleaseComObject(instance);
            }
            catch (Exception) { }
        }

        static void Check(int hr)
        {
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        }
    }
}
