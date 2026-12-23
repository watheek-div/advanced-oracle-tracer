using System.Globalization;

namespace OracleTracer.Features.TraceOptions;

public sealed class TraceOptionsDialogViewModel
{
    public const string SensitiveBindsWarningText =
        "Warning: Bind values may contain sensitive data (passwords, tokens, personal or financial values) written to the server trace file. Leave off unless needed.";

    public const string ClientTimerLimitationText =
        "The time limit runs only in this desktop client and does not survive a client crash, forced exit, sleep, or connection loss.";

    public TraceOptionsDialogViewModel(global::OracleTracer.TraceOptions currentOptions)
    {
        ResultOptions = (currentOptions ?? new global::OracleTracer.TraceOptions()).Clone();
        CaptureWaits = ResultOptions.CaptureWaits;
        CaptureBindValues = ResultOptions.CaptureBindValues;
        EnableTimeLimit = ResultOptions.EnableTimeLimit;
        AutoStopMinutesText = ResultOptions.AutoStopMinutes.ToString(CultureInfo.InvariantCulture);
    }

    public bool CaptureWaits { get; set; }
    public bool CaptureBindValues { get; set; }
    public bool EnableTimeLimit { get; set; }
    public string AutoStopMinutesText { get; set; }
    public string? ValidationError { get; private set; }
    public global::OracleTracer.TraceOptions ResultOptions { get; private set; }

    public void ClearValidationError() => ValidationError = null;

    public bool TrySave(bool captureWaits, bool captureBindValues, bool enableTimeLimit, string? autoStopMinutesText)
    {
        string raw = (autoStopMinutesText ?? string.Empty).Trim();
        int minutes = ResultOptions.AutoStopMinutes;

        if (enableTimeLimit)
        {
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes) ||
                minutes < global::OracleTracer.TraceOptions.MinAutoStopMinutes ||
                minutes > global::OracleTracer.TraceOptions.MaxAutoStopMinutes)
            {
                ValidationError =
                    "Enter a positive whole number between " +
                    global::OracleTracer.TraceOptions.MinAutoStopMinutes.ToString(CultureInfo.InvariantCulture) +
                    " and " +
                    global::OracleTracer.TraceOptions.MaxAutoStopMinutes.ToString(CultureInfo.InvariantCulture) +
                    ".";
                return false;
            }
        }
        else if (raw.Length > 0 &&
                 int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedOptional) &&
                 parsedOptional >= global::OracleTracer.TraceOptions.MinAutoStopMinutes &&
                 parsedOptional <= global::OracleTracer.TraceOptions.MaxAutoStopMinutes)
        {
            minutes = parsedOptional;
        }
        else if (minutes < global::OracleTracer.TraceOptions.MinAutoStopMinutes ||
                 minutes > global::OracleTracer.TraceOptions.MaxAutoStopMinutes)
        {
            minutes = 5;
        }

        ValidationError = null;
        CaptureWaits = captureWaits;
        CaptureBindValues = captureBindValues;
        EnableTimeLimit = enableTimeLimit;
        AutoStopMinutesText = minutes.ToString(CultureInfo.InvariantCulture);
        ResultOptions = new global::OracleTracer.TraceOptions
        {
            CaptureWaits = captureWaits,
            CaptureBindValues = captureBindValues,
            EnableTimeLimit = enableTimeLimit,
            AutoStopMinutes = minutes
        };
        return true;
    }
}
