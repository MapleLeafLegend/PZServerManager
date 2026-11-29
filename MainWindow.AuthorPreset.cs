using System.Windows;

namespace PZServerManager;

public partial class MainWindow
{
    private void ImportAuthorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChangeWorkshopSelection()) return;
        var maps = NormalizeSemicolonList(MapFoldersBox.Text)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var dialog = new AuthorPresetDialog(resolvedModEntries.ToList(), maps, LuaChecksumCheck.IsChecked != false)
            { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { CanApply: true } plan)
            StageAuthorPreset(plan);
    }

    private void StageAuthorPreset(AuthorPresetPlan plan)
    {
        var active = plan.EnabledMods.ToHashSet();
        foreach (var entry in resolvedModEntries) entry.Enabled = active.Contains(entry);
        var remainder = resolvedModEntries.Where(entry => !active.Contains(entry)).ToList();
        resolvedModEntries.Clear();
        resolvedModEntries.AddRange(plan.EnabledMods);
        resolvedModEntries.AddRange(remainder);
        RememberPendingModSelections();
        if (plan.Maps != null)
        {
            MapFoldersBox.Text = settings.MapFolders = string.Join(';', plan.Maps);
            spawnRegionSelectionTouched = true;
        }
        RefreshMapCandidates(true);
        if (plan.Maps != null)
        {
            var selected = plan.Maps.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var enabledIds = plan.EnabledMods.Select(mod => mod.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var map in resolvedMapEntries)
            {
                map.Enabled = selected.Contains(map.MapFolder) && enabledIds.Contains(map.ModId);
                map.SpawnEnabled &= map.Enabled;
            }
            RefreshMapGrid();
        }
        UpdateModEntryDiagnostics();
        RefreshModGrid();
        SetConfigDirty(true);
        SetWorkshopImportStatus("已套用作者預設，共 {0} 個啟用模組。請儲存全部設定。", plan.EnabledMods.Count);
    }
}
