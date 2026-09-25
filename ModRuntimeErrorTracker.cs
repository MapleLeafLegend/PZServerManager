using System.Text.RegularExpressions;

namespace PZServerManager;

public sealed record ModRuntimeAttribution(
    string WorkshopId, string ModId, string ModName, string Summary);

public sealed class ModRuntimeErrorTracker
{
    private static readonly Regex WorkshopPath = new(
        @"(?i)[\\/]workshop[\\/]content[\\/]108600[\\/](?<id>\d+)",
        RegexOptions.Compiled);
    private static readonly Regex ModMarker = new(
        @"(?i)Lua\(MOD:(?<name>[^\)]+)\)", RegexOptions.Compiled);
    private readonly ModRuntimeIssueStore store;
    private string lastFingerprint = "";
    private DateTime lastRecordedUtc = DateTime.MinValue;

    public ModRuntimeErrorTracker(ModRuntimeIssueStore store) => this.store = store;

    public bool Process(string line, IReadOnlyList<ModEntry> entries)
    {
        var attribution = Identify(line, entries);
        if (attribution == null) return false;
        var fingerprint = $"{attribution.WorkshopId}|{attribution.ModId}|{attribution.Summary}";
        var now = DateTime.UtcNow;
        if (fingerprint == lastFingerprint &&
            now - lastRecordedUtc < TimeSpan.FromMilliseconds(250))
            return false;
        lastFingerprint = fingerprint;
        lastRecordedUtc = now;
        store.Record(attribution.WorkshopId, attribution.ModId,
            attribution.ModName, attribution.Summary);
        return true;
    }

    public static ModRuntimeAttribution? Identify(
        string line, IReadOnlyList<ModEntry> entries)
    {
        var workshopMatch = WorkshopPath.Match(line);
        var markerMatch = ModMarker.Match(line);
        if (!workshopMatch.Success && !markerMatch.Success) return null;

        ModEntry? entry = null;
        var workshopId = workshopMatch.Success ? workshopMatch.Groups["id"].Value : "";
        if (workshopId.Length > 0)
        {
            var candidates = entries.Where(candidate =>
                string.Equals(candidate.WorkshopId, workshopId,
                    StringComparison.OrdinalIgnoreCase)).ToList();
            entry = candidates.Count == 1 ? candidates[0] :
                candidates.FirstOrDefault(candidate =>
                    !string.IsNullOrWhiteSpace(candidate.ModId) &&
                    line.Contains(candidate.ModId, StringComparison.OrdinalIgnoreCase));
        }
        if (entry == null && markerMatch.Success)
        {
            var marker = markerMatch.Groups["name"].Value.Trim();
            entry = entries.FirstOrDefault(candidate =>
                        string.Equals(candidate.ModId, marker, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(candidate.ModName, marker, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(candidate.WorkshopTitle, marker, StringComparison.OrdinalIgnoreCase))
                    ?? entries.FirstOrDefault(candidate =>
                        (!string.IsNullOrWhiteSpace(candidate.ModName) &&
                         marker.Contains(candidate.ModName, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(candidate.ModName) &&
                         candidate.ModName.Contains(marker, StringComparison.OrdinalIgnoreCase)));
        }
        if (entry == null && workshopId.Length == 0 && !markerMatch.Success) return null;
        return new ModRuntimeAttribution(
            entry?.WorkshopId ?? workshopId,
            entry?.ModId ?? "",
            entry?.ModName ??
                (markerMatch.Success ? markerMatch.Groups["name"].Value.Trim() : workshopId),
            ModRuntimeIssueStore.SanitizeSummary(line));
    }
}
