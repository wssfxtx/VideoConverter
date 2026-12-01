using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using VideoConverter.Models;
using VideoConverter.Services;
using VideoConverter.Web.Server.Hubs;
using VideoConverter.Web.Server.Services;

if (WindowsServiceHelpers.IsWindowsService())
{
    Directory.SetCurrentDirectory(AppContext.BaseDirectory);
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VIDEOCONVERTER_CONFIG_DIR")))
    {
        Environment.SetEnvironmentVariable("VIDEOCONVERTER_CONFIG_DIR", Path.Combine(AppContext.BaseDirectory, "config"));
    }
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null
});
builder.Host.UseWindowsService(options =>
{
    options.ServiceName = "ApexVideoConverter";
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = null; // Allow large video uploads
});

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = long.MaxValue;
    options.ValueLengthLimit = int.MaxValue;
    options.MultipartHeadersLengthLimit = int.MaxValue;
});

builder.Services.AddSignalR();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[]
    {
        "application/json",
        "application/json; charset=utf-8"
    });
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyHeader().AllowAnyMethod().SetIsOriginAllowed(_ => true).AllowCredentials();
    });
});

builder.Services.AddSingleton<IResolutionService, ResolutionService>();
builder.Services.AddSingleton<IFileDiscoveryService, FileDiscoveryService>();
builder.Services.AddSingleton<ISambaService, SambaService>();
builder.Services.AddSingleton<IHardwareDetectionService, HardwareDetectionService>();
builder.Services.AddSingleton<IFFmpegService, FFmpegService>();
builder.Services.AddSingleton<IFFmpegUpdateService, FFmpegUpdateService>();
builder.Services.AddSingleton<IProcessSuspendService, ProcessSuspendService>();
builder.Services.AddSingleton<IAppSettingsService>(_ => new AppSettingsService());

builder.Services.AddSingleton<LocalTranscodeBackend>(sp =>
{
    var capabilities = new PlatformCapabilities
    {
        SupportsLocalFilePaths = false,
        SupportsFolderPicker = false,
        SupportsLocalFolderOpen = false,
        SupportsCustomFFmpegPicker = false,
        SupportsBrowserUpload = true,
        SupportsServerDirectoryBrowser = true,
        SupportsDownloadOutput = true,
        SupportsWindowChrome = false,
        SupportsSamba = true,
        PlatformLabel = $"Docker/Web · {RuntimeInformation.OSDescription}"
    };

    return new LocalTranscodeBackend(
        sp.GetRequiredService<IHardwareDetectionService>(),
        sp.GetRequiredService<IFFmpegService>(),
        sp.GetRequiredService<IFileDiscoveryService>(),
        sp.GetRequiredService<IProcessSuspendService>(),
        sp.GetRequiredService<IFFmpegUpdateService>(),
        capabilities,
        sambaService: sp.GetRequiredService<ISambaService>(),
        settingsService: sp.GetRequiredService<IAppSettingsService>(),
        enableQueuePersistence: true);
});
builder.Services.AddSingleton<ITranscodeBackend>(sp => sp.GetRequiredService<LocalTranscodeBackend>());
builder.Services.AddHostedService<TranscodeHubBroadcaster>();

var app = builder.Build();

app.UseCors();
app.UseResponseCompression();

// Serve Avalonia WASM static bundle (wwwroot) with required MIME types
var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".wasm"] = "application/wasm";
contentTypeProvider.Mappings[".dat"] = "application/octet-stream";
contentTypeProvider.Mappings[".blat"] = "application/octet-stream";
contentTypeProvider.Mappings[".mjs"] = "application/javascript";
contentTypeProvider.Mappings[".pdb"] = "application/octet-stream";
contentTypeProvider.Mappings[".br"] = "application/brotli";

var webRootPath = Path.Combine(app.Environment.ContentRootPath, "wwwroot");
if (Directory.Exists(webRootPath))
{
    app.UseDefaultFiles();

    // Serve pre-compressed .br / .gz WASM assets and cache immutable _framework bundles
    app.Use(async (context, next) =>
    {
        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
        {
            string reqPath = context.Request.Path.Value ?? "/";
            if (reqPath == "/") reqPath = "/index.html";

            string relPath = reqPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string fullOriginal = Path.GetFullPath(Path.Combine(webRootPath, relPath));
            string fullRoot = Path.GetFullPath(webRootPath);

            if (fullOriginal.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) &&
                !reqPath.EndsWith(".br", StringComparison.OrdinalIgnoreCase) &&
                !reqPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(fullOriginal))
            {
                string acceptEnc = context.Request.Headers.AcceptEncoding.ToString();
                string? compressedPath = null;
                string? encoding = null;

                if (acceptEnc.Contains("br", StringComparison.OrdinalIgnoreCase) && File.Exists(fullOriginal + ".br"))
                {
                    compressedPath = fullOriginal + ".br";
                    encoding = "br";
                }
                else if (acceptEnc.Contains("gzip", StringComparison.OrdinalIgnoreCase) && File.Exists(fullOriginal + ".gz"))
                {
                    compressedPath = fullOriginal + ".gz";
                    encoding = "gzip";
                }

                if (compressedPath != null && encoding != null)
                {
                    if (!contentTypeProvider.TryGetContentType(fullOriginal, out string? mimeType))
                    {
                        mimeType = "application/octet-stream";
                    }

                    context.Response.ContentType = mimeType;
                    context.Response.Headers.ContentEncoding = encoding;
                    context.Response.Headers.Vary = "Accept-Encoding";
                    context.Response.Headers.CacheControl = reqPath.StartsWith("/_framework/", StringComparison.OrdinalIgnoreCase) &&
                        !reqPath.EndsWith("dotnet.boot.js", StringComparison.OrdinalIgnoreCase)
                        ? "public, max-age=31536000, immutable"
                        : "no-cache";

                    if (HttpMethods.IsHead(context.Request.Method))
                    {
                        context.Response.ContentLength = new FileInfo(compressedPath).Length;
                        return;
                    }

                    await context.Response.SendFileAsync(compressedPath, context.RequestAborted);
                    return;
                }
            }
        }

        await next();
    });

    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(webRootPath),
        ContentTypeProvider = contentTypeProvider,
        ServeUnknownFileTypes = true,
        OnPrepareResponse = ctx =>
        {
            string p = ctx.Context.Request.Path.Value ?? string.Empty;
            ctx.Context.Response.Headers.CacheControl = p.StartsWith("/_framework/", StringComparison.OrdinalIgnoreCase) &&
                !p.EndsWith("dotnet.boot.js", StringComparison.OrdinalIgnoreCase)
                ? "public, max-age=31536000, immutable"
                : "no-cache";
        }
    });
}

// ================= REST API ENDPOINTS (MODE C) =================
app.MapGet("/api/engine/status", async (ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.GetEngineStatusAsync(ct)));

app.MapPost("/api/engine/detect", async (ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.AutoDetectFFmpegAsync(ct)));

app.MapPost("/api/engine/upgrade", async (ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.UpgradeFFmpegAsync(ct)));

app.MapPost("/api/engine/ffmpeg-path", async (SetFFmpegPathRequest req, ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.SetCustomFFmpegPathAsync(req.Path, ct)));

app.MapGet("/api/settings", (IAppSettingsService settingsService) =>
    Results.Ok(settingsService.LoadSettings()));

app.MapPut("/api/settings", (AppSettings settings, IAppSettingsService settingsService) =>
{
    settingsService.SaveSettings(settings);
    return Results.Ok(settings);
});

app.MapGet("/api/queue", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    if (backend is LocalTranscodeBackend localBackend)
    {
        return Results.Bytes(localBackend.GetCachedQueueSnapshotUtf8(), "application/json; charset=utf-8");
    }
    return Results.Ok(await backend.GetQueueSnapshotAsync(ct));
});

app.MapGet("/api/browse", async (string? path, bool? refresh, ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.BrowseServerDirectoryAsync(path, refresh ?? false, ct)));

app.MapPost("/api/queue/server-paths", async (AddPathsRequest req, ITranscodeBackend backend, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await backend.AddServerPathsAsync(req.Paths, req.Profile, req.SaveToSourceDirectory, req.OutputDirectory, ct));
    }
    catch (OperationCanceledException)
    {
        return Results.Ok(await backend.GetQueueSnapshotAsync(CancellationToken.None));
    }
});

app.MapPost("/api/queue/upload", async (HttpRequest httpReq, ITranscodeBackend backend, CancellationToken ct) =>
{
    if (!httpReq.HasFormContentType)
    {
        return Results.BadRequest("Expected multipart/form-data.");
    }

    try
    {
        var form = await httpReq.ReadFormAsync(ct);
        var profile = new ConversionProfile();
        if (form.TryGetValue("profile", out var profileJson) && !string.IsNullOrWhiteSpace(profileJson))
        {
            profile = JsonSerializer.Deserialize<ConversionProfile>(profileJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new ConversionProfile();
        }

        var pickedFiles = new List<PickedInputFile>();
        foreach (var formFile in form.Files)
        {
            var captured = formFile;
            pickedFiles.Add(new PickedInputFile
            {
                FileName = captured.FileName,
                SizeBytes = captured.Length,
                OpenReadAsync = _ => Task.FromResult(captured.OpenReadStream())
            });
        }

        var snapshot = await backend.AddUploadedFilesAsync(pickedFiles, profile, saveToSource: true, outputDir: null, ct: ct);
        return Results.Ok(snapshot);
    }
    catch (OperationCanceledException)
    {
        return Results.Ok(await backend.GetQueueSnapshotAsync(CancellationToken.None));
    }
}).DisableAntiforgery();

app.MapPost("/api/queue/start", async (StartQueueRequest req, ITranscodeBackend backend) =>
{
    _ = Task.Run(() => backend.StartAllAsync(req, CancellationToken.None));
    return Results.Accepted();
});

app.MapPost("/api/queue/pause-all", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.PauseAllAsync(ct);
    return Results.Ok();
});

app.MapPost("/api/queue/resume-all", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.ResumeAllAsync(ct);
    return Results.Ok();
});

app.MapPost("/api/queue/cancel-all", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.CancelAllAsync(ct);
    return Results.Ok();
});

app.MapPost("/api/queue/clear-completed", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.ClearCompletedAsync(ct);
    return Results.Ok();
});

app.MapPost("/api/queue/clear-all", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.ClearAllAsync(ct);
    return Results.Ok();
});

app.MapPost("/api/queue/cancel-import", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.CancelImportAsync(ct);
    return Results.Ok();
});

app.MapPost("/api/queue/concurrency", async (SetConcurrencyRequest req, ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.SetMaxConcurrentTasksAsync(req.MaxConcurrentTasks, ct)));

app.MapPost("/api/queue/reorder", async (ReorderTasksRequest req, ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.ReorderTasksAsync(req.TaskIds, ct)));

app.MapPost("/api/queue/refresh", async (AddPathsRequest req, ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.RefreshPendingTasksAsync(req.Profile, req.SaveToSourceDirectory, req.OutputDirectory, ct);
    return Results.Ok();
});

app.MapPost("/api/tasks/{id}/pause", async (string id, ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.PauseTaskAsync(id, ct);
    return Results.Ok();
});

app.MapPost("/api/tasks/{id}/resume", async (string id, ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.ResumeTaskAsync(id, ct);
    return Results.Ok();
});

app.MapPost("/api/tasks/{id}/cancel", async (string id, ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.CancelTaskAsync(id, ct);
    return Results.Ok();
});

app.MapDelete("/api/tasks/{id}", async (string id, ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.RemoveTaskAsync(id, ct);
    return Results.Ok();
});

app.MapPost("/api/queue/remove-selected", async (RemoveTasksRequest req, ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.RemoveTasksAsync(req.TaskIds, ct)));

app.MapGet("/api/tasks/{id}/download", async (string id, LocalTranscodeBackend backend, CancellationToken ct) =>
{
    var opened = await backend.OpenOutputDownloadAsync(id, ct);
    if (opened == null)
    {
        return Results.NotFound();
    }
    return Results.File(opened.Value.Stream, contentType: "application/octet-stream", fileDownloadName: opened.Value.FileName, enableRangeProcessing: true);
});

// ================= MULTI-SERVER SAMBA ENDPOINTS =================
app.MapGet("/api/samba/servers", async (ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.GetSambaServersAsync(ct)));

app.MapPost("/api/samba/servers", async (SambaServerConfig server, ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.SaveSambaServerAsync(server, ct)));

app.MapDelete("/api/samba/servers/{id}", async (string id, ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.DeleteSambaServerAsync(id, ct);
    return Results.Ok();
});

app.MapPost("/api/samba/test", async (SambaServerConfig server, ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.TestSambaConnectionAsync(server, ct)));

app.MapGet("/api/samba/browse", async (string serverId, string? shareName, string? path, bool? refresh, ITranscodeBackend backend, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await backend.BrowseSambaDirectoryAsync(serverId, shareName, path, refresh ?? false, ct));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapPost("/api/samba/queue", async (AddSambaPathsRequest req, ITranscodeBackend backend, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await backend.AddSambaPathsAsync(req, ct));
    }
    catch (OperationCanceledException)
    {
        return Results.Ok(await backend.GetQueueSnapshotAsync(CancellationToken.None));
    }
});

// ================= RUNTIME LOGS ENDPOINTS =================
app.MapGet("/api/logs", async (ITranscodeBackend backend, CancellationToken ct) =>
    Results.Ok(await backend.GetLogsAsync(ct)));

app.MapPost("/api/logs/clear", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    await backend.ClearLogsAsync(ct);
    return Results.Ok();
});

app.MapGet("/api/logs/download", async (ITranscodeBackend backend, CancellationToken ct) =>
{
    var logs = await backend.GetLogsAsync(ct);
    var sb = new System.Text.StringBuilder();
    foreach (var log in logs)
    {
        sb.AppendLine($"[{log.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss}] [{log.Level}] [{log.Category}] {log.Message}");
    }
    var bytes = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
    return Results.File(bytes, "text/plain; charset=utf-8", $"videoconverter-logs-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
});

app.MapHub<TranscodeHub>("/hubs/transcode");

if (File.Exists(Path.Combine(webRootPath, "index.html")))
{
    app.MapFallbackToFile("index.html");
}

var localBackend = app.Services.GetRequiredService<LocalTranscodeBackend>();
app.Lifetime.ApplicationStarted.Register(() =>
{
    _ = System.Threading.Tasks.Task.Run(async () =>
    {
        try
        {
            await localBackend.AutoDetectFFmpegAsync();
            await localBackend.ResumeInterruptedQueueIfNeededAsync();
        }
        catch { }
    });
});
app.Lifetime.ApplicationStopping.Register(() =>
{
    localBackend.PrepareForShutdown();
});

app.Run();

public partial class Program { }
