using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PZServerManager;

internal sealed record ServerJavaJar(string ModId, string ModName, string RelativePath, string Side, string Bounds,
    string? FilePath, string? Hash);

internal static class ServerJavaRuntime
{
    private static readonly Regex JarDeclaration = new(
        @"(?im)^[ \t]*javaJarFile(?<suffix>\d*)[ \t]*=[ \t]*(?<path>[^\r\n]+)");
    private static readonly string[] FrameworkNames = ["zbNative.dll", "ZombieBuddy.jar"];
    private const string TrustFile = "manager-runtime.json";
    private const string ApprovalsFile = "mod_approvals.json";

    internal static string ConfigFolder(string data, string name)
    {
        if (string.IsNullOrWhiteSpace(data) || name.Length == 0 || name is "." or ".." || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("請先選取有效的伺服器設定檔。");
        return Path.GetFullPath(Path.Combine(data, "Server", ".pz-manager-zombie-buddy", name));
    }

    internal static bool Enabled(string config) => File.Exists(Path.Combine(config, TrustFile));

    internal static Dictionary<string, string> FingerprintFramework(string install)
    {
        if (File.Exists(Path.Combine(install, "ZombieBuddy.jar.new")))
            throw new InvalidDataException("偵測到待替換的 ZombieBuddy.jar.new。請先依作者流程完成更新，再重新核准框架。");
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in FrameworkNames)
        {
            var path = Path.Combine(install, name);
            if (!File.Exists(path))
                throw new FileNotFoundException($"伺服器安裝目錄缺少 {name}；請依 ZombieBuddy 安裝說明放入檔案。");
            hashes[name] = HashFile(path);
        }
        return hashes;
    }

    internal static void Trust(string config, Dictionary<string, string> hashes)
        => WriteJson(config, TrustFile, JsonSerializer.Serialize(hashes));

    internal static void Disable(string config) => File.Delete(Path.Combine(config, TrustFile));

    internal static string BuildAgentOption(string install, string config,
        string launcherText, params string?[] inheritedOptions)
    {
        if (new[] { launcherText }.Concat(inheritedOptions).Any(source =>
                source != null && Regex.IsMatch(source, @"(?i)(?:zbNative|ZombieBuddy\.jar)")))
            throw new InvalidDataException("批次檔或 Java 環境已包含 ZombieBuddy；需只保留一種啟動方式。");
        var dll = Path.GetFullPath(Path.Combine(install, "zbNative.dll")).Replace('\\', '/');
        config = Path.GetFullPath(config).Replace('\\', '/');
        if (new[] { dll, config }.Any(path => path.IndexOfAny(['"', '\r', '\n', ',', '=']) >= 0))
            throw new InvalidDataException("ZombieBuddy 路徑含不支援的符號（逗號、等號或引號）。");
        var approved = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(config, TrustFile)));
        if (FingerprintFramework(install).Any(pair => approved?.GetValueOrDefault(pair.Key) != pair.Value))
            throw new InvalidDataException("ZombieBuddy 框架檔案已變更。請在「模組執行環境」重新核對及核准。");
        _ = ReadApprovals(config);
        // JAVA_TOOL_OPTIONS takes VM options only; the CLI's end-of-options marker does not belong in it.
        return $"\"-agentpath:{dll}=config_dir={config},policy=deny-new,frontend=console\"";
    }

    internal static IEnumerable<ServerJavaJar> Inspect(ModEntry entry)
    {
        if (!File.Exists(entry.SourceFile)) return [];
        try
        {
            if (new FileInfo(entry.SourceFile).Length > 512_000) return [];
            return InspectText(entry, File.ReadAllText(entry.SourceFile), true);
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    internal static List<ServerJavaJar> InspectText(ModEntry entry, string text, bool fingerprint)
    {
        var root = Path.GetFullPath(Path.GetDirectoryName(entry.SourceFile)!);
        var result = new List<ServerJavaJar>();
        foreach (Match match in JarDeclaration.Matches(text))
        {
            var relative = match.Groups["path"].Value.Trim().Replace('\\', '/');
            var suffix = match.Groups["suffix"].Value;
            var side = relative.Contains("media/java/client/", StringComparison.OrdinalIgnoreCase) ? "Client" :
                relative.Contains("media/java/server/", StringComparison.OrdinalIgnoreCase) ? "Server" : "Both";
            var min = ReadKey("ZBVersionMin" + suffix);
            var max = ReadKey("ZBVersionMax" + suffix);
            var bounds = min.Length > 0 || max.Length > 0 ? $"{min.DefaultIfBlank()} – {max.DefaultIfBlank()}" : "—";
            string? path = null, hash = null;
            if (!Path.IsPathRooted(relative) && relative.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                relative.Split('/').All(part => part.Length != 0 && part is not (".." or ".") &&
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0))
            {
                try
                {
                    var candidate = Path.Combine(root, relative);
                    if (File.Exists(candidate))
                    {
                        path = candidate;
                        if (fingerprint && side != "Client") hash = HashFile(path);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            result.Add(new ServerJavaJar(entry.ModId, entry.ModName, relative, side, bounds, path, hash));
        }
        return result;

        string ReadKey(string key) => Regex.Match(text,
            $@"(?im)^[ \t]*{Regex.Escape(key)}[ \t]*=[ \t]*([^\r\n]*)").Groups[1].Value.Trim();
    }

    internal static string HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
    }

    internal static JsonObject ReadApprovals(string config)
    {
        var path = Path.Combine(config, ApprovalsFile);
        if (!File.Exists(path)) return new JsonObject();
        var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ??
            throw new InvalidDataException("ZombieBuddy 核准紀錄格式錯誤。");
        if (root.ContainsKey("mods") && root["mods"] is not JsonObject)
            throw new InvalidDataException("ZombieBuddy 核准紀錄的 mods 格式錯誤。");
        return root;
    }

    internal static bool IsApproved(JsonObject root, ServerJavaJar jar) =>
        root["mods"] is JsonObject mods && mods[jar.ModId] is JsonObject hashes &&
        jar.Hash != null && hashes[jar.Hash] is JsonValue value &&
        value.TryGetValue<bool>(out var accepted) && accepted;

    internal static void RecordDecision(string config, ServerJavaJar jar, bool allow)
    {
        if (jar is not { FilePath: not null, Hash: not null, Side: "Server" or "Both" } ||
            HashFile(jar.FilePath) != jar.Hash)
            throw new InvalidDataException("JAR 不適用於伺服器，或檔案已變更。請重新掃描。");
        var root = ReadApprovals(config);
        var mods = (JsonObject)(root["mods"] ??= new JsonObject());
        var hashes = (JsonObject)(mods[jar.ModId] ??= new JsonObject());
        hashes[jar.Hash] = allow;
        WriteJson(config, ApprovalsFile, root.ToJsonString());
    }

    private static void WriteJson(string folder, string name, string text)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, name);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, target, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string DefaultIfBlank(this string value) => value.Length > 0 ? value : "—";
}
