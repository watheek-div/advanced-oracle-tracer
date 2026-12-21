using System.Globalization;

namespace OracleTracer.Features.TraceOptions;

public sealed class TraceOptionsDialogViewModel
{
    public TraceOptionsDialogViewModel(global::OracleTracer.TraceOptions currentOptions)
    {
        ResultOptions = (currentOptions ?? new global::OracleTracer.TraceOptions()).Clone();
        CaptureWaits = ResultOptions.CaptureWaits;
        CaptureBindValues = ResultOptions.CaptureBindValues;
        AutoStopMinutesText = ResultOptions.AutoStopMinutes.ToString(CultureInfo.InvariantCulture);
    }

    public bool CaptureWaits { get; set; }
    public bool CaptureBindValues { get; set; }
    public string AutoStopMinutesText { get; set; }
    public string? ValidationError { get; private set; }
    public global::OracleTracer.TraceOptions ResultOptions { get; private set; }

    public void ClearValidationError() => ValidationError = null;

    public bool TrySave(bool captureWaits, bool captureBindValues, string? autoStopMinutesText)
    {
        string raw = (autoStopMinutesText ?? string.Empty).Trim();
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes) ||
            minutes < global::OracleTracer.TraceOptions.MinAutoStopMinutes ||
            minutes > global::OracleTracer.TraceOptions.MaxAutoStopMinutes)
        {
            ValidationError =
                "Enter a whole number between " +
                global::OracleTracer.TraceOptions.MinAutoStopMinutes.ToString(CultureInfo.InvariantCulture) +
                " and " +
                global::OracleTracer.TraceOptions.MaxAutoStopMinutes.ToString(CultureInfo.InvariantCulture) +
                ".";
            return false;
        }

        ValidationError = null;
        CaptureWaits = captureWaits;
        CaptureBindValues = captureBindValues;
        AutoStopMinutesText = minutes.ToString(CultureInfo.InvariantCulture);
        ResultOptions = new global::OracleTracer.TraceOptions
        {
            CaptureWaits = captureWaits,
            CaptureBindValues = captureBindValues,
            AutoStopMinutes = minutes
        };
        return true;
    }
}
