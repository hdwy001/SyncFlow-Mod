using System.Text.Json;

namespace SyncFlow;

public sealed class SavedNode
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool Selected { get; set; }
    public bool Deleted { get; set; }
}

public sealed class SavedSource
{
    public bool Remember { get; set; } = true; // Old persisted groups remain saved.
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Format { get; set; } = "";
    public string Content { get; set; } = "";
    public int Rejected { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<SavedNode> Nodes { get; set; } = [];
}

public sealed class SavedStore
{
    public int Version { get; set; } = 1;
    public List<SavedSource> Sources { get; set; } = [];
}

internal static class StoreIo
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    public static SavedStore Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new SavedStore();
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<SavedStore>(json, Opts) ?? new SavedStore();
        }
        catch
        {
            return new SavedStore();
        }
    }

    public static void Save(string path, SavedStore store)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        var json = JsonSerializer.Serialize(store, Opts);
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }
}
