using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PZServerManager;

public sealed record WorkshopHealthResult(
    string WorkshopId,
    int ResultCode,
    string Title,
    long TimeUpdated,
    string Availability,
    bool HasProblem)
{
    public int ConsumerAppId { get; init; }
}

public static class WorkshopHealthService
{
    private const string DetailsEndpoint =
        "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
    private static readonly Regex RetirementMarker = new(
        @"\b(discontinued|deprecated|obsolete|abandoned|unsupported|no longer maintained)\b|停止維護|停止更新|已棄用",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static async Task<Dictionary<string, WorkshopHealthResult>> FetchAsync(
        IReadOnlyList<string> ids, string userAgent, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        var result = new Dictionary<string, WorkshopHealthResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in ids.Where(id => ulong.TryParse(id, out _))
                     .Distinct(StringComparer.OrdinalIgnoreCase).Chunk(100))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = new List<KeyValuePair<string, string>>
            {
                new("itemcount", batch.Length.ToString(CultureInfo.InvariantCulture))
            };
            for (var index = 0; index < batch.Length; index++)
                values.Add(new($"publishedfileids[{index}]", batch[index]));
            using var response = await client.PostAsync(
                DetailsEndpoint, new FormUrlEncodedContent(values), cancellationToken);
            response.EnsureSuccessStatusCode();
            var parsed = Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            foreach (var item in parsed) result[item.WorkshopId] = item;
            foreach (var id in batch.Where(id => !result.ContainsKey(id)))
                result[id] = Create(id, 0, "", 0);
        }
        return result;
    }

    public static IReadOnlyList<WorkshopHealthResult> Parse(string json)
    {
        var result = new List<WorkshopHealthResult>();
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("response", out var response) ||
            !response.TryGetProperty("publishedfiledetails", out var details) ||
            details.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var item in details.EnumerateArray())
        {
            var id = item.TryGetProperty("publishedfileid", out var idElement)
                ? idElement.GetString() ?? "" : "";
            if (id.Length == 0) continue;
            var code = item.TryGetProperty("result", out var codeElement) &&
                       codeElement.TryGetInt32(out var parsedCode) ? parsedCode : 0;
            var title = item.TryGetProperty("title", out var titleElement)
                ? titleElement.GetString() ?? "" : "";
            var updated = item.TryGetProperty("time_updated", out var timeElement) &&
                          timeElement.TryGetInt64(out var parsedTime) ? parsedTime : 0;
            var appId = item.TryGetProperty("consumer_app_id", out var appElement) &&
                        appElement.TryGetInt32(out var parsedApp) ? parsedApp : 0;
            result.Add(Create(id, code, title, updated) with { ConsumerAppId = appId });
        }
        return result;
    }

    private static WorkshopHealthResult Create(
        string id, int resultCode, string title, long timeUpdated)
    {
        var availability = resultCode switch
        {
            1 when RetirementMarker.IsMatch(title) => "作者標示停止維護",
            1 => "可用",
            9 => "Steam API 找不到；可用性未確認",
            15 => "私人／拒絕存取",
            0 => "Steam 未回傳此項目",
            _ => $"Steam 回應代碼 {resultCode}"
        };
        return new WorkshopHealthResult(id, resultCode, title, timeUpdated,
            availability, availability != "可用");
    }
}
