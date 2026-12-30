using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace Y70Panel;

public sealed record AppVolume(string Key, string Name, float Volume, bool Muted, Action<float> Set, Action<bool> Mute);

/// <summary>Lautstärke von Standardgerät, Mikrofon und einzelnen Programmen über Windows Core Audio.</summary>
public sealed class AudioService
{
    readonly IMMDeviceEnumerator _devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
    readonly Dictionary<int, string> _names = [];
    static Guid _none = Guid.Empty;

    IMMDevice? Default(int flow) => _devices.GetDefaultAudioEndpoint(flow, 0, out var d) == 0 ? d : null;

    static T? Activate<T>(IMMDevice? device) where T : class
    {
        var id = typeof(T).GUID;
        return device != null && device.Activate(ref id, 23, IntPtr.Zero, out var o) == 0 ? (T)o : null;
    }

    IAudioEndpointVolume? Endpoint(bool mic) => Activate<IAudioEndpointVolume>(Default(mic ? 1 : 0));

    public (float Volume, bool Muted)? Read(bool mic)
    {
        if (Endpoint(mic) is not { } v || v.GetMasterVolumeLevelScalar(out float level) != 0 || v.GetMute(out bool mute) != 0) return null;
        return (level, mute);
    }
    public void SetVolume(float value) => Endpoint(false)?.SetMasterVolumeLevelScalar(Math.Clamp(value, 0, 1), ref _none);
    public void SetMute(bool mic, bool mute) => Endpoint(mic)?.SetMute(mute, ref _none);

    public string DeviceName(bool mic)
    {
        if (Default(mic ? 1 : 0) is not { } d || d.OpenPropertyStore(0, out var store) != 0) return "";
        var key = new PropertyKey { Format = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
        if (store.GetValue(ref key, out var v) != 0) return "";
        try { return v.Type == 31 ? Marshal.PtrToStringUni(v.Pointer) ?? "" : ""; }
        finally { PropVariantClear(ref v); }
    }

    /// <summary>Alle Programme mit offenem Tonausgang. Mehrere Tonspuren desselben Programms werden zusammen geregelt.</summary>
    public List<AppVolume> Apps()
    {
        var found = new List<(string Name, ISimpleAudioVolume Volume)>();
        if (Activate<IAudioSessionManager2>(Default(0)) is not { } manager || manager.GetSessionEnumerator(out var list) != 0) return [];
        list.GetCount(out int count);
        for (int i = 0; i < count; i++)
        {
            if (list.GetSession(i, out var control) != 0 || control is not IAudioSessionControl2 session || control is not ISimpleAudioVolume volume) continue;
            if (session.GetState(out int state) != 0 || state == 2) continue;
            session.GetProcessId(out int pid);
            if (session.IsSystemSoundsSession() == 0) found.Add(("Systemtöne", volume));
            else if (pid != 0 && NameOf(pid) is { } name) found.Add((name, volume));
        }
        return [.. found.GroupBy(f => f.Name).OrderBy(g => g.Key == "Systemtöne").ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(g =>
        {
            var parts = g.Select(x => x.Volume).ToArray();
            parts[0].GetMasterVolume(out float level); parts[0].GetMute(out bool mute);
            return new AppVolume(g.Key, g.Key, level, mute,
                v => { foreach (var p in parts) p.SetMasterVolume(Math.Clamp(v, 0, 1), ref _none); },
                m => { foreach (var p in parts) p.SetMute(m, ref _none); });
        })];
    }

    string? NameOf(int pid)
    {
        if (_names.TryGetValue(pid, out var known)) return known;
        try
        {
            using var p = Process.GetProcessById(pid);
            string name = p.ProcessName;
            try { if (p.MainModule?.FileVersionInfo.FileDescription is { Length: > 1 and < 40 } d) name = d.Trim(); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException) { }
            if (_names.Count > 200) _names.Clear();
            return _names[pid] = name;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }   // schon beendet
    }

    // ---------- Core Audio ----------
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, int context, IntPtr param, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
    }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Sequential)] struct PropVariant { public short Type, R1, R2, R3; public IntPtr Pointer, Second; }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr n);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr n);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float db, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr id, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr id, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator list);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, ref Guid context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out int pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(int optOut);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}

public sealed record Track(string Title, string Artist, string App, bool Playing, BitmapImage? Cover);

/// <summary>Was gerade abgespielt wird, aus der Windows-Mediensteuerung (Spotify, Browser, Player).</summary>
public sealed class MediaService
{
    GlobalSystemMediaTransportControlsSessionManager? _manager;
    string _coverKey = "";
    BitmapImage? _cover;

    async Task<GlobalSystemMediaTransportControlsSession?> Session() =>
        (_manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).GetCurrentSession();

    public async Task<Track?> Read()
    {
        try
        {
            if (await Session() is not { } session || await session.TryGetMediaPropertiesAsync() is not { } p) return null;
            var app = AppName(session.SourceAppUserModelId);
            var key = $"{app}|{p.Title}|{p.Artist}|{p.Thumbnail != null}";
            if (key != _coverKey) { _coverKey = key; _cover = await Load(p.Thumbnail); }
            return new(p.Title, p.Artist, app, session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, _cover);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or UnauthorizedAccessException) { _manager = null; return null; }
    }

    static async Task<BitmapImage?> Load(Windows.Storage.Streams.IRandomAccessStreamReference? source)
    {
        if (source == null) return null;
        try
        {
            using var stream = await source.OpenReadAsync();
            var copy = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(copy);
            copy.Position = 0;
            var b = new BitmapImage();
            b.BeginInit(); b.StreamSource = copy; b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 600; b.EndInit(); b.Freeze();
            return b;
        }
        catch (Exception e) when (e is COMException or IOException or NotSupportedException or FileFormatException) { return null; }
    }

    static string AppName(string id)
    {
        var name = id.Split('!')[0].Split('_')[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        name = name.Split('.')[^1];
        return name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : "";
    }

    public enum Key : byte { Next = 0xB0, Previous = 0xB1, PlayPause = 0xB3 }

    /// <summary>Medientaste statt Sitzungsbefehl: das verstehen auch Programme, die sich nicht bei Windows anmelden.</summary>
    public static void Press(Key key) { keybd_event((byte)key, 0, 1, UIntPtr.Zero); keybd_event((byte)key, 0, 3, UIntPtr.Zero); }
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, int flags, UIntPtr extra);
}
