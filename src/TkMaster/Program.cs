using System.Diagnostics;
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
        app = new { name = "TK Master", version = "0.1.0", port },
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
        defaults = new { patchName = cfg.DefaultPatchName },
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
