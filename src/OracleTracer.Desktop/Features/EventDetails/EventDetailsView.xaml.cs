using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OracleTracer.Features.EventDetails;

public partial class EventDetailsView : UserControl
{
    private TextBox? _lastFocusedTextBox;

    public event EventHandler? CopyRequested;

    public EventDetailsView()
    {
        InitializeComponent();
    }

    public string GetSelectedText()
    {
        if (DetailsTabControl.SelectedIndex == 1)
        {
            return PickSelectedText(_lastFocusedTextBox, RawEventTextBox, RawBindsTextBox);
        }

        return PickSelectedText(_lastFocusedTextBox, StatementTextBox, WaitTextBox, ErrorTextBox, RecordTextBox);
    }

    private void SelectableTextBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            _lastFocusedTextBox = textBox;
        }
    }

    private void CopyEventButton_Click(object sender, RoutedEventArgs e) =>
        CopyRequested?.Invoke(this, EventArgs.Empty);

    private string PickSelectedText(TextBox? preferred, params TextBox[] candidates)
    {
        if (preferred is not null && Array.IndexOf(candidates, preferred) >= 0 &&
            IsEffectivelyVisible(preferred) && preferred.SelectionLength > 0)
        {
            return preferred.SelectedText;
        }

        for (int i = 0; i < candidates.Length; i++)
        {
            TextBox box = candidates[i];
            if (IsEffectivelyVisible(box) && box.SelectionLength > 0)
            {
                return box.SelectedText;
            }
        }

        return string.Empty;
    }

    private bool IsEffectivelyVisible(UIElement element)
    {
        if (PresentationSource.FromVisual(this) is not null)
        {
            return element.IsVisible;
        }

        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            if (ReferenceEquals(current, this))
            {
                return true;
            }

            DependencyObject? parent = current is FrameworkElement fe ? fe.Parent : null;
            if (parent is null && current is Visual)
            {
                parent = VisualTreeHelper.GetParent(current);
            }

            current = parent;
        }

        return true;
    }
}
