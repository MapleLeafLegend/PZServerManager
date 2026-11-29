using System.IO;
using System.Net.Http;
using System.Windows;
using Microsoft.Win32;

namespace PZServerManager;

public partial class MainWindow
{
    private CancellationTokenSource? workshopImportCancellation;

    private void CancelWorkshopImport_Click(object sender, RoutedEventArgs e) =>
        workshopImportCancellation?.Cancel();

    private async void ImportLocalSteam_Click(object sender, RoutedEventArgs e) =>
        await PreviewWorkshopImportAsync(ReadLocalSteamModsAsync);

    private async void ImportWorkshopFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Workshop list (*.txt)|*.txt",
            Title = LocalizationService.Translate("匯入清單檔")
        };
        if (dialog.ShowDialog(this) != true) return;
        await PreviewWorkshopImportAsync(async token =>
        {
            if (new FileInfo(dialog.FileName).Length > 1024 * 1024)
                throw new InvalidDataException("清單檔不得超過 1 MB。");
            return await ExpandWorkshopInputAsync(await File.ReadAllTextAsync(dialog.FileName, token), token);
        });
    }

    private async void ExportLocalSteam_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        button.IsEnabled = false;
        try
        {
            var ids = await ReadLocalSteamModsAsync(CancellationToken.None);
            if (ids.Count == 0) return;
            var dialog = new SaveFileDialog
            {
                Filter = "Workshop list (*.txt)|*.txt",
                FileName = "PZ-Workshop.txt",
                Title = LocalizationService.Translate("匯出本機 Steam 清單")
            };
            if (dialog.ShowDialog(this) != true) return;
            await File.WriteAllLinesAsync(dialog.FileName, ids);
            SetWorkshopImportStatus("已匯出 {0} 個工作坊項目。", ids.Count);
        }
        catch (Exception ex) { SetWorkshopImportStatus("工作坊匯入或匯出失敗：{0}", ex.Message); }
        finally { button.IsEnabled = true; }
    }

    private async Task<List<string>> ReadLocalSteamModsAsync(CancellationToken token)
    {
        var ids = await Task.Run(() => WorkshopImportService.ScanLocal(), token);
        token.ThrowIfCancellationRequested();
        if (ids.Count > 0) return ids;
        var dialog = new OpenFolderDialog { Title = LocalizationService.Translate("選擇 Steam 遊戲庫資料夾") };
        if (dialog.ShowDialog(this) != true) return ids;
        return await Task.Run(() => WorkshopImportService.ScanLocal(dialog.FolderName), token);
    }

    private static async Task<List<string>> ExpandWorkshopInputAsync(string text, CancellationToken token)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PZServerManager/" + AppVersion);
        return await WorkshopImportService.ExpandAsync(text, client, token);
    }

    private void SetWorkshopImportStatus(string format, params object[] args)
    {
        LocalizationService.SetFormattedText(ResolvedModsText, format, args);
        if (SetupOverlay.Visibility == Visibility.Visible)
            LocalizationService.SetFormattedText(SetupStatusText, format, args);
    }

    private async Task PreviewWorkshopImportAsync(Func<CancellationToken, Task<List<string>>> readIds)
    {
        if (workshopImportCancellation != null || !ResolveModsButton.IsEnabled ||
            !CheckModHealthButton.IsEnabled) return;
        using var cancellation = new CancellationTokenSource();
        workshopImportCancellation = cancellation;
        var token = cancellation.Token;
        WorkshopImportActions.IsEnabled = false;
        ModResolveProgress.Visibility = Visibility.Visible;
        CancelWorkshopImportButton.Visibility = Visibility.Visible;
        try
        {
            SetWorkshopImportStatus("正在讀取工作坊清單…");
            var identity = CurrentConfigIdentity();
            var ids = await readIds(token);
            token.ThrowIfCancellationRequested();
            if (ids.Count == 0)
            {
                SetWorkshopImportStatus("沒有找到可預覽的工作坊模組。");
                return;
            }
            var existing = managedWorkshopIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, WorkshopHealthResult> details;
            try
            {
                details = await WorkshopHealthService.FetchAsync(ids, "PZServerManager/" + AppVersion, token);
                ApplyWorkshopHealthResults(details);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Log($"Steam 匯入中繼資料暫時無法讀取：{ex.Message}");
                details = new();
            }
            token.ThrowIfCancellationRequested();
            if (identity != CurrentConfigIdentity())
                throw new InvalidOperationException("伺服器設定檔已切換，請重新預覽。");
            var roots = GetWorkshopContentRoots().ToArray();
            var local = await Task.Run(() => ids.Where(id =>
                details.TryGetValue(id, out var detail) && detail.ResultCode is 9 or 15 &&
                WorkshopImportService.HasDownloadedContent(roots, id, "mod.info")).ToHashSet(), token);
            token.ThrowIfCancellationRequested();
            if (identity != CurrentConfigIdentity())
                throw new InvalidOperationException("伺服器設定檔已切換，請重新預覽。");
            var preview = new WorkshopImportDialog(BuildWorkshopPreview(ids, existing, details, local)) { Owner = this };
            if (preview.ShowDialog() != true)
            {
                SetWorkshopImportStatus("已關閉匯入預覽。");
                return;
            }
            if (!TryPrepareModResolver()) return;
            await ImportSelectedWorkshopAsync(preview.SelectedIds, identity, preview.EnableSafeMods, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetWorkshopImportStatus("已取消匯入，已下載的檔案可在下次匯入繼續使用。");
        }
        catch (Exception ex) { SetWorkshopImportStatus("工作坊匯入或匯出失敗：{0}", ex.Message); }
        finally
        {
            workshopImportCancellation = null;
            WorkshopImportActions.IsEnabled = true;
            ModResolveProgress.Visibility = Visibility.Collapsed;
            CancelWorkshopImportButton.Visibility = Visibility.Collapsed;
        }
    }

    private static List<WorkshopImportRow> BuildWorkshopPreview(IEnumerable<string> ids,
        HashSet<string> existing, IReadOnlyDictionary<string, WorkshopHealthResult> details,
        HashSet<string> local)
    {
        return ids.Select(id =>
        {
            details.TryGetValue(id, out var detail);
            var added = existing.Contains(id);
            var otherGame = detail is { ConsumerAppId: > 0 and not 108600 };
            var hasLocal = local.Contains(id);
            var retry = detail is { ResultCode: 9 } && !hasLocal;
            var status = added ? "已在伺服器清單" : otherGame ? "非 Project Zomboid 模組" :
                hasLocal ? "Steam 可用性未確認；可使用本機檔案驗證" :
                retry ? "Steam 可用性未確認；可個別選取重試" :
                detail?.Availability ?? "Steam 狀態未確認";
            var name = string.IsNullOrWhiteSpace(detail?.Title) ? id : detail.Title;
            return new WorkshopImportRow(id, $"{name}  ·  {LocalizationService.Translate(status)}",
                !added && !otherGame && (detail is not { ResultCode: 15 } || hasLocal), !retry);
        }).ToList();
    }

    private async Task ImportSelectedWorkshopAsync(IReadOnlyList<string> ids,
        string identity, bool enableSafeMods, CancellationToken token)
    {
        var steamCmd = settings.SteamCmdPath;
        var install = settings.InstallDirectory;
        var roots = GetWorkshopContentRoots().ToArray();
        var toDownload = await Task.Run(() =>
            ids.Where(id => !WorkshopImportService.HasDownloadedContent(roots, id, "mod.info")).ToList(), token);
        await DownloadWorkshopItemsAsync(steamCmd, install, toDownload, token);
        token.ThrowIfCancellationRequested();
        if (identity != CurrentConfigIdentity() ||
            !string.Equals(install, InstallPathBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("伺服器設定檔已切換，請重新預覽。");

        var (added, failed) = ClassifyPendingWorkshopIds(ids, managedWorkshopIds);
        if (added.Count == 0)
        {
            WorkshopBox.Text = string.Join(';', failed);
            SetWorkshopImportStatus("沒有可加入的項目，已將 {0} 個 ID 留在匯入欄供重試。", failed.Count);
            return;
        }
        if (resolvedModEntries.Count > 0) RememberPendingModSelections();
        SetManagedWorkshopIds(managedWorkshopIds.Concat(added).ToList());
        var (_, unresolved) = ScanInstalledModEntries(managedWorkshopIds, false, true);
        var unresolvedNew = unresolved.Intersect(added, StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (unresolvedNew.Count > 0)
        {
            failed.AddRange(added.Where(unresolvedNew.Contains));
            added.RemoveAll(unresolvedNew.Contains);
            resolvedModEntries.RemoveAll(entry => unresolvedNew.Contains(entry.WorkshopId));
            SetManagedWorkshopIds(managedWorkshopIds.Where(id => !unresolvedNew.Contains(id)).ToList());
            resolvedWorkshopIdentity = ManagedWorkshopItems();
        }
        var safe = enableSafeMods
            ? WorkshopImportService.SelectSafeModIds(resolvedModEntries, added)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in resolvedModEntries.Where(entry => entry.CanEnable && safe.Contains(entry.ModId)))
            entry.Enabled = true;
        SortModEntriesByDependencies();
        RememberPendingModSelections();
        RefreshWorkshopDependencyCandidates(managedWorkshopIds, CollectReachableWorkshopIds(managedWorkshopIds));
        if (added.Count > 0) SetConfigDirty(true);
        WorkshopBox.Text = string.Join(';', failed);
        if (failed.Count == 0) WorkshopTabs.SelectedItem = ServerModsTab;
        SetWorkshopImportStatus(
            "已加入 {0} 個 Workshop，啟用 {1} 個 Mod，{2} 個待重試，{3} 個尚未解析。請確認後儲存全部設定。",
            added.Count, safe.Count, failed.Count, unresolvedNew.Count);
    }

    private async Task DownloadWorkshopItemsAsync(string steamCmd, string install,
        IReadOnlyList<string> ids, CancellationToken token)
    {
        var commands = WorkshopImportService.DownloadCommands(install, ids).ToList();
        for (var index = 0; index < commands.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            SetWorkshopImportStatus("正在下載工作坊模組，第 {0}／{1} 批…", index + 1, commands.Count);
            var code = await RunProcessAsync(steamCmd, "", Path.GetDirectoryName(steamCmd)!,
                cancellationToken: token, timeout: TimeSpan.FromMinutes(45), argumentList: commands[index]);
            if (code != 0) Log($"Workshop 下載第 {index + 1} 批結束代碼：{code}");
        }
    }

    private void RememberPendingModSelections()
    {
        settings.Mods = string.Join(';', resolvedModEntries.Where(entry => entry.Enabled && entry.CanEnable)
            .Select(entry => entry.ModId));
        ModsBox.Text = settings.Mods;
    }
}
