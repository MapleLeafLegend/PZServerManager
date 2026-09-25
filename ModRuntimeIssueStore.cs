using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PZServerManager;

public sealed class ModRuntimeIssue
{
    public string WorkshopId { get; set; } = "";
    public string ModId { get; set; } = "";
    public string ModName { get; set; } = "";
    public int Count { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public string LastSummary { get; set; } = "";
}

public sealed record ModIssueSnapshot(int Count, DateTime LastSeenUtc, string LastSummary);

public sealed class ModRuntimeIssueStore
{
    private readonly object sync = new();
    private DateTime lastSaveUtc = DateTime.MinValue;
    public Dictionary<string, ModRuntimeIssue> Items { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PZServerManager", "mod-runtime-issues.json");

    public static ModRuntimeIssueStore Load(string? path = null)
    {
        try
        {
            var file = path ?? DefaultPath;
            if (!File.Exists(file)) return new ModRuntimeIssueStore();
            var store = JsonSerializer.Deserialize<ModRuntimeIssueStore>(File.ReadAllText(file))
                        ?? new ModRuntimeIssueStore();
            store.Items = new Dictionary<string, ModRuntimeIssue>(store.Items,
                StringComparer.OrdinalIgnoreCase);
            return store;
        }
        catch { return new ModRuntimeIssueStore(); }
    }

    public void Record(string workshopId, string modId, string modName, string summary)
    {
        lock (sync)
        {
            var key = $"{workshopId.Trim()}|{modId.Trim()}|{modName.Trim()}";
            if (!Items.TryGetValue(key, out var item))
                Items[key] = item = new ModRuntimeIssue
                {
                    WorkshopId = workshopId, ModId = modId, ModName = modName
                };
            item.Count++;
            item.LastSeenUtc = DateTime.UtcNow;
            item.LastSummary = SanitizeSummary(summary);
            if (DateTime.UtcNow - lastSaveUtc >= TimeSpan.FromSeconds(5))
                SaveLocked(null);
        }
    }

    public ModIssueSnapshot? GetFor(ModEntry entry)
    {
        lock (sync)
        {
            var matches = Items.Values.Where(item =>
                (!string.IsNullOrWhiteSpace(entry.WorkshopId) &&
                 string.Equals(item.WorkshopId, entry.WorkshopId, StringComparison.OrdinalIgnoreCase) &&
                 (string.IsNullOrWhiteSpace(item.ModId) ||
                  string.Equals(item.ModId, entry.ModId, StringComparison.OrdinalIgnoreCase))) ||
                (string.IsNullOrWhiteSpace(item.WorkshopId) &&
                 !string.IsNullOrWhiteSpace(entry.ModId) &&
                 string.Equals(item.ModId, entry.ModId, StringComparison.OrdinalIgnoreCase)) ||
                (string.IsNullOrWhiteSpace(item.WorkshopId) &&
                 string.IsNullOrWhiteSpace(item.ModId) &&
                 !string.IsNullOrWhiteSpace(item.ModName) &&
                 !string.IsNullOrWhiteSpace(entry.ModName) &&
                 (string.Equals(item.ModName, entry.ModName, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(item.ModName, entry.WorkshopTitle, StringComparison.OrdinalIgnoreCase) ||
                  entry.ModName.Contains(item.ModName, StringComparison.OrdinalIgnoreCase) ||
                  item.ModName.Contains(entry.ModName, StringComparison.OrdinalIgnoreCase))))
                .ToList();
            if (matches.Count == 0) return null;
            var latest = matches.MaxBy(item => item.LastSeenUtc)!;
            return new ModIssueSnapshot(matches.Sum(item => item.Count),
                latest.LastSeenUtc, latest.LastSummary);
        }
    }

    public int TotalCount
    {
        get { lock (sync) return Items.Values.Sum(item => item.Count); }
    }

    public void Clear()
    {
        lock (sync) { Items.Clear(); SaveLocked(null); }
    }

    public void Save(string? path = null)
    {
        lock (sync) SaveLocked(path);
    }

    private void SaveLocked(string? path)
    {
        try
        {
            var file = path ?? DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, file, true);
            lastSaveUtc = DateTime.UtcNow;
        }
        catch { }
    }

    public static string SanitizeSummary(string value)
    {
        var text = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        text = Regex.Replace(text, @"(?i)[a-z]:[\\/][^\s""]+", match =>
        {
            var path = match.Value.Replace('/', '\\');
            var media = path.IndexOf("\\media\\", StringComparison.OrdinalIgnoreCase);
            var mods = path.IndexOf("\\mods\\", StringComparison.OrdinalIgnoreCase);
            var start = media >= 0 ? media : mods;
            return start >= 0 ? "…" + path[start..] : "[本機路徑]";
        });
        text = Regex.Replace(text, @"\b\d{15,20}\b", "[帳號識別碼]");
        text = Regex.Replace(text, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "[IP]");
        text = Regex.Replace(text, @"\b(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}\b",
            "[MAC]", RegexOptions.IgnoreCase);
        text = Regex.Replace(text,
            @"\b[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\b",
            "[識別碼]", RegexOptions.IgnoreCase);
        return text.Length <= 280 ? text : text[..280] + "…";
    }
}
