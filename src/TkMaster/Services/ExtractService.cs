using System.Text.Json;
using TkMaster.Models;

namespace TkMaster.Services;

public sealed class ExtractListResultDto
{
    public int Total { get; set; }
    public List<string> Files { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

public sealed class ExtractRunResultDto
{
    public int Count { get; set; }
    public List<string> Extracted { get; set; } = [];
    public string Destination { get; set; } = "";
}

/// <summary>Lists and extracts files from vanilla game files or any pack (as TSV for DB/Loc tables).</summary>
public sealed class ExtractService
{
    private readonly RpfmClient _rpfm;
    private readonly AppPaths _paths;

    public ExtractService(RpfmClient rpfm, AppPaths paths)
    {
        _rpfm = rpfm;
        _paths = paths;
    }

    private static void CheckDestination(string destination)
    {
        var full = Path.GetFullPath(destination);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var ok = full.StartsWith(home, StringComparison.Ordinal) || full.StartsWith("/run/media/", StringComparison.Ordinal) || full.StartsWith("/mnt/", StringComparison.Ordinal) || full.StartsWith("/media/", StringComparison.Ordinal);
        if (!ok)
            throw new RpfmException("Destination must be under your home folder or /run/media (the Flatpak RPFM sandbox cannot write to /tmp or arbitrary folders).");
    }

    public async Task<ExtractListResultDto> ListAsync(ExtractListRequest req, CancellationToken ct = default)
    {
        var prefix = (req.Prefix ?? "").Trim();
        var limit = Math.Clamp(req.Limit <= 0 ? 200 : req.Limit, 1, 1000);
        var result = new ExtractListResultDto();
        await _rpfm.Gate.WaitAsync(ct);
        string? packKey = null;
        try
        {
            await _rpfm.EnsureReadyAsync(ct);
            object source;
            if (string.Equals(req.Source, "game_files", StringComparison.OrdinalIgnoreCase))
            {
                source = "game_files";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(req.Source) || !File.Exists(req.Source))
                    throw new RpfmException("Source pack not found on disk: " + req.Source);
                var opened = (await _rpfm.CallAsync("pack.open", new { paths = new[] { req.Source } }, ct)).Deserialize<PackSummaryDto>(JsonDefaults.SnakeCase)!;
                packKey = opened.Key;
                source = RpfmClient.PackSource(packKey);
            }
            var el = await _rpfm.CallAsync("files.list", new { source, path_prefix = prefix, limit }, ct);
            var list = el.Deserialize<FileListDto>(JsonDefaults.SnakeCase) ?? new FileListDto();
            result.Total = list.Total;
            result.Files = list.Files.Select(f => f.Path).ToList();
            if (list.Total > list.Files.Count) result.Notes.Add($"Showing first {list.Files.Count} of {list.Total} files. Narrow the prefix to see others.");
        }
        finally
        {
            if (packKey is not null)
            {
                try { await _rpfm.CallAsync("pack.close", new { pack = packKey }, CancellationToken.None); } catch { /* ignore */ }
            }
            _rpfm.Gate.Release();
        }
        return result;
    }

    public async Task<ExtractRunResultDto> RunAsync(ExtractRunRequest req, CancellationToken ct = default)
    {
        var paths = (req.Paths ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        if (paths.Count == 0) throw new RpfmException("No file paths given. List files first and pick or keep the prefix.");
        var destination = string.IsNullOrWhiteSpace(req.Destination) ? _paths.ExportsDir : req.Destination.Trim();
        CheckDestination(destination);
        Directory.CreateDirectory(destination);

        var result = new ExtractRunResultDto { Destination = destination };
        await _rpfm.Gate.WaitAsync(ct);
        string? packKey = null;
        try
        {
            await _rpfm.EnsureReadyAsync(ct);
            object source;
            if (string.Equals(req.Source, "game_files", StringComparison.OrdinalIgnoreCase))
            {
                source = "game_files";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(req.Source) || !File.Exists(req.Source))
                    throw new RpfmException("Source pack not found on disk: " + req.Source);
                var opened = (await _rpfm.CallAsync("pack.open", new { paths = new[] { req.Source } }, ct)).Deserialize<PackSummaryDto>(JsonDefaults.SnakeCase)!;
                packKey = opened.Key;
                source = RpfmClient.PackSource(packKey);
            }
            var el = await _rpfm.CallAsync("files.extract", new { source, paths, destination, as_tsv = req.AsTsv }, ct);
            var extracted = el.Deserialize<FilesExtractedDto>(JsonDefaults.SnakeCase) ?? new FilesExtractedDto();
            result.Extracted = extracted.Extracted;
            result.Count = extracted.Extracted.Count;
        }
        finally
        {
            if (packKey is not null)
            {
                try { await _rpfm.CallAsync("pack.close", new { pack = packKey }, CancellationToken.None); } catch { /* ignore */ }
            }
            _rpfm.Gate.Release();
        }
        return result;
    }
}
