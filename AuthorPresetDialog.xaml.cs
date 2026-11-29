using System.Windows;
using System.Windows.Controls;

namespace PZServerManager;

public partial class AuthorPresetDialog : Window
{
    private readonly IReadOnlyList<ModEntry> entries;
    private readonly IReadOnlyList<string> currentMaps;
    private readonly bool luaChecksumEnabled;
    internal AuthorPresetPlan? Result { get; private set; }

    internal AuthorPresetDialog(IReadOnlyList<ModEntry> entries,
        IReadOnlyList<string> currentMaps, bool luaChecksumEnabled)
    {
        this.entries = entries;
        this.currentMaps = currentMaps;
        this.luaChecksumEnabled = luaChecksumEnabled;
        InitializeComponent();
        LocalizationService.Apply(this);
    }

    private void PresetBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        Result = null;
        if (ApplyButton == null) return;
        ApplyButton.IsEnabled = false;
        PreviewBox.Clear();
    }

    private void Preview_Click(object sender, RoutedEventArgs e) => Preview();
    private void Option_Click(object sender, RoutedEventArgs e)
    {
        if (Result != null) Preview();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Result?.CanApply == true) DialogResult = true;
    }

    private void Preview()
    {
        try
        {
            var preset = AuthorPresetImport.Parse(PresetBox.Text);
            var manager = AuthorPresetImport.HasHelper(entries, preset, AuthorPresetImport.ManagerId, "3567084868");
            var sorter = AuthorPresetImport.HasHelper(entries, preset, AuthorPresetImport.SorterId, "3423660713");
            SkipManagerBox.Visibility = manager ? Visibility.Visible : Visibility.Collapsed;
            SkipSorterBox.Visibility = sorter ? Visibility.Visible : Visibility.Collapsed;
            Result = AuthorPresetImport.Plan(preset, entries, currentMaps, KeepExtrasBox.IsChecked == true,
                manager && SkipManagerBox.IsChecked == true, sorter && SkipSorterBox.IsChecked == true, luaChecksumEnabled);
            ApplyButton.IsEnabled = Result.CanApply;
            PreviewBox.Text = FormatPreview(Result, manager || sorter);
        }
        catch (FormatException ex)
        {
            Result = null;
            ApplyButton.IsEnabled = false;
            PreviewBox.Text = LocalizationService.Translate(ex.Message);
        }
    }

    private static string FormatPreview(AuthorPresetPlan plan, bool hasHelper)
    {
        var sections = new List<string>();
        if (plan.Preset.Name.Length > 0) sections.Add(plan.Preset.Name);
        if (hasHelper)
            sections.Add(LocalizationService.Translate(
                "已偵測到遊戲內管理工具。GUI 可直接套用順序；若其他模組有硬依賴，仍需保留相關工具。"));
        void Add(string heading, IEnumerable<string> items)
        {
            var values = items.ToList();
            if (values.Count > 0)
                sections.Add(LocalizationService.Translate(heading) + Environment.NewLine +
                    string.Join(Environment.NewLine, values));
        }
        Add("找不到可用的 Mod ID，請先匯入或重新掃描 Workshop", plan.MissingMods);
        Add("找不到地圖或其來源未啟用", plan.MissingMaps);
        Add("必須先處理的依賴、互斥或校驗設定", plan.Errors);
        Add("作者順序與下列載入規則不同", plan.Warnings);
        Add("將略過的遊戲內管理工具", plan.SkippedHelpers);
        Add("將停用的目前模組", plan.DisabledMods);
        Add("套用後的 Mod ID 順序", plan.EnabledMods.Select(mod => mod.ModId));
        Add("套用後的地圖順序", plan.Maps ?? []);
        return string.Join(Environment.NewLine + Environment.NewLine, sections);
    }
}
