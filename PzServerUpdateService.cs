using System.IO;
using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PZServerManager;

internal sealed record PzServerBuildCheck(
    bool Checked,
    bool UpdateAvailable,
    long InstalledBuildId,
    long RequiredBuildId,
    string Message);

internal static class PzServerUpdateService
{
    internal const int AppId = 380870;

    internal static long? ReadInstalledBuildId(string installDirectory, string steamCmdPath)
    {
        foreach (var manifest in GetManifestCandidates(installDirectory, steamCmdPath))
        {
            if (!File.Exists(manifest)) continue;
            try
            {
                string text;
                using (var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    text = reader.ReadToEnd();
                var buildId = ParseBuildId(text);
                if (buildId.HasValue) return buildId;
            }
            catch
            {
                // A later candidate may still represent this installation.
            }
        }
        return null;
    }

    internal static IReadOnlyList<string> GetManifestCandidates(
        string installDirectory, string steamCmdPath)
    {
        var candidates = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path);
                if (!candidates.Contains(full, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(full);
            }
            catch
            {
                // Invalid user-entered paths are reported by the caller.
            }
        }

        try
        {
            Add(Path.Combine(installDirectory, "steamapps", $"appmanifest_{AppId}.acf"));
            var installParent = Directory.GetParent(installDirectory);
            Add(installParent == null ? null : Path.Combine(installParent.FullName,
                $"appmanifest_{AppId}.acf"));
            if (installParent?.Name.Equals("common", StringComparison.OrdinalIgnoreCase) == true)
                Add(Path.Combine(installParent.Parent?.FullName ?? "",
                    $"appmanifest_{AppId}.acf"));
        }
        catch
        {
            // The caller reports invalid installation paths.
        }

        var steamCmdDirectory = Path.GetDirectoryName(steamCmdPath);
        Add(string.IsNullOrWhiteSpace(steamCmdDirectory) ? null :
            Path.Combine(steamCmdDirectory, "steamapps", $"appmanifest_{AppId}.acf"));
        return candidates;
    }

    internal static long? ParseBuildId(string manifestText)
    {
        var match = Regex.Match(manifestText,
            "(?im)^\\s*\"buildid\"\\s*\"(?<value>\\d+)\"\\s*$",
            RegexOptions.CultureInvariant);
        return match.Success && long.TryParse(match.Groups["value"].Value,
            NumberStyles.None, CultureInfo.InvariantCulture, out var buildId)
            ? buildId
            : null;
    }

    internal static long? ParseRemoteBuildId(string appInfoText, string? betaBranch)
    {
        var branch = string.IsNullOrWhiteSpace(betaBranch) ? "public" : betaBranch.Trim();
        foreach (Match branchesMatch in Regex.Matches(appInfoText,
                     @"""branches""\s*\{", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var branchesOpening = appInfoText.IndexOf('{', branchesMatch.Index);
            var branchesEnd = FindBalancedBlockEnd(appInfoText, branchesOpening);
            if (branchesOpening < 0 || branchesEnd <= branchesOpening) continue;
            var branchesBlock = appInfoText[branchesOpening..branchesEnd];
            var branchMatch = Regex.Match(branchesBlock,
                $@"""{Regex.Escape(branch)}""\s*\{{",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!branchMatch.Success) continue;
            var branchOpening = branchesBlock.IndexOf('{', branchMatch.Index);
            var branchEnd = FindBalancedBlockEnd(branchesBlock, branchOpening);
            if (branchOpening < 0 || branchEnd <= branchOpening) continue;
            var branchBlock = branchesBlock[branchOpening..branchEnd];
            var buildMatch = Regex.Match(branchBlock,
                @"""buildid""\s*""(?<value>\d+)""",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (buildMatch.Success && long.TryParse(buildMatch.Groups["value"].Value,
                    NumberStyles.None, CultureInfo.InvariantCulture, out var buildId))
                return buildId;
        }
        return null;
    }

    private static int FindBalancedBlockEnd(string text, int opening)
    {
        if (opening < 0) return -1;
        var depth = 0;
        for (var index = opening; index < text.Length; index++)
        {
            if (text[index] == '{') depth++;
            else if (text[index] == '}' && --depth == 0) return index + 1;
        }
        return -1;
    }

    internal static string BuildInfoArguments() =>
        $"+login anonymous +app_info_update 1 +app_info_print {AppId} +quit";

    internal static async Task<PzServerBuildCheck> CheckViaSteamCmdAsync(
        string installDirectory,
        string steamCmdPath,
        string? betaBranch,
        CancellationToken cancellationToken)
    {
        var installedBuildId = ReadInstalledBuildId(installDirectory, steamCmdPath);
        if (!installedBuildId.HasValue)
            return new(false, false, 0, 0,
                $"找不到 App ID {AppId} 的本機 appmanifest／Build ID。");
        var remote = await QueryRemoteBuildIdAsync(steamCmdPath, betaBranch,
            cancellationToken);
        if (!remote.BuildId.HasValue)
            return new(false, false, installedBuildId.Value, 0, remote.Error);
        return new(true, remote.BuildId.Value != installedBuildId.Value,
            installedBuildId.Value, remote.BuildId.Value, "");
    }


    private static async Task<(long? BuildId, string Error)> QueryRemoteBuildIdAsync(
        string steamCmdPath, string? betaBranch, CancellationToken cancellationToken)
    {
        if (!File.Exists(steamCmdPath)) return (null, "找不到 SteamCMD。");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(steamCmdPath, BuildInfoArguments())
            {
                WorkingDirectory = Path.GetDirectoryName(steamCmdPath) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };
        try
        {
            if (!process.Start()) return (null, "無法啟動 SteamCMD。");
        }
        catch (Exception ex)
        {
            return (null, $"無法啟動 SteamCMD：{ex.Message}");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeout.Token);
        var outputTask = process.StandardOutput.ReadToEndAsync(linked.Token);
        var errorTask = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token);
            var output = await outputTask;
            var error = await errorTask;
            if (process.ExitCode != 0)
                return (null, $"SteamCMD App Info 查詢結束碼 {process.ExitCode}。");
            var remoteBuildId = ParseRemoteBuildId(output + Environment.NewLine + error,
                betaBranch);
            if (!remoteBuildId.HasValue)
                return (null,
                    $"SteamCMD 未回傳 {(string.IsNullOrWhiteSpace(betaBranch) ? "public" : betaBranch)} 分支 Build ID。");
            return (remoteBuildId.Value, "");
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(true);
                await process.WaitForExitAsync();
            }
            catch
            {
                // The process is already gone or Windows rejected a second termination request.
            }
            if (cancellationToken.IsCancellationRequested) throw;
            return (null, "SteamCMD App Info 查詢超過 90 秒，已終止本次查詢程序。");
        }
    }
    internal static string BuildUpdateArguments(ServerSettings settings, bool validate)
    {
        var beta = string.IsNullOrWhiteSpace(settings.BetaBranch)
            ? ""
            : $" -beta \"{settings.BetaBranch.Replace("\"", "")}\"";
        var validation = validate ? " validate" : "";
        return $"+force_install_dir \"{settings.InstallDirectory}\" +login anonymous " +
               $"+app_update {AppId}{beta}{validation} +quit";
    }
}
