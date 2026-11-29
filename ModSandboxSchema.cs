using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PZServerManager;

internal sealed record ModSandboxOption(string Key, string Type, string Default, double? Min, double? Max,
    string ModName, string Translation, string ValueTranslation, string Root)
{
    public bool Accepts(string value)
    {
        value = value.Trim();
        if (Type == "boolean") return value is "true" or "false";
        if (Type == "string") return Regex.IsMatch(value, """^"(?:[^"\\\x00-\x1f]|\\["\\nrt])*"$""");
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
            !double.IsFinite(number) || (Min.HasValue && number < Min.Value) ||
            (Max.HasValue && number > Max.Value)) return false;
        return Type == "double" || int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
    }

    public string Range => Type switch
    {
        "boolean" => "true / false",
        "string" => "\"text\"",
        _ => $"{Min?.ToString(CultureInfo.InvariantCulture)} – {Max?.ToString(CultureInfo.InvariantCulture)}"
    };
}

internal static class ModSandboxSchema
{
    private const string Identifier = "[A-Za-z_][A-Za-z0-9_]*";
    private static readonly Regex Comments = new(@"""(?:\\.|[^""\\])*""|/\*[\s\S]*?\*/|//[^\r\n]*");
    private static readonly Regex Blocks = new(
        $$"""(?m)\boption\s+(?<key>{{Identifier}}\.[A-Za-z_][A-Za-z0-9_]*)\s*\{(?<body>(?:"(?:\\.|[^"\\])*"|[^{}"])*?)\}""");
    private static readonly Regex Fields = new(
        """(?:^|,)\s*(?<name>[A-Za-z_]\w*)\s*=\s*(?<value>"(?:\\.|[^"\\])*"|[^,\r\n]+)""");
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto",
        "if", "in", "local", "nil", "not", "or", "repeat", "return", "then", "true",
        "until", "while", "SandboxVars", "VERSION"
    };

    public static IEnumerable<ModSandboxOption> Read(string root, string modName)
    {
        var path = Path.Combine(root, "media", "sandbox-options.txt");
        string text;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 2_000_000) return [];
            text = File.ReadAllText(path);
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
        return Parse(text, root, modName);
    }

    internal static List<ModSandboxOption> Parse(string text, string root, string modName)
    {
        text = Comments.Replace(text, match => match.Value[0] == '"' ? match.Value : " ");
        if (!Regex.IsMatch(text, @"^\s*VERSION\s*=\s*1\s*(?:,|$)")) return [];
        var result = new List<ModSandboxOption>();
        foreach (Match match in Blocks.Matches(text))
        {
            var key = match.Groups["key"].Value;
            if (key.Split('.').Any(Reserved.Contains)) continue;
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match field in Fields.Matches(match.Groups["body"].Value))
                fields[field.Groups["name"].Value] = field.Groups["value"].Value.Trim();
            var type = fields.GetValueOrDefault("type", "").ToLowerInvariant();
            if (type is not ("boolean" or "string" or "integer" or "double" or "enum") ||
                !fields.TryGetValue("default", out var value)) continue;
            var min = Bound(fields, "min");
            var max = Bound(fields, "max");
            if (type == "enum")
            {
                min = 1;
                if (!int.TryParse(fields.GetValueOrDefault("numValues"), out var count) || count < 1) continue;
                max = count;
            }
            if ((type is "integer" or "double") &&
                (!min.HasValue || !max.HasValue || min > max)) continue;
            if (type == "string" && !value.StartsWith('"'))
                value = '"' + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + '"';
            var translation = fields.GetValueOrDefault("translation", key.Replace('.', '_')).Trim('"');
            var option = new ModSandboxOption(key, type, value, min, max, modName, translation,
                fields.GetValueOrDefault("valueTranslation", translation).Trim('"'), root);
            if (option.Accepts(value)) result.Add(option);
        }
        return result;
    }

    private static double? Bound(Dictionary<string, string> fields, string key) =>
        double.TryParse(fields.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture,
            out var value) && double.IsFinite(value) ? value : null;

    public static Dictionary<string, string> ReadTranslations(string root, string locale)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var folder = Path.Combine(root, "media", "lua", "shared", "Translate", locale);
            var legacy = new FileInfo(Path.Combine(folder, $"Sandbox_{locale}.txt"));
            if (legacy.Exists && legacy.Length < 2_000_000)
                foreach (Match match in Regex.Matches(File.ReadAllText(legacy.FullName),
                    """(?m)^[ \t]*(?<key>Sandbox_\w+)[ \t]*=[ \t]*(?<value>"(?:\\.|[^"\\\r\n])*")"""))
                    try
                    {
                        result[match.Groups["key"].Value] =
                            JsonSerializer.Deserialize<string>(match.Groups["value"].Value) ?? "";
                    }
                    catch (JsonException) { }
            var json = new FileInfo(Path.Combine(folder, "Sandbox.json"));
            if (json.Exists && json.Length < 2_000_000)
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(json.FullName),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    foreach (var item in doc.RootElement.EnumerateObject())
                        if (item.Value.ValueKind == JsonValueKind.String)
                            result[item.Name] = item.Value.GetString() ?? "";
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        return result;
    }
}
