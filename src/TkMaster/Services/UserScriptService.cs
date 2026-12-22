using System.Text;
using System.Text.RegularExpressions;

namespace TkMaster.Services;

public sealed class UserScriptState
{
    public string Path { get; init; } = "";
    public bool Exists { get; init; }
    public List<string> Entries { get; init; } = [];
    public string? BackupPath { get; init; }
}

/// <summary>Reads and writes the Feral port's user.script.txt (mod load order).
/// Order rule on the Feral port: the FIRST entry has the highest priority (overrides later ones).</summary>
public sealed class UserScriptService
{
    private static readonly Regex ModLine = new("^mod\\s+\"(?<name>[^\"]+)\"\\s*;", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private readonly GameEnvironment _env;
    private readonly AppPaths _paths;
    private readonly object _lock = new();

    public UserScriptService(GameEnvironment env, AppPaths paths)
    {
        _env = env;
        _paths = paths;
    }

    public List<string> ReadEntries(string scriptPath)
    {
        var list = new List<string>();
        if (!File.Exists(scriptPath)) return list;
        foreach (var raw in File.ReadAllLines(scriptPath))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var m = ModLine.Match(line);
            if (m.Success) list.Add(m.Groups["name"].Value);
        }
        return list;
    }

    public UserScriptState GetState()
    {
        var info = _env.Resolve();
        return new UserScriptState
        {
            Path = info.UserScriptPath,
            Exists = File.Exists(info.UserScriptPath),
            Entries = ReadEntries(info.UserScriptPath),
        };
    }

    public UserScriptState Save(IEnumerable<string> mods)
    {
        lock (_lock)
        {
            var info = _env.Resolve();
            if (string.IsNullOrWhiteSpace(info.ScriptsDir)) throw new InvalidOperationException("Game scripts folder is not known (game not detected).");
            var cleaned = new List<string>();
            foreach (var mod in mods)
            {
                var name = (mod ?? "").Trim();
                if (name.Length == 0) continue;
                if (name.Contains('"') || name.Contains('\n') || name.Contains('\r') || name.Contains('/') || name.Contains('\\'))
                    throw new InvalidOperationException($"Invalid pack name: {name}");
                if (!name.EndsWith(".pack", StringComparison.OrdinalIgnoreCase)) name += ".pack";
                if (!cleaned.Contains(name, StringComparer.OrdinalIgnoreCase)) cleaned.Add(name);
            }

            string? backup = null;
            Directory.CreateDirectory(info.ScriptsDir);
            if (File.Exists(info.UserScriptPath))
            {
                backup = Path.Combine(_paths.BackupsDir, $"user.script.{DateTime.Now:yyyyMMdd-HHmmss}.txt");
                File.Copy(info.UserScriptPath, backup, overwrite: false);
            }

            var sb = new StringBuilder();
            sb.AppendLine("# Managed by TK Master — Total War: THREE KINGDOMS (Feral Linux port)");
            sb.AppendLine("# First entry = highest priority (overrides later entries).");
            foreach (var name in cleaned)
                sb.AppendLine($"mod \"{name}\";");
            File.WriteAllText(info.UserScriptPath, sb.ToString(), new UTF8Encoding(false));

            return new UserScriptState
            {
                Path = info.UserScriptPath,
                Exists = true,
                Entries = cleaned,
                BackupPath = backup,
            };
        }
    }
}
