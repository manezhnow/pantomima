using System.Windows;
using System.Windows.Controls;

namespace PantomimaSceneWpf;

public sealed record SceneRow(string Text)
{
    /// UIA names a DataGrid row after its item's ToString.
    public override string ToString() => Text;
}

/// Screen "rows" of scene.json: a virtualized DataGrid of 10 000 rows with one column.
public sealed class RowsWindow : Window
{
    public const int RowCount = 10000;

    public RowsWindow()
    {
        var rows = Enumerable.Range(1, RowCount).Select(n => new SceneRow($"Row {n:D5}")).ToList();
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            EnableRowVirtualization = true,
            ItemsSource = rows,
        }.Id("rows", "Rows");
        grid.Columns.Add(new DataGridTextColumn { Header = "Row", Binding = new System.Windows.Data.Binding(nameof(SceneRow.Text)), Width = 200 });

        var status = new TextBlock { Text = $"{RowCount} rows", Margin = new Thickness(0, 8, 0, 0) }.Id("rows-status");
        DockPanel.SetDock(status, Dock.Bottom);
        var root = new DockPanel { Margin = new Thickness(16) };
        root.Children.Add(status);
        root.Children.Add(grid);

        Title = "Pantomima Scene: rows";
        Width = 320;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = root;
    }
}
