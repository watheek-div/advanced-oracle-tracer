using System.Threading;

namespace OracleTracer.Paths;

public interface ITraceFileProbe
{
    TraceFileProbeResult ProbeReadOnly(string resolvedPath, CancellationToken cancellationToken);
}
