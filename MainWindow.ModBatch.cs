using System.Windows;
using System.Windows.Controls;

namespace PZServerManager;

public partial class MainWindow
{
    private sealed record ModChangePlan(List<ModEntry> Entries, List<string> Dependents,
        List<string> Maps, List<string> SpawnRegions);

    private bool CanChangeWorkshopSelection() =>
        workshopImportCancellation == null && ResolveModsButton.IsEnabled;

    private List<ModEntry> GetSelectedMods()
    {
        ResolvedModsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ResolvedModsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        return ResolvedModsGrid.SelectedItems.OfType<ModEntry>().ToList();
    }

    private void EnableSelectedMods_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChangeWorkshopSelection()) return;
        var selected = GetSelectedMods().Where(entry => entry.CanEnable && !entry.Enabled).ToList();
        if (selected.Count == 0) return;
        foreach (var entry in selected) entry.Enabled = true;
        SortModEntriesByDependencies();
        RememberPendingModSelections();
        SetConfigDirty(true);
        SetWorkshopImportStatus("已啟用 {0} 個模組，請查看狀態後儲存全部設定。", selected.Count);
    }

    private void DisableSelectedMods_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChangeWorkshopSelection()) return;
        var selected = GetSelectedMods().Where(entry => entry.CanEnable && entry.Enabled).ToList();
        if (selected.Count == 0) return;
        var plan = PlanModChanges(selected, false);
        if ((plan.Dependents.Count > 0 || plan.Maps.Count > 0 || plan.SpawnRegions.Count > 0) &&
            !ConfirmModChanges("停用選取項目", plan, 0, false)) return;
        foreach (var entry in selected) entry.Enabled = false;
        DisableDependentMods(selected.Select(entry => entry.ModId));
        UpdateModEntryDiagnostics();
        RefreshModGrid();
        RefreshMapCandidates(true);
        RememberPendingModSelections();
        SetConfigDirty(true);
        SetWorkshopImportStatus("已停用 {0} 個選取模組及 {1} 個相依模組，請儲存全部設定。",
            selected.Count, plan.Dependents.Count);
    }

    private ModChangePlan PlanModChanges(List<ModEntry> entries, bool remove)
    {
        var excluded = entries.ToHashSet();
        var remaining = resolvedModEntries.Where(entry => !excluded.Contains(entry)).ToList();
        var stillProvided = remove ? remaining.Select(entry => entry.ModId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unavailable = entries.Select(entry => entry.ModId)
            .Where(id => id.Length > 0 && !stillProvided.Contains(id));
        var dependents = PreviewDependentMods(unavailable, entries);
        var dependentIds = dependents.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var affectedFolders = entries.Concat(remaining.Where(entry => dependentIds.Contains(entry.ModId)))
            .SelectMany(entry => entry.MapFolders).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retainedFolders = remaining.Where(entry => !dependentIds.Contains(entry.ModId) && (remove || entry.Enabled))
            .SelectMany(entry => entry.MapFolders);
        affectedFolders.ExceptWith(retainedFolders);
        affectedFolders.Remove("Muldraugh, KY");
        var configuredMaps = NormalizeSemicolonList(MapFoldersBox.Text).Split(';').ToHashSet(StringComparer.OrdinalIgnoreCase);
        var maps = affectedFolders.Where(folder => configuredMaps.Contains(folder) ||
            resolvedMapEntries.Any(map => map.Enabled && map.MapFolder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase).ToList();
        var existingSpawns = ReadExistingSpawnRegionMaps();
        var spawns = affectedFolders.Where(folder => existingSpawns.Contains(folder) ||
            resolvedMapEntries.Any(map => map.SpawnEnabled && map.MapFolder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase).ToList();
        return new ModChangePlan(entries, dependents, maps, spawns);
    }

    private void ApplyModRemoval(ModChangePlan plan, HashSet<string> workshopIds)
    {
        var removed = plan.Entries.ToHashSet();
        var removedIds = removed.Select(entry => entry.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var enabledBefore = resolvedModEntries.Where(entry => entry.Enabled && entry.CanEnable)
            .Select(entry => entry.ModId).ToList();
        resolvedModEntries.RemoveAll(removed.Contains);
        var stillProvided = resolvedModEntries.Select(entry => entry.ModId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var disabled = plan.Dependents.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in resolvedModEntries.Where(entry => disabled.Contains(entry.ModId)))
            entry.Enabled = false;
        settings.Mods = string.Join(';', enabledBefore.Where(id =>
            (!removedIds.Contains(id) || stillProvided.Contains(id)) && !disabled.Contains(id)));
        ModsBox.Text = settings.Mods;
        SetManagedWorkshopIds(managedWorkshopIds.Where(id => !workshopIds.Contains(id)).ToList());
        if (plan.Maps.Count > 0 || plan.SpawnRegions.Count > 0)
        {
            var affected = plan.Maps.Concat(plan.SpawnRegions).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var maps = NormalizeSemicolonList(MapFoldersBox.Text)
                .Split(';', StringSplitOptions.RemoveEmptyEntries).Where(map => !affected.Contains(map)).ToList();
            if (!maps.Contains("Muldraugh, KY", StringComparer.OrdinalIgnoreCase)) maps.Add("Muldraugh, KY");
            MapFoldersBox.Text = settings.MapFolders = string.Join(';', maps);
            spawnRegionSelectionTouched = true;
        }
        ScanInstalledModEntries(managedWorkshopIds, false, true);
        RefreshWorkshopDependencyCandidates(managedWorkshopIds, CollectReachableWorkshopIds(managedWorkshopIds));
        SetConfigDirty(true);
        SetWorkshopImportStatus("已移出 {0} 個清單項目及 {1} 個 Workshop 來源，請儲存全部設定。",
            plan.Entries.Count, workshopIds.Count);
    }

    private bool ConfirmModChanges(string title, ModChangePlan plan, int workshopCount, bool remove)
    {
        var lines = new List<string>
        {
            LocalizationService.Format("選取結果將影響 {0} 個清單項目、{1} 個 Workshop 來源。", plan.Entries.Count, workshopCount)
        };
        void Add(string heading, IEnumerable<string> items)
        {
            var values = items.ToList();
            if (values.Count == 0) return;
            lines.Add("");
            lines.Add(LocalizationService.Translate(heading));
            lines.AddRange(values);
        }
        Add("受影響項目", plan.Entries.Select(entry =>
            entry.HasWorkshopId ? $"{entry.ModName} ({entry.WorkshopId})" : entry.ModName));
        Add("連帶停用", plan.Dependents);
        Add("移出伺服器地圖", plan.Maps);
        Add("移出管理器重生區域", plan.SpawnRegions);
        lines.Add("");
        lines.Add(LocalizationService.Translate("設定會在儲存全部設定時寫入，本機下載檔案會保留。"));
        var dialog = new Window
        {
            Owner = this, Title = LocalizationService.Translate(title), Width = 650, Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background,
            FontFamily = FontFamily
        };
        var panel = new DockPanel { Margin = new Thickness(14) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = LocalizationService.Translate("取消"), IsCancel = true };
        var confirm = new Button { Content = LocalizationService.Translate(remove ? "確認移出" : "確認停用") };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new TextBox
        {
            Text = string.Join(Environment.NewLine, lines), IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        dialog.Content = panel;
        return dialog.ShowDialog() == true;
    }
}
