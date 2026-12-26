using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.Scanning;

public sealed record SessionInfo(string Id, string Title, ScanMode Mode, DateTime Saved, int Files, long Read, long Total, bool Complete, string? Mirror);

/// <summary>A scan on disk: a small index file for the list, and the full state next to it.</summary>
public sealed class Session(string id, string folder)
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Converters = { new FolderConverter() } };

    sealed record State(ScanRequest Request, Stretch[] Map, FoundFile[] Files, long[] Pending, double Elapsed);

    readonly Lock _gate = new();

    public string Id => id;

    string IndexPath => Path.Combine(folder, id + ".json");
    string StatePath => Path.Combine(folder, id + ".rescue");

    public void Save(ScanJob job)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(folder);
            var files = job.Results.Snapshot();
            var status = job.Status();
            var state = new State(job.Request, job.Map.Snapshot(), [.. files], job.Pending, job.Elapsed);
            using (var output = new GZipStream(File.Create(StatePath + ".tmp"), CompressionLevel.Fastest)) JsonSerializer.Serialize(output, state, Json);
            File.Move(StatePath + ".tmp", StatePath, true);
            var info = new SessionInfo(id, job.Request.Target.Title, job.Request.Mode, DateTime.Now, files.Count(f => f.Origin != Origin.Existing),
                job.Map.Total(Coverage.Read), job.Map.Length, status.Phase == Phase.Done, job.Request.MirrorPath);
            File.WriteAllText(IndexPath, JsonSerializer.Serialize(info, Json));
        }
    }

    public ScanJob Load()
    {
        using var input = new GZipStream(File.OpenRead(StatePath), CompressionMode.Decompress);
        var state = JsonSerializer.Deserialize<State>(input, Json) ?? throw new InvalidDataException(StatePath);
        var job = new ScanJob(state.Request, new ReadMap(state.Request.Target.Length, state.Map), state.Elapsed, state.Pending);
        foreach (var f in state.Files) job.Results.Add(f);
        return job;
    }

    public void Delete()
    {
        File.Delete(IndexPath);
        File.Delete(StatePath);
    }

    public static List<SessionInfo> List(string folder)
    {
        var list = new List<SessionInfo>();
        if (!Directory.Exists(folder)) return list;
        foreach (var path in Directory.GetFiles(folder, "*.json"))
            try { if (JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(path), Json) is { } info) list.Add(info); }
            catch (Exception e) when (e is IOException or JsonException) { }
        return [.. list.OrderByDescending(s => s.Saved)];
    }

    sealed class FolderConverter : JsonConverter<Folder>
    {
        public override Folder Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(reader.GetString() ?? "", null);
        public override void Write(Utf8JsonWriter writer, Folder value, JsonSerializerOptions options) => writer.WriteStringValue(value.Path);
    }
}
