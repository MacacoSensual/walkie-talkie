using System.Text.Json;
using Microsoft.Win32;

namespace WalkieTalkie;

/// <summary>Settings stored in %APPDATA%\WalkieTalkie\config.json.</summary>
public sealed class Config
{
    /// <summary>Name the other computers see when you talk.</summary>
    public string Name { get; set; } = Environment.MachineName;
    /// <summary>Push-to-talk key, any System.Windows.Forms.Keys name: F9, F8, Scroll, RControlKey, Pause…</summary>
    public string Hotkey { get; set; } = "F9";
    /// <summary>UDP port. Must be the same on every computer.</summary>
    public int Port { get; set; } = 50505;
    /// <summary>-1 = Windows default device; 0, 1, 2… = specific device.</summary>
    public int MicDevice { get; set; } = -1;
    public int SpeakerDevice { get; set; } = -1;
    /// <summary>Incoming voice volume (1.0 = normal, 2.0 = louder).</summary>
    public float Volume { get; set; } = 1.0f;
    /// <summary>Microphone boost (1.0 = normal).</summary>
    public float MicGain { get; set; } = 1.0f;
    public bool Beeps { get; set; } = true;
    public bool MuteIncoming { get; set; } = false;
    /// <summary>Key that sends a "buzz" (attention call). "None" disables it.</summary>
    public string BuzzHotkey { get; set; } = "F10";
    public bool AutoUpdate { get; set; } = true;
    /// <summary>GitHub repo (owner/name) whose Releases hold new versions.</summary>
    public string UpdateRepo { get; set; } = "MacacoSensual/walkie-talkie";
    public bool FirstRunDone { get; set; } = false;

    static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WalkieTalkie");
    public static string FilePath => Path.Combine(Dir, "config.json");

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static (Config cfg, string? error) Load()
    {
        if (!File.Exists(FilePath))
        {
            var fresh = new Config();
            fresh.Save();
            return (fresh, null);
        }
        try
        {
            var c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), Opts) ?? new Config();
            if (string.IsNullOrWhiteSpace(c.Name)) c.Name = Environment.MachineName;
            return (c, null);
        }
        catch (Exception ex)
        {
            // Don't overwrite the user's file — just run with defaults and report it.
            return (new Config { FirstRunDone = true }, ex.Message);
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opts));
        }
        catch { /* not fatal */ }
    }

    public Keys HotkeyKey =>
        Enum.TryParse<Keys>(Hotkey, true, out var k) && k != Keys.None ? k : Keys.F9;

    public Keys BuzzKey =>
        Enum.TryParse<Keys>(BuzzHotkey, true, out var k) ? k : Keys.None;

    public Config Clone() => (Config)MemberwiseClone();
}

/// <summary>"Start with Windows" via HKCU\...\Run (no admin needed).</summary>
static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "WalkieTalkie";
    static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) k.SetValue(ValueName, Command);
            else k.DeleteValue(ValueName, false);
        }
        catch { }
    }

    /// <summary>If enabled but the exe was moved, point the entry at the current location.</summary>
    public static void RepairPath()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (k?.GetValue(ValueName) is string s && !s.Equals(Command, StringComparison.OrdinalIgnoreCase))
                k.SetValue(ValueName, Command);
        }
        catch { }
    }
}
