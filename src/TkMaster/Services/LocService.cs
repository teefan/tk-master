using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using TkMaster.Models;

namespace TkMaster.Services;

public sealed class LocMatchDto
{
    public string Source { get; set; } = "";      // "game_files" or pack path
    public string SourceLabel { get; set; } = "";
    public string LocPath { get; set; } = "";
    public int Index { get; set; }
    public string Key { get; set; } = "";
    public string Text { get; set; } = "";
    public string Tooltip { get; set; } = "";
}

public sealed class LocSearchResultDto
{
    public List<LocMatchDto> Matches { get; set; } = [];
    public int ScannedFiles { get; set; }
    public int ScannedPacks { get; set; }
    public int DurationMs { get; set; }
    public bool Truncated { get; set; }
    public List<string> Notes { get; set; } = [];
}

public sealed class LocFixResultDto
{
    public string PatchName { get; set; } = "";
    public string SavedPath { get; set; } = "";
    public long SizeBytes { get; set; }
    public int RowCount { get; set; }
    public int Index { get; set; }
    public string OldText { get; set; } = "";
    public bool Installed { get; set; }
    public string? DataDirPath { get; set; }
    public bool ScriptUpdated { get; set; }
    public List<string> LoadOrder { get; set; } = [];
    public string? BackupPath { get; set; }
}

/// <summary>Search Loc tables across vanilla + mods, and write fixes into a small patch pack.</summary>
public sealed class LocService
{
    private static readonly Regex KeyLike = new("^[A-Za-z0-9_.%\\-]+$", RegexOptions.Compiled);
    private readonly RpfmClient _rpfm;
    private readonly InventoryService _inventory;
    private readonly UserScriptService _userScript;
    private readonly AppPaths _paths;
    private readonly ConfigStore _config;
    private readonly GameEnvironment _env;

    public LocService(RpfmClient rpfm, InventoryService inventory, UserScriptService userScript, AppPaths paths, ConfigStore config, GameEnvironment env)
    {
        _rpfm = rpfm;
        _inventory = inventory;
        _userScript = userScript;
        _paths = paths;
        _config = config;
        _env = env;
    }

    // ------------------------------------------------------------------ search

    public async Task<LocSearchResultDto> SearchAsync(LocSearchRequest req, CancellationToken ct = default)
    {
        var q = (req.Query ?? "").Trim();
        if (q.Length == 0) throw new RpfmException("Type something to search for (a loc key or a piece of text).");
        var mode = (req.Mode ?? "any").ToLowerInvariant();
        var scope = (req.Scope ?? "all").ToLowerInvariant();
        var limit = Math.Clamp(req.Limit <= 0 ? 80 : req.Limit, 1, 250);
        const int perFileLimit = 12;

        var result = new LocSearchResultDto();
        var sw = Stopwatch.StartNew();

        var targets = new List<(string Label, string Source, bool IsPack)>();
        if (scope is "vanilla" or "all") targets.Add(("Vanilla game files", "game_files", false));
        if (scope is "all" or "active")
        {
            var inv = _inventory.GetInventory();
            IEnumerable<PackItemDto> packs = scope == "active" ? ResolveActivePacks(inv) : inv.Local.Concat(inv.Workshop);
            foreach (var p in packs.Where(p => p.TargetExists))
                targets.Add((p.Name, p.Origin == "workshop" ? (p.RealPath ?? p.Path) : p.Path, true));
            if (scope == "active" && !targets.Skip(1).Any())
                result.Notes.Add("user.script.txt has no resolvable mod entries yet — search scope fell back to Vanilla only.");
        }

        // Which filters to run? "any" runs text, plus key when the query looks like a key.
        var runText = mode is "text" or "any";
        var runKey = mode == "key" || (mode == "any" && KeyLike.IsMatch(q));

        await _rpfm.Gate.WaitAsync(ct);
        try
        {
            await _rpfm.EnsureReadyAsync(ct);
            foreach (var target in targets)
            {
                if (result.Matches.Count >= limit) { result.Truncated = true; break; }
                string? packKey = null;
                object source;
                try
                {
                    if (target.IsPack)
                    {
                        var opened = (await _rpfm.CallAsync("pack.open", new { paths = new[] { target.Source } }, ct)).Deserialize<PackSummaryDto>(JsonDefaults.SnakeCase)!;
                        packKey = opened.Key;
                        source = RpfmClient.PackSource(packKey);
                        result.ScannedPacks++;
                    }
                    else
                    {
                        source = "game_files";
                    }

                    var locListEl = await _rpfm.CallAsync("files.list", new { source, file_types = new[] { "Loc" }, limit = 500 }, ct);
                    var locList = locListEl.Deserialize<FileListDto>(JsonDefaults.SnakeCase) ?? new FileListDto();
                    if (locList.Total > locList.Files.Count) result.Notes.Add($"{target.Label} has {locList.Total} loc files; only the first {locList.Files.Count} were searched.");

                    foreach (var loc in locList.Files)
                    {
                        if (result.Matches.Count >= limit) { result.Truncated = true; break; }
                        result.ScannedFiles++;
                        var seen = new HashSet<int>();

                        if (runKey) await CollectMatches(target, source, loc.Path, "key", q, perFileLimit, seen, result, limit, ct);
                        if (runText && result.Matches.Count < limit) await CollectMatches(target, source, loc.Path, "text", q, perFileLimit, seen, result, limit, ct);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    result.Notes.Add($"{target.Label}: {ex.Message}");
                }
                finally
                {
                    if (packKey is not null)
                    {
                        try { await _rpfm.CallAsync("pack.close", new { pack = packKey }, CancellationToken.None); } catch { /* ignore */ }
                    }
                }
            }
        }
        finally
        {
            _rpfm.Gate.Release();
        }

        result.DurationMs = (int)sw.ElapsedMilliseconds;
        return result;
    }

    private List<PackItemDto> ResolveActivePacks(InventoryDto inv)
    {
        var list = new List<PackItemDto>();
        foreach (var name in inv.LoadOrder)
        {
            var local = inv.Local.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (local is not null) { list.Add(local); continue; }
            var ws = inv.Workshop.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (ws is not null) list.Add(ws);
        }
        return list;
    }

    private async Task CollectMatches((string Label, string Source, bool IsPack) target, object source, string locPath,
        string column, string value, int perFileLimit, HashSet<int> seen, LocSearchResultDto result, int limit, CancellationToken ct)
    {
        var req = new
        {
            file = new { source, path = locPath },
            filters = new[] { new { column, op = "contains", value, ignore_case = true } },
            limit = perFileLimit,
        };
        var el = await _rpfm.CallAsync("table.rows", req, ct);
        var rows = el.Deserialize<TableRowsDto>(JsonDefaults.SnakeCase);
        if (rows is null) return;
        foreach (var row in rows.Rows)
        {
            if (result.Matches.Count >= limit) { result.Truncated = true; return; }
            if (!seen.Add(row.Index)) continue;
            var key = row.Values.Count > 0 ? RpfmClient.JsonValueToString(row.Values[0]) : "";
            var text = row.Values.Count > 1 ? RpfmClient.JsonValueToString(row.Values[1]) : "";
            var tooltip = row.Values.Count > 2 ? RpfmClient.JsonValueToString(row.Values[2]) : "";
            result.Matches.Add(new LocMatchDto
            {
                Source = target.Source, SourceLabel = target.Label, LocPath = locPath, Index = row.Index,
                Key = key, Text = text, Tooltip = tooltip,
            });
        }
    }

    // ------------------------------------------------------------------ fix

    public async Task<LocFixResultDto> FixAsync(LocFixRequest req, CancellationToken ct = default)
    {
        var locPath = (req.LocPath ?? "").Trim();
        var key = (req.Key ?? "").Trim();
        if (locPath.Length == 0 || key.Length == 0) throw new RpfmException("locPath and key are required.");
        var newText = req.NewText ?? "";

        var patchName = Path.GetFileName((string.IsNullOrWhiteSpace(req.PatchName) ? _config.Current.DefaultPatchName : req.PatchName).Trim());
        if (!patchName.EndsWith(".pack", StringComparison.OrdinalIgnoreCase)) patchName += ".pack";
        foreach (var bad in Path.GetInvalidFileNameChars().Concat(['"', '\'', ';', ' ']))
            patchName = patchName.Replace(bad, '_');
        if (patchName is ".pack") throw new RpfmException("Invalid patch name.");
        if (patchName.Length > 80) throw new RpfmException("Patch name is too long (max 80 chars).");

        var dest = Path.Combine(_paths.PatchesDir, patchName);
        var env = _env.Resolve();
        var result = new LocFixResultDto { PatchName = patchName, SavedPath = dest };
        var openedKeys = new List<string>();

        await _rpfm.Gate.WaitAsync(ct);
        try
        {
            await _rpfm.EnsureReadyAsync(ct);
            object source = "game_files";
            if (!string.Equals(req.Source, "game_files", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(req.Source) || !File.Exists(req.Source))
                    throw new RpfmException("Source pack not found on disk: " + req.Source);
                var srcPack = await _rpfm.CallAsync("pack.open", new { paths = new[] { req.Source } }, ct);
                var srcKey = srcPack.Deserialize<PackSummaryDto>(JsonDefaults.SnakeCase)!.Key;
                openedKeys.Add(srcKey);
                source = RpfmClient.PackSource(srcKey);
            }

            // Reuse an existing patch pack (accumulate fixes) or create a fresh one.
            string newKey;
            if (File.Exists(dest))
            {
                var existing = (await _rpfm.CallAsync("pack.open", new { paths = new[] { dest } }, ct)).Deserialize<PackSummaryDto>(JsonDefaults.SnakeCase)!;
                newKey = existing.Key;
                openedKeys.Add(newKey);
                if (!existing.PackType.Equals("Mod", StringComparison.OrdinalIgnoreCase))
                    await _rpfm.CallAsync("pack.update", new { pack = newKey, pack_type = "Mod" }, ct);
            }
            else
            {
                var created = (await _rpfm.CallAsync("pack.new", new { name = patchName }, ct)).Deserialize<PackSummaryDto>(JsonDefaults.SnakeCase)!;
                newKey = created.Key;
                openedKeys.Add(newKey);
                if (!created.PackType.Equals("Mod", StringComparison.OrdinalIgnoreCase))
                    await _rpfm.CallAsync("pack.update", new { pack = newKey, pack_type = "Mod" }, ct);
            }
            object newSource = RpfmClient.PackSource(newKey);

            // Does the patch already contain this loc file?
            var have = await _rpfm.CallAsync("files.list", new { source = newSource, path_prefix = locPath, limit = 5 }, ct);
            var haveList = have.Deserialize<FileListDto>(JsonDefaults.SnakeCase) ?? new FileListDto();
            var hasLoc = haveList.Files.Any(f => f.Path.Equals(locPath, StringComparison.OrdinalIgnoreCase));
            if (!hasLoc)
            {
                var copyReq = new Dictionary<string, object?> { ["source"] = source, ["paths"] = new[] { locPath }, ["pack"] = newKey };
                var copied = (await _rpfm.CallAsync("files.copy", copyReq, ct)).Deserialize<FilesAddedDto>(JsonDefaults.SnakeCase) ?? new FilesAddedDto();
                if (copied.Added.Count == 0 || !string.IsNullOrEmpty(copied.Error))
                    throw new RpfmException($"Could not copy {locPath} into the patch pack: {copied.Error ?? string.Join("; ", copied.NotAdded)}");
            }

            // Find the row by exact key in the patch copy.
            var rowsEl = await _rpfm.CallAsync("table.rows", new
            {
                file = new { source = newSource, path = locPath },
                filters = new[] { new { column = "key", op = "equals", value = key, ignore_case = false } },
                limit = 3,
            }, ct);
            var rows = rowsEl.Deserialize<TableRowsDto>(JsonDefaults.SnakeCase) ?? new TableRowsDto();
            var row = rows.Rows.FirstOrDefault(r => r.Values.Count > 0 && RpfmClient.JsonValueToString(r.Values[0]) == key)
                      ?? rows.Rows.FirstOrDefault()
                      ?? throw new RpfmException($"Key not found in {locPath}: {key}");
            result.Index = row.Index;
            result.OldText = row.Values.Count > 1 ? RpfmClient.JsonValueToString(row.Values[1]) : "";

            var edits = new object[] { new { op = "update", index = row.Index, values = new Dictionary<string, object?> { ["text"] = newText } } };
            var edited = await _rpfm.CallAsync("table.edit", new { pack = newKey, path = locPath, edits }, ct);
            result.RowCount = edited.Deserialize<TableEditedDto>(JsonDefaults.SnakeCase)?.RowCount ?? 0;

            var savedEl = await _rpfm.CallAsync("pack.save", new { pack = newKey, path = dest }, ct);
            var saved = savedEl.Deserialize<PackSummaryDto>(JsonDefaults.SnakeCase)!;
            if (!string.IsNullOrEmpty(saved.Path)) result.SavedPath = saved.Path;
            if (File.Exists(result.SavedPath)) result.SizeBytes = new FileInfo(result.SavedPath).Length;

            foreach (var k in openedKeys)
            {
                try { await _rpfm.CallAsync("pack.close", new { pack = k }, ct); } catch { /* ignore */ }
            }
            openedKeys.Clear();
        }
        finally
        {
            foreach (var k in openedKeys)
            {
                try { await _rpfm.CallAsync("pack.close", new { pack = k }, CancellationToken.None); } catch { /* ignore */ }
            }
            _rpfm.Gate.Release();
        }

        if (req.Install)
        {
            if (!env.Valid || env.DataDir is null) throw new RpfmException("Game data folder not detected; patch was saved but not installed.");
            var target = Path.Combine(env.DataDir, patchName);
            File.Copy(result.SavedPath, target, overwrite: true);
            try
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                                 UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
            }
            catch { /* chmod is best effort */ }
            result.Installed = true;
            result.DataDirPath = target;

            // Patch goes FIRST: highest priority, overrides the mods below it.
            var entries = _userScript.ReadEntries(env.UserScriptPath)
                .Where(e => !e.Equals(patchName, StringComparison.OrdinalIgnoreCase)).ToList();
            entries.Insert(0, patchName);
            var state = _userScript.Save(entries);
            result.ScriptUpdated = true;
            result.LoadOrder = state.Entries;
            result.BackupPath = state.BackupPath;
        }
        return result;
    }
}
