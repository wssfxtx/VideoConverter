using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using VideoConverter.Models;
using Xunit;

namespace VideoConverter.Tests;

public class WebServerTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;

    public WebServerTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task WebServer_EngineStatus_ReturnsCurrentOsAndRid()
    {
        var status = await _client.GetFromJsonAsync<EngineStatusDto>("/api/engine/status");

        Assert.NotNull(status);
        Assert.False(string.IsNullOrWhiteSpace(status!.PlatformRid));
        Assert.NotEmpty(status.HardwareOptions);
    }

    [Fact]
    public async Task WebServer_ModeC_BrowseAndQueue_WorksEndToEnd()
    {
        var listing = await _client.GetFromJsonAsync<ServerDirectoryListing>("/api/browse");
        Assert.NotNull(listing);
        Assert.False(string.IsNullOrWhiteSpace(listing!.CurrentPath));

        // Clear any leftover tasks first
        var clearResp = await _client.PostAsync("/api/queue/clear-all", null);
        clearResp.EnsureSuccessStatusCode();

        // Upload sample video stream (Mode C upload)
        string samplePath = @"D:\Projects\VideoConverter\sample_test.mp4";
        Assert.True(File.Exists(samplePath));

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(new ConversionProfile
        {
            Codec = VideoCodecType.H264,
            Container = ContainerFormat.MP4,
            Acceleration = HardwareVendor.CPU,
            Quality = 28,
            SkipIfSourceBitrateLower = false
        })), "profile");

        await using var fs = File.OpenRead(samplePath);
        var streamContent = new StreamContent(fs);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(streamContent, "files", "sample_upload_test.mp4");

        var uploadResp = await _client.PostAsync("/api/queue/upload", form);
        uploadResp.EnsureSuccessStatusCode();

        var snapshot = await uploadResp.Content.ReadFromJsonAsync<QueueSnapshotDto>();
        Assert.NotNull(snapshot);
        Assert.Single(snapshot!.Tasks);
        Assert.True(snapshot.Tasks[0].IsUploadedSource);

        string uploadedTempPath = snapshot.Tasks[0].SourcePath;
        try
        {
            await _client.PostAsync("/api/queue/clear-all", null);
        }
        finally
        {
            if (File.Exists(uploadedTempPath))
            {
                try { File.Delete(uploadedTempPath); } catch { }
            }
        }
    }

    [Fact]
    public async Task WebServer_DownloadMissingTask_ReturnsNotFound()
    {
        var resp = await _client.GetAsync("/api/tasks/nonexistent-task-id/download");
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    [Fact]
    public async Task WebServer_SambaServersCrud_SupportsMultipleServers()
    {
        var server1 = new SambaServerConfig
        {
            Id = $"test_smb_{Guid.NewGuid():N}",
            Name = "Test-NAS-A",
            Host = "192.168.10.10",
            ShareName = "videos"
        };
        var server2 = new SambaServerConfig
        {
            Id = $"test_smb_{Guid.NewGuid():N}",
            Name = "Test-NAS-B",
            Host = "192.168.10.20",
            ShareName = "movies"
        };

        try
        {
            var r1 = await _client.PostAsJsonAsync("/api/samba/servers", server1);
            r1.EnsureSuccessStatusCode();
            var r2 = await _client.PostAsJsonAsync("/api/samba/servers", server2);
            r2.EnsureSuccessStatusCode();

            var list = await _client.GetFromJsonAsync<List<SambaServerConfig>>("/api/samba/servers");
            Assert.NotNull(list);
            Assert.Contains(list!, s => s.Id == server1.Id && s.Name == "Test-NAS-A");
            Assert.Contains(list!, s => s.Id == server2.Id && s.Name == "Test-NAS-B");
        }
        finally
        {
            await _client.DeleteAsync($"/api/samba/servers/{server1.Id}");
            await _client.DeleteAsync($"/api/samba/servers/{server2.Id}");
        }
    }

    [Fact]
    public async Task WebServer_LogsEndpoints_ReturnAndDownloadLogs()
    {
        var logs = await _client.GetFromJsonAsync<List<LogEntryDto>>("/api/logs");
        Assert.NotNull(logs);
        Assert.NotEmpty(logs!);

        var dlResp = await _client.GetAsync("/api/logs/download");
        dlResp.EnsureSuccessStatusCode();
        string body = await dlResp.Content.ReadAsStringAsync();
        Assert.Contains("[", body);
    }
}
