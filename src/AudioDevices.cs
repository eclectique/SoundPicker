using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;

namespace SoundPicker
{
    class AudioDevice
    {
        public string Id;
        public EDataFlow Flow;
        public uint State;
        public string Name;       // "Headphones"
        public string Detail;     // "MOMENTUM TW 3"
        public string FullName;   // "Headphones (MOMENTUM TW 3)"
        public string IconPath;   // "%windir%\system32\mmres.dll,-3011"
        public string Format;     // "48 kHz, 24-bit"
        public bool IsDefault;
        public bool IsDefaultCommunication;

        public bool IsActive { get { return State == AudioDevices.StateActive; } }
        public bool IsTurnedOff { get { return State == AudioDevices.StateDisabled; } }
    }

    // A format for the device's Advanced tab: sample rate and bits per sample (Container = bits each sample takes up)
    class DeviceFormat
    {
        public int Rate, Bits, Container;

        public bool SameAs(DeviceFormat other) { return other != null && other.Rate == Rate && other.Bits == Bits; }

        public override string ToString()
        {
            string khz = Rate % 1000 == 0 ? (Rate / 1000).ToString() : (Rate / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            return khz + " kHz, " + Bits + "-bit";
        }
    }

    class AudioDevices
    {
        public const uint StateActive = 0x1, StateDisabled = 0x2, StateNotPresent = 0x4, StateUnplugged = 0x8;

        static readonly PropertyKey KeyDescription = new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
        static readonly PropertyKey KeyFriendlyName = new PropertyKey("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
        static readonly PropertyKey KeyInterfaceName = new PropertyKey("026e516e-b814-414b-83cd-856d6fef4822", 2);
        static readonly PropertyKey KeyIconPath = new PropertyKey("259abffc-50a7-47ce-af08-68c9a7d73366", 12);
        static readonly PropertyKey KeyDeviceFormat = new PropertyKey("f19f064d-082c-4e27-bc73-6882a1bb8e4c", 0);

        readonly IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

        // Playback devices first, then recording, each in the order Windows lists them
        public List<AudioDevice> List(uint stateMask)
        {
            var result = new List<AudioDevice>();
            foreach (EDataFlow flow in new[] { EDataFlow.Render, EDataFlow.Capture })
            {
                string defaultId = DefaultId(flow, ERole.Console);
                string communicationId = DefaultId(flow, ERole.Communications);
                IMMDeviceCollection collection;
                // An error (e.g. the Windows audio service is restarting) must not look like every device being unplugged
                Check(enumerator.EnumAudioEndpoints(flow, stateMask, out collection));
                if (collection == null) continue;
                try
                {
                    uint count;
                    collection.GetCount(out count);
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice device;
                        if (collection.Item(i, out device) != 0 || device == null) continue;
                        try { result.Add(Describe(device, flow, defaultId, communicationId)); }
                        finally { Marshal.ReleaseComObject(device); }
                    }
                }
                finally { Marshal.ReleaseComObject(collection); }
            }
            return result;
        }

        public string DefaultId(EDataFlow flow, ERole role)
        {
            IMMDevice device;
            if (enumerator.GetDefaultAudioEndpoint(flow, role, out device) != 0 || device == null) return null;
            try
            {
                string id;
                return device.GetId(out id) == 0 ? id : null;
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        // Volume, mute and level of one device; null when the device is gone
        public DeviceAudio OpenAudio(string id)
        {
            IMMDevice device;
            if (string.IsNullOrEmpty(id) || enumerator.GetDevice(id, out device) != 0 || device == null) return null;
            try { return DeviceAudio.Open(device); }
            catch (Exception) { Marshal.ReleaseComObject(device); throw; }
        }

        // The device itself, to be released by the caller; null when it is gone
        public IMMDevice Open(string id)
        {
            IMMDevice device;
            return !string.IsNullOrEmpty(id) && enumerator.GetDevice(id, out device) == 0 ? device : null;
        }

        public DeviceAudio OpenDefaultAudio(EDataFlow flow)
        {
            return OpenAudio(DefaultId(flow, ERole.Console));
        }

        public static void SetDefault(string id, bool asDefault, bool asCommunication)
        {
            var policy = (IPolicyConfig)new PolicyConfigComObject();
            try
            {
                if (asDefault)
                {
                    Check(policy.SetDefaultEndpoint(id, ERole.Console));
                    Check(policy.SetDefaultEndpoint(id, ERole.Multimedia));
                }
                if (asCommunication) Check(policy.SetDefaultEndpoint(id, ERole.Communications));
            }
            finally { Marshal.ReleaseComObject(policy); }
        }

        // Turns an endpoint off or on, like Disable/Enable in the Sound control panel
        public static void SetEnabled(string id, bool enabled)
        {
            var policy = (IPolicyConfig)new PolicyConfigComObject();
            try { Check(policy.SetEndpointVisibility(id, enabled ? 1 : 0)); }
            finally { Marshal.ReleaseComObject(policy); }
        }

        // The driver (KS filter) behind an endpoint, e.g. "{2}.\\?\bthenum#..." for a Bluetooth headset; "" when unknown
        static readonly Dictionary<string, string> driverIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, DateTime> driverMisses = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public string DriverId(string id)
        {
            string driver;
            DateTime missed;
            lock (driverIds)
            {
                if (driverIds.TryGetValue(id, out driver)) return driver;
                // Unknown can be temporary (Windows just started), so it is asked again, but not on every redraw
                if (driverMisses.TryGetValue(id, out missed) && Math.Abs((DateTime.UtcNow - missed).TotalSeconds) < 10) return "";
            }
            driver = "";
            IMMDevice device = null;
            IDeviceTopology topology = null;
            IConnector connector = null;
            try
            {
                if (enumerator.GetDevice(id, out device) == 0 && device != null)
                {
                    Guid iid = typeof(IDeviceTopology).GUID;
                    object instance;
                    if (device.Activate(ref iid, 0x17, IntPtr.Zero, out instance) == 0) topology = instance as IDeviceTopology;
                    string connected;
                    if (topology != null && topology.GetConnector(0, out connector) == 0 && connector != null &&
                        connector.GetDeviceIdConnectedTo(out connected) == 0 && connected != null) driver = connected;
                }
            }
            catch (Exception) { }
            finally
            {
                if (connector != null) Marshal.ReleaseComObject(connector);
                if (topology != null) Marshal.ReleaseComObject(topology);
                if (device != null) Marshal.ReleaseComObject(device);
            }
            lock (driverIds)
            {
                if (driver.Length > 0) driverIds[id] = driver;
                else driverMisses[id] = DateTime.UtcNow;
            }
            return driver;
        }

        public bool IsBluetooth(string id)
        {
            string driver = DriverId(id);
            return driver.IndexOf("bthenum", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   driver.IndexOf("bthhfenum", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   driver.IndexOf("bthleenum", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // The hands-free (call) half of a Bluetooth headset; connecting its stereo half connects the headset
        public bool IsBluetoothHandsFree(string id)
        {
            return DriverId(id).IndexOf("bthhfenum", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Asks the Bluetooth audio driver to connect or disconnect the headset; blocks until it answers.
        // KSPROPSETID_BtAudio, KSPROPERTY_ONESHOT_RECONNECT (0) / KSPROPERTY_ONESHOT_DISCONNECT (1)
        public void BluetoothConnect(string id, bool connect)
        {
            IMMDevice device = null;
            IDeviceTopology topology = null;
            IConnector connector = null, connectedTo = null;
            IKsControl control = null;
            try
            {
                Check(enumerator.GetDevice(id, out device));
                Guid iid = typeof(IDeviceTopology).GUID;
                object instance;
                Check(device.Activate(ref iid, 0x17, IntPtr.Zero, out instance));
                topology = (IDeviceTopology)instance;
                Check(topology.GetConnector(0, out connector));
                Check(connector.GetConnectedTo(out connectedTo));
                Guid ksIid = typeof(IKsControl).GUID;
                Check(((IPart)connectedTo).Activate(1 /* CLSCTX_INPROC_SERVER */, ref ksIid, out instance));
                control = (IKsControl)instance;
                var property = new KsProperty { Set = new Guid("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D"), Id = connect ? 0u : 1u, Flags = 1 /* GET */ };
                uint returned;
                int hr = control.KsProperty(ref property, (uint)Marshal.SizeOf(typeof(KsProperty)), IntPtr.Zero, 0, out returned);
                if (hr != 0)
                    throw new InvalidOperationException((connect ? "The headset did not connect" : "The headset did not disconnect") +
                        " (0x" + hr.ToString("X8") + "). Is it switched on and nearby?");
            }
            finally
            {
                if (control != null) Marshal.ReleaseComObject(control);
                if (connectedTo != null) Marshal.ReleaseComObject(connectedTo);
                if (connector != null) Marshal.ReleaseComObject(connector);
                if (topology != null) Marshal.ReleaseComObject(topology);
                if (device != null) Marshal.ReleaseComObject(device);
            }
        }

        // The device's format as stored for its Advanced tab
        public DeviceFormat CurrentFormat(string id)
        {
            var blob = FormatBlob(id);
            if (blob == null || blob.Length < 16) return null;
            int bits = BitConverter.ToUInt16(blob, 14);
            int valid = blob.Length >= 20 && BitConverter.ToUInt16(blob, 0) == 0xFFFE ? BitConverter.ToUInt16(blob, 18) : 0;
            return new DeviceFormat { Rate = BitConverter.ToInt32(blob, 4), Bits = valid > 0 ? valid : bits, Container = bits };
        }

        // Formats the device takes in exclusive mode, which is what the Advanced tab offers
        public List<DeviceFormat> SupportedFormats(string id)
        {
            var result = new List<DeviceFormat>();
            int channels;
            uint mask;
            ChannelsOf(id, out channels, out mask);
            IMMDevice device;
            Check(enumerator.GetDevice(id, out device));
            IAudioClient client = null;
            try
            {
                Guid iid = typeof(IAudioClient).GUID;
                object instance;
                Check(device.Activate(ref iid, 0x17, IntPtr.Zero, out instance));
                client = (IAudioClient)instance;
                foreach (int rate in new[] { 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000 })
                    foreach (int bits in new[] { 16, 24, 32 })
                        foreach (int container in bits == 24 ? new[] { 24, 32 } : new[] { bits })
                        {
                            var format = new DeviceFormat { Rate = rate, Bits = bits, Container = container };
                            IntPtr data = Marshal.AllocCoTaskMem(40), closest;
                            try
                            {
                                Marshal.Copy(FormatBytes(format, channels, mask, false), 0, data, 40);
                                int hr = client.IsFormatSupported(1 /* exclusive */, data, out closest);
                                if (closest != IntPtr.Zero) Marshal.FreeCoTaskMem(closest);
                                if ((uint)hr == 0x8889000E)
                                    throw new InvalidOperationException("Exclusive mode is turned off for this device, so its formats can't be checked (Sound control panel, Advanced tab).");
                                if (hr == 0) { result.Add(format); break; }
                            }
                            finally { Marshal.FreeCoTaskMem(data); }
                        }
            }
            finally
            {
                if (client != null) Marshal.ReleaseComObject(client);
                Marshal.ReleaseComObject(device);
            }
            return result;
        }

        // Sets the shared-mode format as the Advanced tab does: the device runs at this format, Windows mixes in 32-bit float at the same rate
        public void SetFormat(string id, DeviceFormat format)
        {
            int channels;
            uint mask;
            ChannelsOf(id, out channels, out mask);
            IntPtr device = Marshal.AllocCoTaskMem(40), mix = Marshal.AllocCoTaskMem(40);
            var policy = (IPolicyConfig)new PolicyConfigComObject();
            try
            {
                Marshal.Copy(FormatBytes(format, channels, mask, false), 0, device, 40);
                Marshal.Copy(FormatBytes(new DeviceFormat { Rate = format.Rate, Bits = 32, Container = 32 }, channels, mask, true), 0, mix, 40);
                Check(policy.SetDeviceFormat(id, device, mix));
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
                Marshal.FreeCoTaskMem(device);
                Marshal.FreeCoTaskMem(mix);
            }
        }

        void ChannelsOf(string id, out int channels, out uint mask)
        {
            var blob = FormatBlob(id);
            channels = blob != null && blob.Length >= 4 ? BitConverter.ToUInt16(blob, 2) : 2;
            mask = blob != null && blob.Length >= 24 && BitConverter.ToUInt16(blob, 0) == 0xFFFE ? BitConverter.ToUInt32(blob, 20) : 0;
        }

        // WAVEFORMATEXTENSIBLE: PCM, or IEEE float for Windows' mix format
        public static byte[] FormatBytes(DeviceFormat format, int channels, uint mask, bool isFloat)
        {
            if (mask == 0) mask = channels == 1 ? 0x4u : channels == 2 ? 0x3u : 0u;
            int blockAlign = channels * format.Container / 8;
            var bytes = new byte[40];
            BitConverter.GetBytes((ushort)0xFFFE).CopyTo(bytes, 0);
            BitConverter.GetBytes((ushort)channels).CopyTo(bytes, 2);
            BitConverter.GetBytes(format.Rate).CopyTo(bytes, 4);
            BitConverter.GetBytes(format.Rate * blockAlign).CopyTo(bytes, 8);
            BitConverter.GetBytes((ushort)blockAlign).CopyTo(bytes, 12);
            BitConverter.GetBytes((ushort)format.Container).CopyTo(bytes, 14);
            BitConverter.GetBytes((ushort)22).CopyTo(bytes, 16);
            BitConverter.GetBytes((ushort)format.Bits).CopyTo(bytes, 18);
            BitConverter.GetBytes(mask).CopyTo(bytes, 20);
            new Guid(isFloat ? "00000003-0000-0010-8000-00aa00389b71" : "00000001-0000-0010-8000-00aa00389b71").ToByteArray().CopyTo(bytes, 24);
            return bytes;
        }

        byte[] FormatBlob(string id)
        {
            IMMDevice device;
            if (enumerator.GetDevice(id, out device) != 0 || device == null) return null;
            IPropertyStore store = null;
            try
            {
                if (device.OpenPropertyStore(0, out store) != 0 || store == null) return null;
                PropVariant value;
                var key = KeyDeviceFormat;
                if (store.GetValue(ref key, out value) != 0) return null;
                try
                {
                    if (value.Type != 0x41 || value.BlobSize < 16 || value.BlobData == IntPtr.Zero) return null;
                    var blob = new byte[value.BlobSize];
                    Marshal.Copy(value.BlobData, blob, 0, blob.Length);
                    return blob;
                }
                finally { NativeMethods.PropVariantClear(ref value); }
            }
            finally
            {
                if (store != null) Marshal.ReleaseComObject(store);
                Marshal.ReleaseComObject(device);
            }
        }

        public void Watch(IMMNotificationClient client)
        {
            Check(enumerator.RegisterEndpointNotificationCallback(client));
        }

        public void Unwatch(IMMNotificationClient client)
        {
            enumerator.UnregisterEndpointNotificationCallback(client);
        }

        static AudioDevice Describe(IMMDevice device, EDataFlow flow, string defaultId, string communicationId)
        {
            var d = new AudioDevice { Flow = flow };
            device.GetId(out d.Id);
            device.GetState(out d.State);
            IPropertyStore store;
            if (device.OpenPropertyStore(0 /* STGM_READ */, out store) == 0 && store != null)
            {
                try
                {
                    d.Name = ReadString(store, KeyDescription);
                    d.Detail = ReadString(store, KeyInterfaceName);
                    d.FullName = ReadString(store, KeyFriendlyName);
                    d.IconPath = ReadString(store, KeyIconPath);
                    d.Format = ReadFormat(store);
                }
                finally { Marshal.ReleaseComObject(store); }
            }
            if (string.IsNullOrEmpty(d.FullName)) d.FullName = d.Name ?? d.Id;
            if (string.IsNullOrEmpty(d.Name)) d.Name = d.FullName;
            d.IsDefault = d.Id == defaultId;
            d.IsDefaultCommunication = d.Id == communicationId;
            return d;
        }

        static string ReadString(IPropertyStore store, PropertyKey key)
        {
            PropVariant value;
            if (store.GetValue(ref key, out value) != 0) return null;
            try { return value.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { NativeMethods.PropVariantClear(ref value); }
        }

        // The shared-mode format from the device's Advanced tab, stored as a WAVEFORMATEX(TENSIBLE)
        static string ReadFormat(IPropertyStore store)
        {
            PropVariant value;
            var key = KeyDeviceFormat;
            if (store.GetValue(ref key, out value) != 0) return null;
            try
            {
                if (value.Type != 0x41 /* VT_BLOB */ || value.BlobSize < 16 || value.BlobData == IntPtr.Zero) return null;
                IntPtr data = value.BlobData;
                int tag = (ushort)Marshal.ReadInt16(data, 0);
                int rate = Marshal.ReadInt32(data, 4);
                int bits = (ushort)Marshal.ReadInt16(data, 14);
                bool isFloat = tag == 3;
                if (tag == 0xFFFE && value.BlobSize >= 40)   // WAVE_FORMAT_EXTENSIBLE
                {
                    int valid = (ushort)Marshal.ReadInt16(data, 18);
                    if (valid > 0) bits = valid;
                    var sub = new byte[16];
                    Marshal.Copy(new IntPtr(data.ToInt64() + 24), sub, 0, 16);
                    isFloat = new Guid(sub) == new Guid("00000003-0000-0010-8000-00aa00389b71");
                }
                if (rate <= 0) return null;
                string khz = rate % 1000 == 0 ? (rate / 1000).ToString() : (rate / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                return khz + " kHz, " + bits + "-bit" + (isFloat ? " float" : "");
            }
            catch (Exception) { return null; }
            finally { NativeMethods.PropVariantClear(ref value); }
        }

        static void Check(int hr)
        {
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        }
    }

    [ComVisible(true)]
    public class DeviceWatcher : IMMNotificationClient
    {
        readonly Action changed;

        public DeviceWatcher(Action changed) { this.changed = changed; }

        // Called on a Windows audio thread; the callback only posts to the UI thread
        public void OnDeviceStateChanged(string deviceId, uint newState) { changed(); }
        public void OnDeviceAdded(string deviceId) { changed(); }
        public void OnDeviceRemoved(string deviceId) { changed(); }
        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string defaultDeviceId) { changed(); }
        public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }
    }

    // Something with a volume slider: a device or a program playing through it
    interface IVolume
    {
        bool HasVolume { get; }
        float Volume { get; set; }
        bool Muted { get; set; }
        float Peak { get; }
    }

    class DeviceAudio : IVolume, IDisposable
    {
        static Guid volumeIid = typeof(IAudioEndpointVolume).GUID, meterIid = typeof(IAudioMeterInformation).GUID;
        static Guid sessionsIid = typeof(IAudioSessionManager2).GUID;
        static Guid noContext = Guid.Empty;
        const uint ClsctxAll = 0x17;

        IMMDevice device;
        IAudioEndpointVolume volume;
        IAudioMeterInformation meter;
        IAudioEndpointVolumeCallback watcher;
        IAudioSessionManager2 sessionManager;
        IAudioSessionNotification sessionWatcher;

        // Takes over the device reference
        public static DeviceAudio Open(IMMDevice device)
        {
            var audio = new DeviceAudio { device = device };
            object instance;
            if (device.Activate(ref volumeIid, ClsctxAll, IntPtr.Zero, out instance) == 0) audio.volume = instance as IAudioEndpointVolume;
            if (device.Activate(ref meterIid, ClsctxAll, IntPtr.Zero, out instance) == 0) audio.meter = instance as IAudioMeterInformation;
            return audio;
        }

        public bool HasVolume { get { return volume != null; } }

        // False once Windows has dropped the device behind this object (it was reconnected or the audio service
        // restarted); it then only gives errors and has to be opened again
        public bool IsAlive
        {
            get
            {
                bool muted;
                return volume == null || volume.GetMute(out muted) == 0;
            }
        }

        // 0..1, the same scale as the Windows volume slider
        public float Volume
        {
            get
            {
                float level;
                return volume != null && volume.GetMasterVolumeLevelScalar(out level) == 0 ? level : 0f;
            }
            set { if (volume != null) volume.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, value)), ref noContext); }
        }

        public bool Muted
        {
            get
            {
                bool muted;
                return volume != null && volume.GetMute(out muted) == 0 && muted;
            }
            set { if (volume != null) volume.SetMute(value, ref noContext); }
        }

        // The loudest sample right now, 0..1; stays 0 while no program uses the device
        public float Peak
        {
            get
            {
                float peak;
                return meter != null && meter.GetPeakValue(out peak) == 0 ? peak : 0f;
            }
        }

        public int ChannelCount
        {
            get
            {
                uint count;
                return volume != null && volume.GetChannelCount(out count) == 0 ? (int)count : 0;
            }
        }

        // -1 = all left, 0 = centre, 1 = all right; only for two channels. The louder side keeps the volume,
        // and Windows keeps the ratio when the volume changes afterwards.
        public float Balance
        {
            get
            {
                if (ChannelCount != 2) return 0f;
                float left, right;
                volume.GetChannelVolumeLevelScalar(0, out left);
                volume.GetChannelVolumeLevelScalar(1, out right);
                if (left <= 0.0001f && right <= 0.0001f) return 0f;
                return right < left ? -(1f - right / left) : (1f - left / right);
            }
            set
            {
                if (ChannelCount != 2) return;
                float master = Volume, balance = Math.Max(-1f, Math.Min(1f, value));
                volume.SetChannelVolumeLevelScalar(0, master * (balance > 0 ? 1f - balance : 1f), ref noContext);
                volume.SetChannelVolumeLevelScalar(1, master * (balance < 0 ? 1f + balance : 1f), ref noContext);
            }
        }

        public void Watch(IAudioEndpointVolumeCallback callback)
        {
            if (volume == null || watcher != null) return;
            if (volume.RegisterControlChangeNotify(callback) == 0) watcher = callback;
        }

        // Tells the callback about every new audio session. Windows does so only after the sessions were listed once,
        // and only for a thread that isn't the user interface's.
        public void WatchSessions(IAudioSessionNotification callback)
        {
            if (device == null || sessionManager != null) return;
            object instance;
            if (device.Activate(ref sessionsIid, ClsctxAll, IntPtr.Zero, out instance) != 0) return;
            sessionManager = instance as IAudioSessionManager2;
            if (sessionManager == null) return;
            IAudioSessionEnumerator sessions;
            if (sessionManager.GetSessionEnumerator(out sessions) == 0 && sessions != null)
            {
                int count;
                sessions.GetCount(out count);
                Marshal.ReleaseComObject(sessions);
            }
            if (sessionManager.RegisterSessionNotification(callback) == 0) sessionWatcher = callback;
        }

        // Programs that have sound open on this device right now, one entry per program
        public List<AppGroup> Apps()
        {
            var result = new List<AppGroup>();
            if (device == null) return result;
            object instance;
            if (device.Activate(ref sessionsIid, ClsctxAll, IntPtr.Zero, out instance) != 0) return result;
            var manager = instance as IAudioSessionManager2;
            IAudioSessionEnumerator sessions = null;
            try
            {
                if (manager == null || manager.GetSessionEnumerator(out sessions) != 0 || sessions == null) return result;
                int count;
                sessions.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 control;
                    if (sessions.GetSession(i, out control) != 0 || control == null) continue;
                    var session = AppSession.Create(control);
                    if (session == null) continue;
                    var group = result.Find(g => g.Key == session.Key);
                    if (group == null) result.Add(new AppGroup(session));
                    else group.Sessions.Add(session);
                }
            }
            finally
            {
                if (sessions != null) Marshal.ReleaseComObject(sessions);
                if (manager != null) Marshal.ReleaseComObject(manager);
            }
            result.Sort((a, b) => a.IsSystem != b.IsSystem ? (a.IsSystem ? 1 : -1) : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return result;
        }

        // Plays a short tone on the left, then on the right channel, through this device only. Blocks for about a second.
        public void PlayTestTone()
        {
            Guid clientIid = typeof(IAudioClient).GUID, renderIid = typeof(IAudioRenderClient).GUID;
            object instance;
            Check(device.Activate(ref clientIid, ClsctxAll, IntPtr.Zero, out instance));
            var client = (IAudioClient)instance;
            IntPtr format = IntPtr.Zero;
            IAudioRenderClient render = null;
            try
            {
                Check(client.GetMixFormat(out format));
                int tag = (ushort)Marshal.ReadInt16(format, 0), channels = (ushort)Marshal.ReadInt16(format, 2);
                int rate = Marshal.ReadInt32(format, 4), blockAlign = (ushort)Marshal.ReadInt16(format, 12), bits = (ushort)Marshal.ReadInt16(format, 14);
                bool isFloat = tag == 3;
                if (tag == 0xFFFE)
                {
                    var sub = new byte[16];
                    Marshal.Copy(new IntPtr(format.ToInt64() + 24), sub, 0, 16);
                    isFloat = new Guid(sub) == new Guid("00000003-0000-0010-8000-00aa00389b71");
                }
                if (isFloat ? bits != 32 : bits != 16 && bits != 24 && bits != 32)
                    throw new NotSupportedException("The device uses a " + bits + "-bit format that the test sound does not support.");
                Check(client.Initialize(0 /* shared */, 0, 10000000 /* 1 s */, 0, format, IntPtr.Zero));
                uint bufferFrames;
                Check(client.GetBufferSize(out bufferFrames));
                Check(client.GetService(ref renderIid, out instance));
                render = (IAudioRenderClient)instance;

                int frames = (int)Math.Min(bufferFrames, (uint)(rate * 0.8));
                int bytesPerSample = blockAlign / Math.Max(1, channels);
                var data = new byte[frames * blockAlign];
                int half = frames / 2, fade = Math.Max(1, rate / 100);
                for (int i = 0; i < frames; i++)
                {
                    int part = i < half ? 0 : 1, at = i - part * half;
                    double envelope = Math.Min(1.0, Math.Min(at, half - at) / (double)fade);
                    double sample = 0.25 * Math.Max(0.0, envelope) * Math.Sin(2 * Math.PI * 660 * i / rate);
                    for (int c = 0; c < channels; c++)
                    {
                        double value = channels == 1 || c == part ? sample : 0;
                        int offset = i * blockAlign + c * bytesPerSample;
                        if (isFloat) Buffer.BlockCopy(BitConverter.GetBytes((float)value), 0, data, offset, 4);
                        else
                        {
                            // Integer samples keep their top bytes: 16-bit = bytes 2-3, 24-bit = 1-3, 32-bit = 0-3
                            var bytes = BitConverter.GetBytes((int)(value * int.MaxValue));
                            Buffer.BlockCopy(bytes, 4 - bytesPerSample, data, offset, bytesPerSample);
                        }
                    }
                }
                IntPtr target;
                Check(render.GetBuffer((uint)frames, out target));
                Marshal.Copy(data, 0, target, data.Length);
                Check(render.ReleaseBuffer((uint)frames, 0));
                Check(client.Start());
                System.Threading.Thread.Sleep(frames * 1000 / rate + 150);
                client.Stop();
            }
            finally
            {
                if (render != null) Marshal.ReleaseComObject(render);
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                Marshal.ReleaseComObject(client);
            }
        }

        static void Check(int hr)
        {
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        }

        public void Dispose()
        {
            if (volume != null)
            {
                if (watcher != null) volume.UnregisterControlChangeNotify(watcher);
                Marshal.ReleaseComObject(volume);
            }
            if (sessionManager != null)
            {
                if (sessionWatcher != null) sessionManager.UnregisterSessionNotification(sessionWatcher);
                Marshal.ReleaseComObject(sessionManager);
            }
            sessionManager = null;
            sessionWatcher = null;
            if (meter != null) Marshal.ReleaseComObject(meter);
            if (device != null) Marshal.ReleaseComObject(device);
            volume = null;
            meter = null;
            watcher = null;
            device = null;
        }
    }

    // One audio session of one program on one device
    class AppSession
    {
        static Guid noContext = Guid.Empty;
        static readonly Dictionary<string, string> programNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Key, Name, ExePath, IconPath;
        public string Id, Instance;   // Id is the same again when the program is restarted, Instance is not
        public bool IsSystem, Active; // Active: it is playing or recording right now
        public uint ProcessId;
        IAudioSessionControl2 control;
        ISimpleAudioVolume volume;
        IAudioMeterInformation meter;

        // Null for sessions that have ended or whose program has exited
        public static AppSession Create(IAudioSessionControl2 control)
        {
            int state;
            uint pid;
            if (control.GetState(out state) != 0 || state == 2 /* expired */ || control.GetProcessId(out pid) != 0)
            {
                Marshal.ReleaseComObject(control);
                return null;
            }
            var s = new AppSession { IsSystem = control.IsSystemSoundsSession() == 0 };
            string display, icon;
            if (control.GetDisplayName(out display) != 0) display = null;
            if (control.GetIconPath(out icon) != 0) icon = null;
            if (s.IsSystem)
            {
                s.Key = "system";
                s.Name = "System sounds";
                s.IconPath = string.IsNullOrEmpty(icon) ? @"%SystemRoot%\System32\AudioSrv.Dll,-203" : icon.TrimStart('@');
            }
            else
            {
                var info = ProcessInfo(pid);
                if (info == null) { Marshal.ReleaseComObject(control); return null; }
                s.ExePath = info[0];
                s.Key = info[0].ToLowerInvariant();
                s.Name = !string.IsNullOrEmpty(display) && !display.StartsWith("@") ? display : info[1];
                if (!string.IsNullOrEmpty(icon) && !icon.StartsWith("@")) s.IconPath = icon;
            }
            // Should a session ever come without its volume control, the program is listed anyway, with its meter but no slider
            s.ProcessId = pid;
            s.Active = state == 1;
            if (control.GetSessionIdentifier(out s.Id) != 0 || string.IsNullOrEmpty(s.Id)) s.Id = s.Key;
            if (control.GetSessionInstanceIdentifier(out s.Instance) != 0 || string.IsNullOrEmpty(s.Instance)) s.Instance = s.Id + "|" + pid;
            s.control = control;
            s.volume = control as ISimpleAudioVolume;
            s.meter = control as IAudioMeterInformation;
            return s;
        }

        // { exe path, program name }; the name is the file description, e.g. "Google Chrome", otherwise the file name.
        // Names are kept per exe, not per process id: Windows gives the id of a closed program to another one.
        static string[] ProcessInfo(uint pid)
        {
            IntPtr process = NativeMethods.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
            if (process == IntPtr.Zero) return null;
            try
            {
                var path = new System.Text.StringBuilder(1024);
                int size = path.Capacity;
                if (!NativeMethods.QueryFullProcessImageName(process, 0, path, ref size)) return null;
                string exe = path.ToString(), name;
                lock (programNames) if (programNames.TryGetValue(exe, out name)) return new[] { exe, name };
                try { name = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription; } catch (Exception) { }
                if (string.IsNullOrWhiteSpace(name)) name = System.IO.Path.GetFileNameWithoutExtension(exe);
                name = name.Trim();
                lock (programNames) programNames[exe] = name;
                return new[] { exe, name };
            }
            finally { NativeMethods.CloseHandle(process); }
        }

        public bool HasVolume { get { return volume != null; } }

        public float GetVolume()
        {
            float level;
            return volume != null && volume.GetMasterVolume(out level) == 0 ? level : 0f;
        }

        public void SetVolume(float level) { if (volume != null) volume.SetMasterVolume(Math.Max(0f, Math.Min(1f, level)), ref noContext); }

        public bool GetMuted()
        {
            bool muted;
            return volume != null && volume.GetMute(out muted) == 0 && muted;
        }

        public void SetMuted(bool muted) { if (volume != null) volume.SetMute(muted, ref noContext); }

        public float GetPeak()
        {
            float peak;
            return meter != null && meter.GetPeakValue(out peak) == 0 ? peak : 0f;
        }

        // The volume, meter and session control are one COM object
        public void Release()
        {
            if (control != null) Marshal.ReleaseComObject(control);
            control = null;
            volume = null;
            meter = null;
        }
    }

    // All sessions of one program on one device (a browser often has several), shown as one slider
    class AppGroup : IVolume
    {
        public readonly List<AppSession> Sessions = new List<AppSession>();
        public readonly string Key, Name, ExePath, IconPath;
        public readonly bool IsSystem;

        public AppGroup(AppSession first)
        {
            Sessions.Add(first);
            Key = first.Key;
            Name = first.Name;
            ExePath = first.ExePath;
            IconPath = first.IconPath;
            IsSystem = first.IsSystem;
        }

        public bool HasVolume { get { return Sessions.Any(s => s.HasVolume); } }

        // "firefox.exe", or "system" for System sounds. Without the folder, which has the version in it for some programs.
        public string Exe { get { return IsSystem ? "system" : System.IO.Path.GetFileName(ExePath ?? Key).ToLowerInvariant(); } }

        public IEnumerable<uint> ProcessIds { get { return Sessions.Where(s => s.ProcessId != 0).Select(s => s.ProcessId).Distinct(); } }

        public float Volume
        {
            get { return Sessions.Count == 0 ? 0f : Sessions.Max(s => s.GetVolume()); }
            set { foreach (var s in Sessions) s.SetVolume(value); }
        }

        public bool Muted
        {
            get { return Sessions.Count > 0 && Sessions.All(s => s.GetMuted()); }
            set { foreach (var s in Sessions) s.SetMuted(value); }
        }

        public float Peak { get { return Sessions.Count == 0 ? 0f : Sessions.Max(s => s.GetPeak()); } }

        public void Release()
        {
            foreach (var s in Sessions) s.Release();
            Sessions.Clear();
        }
    }

    // Which device a program plays through when it isn't the Windows default: what "App volume and device preferences"
    // sets in Windows. Uses an undocumented interface (Windows 10 1803 and later); Windows remembers the choice per program.
    static class AppRouting
    {
        const string RenderInterface = "{e6327cad-dcec-4949-ae8a-991e976a79d2}", CaptureInterface = "{2eef81be-33fa-4800-9670-1cd474972c3f}";

        // Null when this Windows doesn't have it
        static object Factory()
        {
            IntPtr name;
            const string className = "Windows.Media.Internal.AudioPolicyConfig";
            if (NativeMethods.WindowsCreateString(className, className.Length, out name) != 0) return null;
            try
            {
                foreach (var iid in new[] { typeof(IAudioPolicyConfigFactory).GUID, typeof(IAudioPolicyConfigFactoryOld).GUID })
                {
                    Guid wanted = iid;
                    IntPtr factory;
                    if (NativeMethods.RoGetActivationFactory(name, ref wanted, out factory) != 0 || factory == IntPtr.Zero) continue;
                    try { return Marshal.GetObjectForIUnknown(factory); }
                    finally { Marshal.Release(factory); }
                }
                return null;
            }
            finally { NativeMethods.WindowsDeleteString(name); }
        }

        // The endpoint id the program is set to, or null for the Windows default
        public static string Get(uint processId, EDataFlow flow)
        {
            var factory = Factory();
            if (factory == null) return null;
            try
            {
                IntPtr value;
                var modern = factory as IAudioPolicyConfigFactory;
                int hr = modern != null ? modern.GetPersistedDefaultAudioEndpoint(processId, flow, ERole.Multimedia, out value)
                                        : ((IAudioPolicyConfigFactoryOld)factory).GetPersistedDefaultAudioEndpoint(processId, flow, ERole.Multimedia, out value);
                if (hr != 0 || value == IntPtr.Zero) return null;
                try
                {
                    uint length;
                    string text = Marshal.PtrToStringUni(NativeMethods.WindowsGetStringRawBuffer(value, out length), (int)length);
                    // \\?\SWD#MMDEVAPI#{0.0.0.00000000}.{guid}#{interface guid}
                    int start = text.IndexOf("MMDEVAPI#", StringComparison.OrdinalIgnoreCase), end = text.LastIndexOf("#{", StringComparison.Ordinal);
                    return start >= 0 && end > start ? text.Substring(start + 9, end - start - 9) : null;
                }
                finally { NativeMethods.WindowsDeleteString(value); }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }

        // id null = back to the Windows default
        public static void Set(IEnumerable<uint> processIds, EDataFlow flow, string id)
        {
            var factory = Factory();
            if (factory == null) throw new NotSupportedException("This version of Windows can't set a device per program.");
            IntPtr value = IntPtr.Zero;
            try
            {
                if (id != null)
                {
                    string full = @"\\?\SWD#MMDEVAPI#" + id + "#" + (flow == EDataFlow.Capture ? CaptureInterface : RenderInterface);
                    if (NativeMethods.WindowsCreateString(full, full.Length, out value) != 0) throw new OutOfMemoryException();
                }
                var modern = factory as IAudioPolicyConfigFactory;
                foreach (uint pid in processIds)
                    foreach (ERole role in new[] { ERole.Multimedia, ERole.Console })
                    {
                        int hr = modern != null ? modern.SetPersistedDefaultAudioEndpoint(pid, flow, role, value)
                                                : ((IAudioPolicyConfigFactoryOld)factory).SetPersistedDefaultAudioEndpoint(pid, flow, role, value);
                        // Remote Desktop's Remote Audio and similar virtual devices can't take a single program
                        if ((uint)hr == 0x80070057) throw new InvalidOperationException("Windows doesn't let a single program use this device.");
                        if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                    }
            }
            finally
            {
                if (value != IntPtr.Zero) NativeMethods.WindowsDeleteString(value);
                Marshal.ReleaseComObject(factory);
            }
        }
    }

    [ComVisible(true)]
    public class VolumeWatcher : IAudioEndpointVolumeCallback
    {
        readonly Action changed;

        public VolumeWatcher(Action changed) { this.changed = changed; }

        // Called on a Windows audio thread, like DeviceWatcher
        public int OnNotify(IntPtr notifyData) { changed(); return 0; }
    }

    static class IconLoader
    {
        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        // iconPath looks like "%windir%\system32\mmres.dll,-3011"; a negative index is a resource id
        public static IntPtr ExtractHandle(string iconPath, int size)
        {
            if (string.IsNullOrEmpty(iconPath)) return IntPtr.Zero;
            string file = iconPath;
            int index = 0;
            int comma = iconPath.LastIndexOf(',');
            if (comma > 0 && int.TryParse(iconPath.Substring(comma + 1).Trim(), out index)) file = iconPath.Substring(0, comma);
            file = Environment.ExpandEnvironmentVariables(file.Trim().Trim('"'));
            var handles = new IntPtr[1];
            var ids = new uint[1];
            uint count = NativeMethods.PrivateExtractIcons(file, index, size, size, handles, ids, 1, 0);
            return count == 1 ? handles[0] : IntPtr.Zero;
        }

        public static Bitmap Load(string iconPath, int size)
        {
            string key = (iconPath ?? "") + "|" + size;
            Bitmap bitmap;
            if (cache.TryGetValue(key, out bitmap)) return bitmap;
            IntPtr handle = ExtractHandle(iconPath, size);
            if (handle != IntPtr.Zero)
            {
                using (var icon = Icon.FromHandle(handle)) bitmap = icon.ToBitmap();
                NativeMethods.DestroyIcon(handle);
            }
            cache[key] = bitmap;
            return bitmap;
        }
    }
}
