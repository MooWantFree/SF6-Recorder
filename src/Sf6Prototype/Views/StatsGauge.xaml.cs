using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Sf6Prototype;

public partial class StatsGauge : UserControl
{
    public StatsGauge() => InitializeComponent();

    private void PreviewSlice(object sender, MouseEventArgs e)
    {
        Legend.SetCurrentValue(ListBox.SelectedItemProperty, ((FrameworkElement)sender).DataContext);
    }

    private void RestorePeak(object sender, MouseEventArgs e) => RestoreWhenIdle();
    private void FocusChanged(object sender, DependencyPropertyChangedEventArgs e) => RestoreWhenIdle();

    private void RestoreWhenIdle()
    {
        if (!IsMouseOver && !IsKeyboardFocusWithin)
            Legend.GetBindingExpression(ListBox.SelectedItemProperty)?.UpdateTarget();
    }
}
