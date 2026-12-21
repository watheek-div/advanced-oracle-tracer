using System.Globalization;

namespace OracleTracer.Features.Shared;

internal static class ByteSizeFormatter
{
    public static string Format(long bytes)
    {
        if (bytes < 0)
        {
            return "0 B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024.0)
        {
            return kb.ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        }

        double mb = kb / 1024.0;
        return mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
    }
}
