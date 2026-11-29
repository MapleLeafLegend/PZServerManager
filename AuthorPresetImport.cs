using System.Text.RegularExpressions;

namespace PZServerManager;

internal sealed record AuthorPreset(string Name, List<string> ModIds, List<string>? Maps);

internal sealed record AuthorPresetPlan(AuthorPreset Preset, List<ModEntry> EnabledMods,
    List<string>? Maps, List<string> DisabledMods, List<string> SkippedHelpers,
    List<string> MissingMods, List<string> MissingMaps, List<string> Errors, List<string> Warnings)
{
    public bool CanApply => EnabledMods.Count > 0 && MissingMods.Count == 0 &&
        MissingMaps.Count == 0 && Errors.Count == 0;
}

internal static class AuthorPresetImport
{
    public const string ManagerId = "ModManager";
    public const string SorterId = "ModLoadOrderSorter_b42";
    public const string VanillaMap = "Muldraugh, KY";
    private static readonly StringComparer IdComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex MapHeading = new(
        @"^(?:地[圖图]\s*(?:順序|顺序|載入順序|载入顺序)|Map(?:\s+load)?\s+order)\s*[:：]\s*|^Map\s*=\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static AuthorPreset Parse(string text)
    {
        if (text.Length > 200_000) throw new FormatException("作者預設超過可預覽的文字長度。");
        var lines = text.Split('\n').Select(line => line.Trim().TrimEnd('\\').Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("```", StringComparison.Ordinal)).ToList();
        var mapIndex = lines.FindIndex(line => MapHeading.IsMatch(line));
        var modLines = mapIndex < 0 ? lines : lines.Take(mapIndex).ToList();
        var first = modLines.FindIndex(line =>
            line.StartsWith("Mods=", StringComparison.OrdinalIgnoreCase) || line.Contains(';') || line.Contains('；'));
        if (first < 0) first = modLines.FindIndex(line =>
            line.Split([':', '：'], 2) is [var prefix, var suffix] &&
            prefix.Length > 0 && suffix.Length > 0 && !suffix.StartsWith("//", StringComparison.Ordinal));
        if (first < 0 && modLines.Count == 1) first = 0;
        if (first < 0) throw new FormatException("找不到 Mod ID 清單。請貼上作者預設或 Mods= 內容。");
        var title = "";
        var firstLine = modLines[first];
        if (firstLine.StartsWith("Mods=", StringComparison.OrdinalIgnoreCase))
            firstLine = firstLine[5..];
        else
        {
            var colon = firstLine.IndexOfAny([':', '：']);
            if (colon >= 0)
            {
                title = firstLine[..colon].Trim();
                firstLine = firstLine[(colon + 1)..];
            }
        }
        var mods = ReadList(new[] { firstLine }.Concat(modLines.Skip(first + 1)));
        if (mods.Count == 0) throw new FormatException("作者預設沒有可匯入的 Mod ID。");
        List<string>? maps = null;
        if (mapIndex >= 0)
        {
            maps = ReadList(new[] { MapHeading.Replace(lines[mapIndex], "", 1) }.Concat(lines.Skip(mapIndex + 1)));
            if (maps.Count == 0) throw new FormatException("找到地圖順序標題，但缺少地圖清單。");
        }
        return new AuthorPreset(title, mods, maps);
    }

    private static List<string> ReadList(IEnumerable<string> lines) =>
        lines.SelectMany(line => line.Split([';', '；'], StringSplitOptions.TrimEntries |
            StringSplitOptions.RemoveEmptyEntries)).Distinct(IdComparer).ToList();

    public static bool HasHelper(IEnumerable<ModEntry> entries, AuthorPreset preset, string modId, string workshopId) =>
        preset.ModIds.Contains(modId, IdComparer) || entries.Any(entry =>
            IdComparer.Equals(entry.ModId, modId) || entry.WorkshopId == workshopId);

    public static AuthorPresetPlan Plan(AuthorPreset preset, IReadOnlyList<ModEntry> entries,
        IReadOnlyList<string> currentMaps, bool keepExtras, bool skipManager, bool skipSorter, bool luaChecksumEnabled)
    {
        var skips = new HashSet<string>(IdComparer);
        if (skipManager) skips.Add(ManagerId);
        if (skipSorter) skips.Add(SorterId);
        var available = entries.Where(entry => entry.CanEnable).ToDictionary(entry => entry.ModId, IdComparer);
        var enabled = new List<ModEntry>();
        var missing = new List<string>();
        var skipped = preset.ModIds.Concat(entries.Where(entry => entry.Enabled).Select(entry => entry.ModId))
            .Where(skips.Contains).Distinct(IdComparer).ToList();
        foreach (var id in preset.ModIds.Where(id => !skips.Contains(id)))
        {
            if (!available.TryGetValue(id, out var entry) || string.IsNullOrWhiteSpace(entry.SourceFile))
                missing.Add(id);
            else enabled.Add(entry);
        }
        if (keepExtras)
        {
            var listed = preset.ModIds.ToHashSet(IdComparer);
            enabled.AddRange(entries.Where(entry => entry.Enabled && entry.CanEnable &&
                !listed.Contains(entry.ModId) && !skips.Contains(entry.ModId)));
        }
        var positions = enabled.Select((entry, index) => (entry.ModId, index))
            .ToDictionary(pair => pair.ModId, pair => pair.index, IdComparer);
        var disabled = entries.Where(entry => entry.Enabled && !positions.ContainsKey(entry.ModId))
            .Select(entry => entry.ModId).Distinct(IdComparer).ToList();
        var errors = new List<string>();
        var warnings = new List<string>();
        foreach (var entry in enabled)
        {
            var position = positions[entry.ModId];
            foreach (var required in entry.Requires)
            {
                if (!positions.TryGetValue(required, out var requiredPosition))
                    errors.Add($"{entry.ModId} ← {required}");
                else if (requiredPosition > position)
                    warnings.Add($"{required} → {entry.ModId}");
            }
            foreach (var after in entry.LoadAfter)
                if (positions.TryGetValue(after, out var afterPosition) && afterPosition > position)
                    warnings.Add($"{after} → {entry.ModId}");
            foreach (var before in entry.LoadBefore)
                if (positions.TryGetValue(before, out var beforePosition) && beforePosition < position)
                    warnings.Add($"{entry.ModId} → {before}");
            if (luaChecksumEnabled && entry.MayNeedLegacyLuaChecksumWorkaround)
                warnings.Add($"{entry.ModId}: " + LocalizationService.Translate(
                    "舊版伺服器可能需要調整 Lua 校驗；目前設定保持不變。"));
            foreach (var alternative in entry.ExclusiveWith)
                if (positions.TryGetValue(alternative, out var alternativePosition) && position < alternativePosition)
                    errors.Add($"{entry.ModId} ↔ {alternative}");
        }

        var maps = ResolveMaps(preset.Maps, entries, enabled, currentMaps, keepExtras, out var missingMaps);
        return new AuthorPresetPlan(preset, enabled, maps, disabled, skipped, missing, missingMaps,
            errors.Distinct(IdComparer).ToList(), warnings.Distinct(IdComparer).ToList());
    }

    private static List<string>? ResolveMaps(List<string>? requested, IReadOnlyList<ModEntry> entries,
        IReadOnlyList<ModEntry> enabled, IReadOnlyList<string> current, bool keepExtras, out List<string> missing)
    {
        missing = new List<string>();
        var known = entries.SelectMany(mod => mod.MapFolders).ToHashSet(IdComparer);
        var allowed = enabled.SelectMany(mod => mod.MapFolders).Concat(current.Where(map => !known.Contains(map)))
            .Append(VanillaMap).ToHashSet(IdComparer);
        if (requested == null && current.All(allowed.Contains)) return null;
        if (requested != null) missing.AddRange(requested.Where(map => !allowed.Contains(map)));
        var maps = (requested ?? current).Where(allowed.Contains).ToList();
        if (requested != null && keepExtras)
        {
            var extras = current.Where(map => allowed.Contains(map) &&
                !maps.Contains(map, IdComparer) && !IdComparer.Equals(map, VanillaMap)).ToList();
            var vanillaPosition = maps.FindIndex(map => IdComparer.Equals(map, VanillaMap));
            maps.InsertRange(vanillaPosition < 0 ? maps.Count : vanillaPosition, extras);
        }
        if (!maps.Contains(VanillaMap, IdComparer)) maps.Add(VanillaMap);
        return maps;
    }

    public static List<string> MergeSelectedMapOrder(IEnumerable<string> current,
        IReadOnlySet<string> detected, IEnumerable<string> selected)
    {
        var result = new List<string>();
        var remaining = new Queue<string>(selected.Distinct(IdComparer));
        var lastDetected = -1;
        foreach (var map in current.Distinct(IdComparer))
        {
            if (!detected.Contains(map))
                result.Add(map);
            else if (remaining.TryDequeue(out var next))
            {
                lastDetected = result.Count;
                result.Add(next);
            }
        }
        var vanilla = result.FindIndex(map => IdComparer.Equals(map, VanillaMap));
        var insertAt = lastDetected >= 0 ? lastDetected + 1 : vanilla >= 0 ? vanilla : result.Count;
        result.InsertRange(insertAt, remaining);
        if (vanilla < 0) result.Add(VanillaMap);
        return result;
    }
}
