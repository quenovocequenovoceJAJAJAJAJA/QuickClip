using System.IO;
using System.Text.Json;

namespace QuickClip.Engine;

/// <summary>A link that was made for a clip, and which part of the clip it shows.</summary>
public sealed record SavedLink(string Url, double Start, double End, bool CanDelete);

/// <summary>
/// Remembers the links made for each clip. Clips are recognised by name and size,
/// so links survive moving the clips folder.
/// </summary>
public sealed class LinkStore
{
    private readonly string _file;
    private readonly Dictionary<string, List<SavedLink>> _links = [];

    public LinkStore(string? file = null)
    {
        _file = file ?? Path.Combine(AppPaths.Data, "links.json");
        try
        {
            if (File.Exists(_file)) _links = JsonSerializer.Deserialize<Dictionary<string, List<SavedLink>>>(File.ReadAllText(_file)) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log.Write($"Links could not be read: {e.Message}"); }
    }

    public static string KeyOf(FileInfo clip) => $"{clip.Name}|{clip.Length}";

    public IReadOnlyList<SavedLink> For(string key) => _links.TryGetValue(key, out var list) ? list : [];

    public SavedLink? Find(string key, double start, double end) =>
        For(key).LastOrDefault(l => Math.Abs(l.Start - start) < 0.05 && Math.Abs(l.End - end) < 0.05);

    public void Add(string key, SavedLink link)
    {
        if (!_links.TryGetValue(key, out var list)) _links[key] = list = [];
        list.RemoveAll(l => Math.Abs(l.Start - link.Start) < 0.05 && Math.Abs(l.End - link.End) < 0.05);
        list.Add(link);
        Save();
    }

    public void Remove(string key) { if (_links.Remove(key)) Save(); }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_links));
            File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"Links could not be saved: {e.Message}"); }
    }
}
