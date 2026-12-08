using System.Collections.Generic;
using System.Text.Json.Serialization;
using VideoConverter.Services;

namespace VideoConverter.Models;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ConversionProfile))]
[JsonSerializable(typeof(VideoFileInfo))]
[JsonSerializable(typeof(HardwareOption))]
[JsonSerializable(typeof(EngineStatusDto))]
[JsonSerializable(typeof(TaskKind))]
[JsonSerializable(typeof(TranscodeTaskDto))]
[JsonSerializable(typeof(QueueSnapshotDto))]
[JsonSerializable(typeof(PersistedQueueState))]
[JsonSerializable(typeof(ServerDirectoryEntry))]
[JsonSerializable(typeof(ServerDirectoryListing))]
[JsonSerializable(typeof(StartQueueRequest))]
[JsonSerializable(typeof(SetConcurrencyRequest))]
[JsonSerializable(typeof(ReorderTasksRequest))]
[JsonSerializable(typeof(RemoveTasksRequest))]
[JsonSerializable(typeof(AddPathsRequest))]
[JsonSerializable(typeof(SetFFmpegPathRequest))]
[JsonSerializable(typeof(LogEntryDto))]
[JsonSerializable(typeof(List<LogEntryDto>))]
[JsonSerializable(typeof(SambaServerConfig))]
[JsonSerializable(typeof(List<SambaServerConfig>))]
[JsonSerializable(typeof(SambaDirectoryEntry))]
[JsonSerializable(typeof(SambaDirectoryListing))]
[JsonSerializable(typeof(SambaConnectionTestResult))]
[JsonSerializable(typeof(AddSambaPathsRequest))]
[JsonSerializable(typeof(ServerEndpointConfig))]
[JsonSerializable(typeof(List<ServerEndpointConfig>))]
[JsonSerializable(typeof(ServerEndpointStoreData))]
public partial class VideoConverterJsonContext : JsonSerializerContext
{
}
