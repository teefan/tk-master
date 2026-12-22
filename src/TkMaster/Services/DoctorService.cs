using System.Diagnostics;
using System.Text.Json;
using TkMaster.Models;

namespace TkMaster.Services;

public sealed class DoctorResultDto
{
    public int DurationMs { get; set; }
    public int PacksChecked { get; set; }
    public int Total { get; set; }
    public Dictionary<string, int> ByLevel { get; set; } = [];
    public Dictionary<string, int> ByType { get; set; } = [];
    public List<DoctorFindingDto> Findings { get; set; } = [];
    public bool Truncated { get; set; }
    public List<string> Notes { get; set; } = [];
}

public sealed class DoctorFindingDto
{
    public string Pack { get; set; } = "";
    public string PackKey { get; set; } = "";
    public string Path { get; set; } = "";
    public string ReportType { get; set; } = "";
    public string Level { get; set; } = "";
    public string Message { get; set; } = "";
    public string Checked { get; set; } = "";
}

/// <summary>Runs RPFM's diagnostics across a selection of packs, with the 3K vanilla data as reference.</summary>
public sealed class DoctorService
{
    private const int MaxFindings = 4000;
    private readonly RpfmClient _rpfm;

    public DoctorService(RpfmClient rpfm)
    {
        _rpfm = rpfm;
    }

    public async Task<DoctorResultDto> RunAsync(List<string> packPaths, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var result = new DoctorResultDto();
        var keys = new List<(string Key, string Name, string Path)>();
        await _rpfm.Gate.WaitAsync(ct);
        try
        {
            await _rpfm.EnsureReadyAsync(ct);
            foreach (var raw in packPaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                if (!File.Exists(raw))
                {
                    result.Notes.Add($"Skipped (file not found): {raw}");
                    continue;
                }
                try
                {
                    var opened = await _rpfm.CallAsync("pack.open", new { paths = new[] { raw } }, ct);
                    var openedSummary = opened.Deserialize<PackSummaryDto>(JsonDefaults.SnakeCase)!;
                    keys.Add((openedSummary.Key, openedSummary.Name, raw));
                }
                catch (Exception ex)
                {
                    result.Notes.Add($"Could not open {Path.GetFileName(raw)}: {ex.Message}");
                }
            }
            result.PacksChecked = keys.Count;
            if (keys.Count == 0)
            {
                result.Notes.Add("No packs could be opened.");
                result.DurationMs = (int)sw.ElapsedMilliseconds;
                return result;
            }

            var summaryEl = await _rpfm.CallJobAsync("diagnostics.run", new { paths = Array.Empty<string>() }, TimeSpan.FromMinutes(30), ct);
            var summary = summaryEl.Deserialize<DiagnosticSummaryDto>(JsonDefaults.SnakeCase) ?? new DiagnosticSummaryDto();
            result.Total = summary.Total;
            result.ByLevel = summary.ByLevel;
            result.ByType = summary.ByType;

            var names = keys.GroupBy(k => k.Key).ToDictionary(g => g.Key, g => g.First());
            var offset = 0;
            const int pageSize = 500;
            while (result.Findings.Count < MaxFindings && offset < summary.Total)
            {
                var page = await _rpfm.CallAsync("diagnostics.list", new { limit = pageSize, offset }, ct);
                var list = page.Deserialize<DiagnosticListDto>(JsonDefaults.SnakeCase) ?? new DiagnosticListDto();
                if (list.Results.Count == 0) break;
                foreach (var r in list.Results)
                {
                    if (result.Findings.Count >= MaxFindings) { result.Truncated = true; break; }
                    var packName = names.TryGetValue(r.Pack, out var meta) ? meta.Name : (string.IsNullOrEmpty(r.Pack) ? "(general)" : r.Pack);
                    result.Findings.Add(new DoctorFindingDto
                    {
                        Pack = packName, PackKey = r.Pack, Path = r.Path, ReportType = r.ReportType,
                        Level = r.Level.ToLowerInvariant(), Message = r.Message, Checked = r.Checked,
                    });
                }
                offset += list.Results.Count;
            }
            if (summary.Total > result.Findings.Count) result.Truncated = true;
        }
        finally
        {
            foreach (var k in keys)
            {
                try { await _rpfm.CallAsync("pack.close", new { pack = k.Key }, CancellationToken.None); } catch { /* ignore */ }
            }
            _rpfm.Gate.Release();
        }
        result.DurationMs = (int)sw.ElapsedMilliseconds;
        return result;
    }
}
