namespace OracleTracer.Parsing;

public enum TraceEventKind
{
    Unknown,
    ParsingInCursor,
    EndOfStmt,
    Parse,
    Exec,
    Fetch,
    Wait,
    Error,
    Stat,
    Close,
    Xctend
}
