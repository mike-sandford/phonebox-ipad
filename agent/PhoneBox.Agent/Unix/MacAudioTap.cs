using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

/// <summary>
/// A Core Audio tap of everything the Mac plays (macOS 14.2 or later), for the Spectrum bars widget: a global stereo
/// process tap, a private aggregate device that has the tap as its input, and an IO proc that hands each buffer on as
/// mono float samples. No audio is kept or sent anywhere; the caller reduces it to band levels.
/// macOS asks once for "System Audio Recording" (Privacy &amp; Security › Screen &amp; System Audio Recording). Until it
/// is allowed the tap runs but delivers silence.
/// </summary>
internal sealed class MacAudioTap : IDisposable
{
    private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Foundation = "/System/Library/Frameworks/Foundation.framework/Foundation";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    private const uint SystemObject = 1; // kAudioObjectSystemObject
    private const uint ScopeGlobal = 0x676C6F62; // 'glob'
    private const uint ElementMain = 0;
    private const uint DefaultOutputDevice = 0x644F7574; // 'dOut'
    private const uint DeviceUid = 0x75696420; // 'uid '
    private const uint TapFormat = 0x74666D74; // 'tfmt'
    private const uint FormatLinearPcm = 0x6C70636D; // 'lpcm'
    private const uint FlagIsFloat = 1, FlagIsNonInterleaved = 1u << 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct Address { public uint Selector, Scope, Element; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamDescription
    {
        public double SampleRate;
        public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
    }

    /// <summary>OSStatus (AudioObjectID, const AudioTimeStamp*, const AudioBufferList* in, const AudioTimeStamp*, AudioBufferList* out, const AudioTimeStamp*, void*)</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IoProc(uint device, nint now, nint input, nint inputTime, nint output, nint outputTime, nint client);

    [DllImport(CoreAudio)] private static extern int AudioObjectGetPropertyData(uint id, ref Address address, uint qualifierSize, nint qualifier, ref uint size, out uint data);
    [DllImport(CoreAudio, EntryPoint = "AudioObjectGetPropertyData")] private static extern int AudioObjectGetPropertyDataPtr(uint id, ref Address address, uint qualifierSize, nint qualifier, ref uint size, out nint data);
    [DllImport(CoreAudio, EntryPoint = "AudioObjectGetPropertyData")] private static extern int AudioObjectGetPropertyDataFormat(uint id, ref Address address, uint qualifierSize, nint qualifier, ref uint size, out StreamDescription data);
    [DllImport(CoreAudio)] private static extern int AudioHardwareCreateProcessTap(nint description, out uint tap);
    [DllImport(CoreAudio)] private static extern int AudioHardwareDestroyProcessTap(uint tap);
    [DllImport(CoreAudio)] private static extern int AudioHardwareCreateAggregateDevice(nint description, out uint device);
    [DllImport(CoreAudio)] private static extern int AudioHardwareDestroyAggregateDevice(uint device);
    [DllImport(CoreAudio)] private static extern int AudioDeviceCreateIOProcID(uint device, IoProc proc, nint client, out nint procId);
    [DllImport(CoreAudio)] private static extern int AudioDeviceDestroyIOProcID(uint device, nint procId);
    [DllImport(CoreAudio)] private static extern int AudioDeviceStart(uint device, nint procId);
    [DllImport(CoreAudio)] private static extern int AudioDeviceStop(uint device, nint procId);
    [DllImport(CoreFoundation)] private static extern void CFRelease(nint value);

    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC)] private static extern nint objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint receiver, nint selector, nint a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint receiver, nint selector, nint a, nint b);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendBool(nint receiver, nint selector, [MarshalAs(UnmanagedType.I1)] bool a);

    private uint _tapId, _deviceId;
    private nint _procId, _description;
    private readonly IoProc _proc; // kept here so the collector leaves the callback alone while Core Audio holds it
    private readonly Action<float[], int> _onSamples;
    private float[] _scratch = new float[4096];
    private float[] _mono = new float[4096];
    private int _disposed;

    public double SampleRate { get; private set; }
    public int Channels { get; private set; }
    private bool _nonInterleaved;

    private MacAudioTap(Action<float[], int> onSamples)
    {
        _onSamples = onSamples;
        _proc = OnIo;
    }

    /// <summary>Starts tapping; throws with the reason when this Mac cannot (older than 14.2, no output device…).</summary>
    public static MacAudioTap Start(Action<float[], int> onSamples)
    {
        var tap = new MacAudioTap(onSamples);
        try { tap.Open(); }
        catch { tap.Dispose(); throw; }
        return tap;
    }

    private static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidOperationException($"{what} failed ({FourCc(status)})");
    }

    /// <summary>An OSStatus as Core Audio's four letters ('!obj') when it is one, else the number.</summary>
    internal static string FourCc(int status)
    {
        var b = new[] { (byte)(status >> 24), (byte)(status >> 16), (byte)(status >> 8), (byte)status };
        return b.All(c => c is >= 32 and < 127) ? $"'{System.Text.Encoding.ASCII.GetString(b)}'" : status.ToString();
    }

    private static nint Sel(string name) => sel_registerName(name);
    private static nint Class(string name) => objc_getClass(name);

    private static nint NSString(string value)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(value);
        try { return Send(Class("NSString"), Sel("stringWithUTF8String:"), utf8); }
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    private static string? ManagedString(nint nsString) =>
        nsString == 0 ? null : Marshal.PtrToStringUTF8(Send(nsString, Sel("UTF8String")));

    private static nint NSBool(bool value) => SendBool(Class("NSNumber"), Sel("numberWithBool:"), value);

    private static nint Dictionary(params (string Key, nint Value)[] entries)
    {
        var dict = Send(Class("NSMutableDictionary"), Sel("dictionary"));
        foreach (var (key, value) in entries) Send(dict, Sel("setObject:forKey:"), value, NSString(key));
        return dict;
    }

    private static nint Array(params nint[] items)
    {
        var array = Send(Class("NSMutableArray"), Sel("array"));
        foreach (var item in items) Send(array, Sel("addObject:"), item);
        return array;
    }

    /// <summary>The UID of the default output device, or null when there is none.</summary>
    public static string? DefaultOutputUid()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var address = new Address { Selector = DefaultOutputDevice, Scope = ScopeGlobal, Element = ElementMain };
        uint size = 4;
        if (AudioObjectGetPropertyData(SystemObject, ref address, 0, 0, ref size, out var device) != 0 || device == 0) return null;
        address.Selector = DeviceUid;
        size = (uint)IntPtr.Size;
        if (AudioObjectGetPropertyDataPtr(device, ref address, 0, 0, ref size, out var uid) != 0 || uid == 0) return null;
        var pool = objc_autoreleasePoolPush();
        try { return ManagedString(uid); }
        finally { objc_autoreleasePoolPop(pool); CFRelease(uid); }
    }

    private void Open()
    {
        // the classes below live in these frameworks; loading them by path makes objc_getClass find them
        NativeLibrary.Load(Foundation);
        NativeLibrary.Load(CoreAudio);
        var tapClass = Class("CATapDescription");
        if (tapClass == 0) throw new PlatformNotSupportedException("tapping the Mac's audio needs macOS 14.2 or later");
        var output = DefaultOutputUid() ?? throw new InvalidOperationException("no output device");

        var pool = objc_autoreleasePoolPush();
        try
        {
            // everything the Mac plays, mixed to stereo, excluding no process; the sound itself is not muted
            _description = Send(Send(tapClass, Sel("alloc")), Sel("initStereoGlobalTapButExcludeProcesses:"), Array());
            if (_description == 0) throw new InvalidOperationException("CATapDescription could not be made");
            SendBool(_description, Sel("setPrivate:"), true);
            Send(_description, Sel("setName:"), NSString("PhoneBox spectrum"));
            Check(AudioHardwareCreateProcessTap(_description, out _tapId), "AudioHardwareCreateProcessTap");
            var tapUuid = ManagedString(Send(Send(_description, Sel("UUID")), Sel("UUIDString")))
                ?? throw new InvalidOperationException("the tap has no UUID");

            var format = new Address { Selector = TapFormat, Scope = ScopeGlobal, Element = ElementMain };
            var size = (uint)Marshal.SizeOf<StreamDescription>();
            Check(AudioObjectGetPropertyDataFormat(_tapId, ref format, 0, 0, ref size, out var asbd), "reading the tap's format");
            if (asbd.FormatId != FormatLinearPcm || (asbd.FormatFlags & FlagIsFloat) == 0 || asbd.BitsPerChannel != 32)
                throw new NotSupportedException($"the tap's format is not 32-bit float (flags {asbd.FormatFlags}, {asbd.BitsPerChannel} bits)");
            SampleRate = asbd.SampleRate > 0 ? asbd.SampleRate : 48000;
            Channels = (int)Math.Max(1, asbd.ChannelsPerFrame);
            _nonInterleaved = (asbd.FormatFlags & FlagIsNonInterleaved) != 0;

            // a private aggregate device clocked by the default output, with the tap as its input
            var aggregate = Dictionary(
                ("name", NSString("PhoneBox spectrum")),
                ("uid", NSString("net.oxog.phonebox.spectrum." + Guid.NewGuid().ToString("N"))),
                ("master", NSString(output)),
                ("private", NSBool(true)),
                ("stacked", NSBool(false)),
                ("tapautostart", NSBool(true)),
                ("subdevices", Array(Dictionary(("uid", NSString(output))))),
                ("taps", Array(Dictionary(("drift", NSBool(true)), ("uid", NSString(tapUuid))))));
            Check(AudioHardwareCreateAggregateDevice(aggregate, out _deviceId), "AudioHardwareCreateAggregateDevice");
        }
        finally { objc_autoreleasePoolPop(pool); }

        Check(AudioDeviceCreateIOProcID(_deviceId, _proc, 0, out _procId), "AudioDeviceCreateIOProcID");
        Check(AudioDeviceStart(_deviceId, _procId), "AudioDeviceStart");
    }

    /// <summary>Core Audio's IO thread: the input buffers (the tap) downmixed to mono and handed on.</summary>
    private int OnIo(uint device, nint now, nint input, nint inputTime, nint output, nint outputTime, nint client)
    {
        try
        {
            if (input == 0 || Volatile.Read(ref _disposed) != 0) return 0;
            var count = MonoFrom(input, Channels, ref _scratch, ref _mono);
            if (count > 0) _onSamples(_mono, count);
        }
        catch { } // nothing may escape into Core Audio's thread
        return 0;
    }

    /// <summary>
    /// The frames of an AudioBufferList of 32-bit floats as mono in <paramref name="mono"/>: interleaved channels in one
    /// buffer, or one buffer per channel. Stereo is averaged; wider layouts are scaled like stereo (as on Windows).
    /// Only the last buffers, <paramref name="tapChannels"/> channels' worth, are read: the aggregate device lists the
    /// tap's stream after any input of its clock device (a headset's microphone), which must never reach the bars.
    /// </summary>
    internal static int MonoFrom(nint list, int tapChannels, ref float[] scratch, ref float[] mono)
    {
        // AudioBufferList: UInt32 mNumberBuffers, then (8-byte aligned) AudioBuffer { UInt32 channels; UInt32 bytes; void* data }
        var buffers = Marshal.ReadInt32(list);
        if (buffers <= 0 || buffers > 64) return 0;
        // the first buffer of the tap: walk back from the end until its channels are covered
        var first = buffers - 1;
        for (var have = Math.Max(1, Marshal.ReadInt32(list + 8 + first * 16)); first > 0 && have < tapChannels; )
            have += Math.Max(1, Marshal.ReadInt32(list + 8 + --first * 16));
        var frames = -1;
        var totalChannels = 0;
        for (var b = first; b < buffers; b++)
        {
            var entry = list + 8 + b * 16;
            var channels = Math.Max(1, Marshal.ReadInt32(entry));
            var bytes = Marshal.ReadInt32(entry + 4);
            var data = Marshal.ReadIntPtr(entry + 8);
            if (data == 0 || bytes <= 0) continue;
            var samples = bytes / 4;
            var bufferFrames = samples / channels;
            if (frames < 0)
            {
                frames = bufferFrames;
                if (mono.Length < frames) mono = new float[frames];
                System.Array.Clear(mono, 0, frames);
            }
            var n = Math.Min(frames, bufferFrames);
            if (scratch.Length < samples) scratch = new float[samples];
            Marshal.Copy(data, scratch, 0, samples);
            for (var i = 0; i < n; i++)
            {
                float sum = 0;
                for (var c = 0; c < channels; c++) sum += scratch[i * channels + c];
                mono[i] += sum;
            }
            totalChannels += channels;
        }
        if (frames <= 0) return 0;
        var scale = 1f / Math.Min(Math.Max(totalChannels, 1), 2);
        for (var i = 0; i < frames; i++) mono[i] *= scale;
        return frames;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        if (_deviceId != 0 && _procId != 0)
        {
            AudioDeviceStop(_deviceId, _procId);
            AudioDeviceDestroyIOProcID(_deviceId, _procId);
        }
        if (_deviceId != 0) AudioHardwareDestroyAggregateDevice(_deviceId);
        if (_tapId != 0) AudioHardwareDestroyProcessTap(_tapId);
        if (_description != 0) Send(_description, Sel("release"));
        _deviceId = _tapId = 0;
        _procId = _description = 0;
    }
}
