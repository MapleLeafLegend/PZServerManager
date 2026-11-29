using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace PZServerManager;

public partial class MainWindow
{
    private volatile bool zombieBuddyOutputSeen;
    private string? lastZombieBuddyProfile;

    private void ShowModRuntime_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChangeWorkshopSelection() || !TryPrepareModResolver(false)) return;
        try
        {
            var install = InstallPathBox.Text.Trim();
            var data = DataPathBox.Text.Trim();
            var name = ServerNameBox.Text.Trim();
            var folder = ServerJavaRuntime.ConfigFolder(data, name);
            var iniPath = Path.Combine(data, "Server", name + ".ini");
            var onDisk = File.Exists(iniPath) && TryReadIniValue(
                ConfigFileEncoding.ReadText(iniPath, SelectedEncodingMode()), "Mods", out var raw)
                ? NormalizeSemicolonList(raw).Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(id => id.TrimStart('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            FindInstalledModEntries(managedWorkshopIds, true);
            var dialog = new ModRuntimeDialog(install, folder, resolvedModEntries.ToList(), onDisk,
                () => serverProcess is { HasExited: false },
                () => LocalizationService.Translate(string.Equals(lastZombieBuddyProfile, folder,
                        StringComparison.OrdinalIgnoreCase) && zombieBuddyOutputSeen
                    ? "這次啟動已收到 ZombieBuddy 輸出；個別 Java 補丁是否生效請查看伺服器記錄。"
                    : "尚無此設定檔的 ZombieBuddy 啟動輸出。")) { Owner = this };
            dialog.ShowDialog();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, LocalizationService.Translate("模組執行環境"));
        }
    }

    private bool TryPrepareServerJava(string launcher, bool interactive, out string options)
    {
        options = "";
        lastZombieBuddyProfile = null;
        zombieBuddyOutputSeen = false;
        try
        {
            var folder = ServerJavaRuntime.ConfigFolder(settings.DataDirectory, settings.ServerName);
            lastZombieBuddyProfile = folder;
            if (!ServerJavaRuntime.Enabled(folder)) return true;
            options = ServerJavaRuntime.BuildAgentOption(settings.InstallDirectory, folder,
                File.ReadAllText(launcher), Environment.GetEnvironmentVariable("JAVA_TOOL_OPTIONS"),
                Environment.GetEnvironmentVariable("_JAVA_OPTIONS"), Environment.GetEnvironmentVariable("JDK_JAVA_OPTIONS"));
            Log("ZombieBuddy：已通過框架預檢；只會載入已核准的 JAR。");
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            ReportStartBlocker(interactive, ex.Message, "ZombieBuddy 啟動預檢");
            return false;
        }
    }

    private void RefreshModSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChangeWorkshopSelection() || !TryPrepareModResolver(false)) return;
        ModSandboxDetailsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ModSandboxDetailsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        FindInstalledModEntries(managedWorkshopIds, true);
    }

    private void RefreshModSandboxSchema(bool keepPending)
    {
        var saved = ParseLuaTextForInspection(RawSandboxBox.Text)
            .Where(IsModSandboxRow).GroupBy(row => row.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var pending = keepPending
            ? featuredSandboxRows.Where(row => IsModSandboxRow(row) && row.CurrentValue != row.OriginalValue)
                .GroupBy(row => row.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal)
            : new Dictionary<string, ConfigValueRow>(StringComparer.Ordinal);
        var declared = new Dictionary<string, ModSandboxOption>(StringComparer.Ordinal);
        if (RawSandboxBox.Text.Length == 0 || IsBuild42StableSandbox(RawSandboxBox.Text))
        {
            foreach (var entry in resolvedModEntries.Where(entry => entry.Enabled &&
                         !entry.DuplicateSource && File.Exists(entry.SourceFile)))
                foreach (var root in GetBuild42ContentRoots(entry.SourceFile))
                    foreach (var option in ModSandboxSchema.Read(root, entry.ModName))
                        if (option.Key.Split('.')[0] is not ("Map" or "ZombieLore" or "ZombieConfig" or
                                "MultiplierConfig" or "Basement"))
                            declared[option.Key] = option;
        }

        featuredSandboxRows.RemoveAll(row => IsModSandboxRow(row) && row.DeclaredModOption != null);
        featuredSandboxRows.RemoveAll(row => IsModSandboxRow(row) && declared.ContainsKey(row.Key));
        foreach (var option in declared.Values.OrderBy(option => option.ModName).ThenBy(option => option.Key))
        {
            saved.TryGetValue(option.Key, out var existing);
            var baseline = existing?.CurrentValue ?? option.Default;
            featuredSandboxRows.Add(new ConfigValueRow
            {
                Key = option.Key, Category = option.Key.Split('.')[0], OriginalValue = baseline,
                CurrentValue = pending.GetValueOrDefault(option.Key)?.CurrentValue ?? baseline,
                DefaultValue = option.Default, CanReset = true, AllowedRange = option.Range,
                MetadataSource = "sandbox-options.txt", Notes = option.ModName,
                Status = existing == null ? "尚未寫入；使用模組預設值" : "已寫入設定檔",
                MinimumValue = option.Min, MaximumValue = option.Max,
                DeclaredModOption = option, ExistsInSandbox = existing != null
            });
        }
        foreach (var previous in pending.Values)
            if (!featuredSandboxRows.Any(row => row.Key == previous.Key))
                featuredSandboxRows.Add(previous);
        foreach (var existing in saved.Values)
            if (!featuredSandboxRows.Any(row => row.Key == existing.Key))
                featuredSandboxRows.Add(existing);

        var rows = featuredSandboxRows.Where(IsModSandboxRow).ToList();
        LocalizeModSandboxRows(rows);
        ModSandboxDetailsGrid.ItemsSource = rows;
        LocalizationService.SetFormattedText(ModSandboxDetailsSummaryText,
            "模組設定：{0} 項（{1} 項由本機模組宣告）", rows.Count, declared.Count);
    }

    private void LocalizeModSandboxRows(IEnumerable<ConfigValueRow> rows)
    {
        var localized = new Dictionary<string, string>(StringComparer.Ordinal);
        var ready = rows.ToList();
        if (ready.Count == 0) return;
        var roots = resolvedModEntries.Where(entry => entry.Enabled && File.Exists(entry.SourceFile))
            .SelectMany(entry => GetBuild42ContentRoots(entry.SourceFile)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var root in roots)
        {
            foreach (var pair in ModSandboxSchema.ReadTranslations(root, "EN")) localized.TryAdd(pair.Key, pair.Value);
        }
        if (LocalizationService.CurrentLanguage == "zh-TW")
            foreach (var root in roots)
                foreach (var pair in ModSandboxSchema.ReadTranslations(root, "CH")) localized[pair.Key] = pair.Value;

        foreach (var row in ready)
        {
            ConfigSettingLocalization.Apply(row);
            if (row.DeclaredModOption is not { } option) continue;
            var label = "Sandbox_" + option.Translation;
            row.DisplayName = localized.GetValueOrDefault(label) ?? option.Key.Split('.')[1];
            row.LocalizedNotes = option.ModName + " — " + (localized.GetValueOrDefault(label + "_tooltip") ??
                LocalizationService.Translate(row.Status));
            if (option.Type == "enum" && option.Max is > 0 and <= 100)
            {
                var options = Enumerable.Range(1, (int)option.Max.Value)
                    .Select(n => (Number: n, Label: localized.GetValueOrDefault(
                        $"Sandbox_{option.ValueTranslation}_option{n}")))
                    .Where(pair => pair.Label != null).Select(pair => $"{pair.Number}={pair.Label}");
                var labels = string.Join("；", options);
                if (labels.Length != 0) row.LocalizedAllowedRange = option.Range + " / " + labels;
            }
        }
    }

    private static string InsertDeclaredModOption(string text, ConfigValueRow row)
    {
        var option = row.DeclaredModOption ?? throw new InvalidDataException(row.Key);
        if (!option.Accepts(row.CurrentValue)) throw new InvalidDataException(row.Key);
        var parts = option.Key.Split('.');
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var sections = Regex.Matches(text, $@"(?m)^[ \t]*{Regex.Escape(parts[0])}[ \t]*=[ \t]*(?<brace>\{{)?")
            .Cast<Match>().Where(match => LuaBraceDepthBefore(text, match.Index) == 1).ToList();
        var field = $"        {parts[1]} = {row.CurrentValue.Trim()},{newline}";
        if (sections.Count == 0)
        {
            var table = Regex.Match(text, @"(?m)^[ \t]*SandboxVars\s*=\s*(?<brace>\{)");
            if (!table.Success) throw new InvalidDataException("找不到 SandboxVars 表格。");
            return text.Insert(table.Groups["brace"].Index + 1,
                $"{newline}    {parts[0]} = {{{newline}{field}    }},{newline}");
        }
        if (sections.Count != 1 || !sections[0].Groups["brace"].Success)
            throw new InvalidDataException($"Sandbox 區段格式不支援：{parts[0]}");
        var opening = sections[0].Groups["brace"].Index;
        var end = FindLuaSectionEnd(text, opening);
        var segment = text[opening..end];
        var openingLine = segment.Split('\n', 2)[0].Trim();
        if (openingLine != "{" && openingLine != "{}" && !openingLine.StartsWith("{ --", StringComparison.Ordinal))
            throw new InvalidDataException($"Sandbox 區段格式不支援：{parts[0]}");
        if (Regex.Matches(segment, $@"(?m)(?:^|(?<=\{{))\s*{Regex.Escape(parts[1])}\s*=")
            .Cast<Match>().Any(match => LuaBraceDepthBefore(segment, match.Index) == 1))
            throw new InvalidDataException($"Sandbox 已存在不同格式的設定鍵：{row.Key}");
        return text.Insert(opening + 1, newline + field);
    }
}
