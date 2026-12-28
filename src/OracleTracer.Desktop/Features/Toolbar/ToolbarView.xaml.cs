using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OracleTracer.Tracing;

namespace OracleTracer.Features.Toolbar;

public partial class ToolbarView : UserControl
{
    private const double DividerFootprint = 21.0; // 1 DIP divider + 10 DIP left + 10 DIP right margin
    private const double SingleRowStatusGap = 12.0;
    private const double MinSingleRowStatusWidth = 180.0;
    private const double MinStatusTextMaxWidth = 36.0;
    private const double MinConnectionStatusWithFullVersion = 96.0;
    private const double RoundingSafetyDip = 8.0;

    private static readonly Size InfiniteSize = new(double.PositiveInfinity, double.PositiveInfinity);
    private static readonly Thickness ZeroMargin = new(0);
    private static readonly Thickness StackedGroupMargin = new(0, 2, 0, 0);
    private static readonly Thickness SingleRowStatusMargin = new(12, 2, 0, 2);
    private static readonly Thickness StackedStatusMargin = new(0, 10, 0, 1);

    public event EventHandler? ConnectRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? StartTraceRequested;
    public event EventHandler? StopTraceRequested;
    public event EventHandler? TraceOptionsRequested;
    public event EventHandler? OpenTraceFileRequested;
    public event EventHandler<TraceExportKind>? ExportRequested;

    public ToolbarView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SyncExportMenuDataContext();
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e) =>
        ConnectRequested?.Invoke(this, EventArgs.Empty);

    private void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void StartTraceButton_Click(object sender, RoutedEventArgs e) =>
        StartTraceRequested?.Invoke(this, EventArgs.Empty);

    private void StopTraceButton_Click(object sender, RoutedEventArgs e) =>
        StopTraceRequested?.Invoke(this, EventArgs.Empty);

    private void TraceOptionsButton_Click(object sender, RoutedEventArgs e) =>
        TraceOptionsRequested?.Invoke(this, EventArgs.Empty);

    private void OpenTraceFileButton_Click(object sender, RoutedEventArgs e) =>
        OpenTraceFileRequested?.Invoke(this, EventArgs.Empty);

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        SyncExportMenuDataContext();
        if (ExportButton.ContextMenu is null)
        {
            return;
        }

        ExportButton.ContextMenu.PlacementTarget = ExportButton;
        ExportButton.ContextMenu.Placement = PlacementMode.Bottom;
        ExportButton.ContextMenu.IsOpen = true;
    }

    private void ExportRawTraceMenuItem_Click(object sender, RoutedEventArgs e) =>
        ExportRequested?.Invoke(this, TraceExportKind.RawTrace);

    private void ExportCsvMenuItem_Click(object sender, RoutedEventArgs e) =>
        ExportRequested?.Invoke(this, TraceExportKind.CsvEvents);

    private void ExportSqlMenuItem_Click(object sender, RoutedEventArgs e) =>
        ExportRequested?.Invoke(this, TraceExportKind.SqlStatements);

    protected override Size MeasureOverride(Size constraint)
    {
        UpdateResponsiveLayout(constraint.Width);
        return base.MeasureOverride(constraint);
    }

    private void UpdateResponsiveLayout(double availableWidth)
    {
        double horizontalChrome =
            ToolbarBorder.Padding.Left +
            ToolbarBorder.Padding.Right +
            ToolbarBorder.BorderThickness.Left +
            ToolbarBorder.BorderThickness.Right;
        double innerWidth = double.IsInfinity(availableWidth) || double.IsNaN(availableWidth)
            ? double.PositiveInfinity
            : Math.Max(0, availableWidth - horizontalChrome);

        ConnectionGroupButtons.Measure(InfiniteSize);
        TracingGroupButtons.Measure(InfiniteSize);
        FileExportGroupButtons.Measure(InfiniteSize);

        double g1 = ConnectionGroupButtons.DesiredSize.Width;
        double g2 = TracingGroupButtons.DesiredSize.Width;
        double g3 = FileExportGroupButtons.DesiredSize.Width;
        double singleLineActionsWidth = g1 + DividerFootprint + g2 + DividerFootprint + g3;

        bool hasVersion = !string.IsNullOrEmpty(ServerVersionTextBlock.Text) &&
                          ServerVersionTextBlock.Visibility != Visibility.Collapsed;
        double versionWidth = hasVersion ? MeasureTextBlockWidth(ServerVersionTextBlock) : 0;
        double separatorWidth = hasVersion ? MeasureTextBlockWidth(ServerVersionSeparatorTextBlock) : 0;
        double statusTextWidth = MeasureTextBlockWidth(ConnectionStatusTextBlock);
        double fullStatusWidth = versionWidth + separatorWidth + statusTextWidth;

        bool useSingleRow;
        double actionsWidth;
        double statusBudget;

        if (double.IsInfinity(innerWidth))
        {
            useSingleRow = true;
            actionsWidth = double.PositiveInfinity;
            statusBudget = double.PositiveInfinity;
        }
        else
        {
            double remainingForStatus = innerWidth - singleLineActionsWidth - SingleRowStatusGap - RoundingSafetyDip;
            if (remainingForStatus >= fullStatusWidth || remainingForStatus >= MinSingleRowStatusWidth)
            {
                useSingleRow = true;
                statusBudget = Math.Max(0, remainingForStatus);
                actionsWidth = Math.Max(0, innerWidth - Math.Min(fullStatusWidth, statusBudget) - SingleRowStatusGap);
            }
            else
            {
                useSingleRow = false;
                actionsWidth = innerWidth;
                statusBudget = innerWidth;
            }
        }

        if (useSingleRow)
        {
            SetGridColumnSpanIfChanged(ActionsPanel, 1);
            SetGridRowIfChanged(StatusPanel, 0);
            SetGridColumnIfChanged(StatusPanel, 1);
            SetGridColumnSpanIfChanged(StatusPanel, 1);
            SetMarginIfChanged(StatusPanel, SingleRowStatusMargin);
            SetVisibilityIfChanged(StatusRowSeparator, Visibility.Collapsed);
        }
        else
        {
            SetGridColumnSpanIfChanged(ActionsPanel, 2);
            SetGridRowIfChanged(StatusPanel, 1);
            SetGridColumnIfChanged(StatusPanel, 0);
            SetGridColumnSpanIfChanged(StatusPanel, 2);
            SetMarginIfChanged(StatusPanel, StackedStatusMargin);
            SetVisibilityIfChanged(StatusRowSeparator, Visibility.Visible);
        }

        bool group2WithGroup1;
        bool group3WithPrevious;
        if (double.IsInfinity(actionsWidth))
        {
            group2WithGroup1 = true;
            group3WithPrevious = true;
        }
        else
        {
            group2WithGroup1 = g1 + DividerFootprint + g2 + RoundingSafetyDip <= actionsWidth;
            double rowWidthBeforeFileGroup = group2WithGroup1
                ? g1 + DividerFootprint + g2
                : g2;
            group3WithPrevious = rowWidthBeforeFileGroup + DividerFootprint + g3 + RoundingSafetyDip <= actionsWidth;
        }

        if (group2WithGroup1 && group3WithPrevious)
        {
            // All three groups on row 0 with both dividers.
            PlaceGroup(ConnectionGroupButtons, row: 0, column: 0, columnSpan: 1, ZeroMargin);
            PlaceGroup(TracingGroup, row: 0, column: 1, columnSpan: 1, ZeroMargin);
            PlaceGroup(FileExportGroup, row: 0, column: 2, columnSpan: 1, ZeroMargin);
            SetVisibilityIfChanged(TracingDivider, Visibility.Visible);
            SetVisibilityIfChanged(FileExportDivider, Visibility.Visible);
        }
        else if (group2WithGroup1)
        {
            // Groups 1 & 2 on row 0; group 3 cleanly on row 1 with no orphan divider.
            PlaceGroup(ConnectionGroupButtons, row: 0, column: 0, columnSpan: 1, ZeroMargin);
            PlaceGroup(TracingGroup, row: 0, column: 1, columnSpan: 2, ZeroMargin);
            PlaceGroup(FileExportGroup, row: 1, column: 0, columnSpan: 3, StackedGroupMargin);
            SetVisibilityIfChanged(TracingDivider, Visibility.Visible);
            SetVisibilityIfChanged(FileExportDivider, Visibility.Collapsed);
        }
        else if (group3WithPrevious)
        {
            // Group 1 on row 0; groups 2 & 3 on row 1 with divider between them.
            PlaceGroup(ConnectionGroupButtons, row: 0, column: 0, columnSpan: 3, ZeroMargin);
            PlaceGroup(TracingGroup, row: 1, column: 0, columnSpan: 1, StackedGroupMargin);
            PlaceGroup(FileExportGroup, row: 1, column: 1, columnSpan: 2, StackedGroupMargin);
            SetVisibilityIfChanged(TracingDivider, Visibility.Collapsed);
            SetVisibilityIfChanged(FileExportDivider, Visibility.Visible);
        }
        else
        {
            // Each group on its own row with no dividers.
            PlaceGroup(ConnectionGroupButtons, row: 0, column: 0, columnSpan: 3, ZeroMargin);
            PlaceGroup(TracingGroup, row: 1, column: 0, columnSpan: 3, StackedGroupMargin);
            PlaceGroup(FileExportGroup, row: 2, column: 0, columnSpan: 3, StackedGroupMargin);
            SetVisibilityIfChanged(TracingDivider, Visibility.Collapsed);
            SetVisibilityIfChanged(FileExportDivider, Visibility.Collapsed);
        }

        ApplyStatusMaxWidths(statusBudget, hasVersion, versionWidth, separatorWidth, fullStatusWidth);
    }

    private static void PlaceGroup(FrameworkElement group, int row, int column, int columnSpan, Thickness margin)
    {
        SetGridRowIfChanged(group, row);
        SetGridColumnIfChanged(group, column);
        SetGridColumnSpanIfChanged(group, columnSpan);
        SetMarginIfChanged(group, margin);
    }

    private void ApplyStatusMaxWidths(
        double statusBudget,
        bool hasVersion,
        double versionWidth,
        double separatorWidth,
        double fullStatusWidth)
    {
        if (double.IsInfinity(statusBudget) || fullStatusWidth <= statusBudget)
        {
            SetMaxWidthIfChanged(ServerVersionTextBlock, double.PositiveInfinity);
            SetMaxWidthIfChanged(ConnectionStatusTextBlock, double.PositiveInfinity);
            return;
        }

        if (!hasVersion)
        {
            SetMaxWidthIfChanged(ServerVersionTextBlock, double.PositiveInfinity);
            SetMaxWidthIfChanged(ConnectionStatusTextBlock, Math.Max(MinStatusTextMaxWidth, statusBudget));
            return;
        }

        double availableForText = Math.Max(0, statusBudget - separatorWidth);
        if (versionWidth + MinConnectionStatusWithFullVersion <= availableForText)
        {
            SetMaxWidthIfChanged(ServerVersionTextBlock, double.PositiveInfinity);
            SetMaxWidthIfChanged(ConnectionStatusTextBlock, Math.Max(MinStatusTextMaxWidth, availableForText - versionWidth));
            return;
        }

        double versionMax = Math.Min(versionWidth, Math.Max(MinStatusTextMaxWidth, availableForText * 0.4));
        double statusMax = Math.Max(MinStatusTextMaxWidth, availableForText - versionMax);
        SetMaxWidthIfChanged(ServerVersionTextBlock, versionMax);
        SetMaxWidthIfChanged(ConnectionStatusTextBlock, statusMax);
    }

    private static double MeasureTextBlockWidth(TextBlock textBlock)
    {
        string text = textBlock.Text ?? string.Empty;
        double marginWidth = textBlock.Margin.Left + textBlock.Margin.Right;
        if (text.Length == 0)
        {
            return marginWidth;
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(textBlock).PixelsPerDip;
        var typeface = new Typeface(
            textBlock.FontFamily,
            textBlock.FontStyle,
            textBlock.FontWeight,
            textBlock.FontStretch);
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            textBlock.FontSize,
            Brushes.Black,
            pixelsPerDip);
        return Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + 4.0 + marginWidth;
    }

    private static void SetGridRowIfChanged(UIElement element, int row)
    {
        if (Grid.GetRow(element) != row)
        {
            Grid.SetRow(element, row);
        }
    }

    private static void SetGridColumnIfChanged(UIElement element, int column)
    {
        if (Grid.GetColumn(element) != column)
        {
            Grid.SetColumn(element, column);
        }
    }

    private static void SetGridColumnSpanIfChanged(UIElement element, int span)
    {
        if (Grid.GetColumnSpan(element) != span)
        {
            Grid.SetColumnSpan(element, span);
        }
    }

    private static void SetVisibilityIfChanged(UIElement element, Visibility visibility)
    {
        if (element.Visibility != visibility)
        {
            element.Visibility = visibility;
        }
    }

    private static void SetMarginIfChanged(FrameworkElement element, Thickness margin)
    {
        if (element.Margin != margin)
        {
            element.Margin = margin;
        }
    }

    private static void SetMaxWidthIfChanged(FrameworkElement element, double maxWidth)
    {
        bool bothInfinity = double.IsPositiveInfinity(element.MaxWidth) && double.IsPositiveInfinity(maxWidth);
        if (!bothInfinity && Math.Abs(element.MaxWidth - maxWidth) > 0.5)
        {
            element.MaxWidth = maxWidth;
        }
    }

    private void SyncExportMenuDataContext()
    {
        if (ExportButton.ContextMenu is not null)
        {
            ExportButton.ContextMenu.DataContext = DataContext;
        }
    }
}
