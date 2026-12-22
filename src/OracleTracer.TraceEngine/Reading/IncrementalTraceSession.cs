using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Parsing;

namespace OracleTracer.Reading;

public sealed class TraceParserReadResult
{
    public TraceParserReadResult(TraceReadResult readResult, IReadOnlyList<TraceEvent> events)
    {
        ReadResult = readResult ?? throw new ArgumentNullException(nameof(readResult));
        Events = events ?? Array.Empty<TraceEvent>();
    }

    public TraceReadResult ReadResult { get; }

    public IReadOnlyList<TraceEvent> Events { get; }
}

public sealed class IncrementalTraceSession : IDisposable
{
    private readonly IncrementalTraceReader _reader;
    private readonly TraceParser _parser;

    public IncrementalTraceSession(IncrementalTraceReader reader, TraceParser parser)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
    }

    public IncrementalTraceReader Reader => _reader;

    public TraceParser Parser => _parser;

    public Task<TraceReadResult> CaptureBaselineAsync(CancellationToken cancellationToken = default) =>
        _reader.CaptureBaselineAsync(cancellationToken);

    public async Task<TraceParserReadResult> ReadOnceAsync(CancellationToken cancellationToken = default)
    {
        TraceReadResult result = await _reader.ReadOnceAsync(cancellationToken).ConfigureAwait(false);
        if (!result.HasText)
        {
            return new TraceParserReadResult(result, Array.Empty<TraceEvent>());
        }

        IReadOnlyList<TraceEvent> events = _parser.Feed(result.Text);
        return new TraceParserReadResult(result, events);
    }

    public async Task<TraceParserReadResult> DrainAndFlushAsync(CancellationToken cancellationToken = default)
    {
        var events = new List<TraceEvent>();
        TraceReadResult result = await _reader.DrainAsync(
            chunk =>
            {
                if (chunk.Length > 0)
                {
                    events.AddRange(_parser.Feed(chunk));
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (result.IsFinalized)
        {
            events.AddRange(_parser.Flush());
        }

        return new TraceParserReadResult(result, events.Count == 0 ? Array.Empty<TraceEvent>() : events);
    }

    public void Dispose() => _reader.Dispose();
}
