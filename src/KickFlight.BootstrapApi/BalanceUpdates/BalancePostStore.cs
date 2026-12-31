using System.Text.Json;
using System.Text.RegularExpressions;

namespace KickFlight.BootstrapApi.BalanceUpdates;

public sealed class BalanceStoreState
{
    public string Baseline { get; set; } = "";
    public string Live { get; set; } = "";
    public bool InitialDone { get; set; }
    /// <summary>Auto/initial posts whose publish or dismiss already moved the baseline.</summary>
    public List<string> Consumed { get; set; } = [];
}

/// <summary>
/// JSON files under one directory: state.json, posts/{id}.json, snapshots/{hash}.json, audit.jsonl.
/// Not thread safe: <see cref="BalanceUpdatesService"/> serialises every call.
/// </summary>
public sealed partial class BalancePostStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly JsonSerializerOptions Line = new(JsonSerializerDefaults.Web);

    public string Directory { get; } = directory;

    public static bool IsPostId(string? id) => id is not null && PostId().IsMatch(id);

    [GeneratedRegex(@"\A[a-f0-9]{32}\z")]
    private static partial Regex PostId();

    [GeneratedRegex(@"\A[a-f0-9]{64}\z")]
    private static partial Regex SnapshotHash();

    private string StatePath => Path.Combine(Directory, "state.json");

    private string PostPath(string id) => IsPostId(id)
        ? Path.Combine(Directory, "posts", id + ".json")
        : throw new ArgumentException("Invalid post id", nameof(id));

    private string SnapshotPath(string hash) => SnapshotHash().IsMatch(hash)
        ? Path.Combine(Directory, "snapshots", hash + ".json")
        : throw new InvalidDataException("Invalid snapshot hash in the balance store");

    public BalanceStoreState? LoadState() => Read<BalanceStoreState>(StatePath);

    public void SaveState(BalanceStoreState state) => Write(StatePath, state);

    public BalanceUpdatePost? LoadPost(string id) => Read<BalanceUpdatePost>(PostPath(id));

    public IReadOnlyList<BalanceUpdatePost> LoadPosts()
    {
        var folder = Path.Combine(Directory, "posts");
        if (!System.IO.Directory.Exists(folder)) return [];
        return System.IO.Directory.EnumerateFiles(folder, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(IsPostId)
            .Select(id => LoadPost(id!)!)
            .ToList();
    }

    public void SavePost(BalanceUpdatePost post) => Write(PostPath(post.Id), post);

    public void RemovePost(string id) => File.Delete(PostPath(id));

    public BalanceSnapshot LoadSnapshot(string hash) => Read<BalanceSnapshot>(SnapshotPath(hash))
        ?? throw new InvalidDataException($"Balance snapshot {hash} is missing");

    public void SaveSnapshot(BalanceSnapshot snapshot)
    {
        var path = SnapshotPath(snapshot.Hash);
        if (!File.Exists(path)) Write(path, snapshot);
    }

    public void Audit(DateTimeOffset time, string actor, string action, string postId, int revision)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.AppendAllText(Path.Combine(Directory, "audit.jsonl"),
            JsonSerializer.Serialize(new { time, actor, action, postId, revision }, Line) + "\n");
    }

    private static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException($"{path} is empty");
    }

    private static void Write<T>(string path, T value)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Unique, so that two processes sharing a store cannot interleave their bytes.
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        // Flushed before the rename: a power loss must not leave an empty snapshot that the state points to.
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(JsonSerializer.SerializeToUtf8Bytes(value, Json));
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            // Gone after a successful move; after a failure (disk full) it must not pile up.
            File.Delete(temporary);
        }
    }
}
