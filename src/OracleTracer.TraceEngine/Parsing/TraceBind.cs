namespace OracleTracer.Parsing;

public enum TraceBindValueState
{
    Missing,
    Null,
    Empty,
    Value
}

public sealed class TraceBind
{
    internal TraceBind(
        int position,
        string? name,
        string? oracleType,
        int? oracleTypeCode,
        string? value,
        string rawText,
        bool isNull,
        bool isMissing,
        bool isEmpty,
        bool isTruncated,
        TraceBindValueState valueState)
    {
        Position = position;
        Name = name;
        OracleType = oracleType;
        OracleTypeCode = oracleTypeCode;
        Value = value;
        RawText = rawText;
        IsNull = isNull;
        IsMissing = isMissing;
        IsEmpty = isEmpty;
        IsTruncated = isTruncated;
        ValueState = valueState;
    }

    public int Position { get; }

    public int Index => Position;

    public string? Name { get; }

    public string? OracleType { get; }

    public string? Type => OracleType;

    public int? OracleTypeCode { get; }

    public int? TypeCode => OracleTypeCode;

    public string? Value { get; }

    public string RawText { get; }

    public string RawRecord => RawText;

    public bool IsNull { get; }

    public bool IsMissing { get; }

    public bool IsEmpty { get; }

    public bool IsTruncated { get; }

    public bool HasValue => !IsNull && !IsMissing;

    public TraceBindValueState ValueState { get; }

    public TraceBindValueState State => ValueState;

    public TraceBindValueState ValueKind => ValueState;
}
