using System.Windows;
using System.Windows.Controls;
using LumeLite.Core.Models;
using LumeLite.WPF.ViewModels;

namespace LumeLite.WPF.Controls;

public partial class HighlightRulesPanel : UserControl
{
    public HighlightRulesPanel()
    {
        InitializeComponent();
    }

    // Forwards a committed edit (CheckBox Click, TextBox LostFocus) on one rule to
    // MainViewModel.ApplyHighlightRuleEditCommand, which re-applies highlighting to the log list.
    // Uses Click rather than Checked/Unchecked deliberately: Checked/Unchecked also fire when a
    // binding applies its *initial* value while a container is being (re)created — and since
    // ApplyHighlightRuleEdit itself recreates this rule's container (remove+re-insert, to refresh
    // sibling bindings), that would re-fire Checked on the new container, calling this method again,
    // recreating the container again, forever. Click only fires from actual mouse/keyboard input,
    // never from a binding, so it can't be re-triggered by the container recreation it causes.
    private void RuleControl_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: HighlightRule rule } && DataContext is MainViewModel vm)
            vm.ApplyHighlightRuleEditCommand.Execute(rule);
    }

    // SelectionChanged has the same "fires on initial bind" problem as Checked/Unchecked (see above),
    // but ComboBox has no Click-equivalent event that only fires on real user interaction. Instead:
    // a (re)created ComboBox's very first SelectionChanged — whether this is its 1st or 100th
    // recreation — always reports zero RemovedItems, since the control itself has no prior selection
    // to remove. A genuine user re-selection always has a previous selection in RemovedItems. This
    // reliably tells the two cases apart regardless of how many times the container gets recreated.
    private void RuleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.RemovedItems.Count == 0) return;
        if (sender is FrameworkElement { DataContext: HighlightRule rule } && DataContext is MainViewModel vm)
            vm.ApplyHighlightRuleEditCommand.Execute(rule);
    }
}
