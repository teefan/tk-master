using System.Text.Json;
using System.Text.Json.Serialization;

namespace TkMaster.Models;

/// <summary>Shared JSON options: the RPFM server speaks snake_case JSON.</summary>
public static class JsonDefaults
{
    public static readonly JsonSerializerOptions SnakeCase = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };
}

public sealed class MapUrlRequest
{
    public string? Url { get; set; }
}

// ---------- RPFM DTOs (snake_case on the wire) ----------

public sealed class PackSummaryDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Path { get; set; }
    public string PackType { get; set; } = "";
    public int FileCount { get; set; }
}

public sealed class DependencyStatusDto
{
    public bool VanillaLoaded { get; set; }
    public bool AssemblyKitLoaded { get; set; }
    public int ParentFiles { get; set; }
    public string? Error { get; set; }
}

public sealed class SessionStatusDto
{
    public string Game { get; set; } = "";
    public bool SchemaLoaded { get; set; }
    public DependencyStatusDto? Dependencies { get; set; }
    public List<PackSummaryDto> Packs { get; set; } = [];
}

public sealed class FileEntryDto
{
    public string Path { get; set; } = "";
    public string FileType { get; set; } = "";
}

public sealed class FileListDto
{
    public List<FileEntryDto> Files { get; set; } = [];
    public List<string> Folders { get; set; } = [];
    public int Total { get; set; }
}

public sealed class TableInfoDto
{
    public string TableName { get; set; } = "";
    public int Version { get; set; }
    public int RowCount { get; set; }
    public List<JsonElement> Columns { get; set; } = [];
}

public sealed class TableRowDto
{
    public int Index { get; set; }
    public List<JsonElement> Values { get; set; } = [];
}

public sealed class TableRowsDto
{
    public List<string> Columns { get; set; } = [];
    public List<TableRowDto> Rows { get; set; } = [];
    public int Total { get; set; }
}

public sealed class DiagnosticSummaryDto
{
    public int Total { get; set; }
    public Dictionary<string, int> ByLevel { get; set; } = [];
    public Dictionary<string, int> ByType { get; set; } = [];
}

public sealed class DiagnosticResultDto
{
    public string Pack { get; set; } = "";
    public string Path { get; set; } = "";
    public string Checked { get; set; } = "";
    public string ReportType { get; set; } = "";
    public string Level { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class DiagnosticListDto
{
    public List<DiagnosticResultDto> Results { get; set; } = [];
    public int Total { get; set; }
}

public sealed class FilesAddedDto
{
    public List<string> Added { get; set; } = [];
    public List<string> NotAdded { get; set; } = [];
    public string? Error { get; set; }
}

public sealed class TableEditedDto
{
    public int RowCount { get; set; }
}

public sealed class FilesExtractedDto
{
    public List<string> Extracted { get; set; } = [];
}

// ---------- REST request/response models (camelCase) ----------

public sealed class SaveLoadOrderRequest
{
    public List<string> Mods { get; set; } = [];
}

public sealed class DoctorRunRequest
{
    public List<string> Packs { get; set; } = [];
}

public sealed class LocSearchRequest
{
    public string Query { get; set; } = "";
    /// <summary>"key" | "text" | "any"</summary>
    public string Mode { get; set; } = "any";
    /// <summary>"all" | "vanilla" | "active"</summary>
    public string Scope { get; set; } = "all";
    public int Limit { get; set; } = 80;
}

public sealed class LocFixRequest
{
    /// <summary>"game_files" or a pack path.</summary>
    public string Source { get; set; } = "game_files";
    public string LocPath { get; set; } = "";
    public string Key { get; set; } = "";
    public string NewText { get; set; } = "";
    public string PatchName { get; set; } = "";
    public bool Install { get; set; } = true;
}

public sealed class ExtractListRequest
{
    public string Source { get; set; } = "game_files";
    public string Prefix { get; set; } = "";
    public int Limit { get; set; } = 200;
}

public sealed class ExtractRunRequest
{
    public string Source { get; set; } = "game_files";
    public List<string> Paths { get; set; } = [];
    public string Destination { get; set; } = "";
    public bool AsTsv { get; set; } = true;
}
