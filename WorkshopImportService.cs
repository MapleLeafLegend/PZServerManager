using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PZServerManager;

public static class WorkshopImportService
{
    private const string CollectionEndpoint =
        "https://api.steampowered.com/ISteamRemoteStorage/GetCollectionDetails/v1/";
    private const string WorkshopApp = "108600";

    public static (string Id, bool IsLink) ParseInput(string value)
    {
        if (TryNormalizeId(value, out var id)) return (id, false);
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme is "https" or "http") && uri.Host == "steamcommunity.com" &&
            uri.AbsolutePath.TrimEnd('/') == "/sharedfiles/filedetails" &&
            uri.UserInfo.Length == 0 && uri.IsDefaultPort)
        {
            foreach (var parameter in uri.Query.TrimStart('?').Split('&'))
                if (parameter.StartsWith("id=", StringComparison.OrdinalIgnoreCase) &&
                    TryNormalizeId(parameter[3..], out id))
                    return (id, true);
        }
        throw new FormatException("請輸入 Workshop 數字 ID 或 Steam 工作坊網址。");
    }

    private static bool TryNormalizeId(string value, out string id)
    {
        id = "";
        if (value.Length is 0 or > 20 || !value.All(char.IsAsciiDigit) ||
            !ulong.TryParse(value, out var number) || number == 0) return false;
        id = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    public static async Task<List<string>> ExpandAsync(string input, HttpClient client,
        CancellationToken cancellationToken = default)
    {
        var result = new List<string>();
        var seenItems = new HashSet<string>();
        var seenCollections = new HashSet<string>();
        var confirmedCollections = new HashSet<string>();
        async Task Visit(string id, bool checkCollection, bool requireCollection)
        {
            if (checkCollection)
            {
                if (!seenCollections.Add(id)) return;
                if (seenCollections.Count > 100)
                    throw new InvalidDataException("收藏包含過多子收藏，請分批匯入。");
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["collectioncount"] = "1", ["publishedfileids[0]"] = id
                });
                using var response = await client.PostAsync(CollectionEndpoint, form, cancellationToken)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                var details = document.RootElement.GetProperty("response").GetProperty("collectiondetails");
                foreach (var collection in details.EnumerateArray())
                {
                    if (collection.GetProperty("result").GetInt32() != 1) continue;
                    confirmedCollections.Add(id);
                    if (!collection.TryGetProperty("children", out var children)) return;
                    foreach (var child in children.EnumerateArray().OrderBy(child =>
                                 child.TryGetProperty("sortorder", out var order) ? order.GetInt32() : 0))
                    {
                        if (!TryNormalizeId(child.GetProperty("publishedfileid").ToString(), out var childId))
                            throw new InvalidDataException("Steam 回傳無效的收藏項目 ID。");
                        var nested = child.TryGetProperty("filetype", out var type) && type.GetInt32() == 2;
                        await Visit(childId, nested, nested).ConfigureAwait(false);
                    }
                    return;
                }
                if (requireCollection)
                    throw new InvalidDataException($"Steam 無法讀取子收藏 {id}。");
            }
            if (seenItems.Add(id)) result.Add(id);
            if (result.Count > 5000)
                throw new InvalidDataException("匯入上限為 5000 個項目，請分批處理。");
        }

        foreach (var token in input.Split([';', '；', ',', '\r', '\n', '\t', ' '],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var (id, isLink) = ParseInput(token);
            await Visit(id, isLink, false).ConfigureAwait(false);
        }
        return result.Where(id => !confirmedCollections.Contains(id)).ToList();
    }

    public static List<string> ScanLocal(string? selectedLibrary = null)
    {
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (selectedLibrary != null)
        {
            libraries.Add(selectedLibrary);
        }
        else
        {
            var steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (!string.IsNullOrWhiteSpace(steamPath)) libraries.Add(steamPath);
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86,
                         Environment.SpecialFolder.ProgramFiles })
                libraries.Add(Path.Combine(Environment.GetFolderPath(folder), "Steam"));

            foreach (var root in libraries.ToArray())
            {
                var file = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(file)) continue;
                foreach (Match match in Regex.Matches(File.ReadAllText(file), "\"path\"\\s+\"([^\"]+)\""))
                    libraries.Add(match.Groups[1].Value.Replace(@"\\", @"\"));
            }
        }

        var ids = new HashSet<string>();
        foreach (var library in libraries)
        {
            var steamApps = string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(library)),
                "steamapps", StringComparison.OrdinalIgnoreCase) ? library : Path.Combine(library, "steamapps");
            var content = Path.Combine(steamApps, "workshop", "content", WorkshopApp);
            if (!Directory.Exists(content)) continue;
            foreach (var directory in Directory.EnumerateDirectories(content))
                if (TryNormalizeId(Path.GetFileName(directory), out var id) &&
                    Directory.Exists(Path.Combine(directory, "mods")) &&
                    Directory.EnumerateFileSystemEntries(Path.Combine(directory, "mods")).Any())
                    ids.Add(id);
        }
        return ids.OrderBy(id => id.Length).ThenBy(id => id, StringComparer.Ordinal).ToList();
    }

    public static bool HasDownloadedContent(IEnumerable<string> roots, string id, string filePattern = "*")
    {
        if (!TryNormalizeId(id, out _)) return false;
        foreach (var root in roots)
        {
            try
            {
                var item = Path.Combine(root, id);
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint };
                if (Directory.Exists(item) && Directory.EnumerateFiles(item, filePattern, options).Any()) return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return false;
    }

    public static IEnumerable<IReadOnlyList<string>> DownloadCommands(string installDirectory, IEnumerable<string> ids)
    {
        foreach (var batch in ids.Where(id => TryNormalizeId(id, out _)).Distinct().Chunk(20))
        {
            var arguments = new List<string> { "+force_install_dir", installDirectory, "+login", "anonymous" };
            foreach (var id in batch)
                arguments.AddRange(["+workshop_download_item", WorkshopApp, id, "validate"]);
            arguments.Add("+quit");
            yield return arguments;
        }
    }

    public static HashSet<string> SelectSafeModIds(IEnumerable<ModEntry> entries,
        IEnumerable<string> importedIds, bool luaChecksumEnabled = true)
    {
        var imported = importedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resolved = entries.ToList();
        var enabled = resolved.Where(entry => entry.Enabled && entry.CanEnable)
            .Select(entry => entry.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = resolved.Where(entry => imported.Contains(entry.WorkshopId) &&
                !string.IsNullOrWhiteSpace(entry.ModId))
            .GroupBy(entry => entry.WorkshopId, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .Where(entry => !entry.Enabled && entry.CanEnable && !entry.HasHealthIssue &&
                !string.IsNullOrWhiteSpace(entry.SourceFile) && entry.SelectionPolicy == "可獨立選擇" &&
                (!luaChecksumEnabled || !entry.RequiresDisabledLuaChecksum))
            .ToList();
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool changed;
        do
        {
            changed = false;
            foreach (var entry in candidates)
            {
                if (!entry.Requires.All(enabled.Contains) || !enabled.Add(entry.ModId)) continue;
                result.Add(entry.ModId);
                changed = true;
            }
        } while (changed);
        return result;
    }
}
