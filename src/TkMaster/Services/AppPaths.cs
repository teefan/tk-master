using System.Text.Json;

namespace TkMaster.Services;

/// <summary>All on-disk locations the app uses. Work dirs live under the user's home (never /tmp)
/// because Flatpak's RPFM sandbox cannot see the host's /tmp.</summary>
public sealed class AppPaths
{
    public string HomeDir { get; }
    public string AppDataRoot { get; }
    public string ConfigDir { get; }
    public string ConfigFile { get; }
    public string PatchesDir { get; }
    public string WorkDir { get; }
    public string BackupsDir { get; }
    public string ExportsDir { get; }
    public string LogFile { get; }
    public string RpfmServerLog { get; }

    public AppPaths()
    {
        HomeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataBase = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdgData
            ? xdgData
            : Path.Combine(HomeDir, ".local", "share");
        var configBase = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdgConfig
            ? xdgConfig
            : Path.Combine(HomeDir, ".config");

        AppDataRoot = Path.Combine(dataBase, "tk-master");
        ConfigDir = Path.Combine(configBase, "tk-master");
        ConfigFile = Path.Combine(ConfigDir, "config.json");
        PatchesDir = Path.Combine(AppDataRoot, "patches");
        WorkDir = Path.Combine(AppDataRoot, "work");
        BackupsDir = Path.Combine(AppDataRoot, "backups");
        ExportsDir = Path.Combine(AppDataRoot, "exports");
        LogFile = Path.Combine(AppDataRoot, "tk-master.log");
        RpfmServerLog = Path.Combine(AppDataRoot, "rpfm_server.log");

        foreach (var dir in new[] { AppDataRoot, ConfigDir, PatchesDir, WorkDir, BackupsDir, ExportsDir })
            Directory.CreateDirectory(dir);
    }
}

public sealed class AppConfig
{
    public string? GameDir { get; set; }
    public string RpfmCommand { get; set; } = "flatpak";
    public string[] RpfmArgs { get; set; } = ["run", "--command=rpfm_server", "io.github.frodo45127.rpfm"];
    public string RpfmHttpBase { get; set; } = "http://127.0.0.1:45127";
    public string RpfmWsUrl { get; set; } = "ws://127.0.0.1:45127/ws";
    public string DefaultPatchName { get; set; } = "zz_translation_patch.pack";
    /// <summary>URL of the companion TK Map viewer (served by its own Vite dev/preview server).</summary>
    public string TkMapUrl { get; set; } = "http://127.0.0.1:5173/";
}

public sealed class ConfigStore
{
    private readonly AppPaths _paths;
    private readonly object _lock = new();
    private AppConfig _config;

    public ConfigStore(AppPaths paths)
    {
        _paths = paths;
        _config = Load();
    }

    public AppConfig Current
    {
        get { lock (_lock) return _config; }
    }

    public void Update(Action<AppConfig> mutate)
    {
        lock (_lock)
        {
            mutate(_config);
            try
            {
                Directory.CreateDirectory(_paths.ConfigDir);
                File.WriteAllText(_paths.ConfigFile, JsonSerializer.Serialize(_config, new JsonSerializerOptions(Models.JsonDefaults.Web) { WriteIndented = true }));
            }
            catch (Exception ex) { AppLog.Warn("Could not save config: " + ex.Message); }
        }
    }

    private AppConfig Load()
    {
        try
        {
            if (File.Exists(_paths.ConfigFile))
            {
                var loaded = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(_paths.ConfigFile), Models.JsonDefaults.Web);
                if (loaded is not null) return loaded;
            }
        }
        catch { /* fall through to defaults */ }
        var fresh = new AppConfig();
        try
        {
            Directory.CreateDirectory(_paths.ConfigDir);
            File.WriteAllText(_paths.ConfigFile, JsonSerializer.Serialize(fresh, new JsonSerializerOptions(Models.JsonDefaults.Web) { WriteIndented = true }));
        }
        catch { /* ignore */ }
        return fresh;
    }
}

public static class AppLog
{
    private static readonly object Lock = new();
    private static string? _file;

    public static void Init(string file) => _file = file;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        lock (Lock)
        {
            try
            {
                if (_file is not null)
                    File.AppendAllText(_file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
            catch { /* logging must never throw */ }
        }
    }
}
