namespace PZServerManager;

public sealed class ModEntry
{
    public bool Enabled { get; set; }
    public bool CanEnable => !string.IsNullOrWhiteSpace(ModId) && !DuplicateSource;
    public bool MayNeedLegacyLuaChecksumWorkaround =>
        ModId.Equals("BetterGeneratorInfo", StringComparison.OrdinalIgnoreCase);
    public bool HasWorkshopId => ulong.TryParse(WorkshopId, out _);
    public bool IsLocalOnly { get; set; }
    public bool InferredWorkshopLink { get; set; }
    public bool DuplicateSource { get; set; }
    public bool HasOrderingCycle { get; set; }
    public string DisplayWorkshopId => HasWorkshopId ? WorkshopId : "—";
    public string DisplayModId => string.IsNullOrWhiteSpace(ModId) ? "—" : ModId;
    public string SourceKind => HasWorkshopId ? "Steam Workshop" :
        IsLocalOnly ? "本機模組" : "未解析來源";
    public int Order { get; set; }
    public string WorkshopId { get; set; } = "";
    public string WorkshopTitle { get; set; } = "";
    public string ModName { get; set; } = "";
    public string ModId { get; set; } = "";
    public string Variant { get; set; } = "";
    public string Category { get; set; } = "伺服器 MOD";
    public string ClientPolicy { get; set; } = "伺服器必需";
    public string Dependencies { get; set; } = "無";
    public string Ordering { get; set; } = "無";
    public string SelectionPolicy { get; set; } = "可獨立選擇";
    public string Status { get; set; } = "可用";
    public string HealthStatus { get; set; } = "尚未檢查";
    public bool HasHealthIssue { get; set; }
    public int RuntimeErrorCount { get; set; }
    public string LastRuntimeErrorAt { get; set; } = "—";
    public string LastRuntimeErrorSummary { get; set; } = "尚無已歸因錯誤";
    public List<string> Requires { get; set; } = new();
    public List<string> ExclusiveWith { get; } = new();
    public List<string> LoadBefore { get; set; } = new();
    public List<string> LoadAfter { get; set; } = new();
    public List<string> MapFolders { get; set; } = new();
    public string SourceFile { get; set; } = "";
    public bool HasClientLua { get; set; }
    public bool HasSharedLua { get; set; }
    public bool HasServerLua { get; set; }
    public bool HasGameData { get; set; }
}
