using System.Windows;
using System.Windows.Controls;

namespace LumeLite.WPF.Controls;

public partial class DetailPanel : UserControl
{
    public DetailPanel()
    {
        InitializeComponent();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e) => OpenContextMenu(sender);

    private void FilterButton_Click(object sender, RoutedEventArgs e) => OpenContextMenu(sender);

    private static void OpenContextMenu(object sender)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.DataContext = button.DataContext;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }
}
