using System.Text.Json;
using System.Text.RegularExpressions;

namespace TkMaster.Services;

public sealed class GameEnvInfo
{
    public bool Valid { get; init; }
    public string? GameDir { get; init; }
    public string? DataDir { get; init; }
    public string? DetectedVia { get; init; }
    public string FeralRoot { get; init; } = "";
    public string WorkshopModsDir { get; init; } = "";
    public string ScriptsDir { get; init; } = "";
    public string UserScriptPath { get; init; } = "";
    public string? WorkshopContentDir { get; init; }
}

/// <summary>Locates the Feral Linux port of Total War: THREE KINGDOMS and the RPFM settings.</summary>
public sealed class GameEnvironment
{
    private const string GameFolderName = "Total War THREE KINGDOMS";
    private readonly AppPaths _paths;
    private readonly ConfigStore _config;
    private readonly object _lock = new();
    private GameEnvInfo? _cached;
    private DateTime _cachedAt = DateTime.MinValue;

    public GameEnvironment(AppPaths paths, ConfigStore config)
    {
        _paths = paths;
        _config = config;
    }

    public string RpfmFlatpakSettings => Path.Combine(_paths.HomeDir, ".var", "app", "io.github.frodo45127.rpfm", "config", "rpfm", "settings.json");
    public string RpfmHostSettings => Path.Combine(_paths.HomeDir, ".config", "rpfm", "settings.json");

    /// <summary>The 3K path RPFM itself has configured (if any).</summary>
    public string? ReadRpfmSettingsGamePath()
    {
        foreach (var file in new[] { RpfmFlatpakSettings, RpfmHostSettings })
        {
            try
            {
                if (!File.Exists(file)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("string", out var strings) &&
                    strings.TryGetProperty("three_kingdoms", out var p))
                {
                    var value = p.GetString();
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
            }
            catch { /* ignore malformed settings */ }
        }
        return null;
    }

    public GameEnvInfo Resolve(bool force = false)
    {
        lock (_lock)
        {
            if (!force && _cached is not null && DateTime.UtcNow - _cachedAt < TimeSpan.FromSeconds(20))
                return _cached;
            _cached = Detect();
            _cachedAt = DateTime.UtcNow;
            return _cached;
        }
    }

    private GameEnvInfo Detect()
    {
        var feralRoot = Path.Combine(_paths.HomeDir, ".local", "share", "feral-interactive", "Three Kingdoms");
        var modsDir = Path.Combine(feralRoot, "VFS", "Local", "mods");
        var scriptsDir = Path.Combine(feralRoot, "VFS", "User", "AppData", "Roaming", "The Creative Assembly", "ThreeKingdoms", "scripts");
        var userScript = Path.Combine(scriptsDir, "user.script.txt");

        var candidates = new List<(string? Dir, string Via)>();
        if (!string.IsNullOrWhiteSpace(_config.Current.GameDir))
            candidates.Add((_config.Current.GameDir, "config"));
        var rpfmPath = ReadRpfmSettingsGamePath();
        if (!string.IsNullOrWhiteSpace(rpfmPath))
            candidates.Add((rpfmPath, "RPFM settings"));
        foreach (var lib in ReadSteamLibraryFolders())
            candidates.Add((Path.Combine(lib, "steamapps", "common", GameFolderName), "Steam library folders"));
        foreach (var guess in GuessLibraryPaths())
            candidates.Add((guess, "filesystem scan"));

        string? gameDir = null, via = null;
        foreach (var (dir, source) in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var dataDir = Path.Combine(dir, "share", "data", "data");
            if (Directory.Exists(dataDir) && File.Exists(Path.Combine(dir, "ThreeKingdoms.sh")))
            {
                gameDir = dir; via = source; break;
            }
        }

        var workshopContent = FindWorkshopContent(modsDir, gameDir);
        return new GameEnvInfo
        {
            Valid = gameDir is not null,
            GameDir = gameDir,
            DataDir = gameDir is null ? null : Path.Combine(gameDir, "share", "data", "data"),
            DetectedVia = via,
            FeralRoot = feralRoot,
            WorkshopModsDir = modsDir,
            ScriptsDir = scriptsDir,
            UserScriptPath = userScript,
            WorkshopContentDir = workshopContent,
        };
    }

    private string? FindWorkshopContent(string modsDir, string? gameDir)
    {
        try
        {
            if (Directory.Exists(modsDir))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(modsDir))
                {
                    var target = File.ResolveLinkTarget(entry, returnFinalTarget: true)?.FullName;
                    if (target is null) continue;
                    var dir = Path.GetDirectoryName(target);
                    while (!string.IsNullOrEmpty(dir))
                    {
                        if (Path.GetFileName(dir) == "779340") return dir;
                        dir = Path.GetDirectoryName(dir);
                    }
                }
            }
        }
        catch { /* ignore */ }

        if (gameDir is not null)
        {
            // <library>/steamapps/common/<game> -> <library>/steamapps/workshop/content/779340
            var steamApps = Directory.GetParent(Path.GetDirectoryName(gameDir)!)?.Parent; // ...\steamapps
            if (steamApps is not null)
            {
                var guess = Path.Combine(steamApps.FullName, "workshop", "content", "779340");
                if (Directory.Exists(guess)) return guess;
            }
        }
        return null;
    }

    private IEnumerable<string> ReadSteamLibraryFolders()
    {
        var vdfCandidates = new[]
        {
            Path.Combine(_paths.HomeDir, ".steam", "steam", "steamapps", "libraryfolders.vdf"),
            Path.Combine(_paths.HomeDir, ".local", "share", "Steam", "steamapps", "libraryfolders.vdf"),
        };
        var seen = new HashSet<string>();
        foreach (var vdf in vdfCandidates)
        {
            string text;
            try { if (!File.Exists(vdf)) continue; text = File.ReadAllText(vdf); }
            catch { continue; }
            foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
            {
                var path = m.Groups[1].Value.Replace("\\\\", "\\");
                if (seen.Add(path)) yield return path;
            }
        }
    }

    private IEnumerable<string> GuessLibraryPaths()
    {
        var roots = new List<string> { Path.Combine(_paths.HomeDir, "SteamLibrary"), Path.Combine(_paths.HomeDir, "Games", "SteamLibrary") };
        try
        {
            foreach (var mount in new[] { "/run/media", "/mnt", "/media" })
            {
                if (!Directory.Exists(mount)) continue;
                foreach (var lvl1 in SafeEnumerateDirectories(mount))
                {
                    roots.Add(Path.Combine(lvl1, "SteamLibrary"));
                    roots.Add(Path.Combine(lvl1, "Games", "SteamLibrary"));
                    foreach (var lvl2 in SafeEnumerateDirectories(lvl1))
                        roots.Add(Path.Combine(lvl2, "SteamLibrary"));
                }
            }
        }
        catch { /* ignore */ }
        foreach (var root in roots)
            yield return Path.Combine(root, "steamapps", "common", GameFolderName);
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        try { return Directory.EnumerateDirectories(path); }
        catch { return []; }
    }
}
