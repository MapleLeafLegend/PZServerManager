using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace PZServerManager;

public partial class ModRuntimeDialog : Window
{
    private readonly string install;
    private readonly string config;
    private readonly IReadOnlyList<ModEntry> entries;
    private readonly HashSet<string> onDisk;
    private readonly Func<bool> isRunning;
    private readonly Func<string> evidence;
    private static readonly IReadOnlyDictionary<string, string> Notes = new Dictionary<string, string>(
        StringComparer.OrdinalIgnoreCase)
    {
        ["ViewpointTrueBallistics"] = "完整射程與命中驗證需伺服器 Java；基本模式可保留原版射程。",
        ["ViewpointAdvancedThrowables"] = "投擲由伺服器 Lua 處理；第一人稱 Java 功能在玩家端。",
        ["Viewpoint"] = "第一人稱渲染在玩家端。",
        ["ViewpointProperRoofs"] = "屋頂放置需伺服器端模組；渲染與操作在玩家端。",
        ["ViewpointPlacementFix"] = "放置畫面修正在玩家端；仍需遵循已啟用模組的依賴。"
    };

    private sealed record RuntimeRow(string ModId, string Ini, string Side, string JarOrNote, string Bounds,
        string State, ServerJavaJar? Jar = null);

    internal ModRuntimeDialog(string install, string config, IReadOnlyList<ModEntry> entries, HashSet<string> onDisk,
        Func<bool> isRunning, Func<string> evidence)
    {
        this.install = install;
        this.config = config;
        this.entries = entries;
        this.onDisk = onDisk;
        this.isRunning = isRunning;
        this.evidence = evidence;
        InitializeComponent();
        LocalizationService.Apply(this);
        Loaded += async (_, _) => await RefreshAsync();
    }

    private static string T(string key) => LocalizationService.Translate(key);

    private static bool ExpectedError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException;

    private async Task RefreshAsync()
    {
        LocalizationService.SetText(RuntimeStatus, "正在讀取模組與框架檔案…");
        RuntimeEvidence.Text = evidence();
        try
        {
            var state = await Task.Run(() =>
            {
                var configEnabled = ServerJavaRuntime.Enabled(config);
                var frameworkReady = File.Exists(Path.Combine(install, "zbNative.dll")) &&
                    File.Exists(Path.Combine(install, "ZombieBuddy.jar"));
                var status = configEnabled ? "已設定 ZombieBuddy；啟動時會驗證框架檔案與核准紀錄。" :
                    frameworkReady ? "已找到 ZombieBuddy 框架；尚未啟用。" :
                    "尚未安裝 ZombieBuddy 框架；可先查閱官方安裝說明。";
                var approvals = ServerJavaRuntime.ReadApprovals(config);
                var rows = new List<RuntimeRow>();
                foreach (var mod in entries.Where(entry => entry.ModId.Length != 0 && !entry.DuplicateSource))
                {
                    var enabled = onDisk.Contains(mod.ModId) ? T("已儲存啟用") : T("未儲存啟用");
                    var jars = ServerJavaRuntime.Inspect(mod).ToList();
                    foreach (var jar in jars)
                    {
                        var side = jar.Side switch
                        {
                            "Server" => "伺服器 Java",
                            "Client" => "玩家端 Java",
                            _ => "雙端 Java"
                        };
                        rows.Add(new RuntimeRow(mod.ModId, enabled, T(side), jar.RelativePath, jar.Bounds,
                            T(jar.FilePath == null ? "找不到 JAR" : jar.Side == "Client" ? "伺服器不載入此 JAR" :
                                ServerJavaRuntime.IsApproved(approvals, jar) ? "已核准此版本" : "尚未核准此版本"), jar));
                    }
                    var framework = mod.ModId.Equals("ZombieBuddy", StringComparison.OrdinalIgnoreCase);
                    if (Notes.TryGetValue(mod.ModId, out var note) || framework ||
                        (jars.Count == 0 && mod.Requires.Contains("ZombieBuddy", StringComparer.OrdinalIgnoreCase)))
                        rows.Add(new RuntimeRow(mod.ModId, enabled,
                            T(framework ? "Java 框架" : "依賴／功能提示"), T(note ?? "以本機宣告為準"),
                            "—", T(File.Exists(mod.SourceFile) ? "已下載" : "未找到本機檔案")));
                }
                return (Status: status, Rows: rows);
            });
            LocalizationService.SetText(RuntimeStatus, state.Status);
            RuntimeGrid.ItemsSource = state.Rows;
        }
        catch (Exception ex) when (ExpectedError(ex))
        {
            RuntimeGrid.ItemsSource = null;
            RuntimeStatus.Text = ex.Message;
        }
    }

    private bool CanChange()
    {
        if (!isRunning()) return true;
        MessageBox.Show(this, T("請先停止伺服器，再修改 Java 框架或 JAR 核准。"), Title);
        return false;
    }

    private async void Trust_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChange()) return;
        try
        {
            var hashes = await Task.Run(() => ServerJavaRuntime.FingerprintFramework(install));
            if (!CanChange()) return;
            if (MessageBox.Show(this,
                T("確認信任伺服器安裝目錄中的這兩個框架檔案？啟動時將以伺服器的權限載入它們。") +
                "\n\n" + string.Join("\n", hashes.Select(pair => $"{pair.Key}\nSHA-256: {pair.Value}")),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (!CanChange()) return;
            ServerJavaRuntime.Trust(config, hashes);
            await RefreshAsync();
        }
        catch (Exception ex) when (ExpectedError(ex)) { MessageBox.Show(this, ex.Message, Title); }
    }

    private async void Disable_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChange()) return;
        try
        {
            ServerJavaRuntime.Disable(config);
            await RefreshAsync();
        }
        catch (Exception ex) when (ExpectedError(ex)) { MessageBox.Show(this, ex.Message, Title); }
    }

    private async void Approve_Click(object sender, RoutedEventArgs e) => await DecideAsync(true);
    private async void Revoke_Click(object sender, RoutedEventArgs e) => await DecideAsync(false);
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task DecideAsync(bool approve)
    {
        if (!CanChange()) return;
        if (RuntimeGrid.SelectedItem is not RuntimeRow { Jar: { Hash: not null } jar })
        {
            MessageBox.Show(this, T("請選取本機存在且可在伺服器載入的 JAR。"), Title);
            return;
        }
        if (approve && MessageBox.Show(this, T("只在信任作者與此檔案時核准。此核准只適用於下列 SHA-256。") +
                $"\n\n{jar.ModId}\n{jar.RelativePath}\nSHA-256: {jar.Hash}",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (!CanChange()) return;
        try
        {
            ServerJavaRuntime.RecordDecision(config, jar, approve);
            await RefreshAsync();
        }
        catch (Exception ex) when (ExpectedError(ex)) { MessageBox.Show(this, ex.Message, Title); }
    }

    private void Docs_Click(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(
        "https://github.com/zed-0xff/ZombieBuddy/blob/master/doc/Installation.md") { UseShellExecute = true });
}
