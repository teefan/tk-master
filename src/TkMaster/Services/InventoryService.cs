namespace TkMaster.Services;

public sealed class PackItemDto
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? RealPath { get; set; }
    public long SizeBytes { get; set; }
    public DateTime? ModifiedUtc { get; set; }
    /// <summary>"workshop" or "local".</summary>
    public string Origin { get; set; } = "";
    public bool TargetExists { get; set; } = true;
    public bool InLoadOrder { get; set; }
    public bool IsSymlink { get; set; }
}

public sealed class InventoryDto
{
    public bool GameValid { get; set; }
    public string? GameDir { get; set; }
    public string? DataDir { get; set; }
    public string? DetectedVia { get; set; }
    public string WorkshopModsDir { get; set; } = "";
    public string? WorkshopContentDir { get; set; }
    public string UserScriptPath { get; set; } = "";
    public bool UserScriptExists { get; set; }
    public List<string> LoadOrder { get; set; } = [];
    public List<PackItemDto> Workshop { get; set; } = [];
    public List<PackItemDto> Local { get; set; } = [];
    public int DataDirPackCount { get; set; }
}

/// <summary>Scans the Feral port's folders: Workshop symlinks, local packs, and user.script.txt.</summary>
public sealed class InventoryService
{
    // Feral Linux vanilla packs (from RPFM's LnxSteam profile for 779340). Anything else in share/data/data is a local mod.
    public static readonly HashSet<string> VanillaPacks = new(StringComparer.OrdinalIgnoreCase)
    {
        "audio.pack", "audio_bl.pack", "boot.pack", "data.pack", "data_bl.pack", "data_dlc06.pack", "data_dlc07.pack",
        "data_ep.pack", "data_mh.pack", "data_yt.pack", "data_yt_bl.pack", "database.pack", "fast.pack", "fast_bl.pack",
        "models.pack", "models2.pack", "movies.pack", "movies2.pack", "movies_bl.pack", "movies_dlc06.pack", "movies_ep.pack",
        "movies_mh.pack", "movies_wb.pack", "movies_yt.pack", "movies_yt_bl.pack", "shaders.pack", "shaders_bl.pack",
        "terrain.pack", "terrain2.pack", "terrain3.pack", "terrain4.pack", "terrain5.pack", "variants.pack",
        "variants_bl.pack", "variants_dds.pack", "variants_dds_bl.pack", "vegetation.pack",
    };

    private readonly GameEnvironment _env;
    private readonly UserScriptService _userScript;

    public InventoryService(GameEnvironment env, UserScriptService userScript)
    {
        _env = env;
        _userScript = userScript;
    }

    public InventoryDto GetInventory(bool force = false)
    {
        var env = _env.Resolve(force);
        var state = _userScript.GetState();
        var order = state.Entries.Select(e => e.ToLowerInvariant()).ToHashSet();
        var dto = new InventoryDto
        {
            GameValid = env.Valid,
            GameDir = env.GameDir,
            DataDir = env.DataDir,
            DetectedVia = env.DetectedVia,
            WorkshopModsDir = env.WorkshopModsDir,
            WorkshopContentDir = env.WorkshopContentDir,
            UserScriptPath = env.UserScriptPath,
            UserScriptExists = state.Exists,
            LoadOrder = state.Entries,
        };
        if (!env.Valid || env.DataDir is null) return dto;

        // Workshop packs are symlinks dropped by the Feral port into VFS/Local/mods.
        foreach (var link in SafeEntries(env.WorkshopModsDir).Where(p => p.EndsWith(".pack", StringComparison.OrdinalIgnoreCase)).OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(link);
            var info = new FileInfo(link);
            string? real = null;
            var isLink = info.LinkTarget is not null;
            try { real = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? link; } catch { real = null; }
            var exists = real is not null && File.Exists(real);
            var target = exists ? new FileInfo(real!) : null;
            dto.Workshop.Add(new PackItemDto
            {
                Name = name, Path = link, RealPath = real, SizeBytes = target?.Length ?? 0,
                ModifiedUtc = target?.LastWriteTimeUtc, Origin = "workshop", TargetExists = exists,
                InLoadOrder = order.Contains(name.ToLowerInvariant()), IsSymlink = isLink,
            });
        }

        // Local mods: anything in share/data/data that is not a vanilla pack.
        foreach (var file in SafeEntries(env.DataDir).Where(p => p.EndsWith(".pack", StringComparison.OrdinalIgnoreCase)))
        {
            var name = Path.GetFileName(file);
            if (VanillaPacks.Contains(name)) continue;
            var info = new FileInfo(file);
            dto.Local.Add(new PackItemDto
            {
                Name = name, Path = file, RealPath = file, SizeBytes = info.Length, ModifiedUtc = info.LastWriteTimeUtc,
                Origin = "local", TargetExists = true, InLoadOrder = order.Contains(name.ToLowerInvariant()), IsSymlink = false,
            });
        }
        dto.Local = dto.Local.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        try { dto.DataDirPackCount = Directory.EnumerateFiles(env.DataDir, "*.pack").Count(); } catch { dto.DataDirPackCount = 0; }
        return dto;
    }

    /// <summary>Resolve a mod file name from user.script.txt to a path on disk (local first, then Workshop).</summary>
    public string? ResolvePackPath(string packName, InventoryDto? inventory = null)
    {
        inventory ??= GetInventory();
        var local = inventory.Local.FirstOrDefault(p => p.Name.Equals(packName, StringComparison.OrdinalIgnoreCase));
        if (local is not null) return local.Path;
        var ws = inventory.Workshop.FirstOrDefault(p => p.Name.Equals(packName, StringComparison.OrdinalIgnoreCase));
        if (ws is not null) return ws.Path;
        return null;
    }

    /// <summary>All packs the Doctor can check, with their active state.</summary>
    public List<DoctorPackDto> GetDoctorPacks()
    {
        var inv = GetInventory();
        var list = new List<DoctorPackDto>();
        foreach (var p in inv.Local)
            list.Add(new DoctorPackDto { Name = p.Name, Path = p.Path, Origin = "local", SizeBytes = p.SizeBytes, InLoadOrder = p.InLoadOrder, TargetExists = true });
        foreach (var p in inv.Workshop)
            list.Add(new DoctorPackDto { Name = p.Name, Path = p.RealPath ?? p.Path, Origin = "workshop", SizeBytes = p.SizeBytes, InLoadOrder = p.InLoadOrder, TargetExists = p.TargetExists });
        return list;
    }

    private static IEnumerable<string> SafeEntries(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateFileSystemEntries(dir) : []; }
        catch { return []; }
    }
}

public sealed class DoctorPackDto
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Origin { get; set; } = "";
    public long SizeBytes { get; set; }
    public bool InLoadOrder { get; set; }
    public bool TargetExists { get; set; } = true;
}
