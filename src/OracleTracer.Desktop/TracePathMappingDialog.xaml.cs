using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using OracleTracer.Features.TracePaths;
using OracleTracer.Paths;

namespace OracleTracer;

public partial class TracePathMappingDialog : Window
{
    private readonly TracePathMappingDialogViewModel _viewModel;

    public IReadOnlyList<TracePathMapping> ResultMappings => _viewModel.ResultMappings;
    public TracePathAccessPolicy ResultPolicy => _viewModel.ResultPolicy;

    public TracePathMappingDialog(IEnumerable<TracePathMapping>? currentMappings)
    {
        InitializeComponent();

        _viewModel = new TracePathMappingDialogViewModel(currentMappings);
        DataContext = _viewModel;

        Loaded += (_, _) => ServerDirectoryTextBox.Focus();
    }

    private void MappingInput_TextChanged(object sender, TextChangedEventArgs e) => ClearError();

    private void AddMappingButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.TryAddMapping(
                ServerDirectoryTextBox.Text,
                TargetDirectoryTextBox.Text,
                out TracePathMappingField focusField))
        {
            ShowError(_viewModel.ValidationError ?? string.Empty, ResolveFocusTarget(focusField));
            return;
        }

        ClearError();
        ServerDirectoryTextBox.Clear();
        TargetDirectoryTextBox.Clear();
        ServerDirectoryTextBox.Focus();
    }

    private void RemoveMappingButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.RemoveSelectedMapping())
        {
            ClearError();
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.TrySave(
                ServerDirectoryTextBox.Text,
                TargetDirectoryTextBox.Text,
                out TracePathMappingField focusField))
        {
            ShowError(_viewModel.ValidationError ?? string.Empty, ResolveFocusTarget(focusField));
            return;
        }

        DialogResult = true;
    }

    private Control ResolveFocusTarget(TracePathMappingField field) =>
        field == TracePathMappingField.TargetDirectory
            ? TargetDirectoryTextBox
            : ServerDirectoryTextBox;

    private void ClearError()
    {
        _viewModel.ClearValidationError();
        if (ValidationErrorTextBlock.Visibility == Visibility.Visible)
        {
            ValidationErrorTextBlock.Text = string.Empty;
            ValidationErrorTextBlock.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowError(string message, Control focusTarget)
    {
        ValidationErrorTextBlock.Text = message;
        ValidationErrorTextBlock.Visibility = Visibility.Visible;
        focusTarget.Focus();

        if (focusTarget is TextBox textBox)
        {
            textBox.SelectAll();
        }
    }
}
