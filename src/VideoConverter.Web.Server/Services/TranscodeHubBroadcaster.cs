using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using VideoConverter.Models;
using VideoConverter.Services;
using VideoConverter.Web.Server.Hubs;

namespace VideoConverter.Web.Server.Services;

public sealed class TranscodeHubBroadcaster : IHostedService
{
    private readonly ITranscodeBackend _backend;
    private readonly IHubContext<TranscodeHub> _hubContext;

    public TranscodeHubBroadcaster(ITranscodeBackend backend, IHubContext<TranscodeHub> hubContext)
    {
        _backend = backend;
        _hubContext = hubContext;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _backend.QueueSnapshotReceived += OnQueueSnapshot;
        _backend.TaskUpdated += OnTaskUpdated;
        _backend.EngineStatusUpdated += OnEngineStatusUpdated;
        _backend.LogAdded += OnLogAdded;

        // Trigger OS-aware FFmpeg detection / auto-download at server startup
        _ = _backend.AutoDetectFFmpegAsync(CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _backend.QueueSnapshotReceived -= OnQueueSnapshot;
        _backend.TaskUpdated -= OnTaskUpdated;
        _backend.EngineStatusUpdated -= OnEngineStatusUpdated;
        _backend.LogAdded -= OnLogAdded;
        return Task.CompletedTask;
    }

    private void OnQueueSnapshot(QueueSnapshotDto snapshot)
    {
        _ = _hubContext.Clients.All.SendAsync("QueueSnapshotReceived", snapshot);
    }

    private void OnTaskUpdated(TranscodeTaskDto task)
    {
        _ = _hubContext.Clients.All.SendAsync("TaskUpdated", task);
    }

    private void OnEngineStatusUpdated(EngineStatusDto status)
    {
        _ = _hubContext.Clients.All.SendAsync("EngineStatusUpdated", status);
    }

    private void OnLogAdded(LogEntryDto entry)
    {
        _ = _hubContext.Clients.All.SendAsync("LogAdded", entry);
    }
}
