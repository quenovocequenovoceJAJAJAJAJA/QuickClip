using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickClip.Engine;

public enum Quality { Small, Balanced, High }
public enum VideoCodec { H264, Hevc }

public sealed class Settings
{
    public int ClipSeconds { get; set; } = 30;
    public uint HotkeyModifiers { get; set; }          // MOD_ALT 1, MOD_CONTROL 2, MOD_SHIFT 4
    public uint HotkeyVirtualKey { get; set; } = 0x77; // F8
    public string ClipsFolder { get; set; } = AppPaths.DefaultClips;
    public string Display { get; set; } = "";          // "" = main screen
    public int MaxHeight { get; set; }                 // 0 = same as the screen
    public int Fps { get; set; } = 60;
    public Quality Quality { get; set; } = Quality.Balanced;
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    public bool ForceCpuEncoding { get; set; }
    public bool RecordSystemAudio { get; set; } = true;
    public int SystemVolume { get; set; } = 100;
    public bool RecordMic { get; set; }
    public int MicVolume { get; set; } = 100;
    public string MicDevice { get; set; } = "";        // "" = Windows default
    public bool PlaySound { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
    public bool SkipLinkQuestion { get; set; }
    public string CatboxAccount { get; set; } = ""; // encrypted, see Secret

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static string FilePath => Path.Combine(AppPaths.Data, "settings.json");

    [JsonIgnore] public bool IsFirstRun { get; private set; }

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Sanitize(JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings());
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Write($"Settings could not be read, using defaults: {e.Message}");
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch (Exception) { }
            return new Settings();
        }
        return new Settings { IsFirstRun = true };
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.Data);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
        IsFirstRun = false;
    }

    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this, Json), Json)!;

    private static Settings Sanitize(Settings s)
    {
        s.ClipSeconds = Math.Clamp(s.ClipSeconds, 10, 600);
        s.Fps = Math.Clamp(s.Fps, 15, 240);
        s.MaxHeight = s.MaxHeight <= 0 ? 0 : Math.Clamp(s.MaxHeight, 360, 4320);
        s.SystemVolume = Math.Clamp(s.SystemVolume, 0, 200);
        s.MicVolume = Math.Clamp(s.MicVolume, 0, 200);
        if (s.HotkeyVirtualKey == 0) s.HotkeyVirtualKey = 0x77;
        if (string.IsNullOrWhiteSpace(s.ClipsFolder)) s.ClipsFolder = AppPaths.DefaultClips;
        s.Display ??= "";
        s.MicDevice ??= "";
        s.CatboxAccount ??= "";
        return s;
    }
}
