using System.Windows;
using System.Windows.Controls;

namespace RelayTerm;

internal static class SettingsNavigation
{
    internal static void FocusField(TabControl tabs, Control field)
    {
        // Inactive tabs retain their logical children but have no visual parent.
        for (DependencyObject? node = field; node != null; node = LogicalTreeHelper.GetParent(node))
        {
            if (node is not TabItem tab || !tabs.Items.Contains(tab)) continue;
            tabs.SelectedItem = tab;
            tabs.UpdateLayout();
            break;
        }
        field.Focus();
        field.BringIntoView();
    }
}
