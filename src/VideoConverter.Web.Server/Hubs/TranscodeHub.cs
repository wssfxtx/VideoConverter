using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using VideoConverter.Services;

namespace VideoConverter.Web.Server.Hubs;

public class TranscodeHub : Hub
{
    private readonly ITranscodeBackend _backend;

    public TranscodeHub(ITranscodeBackend backend)
    {
        _backend = backend;
    }

    public override async Task OnConnectedAsync()
    {
        var engine = await _backend.GetEngineStatusAsync();
        var queue = await _backend.GetQueueSnapshotAsync();
        await Clients.Caller.SendAsync("EngineStatusUpdated", engine);
        await Clients.Caller.SendAsync("QueueSnapshotReceived", queue);
        await base.OnConnectedAsync();
    }
}
