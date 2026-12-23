using System.Diagnostics;
using System.Text.Json;
using TkMaster.Models;
using TkMaster.Services;

// ---------------------------------------------------------------------------
// TK Master — a mod workbench for Total War: THREE KINGDOMS (Feral Linux port first).
// Local web app: ASP.NET Core minimal API + static SPA in wwwroot.
// ---------------------------------------------------------------------------

var port = 5188;
var noBrowser = false;
string? gameDirOverride = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p): port = p; i++; break;
        case "--no-browser": noBrowser = true; break;
        case "--game-dir" when i + 1 < args.Length: gameDirOverride = args[i + 1]; i++; break;
    }
}

var builder = WebApplication.CreateBuilder(args);
var paths = new AppPaths();
AppLog.Init(paths.LogFile);
AppLog.Info($"TK Master starting (port {port}).");

var config = new ConfigStore(paths);
if (gameDirOverride is not null) config.Update(c => c.GameDir = gameDirOverride);

var env = new GameEnvironment(paths, config);
var userScript = new UserScriptService(env, paths);
var rpfm = new RpfmClient(paths, config);
var inventory = new InventoryService(env, userScript);
var doctor = new DoctorService(rpfm);
var loc = new LocService(rpfm, inventory, userScript, paths, config, env);
var extract = new ExtractService(rpfm, paths);

builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

var webRoot = Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
if (!Directory.Exists(webRoot))
{
    var alt = Path.Combine(AppContext.BaseDirectory, "wwwroot");
    if (Directory.Exists(alt)) builder.WebHost.UseWebRoot(alt);
}

builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(config);
builder.Services.AddSingleton(env);
builder.Services.AddSingleton(userScript);
builder.Services.AddSingleton(rpfm);
builder.Services.AddSingleton(inventory);
builder.Services.AddSingleton(doctor);
builder.Services.AddSingleton(loc);
builder.Services.AddSingleton(extract);

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// --------------------------------------------------------------------------- helpers

static async Task<IResult> Handle(Func<Task<object?>> action)
{
    try
    {
        var result = await action();
        return Results.Json(result, JsonDefaults.Web);
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(499);
    }
    catch (Exception ex) when (ex is RpfmException or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException or ArgumentException)
    {
        AppLog.Warn("Request failed: " + ex.Message);
        return Results.Json(new { error = ex.Message }, JsonDefaults.Web, statusCode: 400);
    }
    catch (Exception ex)
    {
        AppLog.Error("Request crashed: " + ex);
        return Results.Json(new { error = ex.Message }, JsonDefaults.Web, statusCode: 500);
    }
}

async Task<object> BuildStatusAsync()
{
    var rpfmStatus = await rpfm.RefreshStatusAsync();
    var inv = inventory.GetInventory(force: true);
    var cfg = config.Current;
    return new
    {
        app = new { name = "TK Master", version = "0.1.7", port },
        rpfm = new
        {
            connected = rpfmStatus.Connected, serverReachable = rpfmStatus.ServerReachable, version = rpfmStatus.Version,
            startedByUs = rpfmStatus.StartedByUs, game = rpfmStatus.Game, schemaLoaded = rpfmStatus.SchemaLoaded,
            vanillaLoaded = rpfmStatus.VanillaLoaded, assemblyKitLoaded = rpfmStatus.AssemblyKitLoaded,
            error = rpfmStatus.Error, updatedAt = rpfmStatus.UpdatedAt,
        },
        env = new
        {
            valid = inv.GameValid, gameDir = inv.GameDir, dataDir = inv.DataDir, detectedVia = inv.DetectedVia,
            workshopModsDir = inv.WorkshopModsDir, workshopContentDir = inv.WorkshopContentDir,
            userScriptPath = inv.UserScriptPath, userScriptExists = inv.UserScriptExists, loadOrder = inv.LoadOrder,
            counts = new
            {
                workshop = inv.Workshop.Count(w => w.TargetExists),
                workshopBroken = inv.Workshop.Count(w => !w.TargetExists),
                local = inv.Local.Count,
                dataPackCount = inv.DataDirPackCount,
            },
        },
        paths = new
        {
            appDataRoot = paths.AppDataRoot, patchesDir = paths.PatchesDir, exportsDir = paths.ExportsDir,
            backupsDir = paths.BackupsDir, workDir = paths.WorkDir, logFile = paths.LogFile,
            rpfmServerLog = paths.RpfmServerLog, configFile = paths.ConfigFile, rpfmSettingsFile = env.RpfmFlatpakSettings,
        },
        defaults = new { patchName = cfg.DefaultPatchName, tkMapUrl = cfg.TkMapUrl },
    };
}

async Task<object> BuildMapStatusAsync()
{
    var cfg = config.Current;
    var url = string.IsNullOrWhiteSpace(cfg.TkMapUrl) ? "http://127.0.0.1:5173/" : cfg.TkMapUrl.Trim();
    if (!url.EndsWith('/')) url += "/";
    var bundleDir = Path.Combine(paths.AppDataRoot, "maps", "3k_dlc07_main_map");
    var manifestPath = Path.Combine(bundleDir, "manifest.json");
    var repoDir = Path.Combine(paths.HomeDir, "Projects", "JavaScript", "tk-map");
    var repoExists = File.Exists(Path.Combine(repoDir, "package.json"));

    object? bundle = null;
    var bundleExists = File.Exists(manifestPath);
    if (bundleExists)
    {
        string? title = null, builtAt = null;
        bool hasTerrain = false, hasRaster = false, hasTextures = false, hasVegetation = false;
        bool hasMaterial = false, hasSnow = false, hasDetail = false;
        long terrainMeshes = 0, terrainTriangles = 0, textureLayers = 0;
        long materialLayers = 0, snowSeasons = 0, detailSize = 0, seasonalTreeAtlases = 0;
        long vegetationInstances = 0, vegetationTypes = 0, vegetationTriangles = 0;
        bool hasStartpos = false;
        long factionCount = 0, characterCount = 0, ownedRegions = 0, buildingCount = 0, traitCount = 0;
        bool hasSettlement3d = false;
        long settlementModels = 0, settlementParts = 0, settlementInstances = 0, settlementTriangles = 0, settlementSites = 0;
        long settlementSlotBuildings = 0, settlementSlotInstances = 0, settlementSlotTriangles = 0, settlementSlotBuildingsSkipped = 0;
        long settlementFillerSlots = 0, settlementFillerInstances = 0, settlementFillerTriangles = 0, settlementFillerSlotsSkipped = 0;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            if (root.TryGetProperty("title", out var t)) title = t.GetString();
            if (root.TryGetProperty("builtAt", out var b)) builtAt = b.GetString();
            if (root.TryGetProperty("terrain", out var tr) && tr.ValueKind == JsonValueKind.Object)
            {
                hasTerrain = true;
                if (tr.TryGetProperty("counts", out var tc))
                {
                    if (tc.TryGetProperty("meshes", out var m)) terrainMeshes = m.GetInt64();
                    if (tc.TryGetProperty("triangles", out var tri)) terrainTriangles = tri.GetInt64();
                }
                if (tr.TryGetProperty("textures", out var tx) && tx.ValueKind == JsonValueKind.Object)
                {
                    hasTextures = true;
                    if (tx.TryGetProperty("counts", out var txc) && txc.TryGetProperty("layers", out var tl)) textureLayers = tl.GetInt64();
                    if (tx.TryGetProperty("material", out var mat) && mat.ValueKind == JsonValueKind.Object)
                    {
                        hasMaterial = true;
                        if (mat.TryGetProperty("counts", out var mc) && mc.TryGetProperty("layers", out var ml)) materialLayers = ml.GetInt64();
                    }
                    if (tx.TryGetProperty("snow", out var snow) && snow.ValueKind == JsonValueKind.Object)
                    {
                        hasSnow = true;
                        if (snow.TryGetProperty("counts", out var sc) && sc.TryGetProperty("seasons", out var ss)) snowSeasons = ss.GetInt64();
                    }
                    if (tx.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.Object)
                    {
                        hasDetail = true;
                        if (detail.TryGetProperty("size", out var ds)) detailSize = ds.GetInt64();
                    }
                }
            }
            if (root.TryGetProperty("counts", out var cnt) && cnt.ValueKind == JsonValueKind.Object)
            {
                if (cnt.TryGetProperty("factions", out var fc)) factionCount = fc.GetInt64();
                if (cnt.TryGetProperty("characters", out var cc)) characterCount = cc.GetInt64();
            }
            if (root.TryGetProperty("files", out var fl) && fl.ValueKind == JsonValueKind.Object
                && fl.TryGetProperty("factions", out _) && fl.TryGetProperty("characters", out _)) hasStartpos = true;
            if (root.TryGetProperty("raster", out var ra) && ra.ValueKind == JsonValueKind.Object) hasRaster = true;
            if (root.TryGetProperty("vegetation", out var vg) && vg.ValueKind == JsonValueKind.Object)
            {
                hasVegetation = true;
                if (vg.TryGetProperty("counts", out var vc))
                {
                    if (vc.TryGetProperty("instances", out var vi)) vegetationInstances = vi.GetInt64();
                    if (vc.TryGetProperty("types", out var vt)) vegetationTypes = vt.GetInt64();
                    if (vc.TryGetProperty("triangles", out var vtri)) vegetationTriangles = vtri.GetInt64();
                }
                if (vg.TryGetProperty("seasonTextures", out var st) && st.ValueKind == JsonValueKind.Object)
                    seasonalTreeAtlases = st.EnumerateObject().Count();
            }
            if (root.TryGetProperty("settlements3d", out var s3d) && s3d.ValueKind == JsonValueKind.Object)
            {
                hasSettlement3d = true;
                if (s3d.TryGetProperty("counts", out var s3c) && s3c.ValueKind == JsonValueKind.Object)
                {
                    if (s3c.TryGetProperty("models", out var sm)) settlementModels = sm.GetInt64();
                    if (s3c.TryGetProperty("parts", out var sp)) settlementParts = sp.GetInt64();
                    if (s3c.TryGetProperty("instances", out var si)) settlementInstances = si.GetInt64();
                    if (s3c.TryGetProperty("triangles", out var stri)) settlementTriangles = stri.GetInt64();
                    if (s3c.TryGetProperty("settlements", out var ss)) settlementSites = ss.GetInt64();
                    if (s3c.TryGetProperty("slotBuildings", out var sb)) settlementSlotBuildings = sb.GetInt64();
                    if (s3c.TryGetProperty("slotInstances", out var sbi)) settlementSlotInstances = sbi.GetInt64();
                    if (s3c.TryGetProperty("slotTriangles", out var sbt)) settlementSlotTriangles = sbt.GetInt64();
                    if (s3c.TryGetProperty("slotBuildingsSkipped", out var sbs)) settlementSlotBuildingsSkipped = sbs.GetInt64();
                    if (s3c.TryGetProperty("fillerSlots", out var fs)) settlementFillerSlots = fs.GetInt64();
                    if (s3c.TryGetProperty("fillerInstances", out var fsi)) settlementFillerInstances = fsi.GetInt64();
                    if (s3c.TryGetProperty("fillerTriangles", out var fst)) settlementFillerTriangles = fst.GetInt64();
                    if (s3c.TryGetProperty("fillerSlotsSkipped", out var fss)) settlementFillerSlotsSkipped = fss.GetInt64();
                }
            }
        }
        catch { /* a half-written manifest still counts as a bundle */ }
        long sizeBytes = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(bundleDir, "*", SearchOption.AllDirectories))
            {
                try { sizeBytes += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }
        if (hasStartpos)
        {
            try
            {
                var regionsPath = Path.Combine(bundleDir, "regions.json");
                if (File.Exists(regionsPath))
                {
                    using var rdoc = JsonDocument.Parse(File.ReadAllText(regionsPath));
                    if (rdoc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var reg in rdoc.RootElement.EnumerateArray())
                        {
                            if (reg.ValueKind != JsonValueKind.Object) continue;
                            if (reg.TryGetProperty("factionId", out var fid) && fid.ValueKind == JsonValueKind.Number) ownedRegions++;
                            if (reg.TryGetProperty("buildings", out var bld) && bld.ValueKind == JsonValueKind.Array) buildingCount += bld.GetArrayLength();
                            if (reg.TryGetProperty("traits", out var tr) && tr.ValueKind == JsonValueKind.Array) traitCount += tr.GetArrayLength();
                        }
                    }
                }
            }
            catch { /* region enrichment is optional for the card */ }
        }
        bundle = new { title, builtAt, hasTerrain, hasRaster, hasTextures, textureLayers, hasMaterial, materialLayers, hasSnow, snowSeasons, hasDetail, detailSize, hasVegetation, vegetationInstances, vegetationTypes, vegetationTriangles, seasonalTreeAtlases, hasSettlement3d, settlementModels, settlementParts, settlementInstances, settlementTriangles, settlementSites, settlementSlotBuildings, settlementSlotInstances, settlementSlotTriangles, settlementSlotBuildingsSkipped, settlementFillerSlots, settlementFillerInstances, settlementFillerTriangles, settlementFillerSlotsSkipped, hasStartpos, factionCount, characterCount, ownedRegions, buildingCount, traitCount, terrainMeshes, terrainTriangles, sizeBytes };
    }

    var reachable = false;
    int? httpStatus = null;
    string? error = null;
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1500) };
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        httpStatus = (int)resp.StatusCode;
        reachable = resp.IsSuccessStatusCode;
    }
    catch (Exception ex)
    {
        error = ex.GetBaseException().Message;
    }

    var launchCommand = $"cd \"{repoDir}\" && npm run dev";
    return new
    {
        url, reachable, httpStatus, error,
        bundleDir, bundleExists, bundle,
        repoDir, repoExists, launchCommand,
        viewerUrl = url,
    };
}

// --------------------------------------------------------------------------- endpoints

app.MapGet("/api/status", () => Handle(async () => await BuildStatusAsync()));

app.MapPost("/api/rpfm/connect", () => Handle(async () =>
{
    await rpfm.ForceReconnectAsync();
    return await BuildStatusAsync();
}));

app.MapPost("/api/rpfm/cache", () => Handle(async () =>
{
    await rpfm.CallJobAsync("dependencies.generate_cache", new { }, TimeSpan.FromMinutes(20));
    var status = await rpfm.RefreshStatusAsync();
    return new { ok = true, rpfm = status };
}));

app.MapGet("/api/map/status", () => Handle(async () => await BuildMapStatusAsync()));

app.MapPost("/api/map/url", (MapUrlRequest req) => Handle(async () =>
{
    var raw = (req.Url ?? "").Trim();
    if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
        throw new ArgumentException("Viewer URL must be an absolute http(s) URL, e.g. http://127.0.0.1:5173/");
    var normalized = uri.ToString();
    if (!normalized.EndsWith('/')) normalized += "/";
    config.Update(c => c.TkMapUrl = normalized);
    return await BuildMapStatusAsync();
}));

app.MapGet("/api/mods", () => Handle(() =>
{
    var inv = inventory.GetInventory(force: true);
    return Task.FromResult<object?>(inv);
}));

app.MapPost("/api/loadorder", (SaveLoadOrderRequest req) => Handle(() =>
{
    var state = userScript.Save(req.Mods ?? []);
    var inv = inventory.GetInventory(force: true);
    return Task.FromResult<object?>(new { saved = true, state, inventory = inv });
}));

app.MapGet("/api/doctor/packs", () => Handle(() =>
{
    var packs = inventory.GetDoctorPacks();
    return Task.FromResult<object?>(new { packs });
}));

app.MapPost("/api/doctor/run", (DoctorRunRequest req, CancellationToken ct) => Handle(async () =>
    await doctor.RunAsync(req.Packs ?? [], ct)));

app.MapPost("/api/loc/search", (LocSearchRequest req, CancellationToken ct) => Handle(async () =>
    await loc.SearchAsync(req, ct)));

app.MapPost("/api/loc/fix", (LocFixRequest req, CancellationToken ct) => Handle(async () =>
    await loc.FixAsync(req, ct)));

app.MapPost("/api/extract/list", (ExtractListRequest req, CancellationToken ct) => Handle(async () =>
    await extract.ListAsync(req, ct)));

app.MapPost("/api/extract/run", (ExtractRunRequest req, CancellationToken ct) => Handle(async () =>
    await extract.RunAsync(req, ct)));

// --------------------------------------------------------------------------- start

// Warm up the RPFM connection in the background so the dashboard shows live state quickly.
_ = Task.Run(async () =>
{
    try { await rpfm.EnsureReadyAsync(); }
    catch (Exception ex) { AppLog.Warn("Background RPFM connect failed: " + ex.Message); }
});

if (!noBrowser)
{
    try
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            Process.Start(new ProcessStartInfo("xdg-open", $"http://127.0.0.1:{port}") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
        }
    }
    catch { /* opening a browser is optional */ }
}

Console.WriteLine($"TK Master {typeof(Program).Assembly.GetName().Version} → http://127.0.0.1:{port}");
try
{
    await app.RunAsync();
}
finally
{
    await rpfm.DisposeAsync();
}
