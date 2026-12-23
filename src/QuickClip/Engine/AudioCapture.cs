using System.Runtime.InteropServices;

namespace QuickClip.Engine;

public sealed record AudioDevice(string Id, string Name);

/// <summary>
/// Records either what the PC is playing or a microphone into an <see cref="AudioRing"/>.
/// Follows the default device, so plugging in a headset mid-game keeps working.
/// </summary>
public sealed class AudioCapture : IDisposable
{
    private readonly bool _loopback;
    private readonly string _deviceId;
    private readonly AudioRing _ring;
    private readonly Thread _thread;
    private volatile bool _stop;

    /// <summary>Seconds between the newest sound being heard and it arriving here. A sanity check on its timestamps.</summary>
    public double ArrivalDelay { get; private set; }

    public AudioCapture(bool loopback, string deviceId, AudioRing ring)
    {
        (_loopback, _deviceId, _ring) = (loopback, deviceId, ring);
        _thread = new Thread(Loop) { IsBackground = true, Name = loopback ? "Game audio" : "Mic", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(2000);
    }

    private void Loop()
    {
        string? lastError = null;
        while (!_stop)
        {
            try
            {
                CaptureUntilDeviceChanges();
                lastError = null;
            }
            catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException)
            {
                if (e.Message != lastError) Log.Write($"{(_loopback ? "Game sound" : "Microphone")} unavailable, will keep trying: {e.Message}");
                lastError = e.Message;
                for (var i = 0; i < 20 && !_stop; i++) Thread.Sleep(100);
            }
        }
    }

    private void CaptureUntilDeviceChanges()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        try
        {
            if (_deviceId != "" && enumerator.GetDevice(_deviceId, out var chosen) >= 0
                && chosen.GetState(out var state) >= 0 && state == 1) device = chosen;
            var followDefault = device == null;
            device ??= DefaultDevice(enumerator);
            device.GetId(out var id);

            var iid = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, 0, out var obj));
            client = (IAudioClient)obj;

            var format = new WAVEFORMATEX
            {
                FormatTag = 1, Channels = 2, SamplesPerSec = AudioRing.Rate, BitsPerSample = 16,
                BlockAlign = 4, AvgBytesPerSec = AudioRing.Rate * 4,
            };
            // Windows converts whatever the device uses (5.1, 96 kHz, mono mics...) to this one format.
            const uint autoConvert = 0x80000000, betterQuality = 0x08000000, loopback = 0x00020000;
            var flags = autoConvert | betterQuality | (_loopback ? loopback : 0);
            Marshal.ThrowExceptionForHR(client.Initialize(0, flags, 2_000_000, 0, ref format, 0));
            iid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out obj));
            capture = (IAudioCaptureClient)obj;
            Marshal.ThrowExceptionForHR(client.Start());

            var buffer = Array.Empty<short>();
            var nextDeviceCheck = Clock.Now + 2;
            var early = 0.0;
            while (!_stop)
            {
                Thread.Sleep(10);
                while (true)
                {
                    Marshal.ThrowExceptionForHR(capture.GetNextPacketSize(out var waiting));
                    if (waiting == 0) break;
                    Marshal.ThrowExceptionForHR(capture.GetBuffer(out var data, out var frames, out var bufferFlags, out _, out var qpc));
                    var n = (int)frames * 2;
                    if (buffer.Length < n) buffer = new short[n];
                    const uint silent = 2, badTimestamp = 4;
                    if ((bufferFlags & silent) != 0) Array.Clear(buffer, 0, n);
                    else Marshal.Copy(data, buffer, 0, n);
                    Marshal.ThrowExceptionForHR(capture.ReleaseBuffer(frames));
                    var time = (bufferFlags & badTimestamp) != 0 ? Clock.Now - frames / (double)AudioRing.Rate : qpc / 1e7;
                    // Wireless headsets and virtual devices stamp sound with when it will be heard, which can be
                    // 150 ms ahead of the picture. Sound can't arrive before it exists, so shift by however early it seems.
                    early = Math.Min(early, Clock.Now - time - frames / (double)AudioRing.Rate);
                    time += early;
                    ArrivalDelay = Clock.Now - time - frames / (double)AudioRing.Rate;
                    _ring.Write(time, buffer.AsSpan(0, n));
                }

                if (followDefault && Clock.Now > nextDeviceCheck)
                {
                    nextDeviceCheck = Clock.Now + 2;
                    var current = DefaultDevice(enumerator);
                    current.GetId(out var currentId);
                    Marshal.ReleaseComObject(current);
                    if (currentId != id) return;
                }
            }
        }
        finally
        {
            client?.Stop();
            foreach (var o in new object?[] { capture, client, device, enumerator })
                if (o != null) Marshal.ReleaseComObject(o);
        }
    }

    private IMMDevice DefaultDevice(IMMDeviceEnumerator e)
    {
        Marshal.ThrowExceptionForHR(e.GetDefaultAudioEndpoint(_loopback ? 0 : 1, 0, out var device));
        return device;
    }

    public static List<AudioDevice> Microphones()
    {
        var list = new List<AudioDevice>();
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(1, 1, out var devices));
            devices.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                devices.Item(i, out var device);
                device.GetId(out var id);
                device.OpenPropertyStore(0, out var store);
                var key = new PROPERTYKEY { Id = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
                store.GetValue(ref key, out var value);
                list.Add(new AudioDevice(id, (value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null) ?? "Microphone"));
                PropVariantClear(ref value);
            }
        }
        catch (COMException e) { Log.Write($"Could not list microphones: {e.Message}"); }
        return list;
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT value);

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEX
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Size;
    }

    [StructLayout(LayoutKind.Sequential)] private struct PROPERTYKEY { public Guid Id; public uint Pid; }
    [StructLayout(LayoutKind.Sequential)] private struct PROPVARIANT { public ushort Type, R1, R2, R3; public nint Pointer; public nint Pointer2; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(); void GetAt();
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, ref WAVEFORMATEX format, nint session);
        void GetBufferSize(); void GetStreamLatency(); void GetCurrentPadding(); void IsFormatSupported(); void GetMixFormat(); void GetDevicePeriod();
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        void Reset(); void SetEventHandle();
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
