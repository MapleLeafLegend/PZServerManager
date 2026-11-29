using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace PZServerManager;

public sealed record WorkshopImportRow(string Id, string Display, bool CanSelect, bool IncludeInBulk = true);

public partial class WorkshopImportDialog : Window
{
    private readonly IReadOnlyList<WorkshopImportRow> rows;
    private readonly HashSet<string> chosen = new();
    private bool applyingFilter;

    public WorkshopImportDialog(IReadOnlyList<WorkshopImportRow> rows)
    {
        this.rows = rows;
        InitializeComponent();
        LocalizationService.Apply(this);
        LocalizationService.SetFormattedText(ImportSummary,
            "共 {0} 個工作坊項目。點選清單以取消或重新選取，再確認匯入。", rows.Count);
        ItemsList.ItemsSource = rows;
        SelectAll();
        UpdateCount();
    }

    public IReadOnlyList<string> SelectedIds => rows
        .Where(row => chosen.Contains(row.Id)).Select(row => row.Id).ToList();
    public bool EnableSafeMods => EnableSafeModsCheck.IsChecked == true;

    private void SelectAll()
    {
        foreach (var row in ItemsList.Items.OfType<WorkshopImportRow>().Where(row => row.CanSelect && row.IncludeInBulk))
            if (!ItemsList.SelectedItems.Contains(row)) ItemsList.SelectedItems.Add(row);
    }
    private void SelectAll_Click(object sender, RoutedEventArgs e) => SelectAll();
    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        chosen.Clear();
        ItemsList.UnselectAll();
        UpdateCount();
    }
    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedIds.Count > 0) DialogResult = true;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ItemsList?.ItemsSource == null) return;
        var query = SearchBox.Text.Trim();
        applyingFilter = true;
        try
        {
            CollectionViewSource.GetDefaultView(ItemsList.ItemsSource).Filter = value =>
                value is WorkshopImportRow row && (row.Id.Contains(query, StringComparison.Ordinal) ||
                    row.Display.Contains(query, StringComparison.CurrentCultureIgnoreCase));
            foreach (var row in ItemsList.Items.OfType<WorkshopImportRow>().Where(row => chosen.Contains(row.Id)))
                if (!ItemsList.SelectedItems.Contains(row)) ItemsList.SelectedItems.Add(row);
        }
        finally { applyingFilter = false; }
        UpdateCount();
    }

    private void ItemsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingFilter) return;
        foreach (var row in e.RemovedItems.OfType<WorkshopImportRow>()) chosen.Remove(row.Id);
        foreach (var row in e.AddedItems.OfType<WorkshopImportRow>().Where(row => row.CanSelect)) chosen.Add(row.Id);
        UpdateCount();
    }

    private void UpdateCount()
    {
        if (SelectedCount == null || ConfirmButton == null) return;
        var count = chosen.Count;
        LocalizationService.SetFormattedText(SelectedCount, "已選取 {0} 項", count);
        ConfirmButton.IsEnabled = count > 0;
    }
}
