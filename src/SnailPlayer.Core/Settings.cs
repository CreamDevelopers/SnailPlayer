using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnailPlayer.Core;

public enum RepeatMode { Off, All, One }

public enum ReplayGainMode { Off, Track, Album }

public sealed class AppSettings
{
    public List<string> LibraryFolders { get; set; } = [];
    public double Volume { get; set; } = 0.8;
    public bool Shuffle { get; set; }
    public RepeatMode Repeat { get; set; } = RepeatMode.Off;
    public ReplayGainMode ReplayGain { get; set; } = ReplayGainMode.Track;
    /// <summary>Pre-amp applied with ReplayGain (dB).</summary>
    public float ReplayGainPreamp { get; set; }
    public int CrossfadeMs { get; set; }
    public bool ExclusiveMode { get; set; }
    public string? OutputDeviceId { get; set; }
    public float[] EqualizerGains { get; set; } = new float[10];
    public bool EqualizerEnabled { get; set; }
    /// <summary>KT3: repeat the loop this many extra times (-1 forever, 0 play through).</summary>
    public int Kt3LoopRepeat { get; set; } = 1;
    /// <summary>0..1 strength of the beat pulse and the lights (0 for light sensitivity).</summary>
    public double EffectIntensity { get; set; } = 0.6;
    /// <summary>Raindrops on the glass (songs without a video).</summary>
    public bool Rain { get; set; } = true;
    /// <summary>Show the lyrics over a video (off when the video already has them).</summary>
    public bool LyricsOnVideo { get; set; } = true;
    /// <summary>0..1 how much a video is darkened.</summary>
    public double VideoDim { get; set; } = 0.15;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 780;
    /// <summary>Restore the last queue and position at startup.</summary>
    public List<string> LastQueue { get; set; } = [];
    public int LastQueueIndex { get; set; } = -1;
    public double LastPositionSeconds { get; set; }

    public static readonly float[] EqualizerFrequencies = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
}

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // Keep paths with Japanese folder names readable in the file.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
        }
        catch (JsonException)
        {
            // A broken settings file must never stop the player from starting; keep a copy for diagnosis.
            File.Copy(path, path + ".broken", true);
        }
        return new AppSettings();
    }

    public void Save(AppSettings s)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Options));
        File.Move(tmp, path, true);  // atomic replace
    }
}
