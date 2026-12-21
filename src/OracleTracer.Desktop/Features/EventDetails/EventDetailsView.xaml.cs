using System;
using System.Windows;
using System.Windows.Controls;

namespace OracleTracer.Features.EventDetails;

public partial class EventDetailsView : UserControl
{
    public event EventHandler? CopyRequested;

    public EventDetailsView()
    {
        InitializeComponent();
    }

    private void CopyEventButton_Click(object sender, RoutedEventArgs e) =>
        CopyRequested?.Invoke(this, EventArgs.Empty);
}
