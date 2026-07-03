using System.Text.Json;
using System.Text.Json.Serialization;
using GCPad.Models;

namespace GCPad.Services;

/// <summary>
/// Loads and saves the app configuration as JSON under %APPDATA%\GCPad.
/// Writes go to a temp file first and then replace the target, so a crash
/// mid-save can never corrupt saved calibrations.
/// </summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly string _configPath;
    private readonly object _saveLock = new();

    public AppConfig Config { get; private set; } = new();

    public ConfigStore()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GCPad");
        Directory.CreateDirectory(dir);
        _configPath = Path.Combine(dir, "config.json");
    }

    public void Load()
    {
        try
        {
            if (File.Exists(_configPath))
                Config = JsonSerializer.Deserialize<AppConfig>(
                    File.ReadAllText(_configPath), JsonOptions) ?? new AppConfig();
        }
        catch (Exception)
        {
            // Unreadable config — start fresh rather than crash; the bad file
            // is kept aside so calibrations can be recovered by hand.
            try { File.Copy(_configPath, _configPath + ".bad", overwrite: true); } catch { }
            Config = new AppConfig();
        }

        foreach (var (address, profile) in Config.Controllers)
            profile.Address = address;
    }

    public void Save()
    {
        lock (_saveLock)
        {
            string tmp = _configPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Config, JsonOptions));
            File.Move(tmp, _configPath, overwrite: true);
        }
    }

    /// <summary>Returns the existing profile for an address, or creates and stores a new one.</summary>
    public ControllerProfile GetOrCreateProfile(ulong address, string? name)
    {
        string key = ControllerProfile.FormatAddress(address);
        if (!Config.Controllers.TryGetValue(key, out var profile))
        {
            profile = new ControllerProfile
            {
                Address = key,
                Nickname = string.IsNullOrWhiteSpace(name) || name == "DeviceName"
                    ? $"GameCube Controller {Config.Controllers.Count + 1}"
                    : name,
            };
            Config.Controllers[key] = profile;
            Save();
        }
        return profile;
    }
}
