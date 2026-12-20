using System.Runtime.CompilerServices;
using System.Text;

namespace LiuniumAgent.Core;

public sealed record SseEvent(
    string? Id,
    string EventType,
    string Data);

/// <summary>
/// Parses standard W3C Server-Sent Events (SSE) streams with id / event / data lines
/// to support Last-Event-ID / after_seq cursor resumption.
/// </summary>
public static class SseEventParser
{
    public static async IAsyncEnumerable<SseEvent> ParseAsync(
        Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

        string? id = null;
        string? eventType = null;
        var data = new StringBuilder();

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                if (data.Length > 0 || eventType is not null)
                    yield return Flush(ref id, ref eventType, data);
                yield break;
            }

            if (line.Length == 0)
            {
                if (data.Length > 0 || eventType is not null)
                    yield return Flush(ref id, ref eventType, data);
                continue;
            }

            if (line[0] == ':')
                continue; // SSE comment / keepalive

            var colon = line.IndexOf(':');
            var field = colon >= 0 ? line[..colon] : line;
            var value = colon >= 0 ? line[(colon + 1)..] : string.Empty;
            if (value.StartsWith(' ')) value = value[1..];

            switch (field)
            {
                case "id":
                    id = value;
                    break;
                case "event":
                    eventType = value;
                    break;
                case "data":
                    if (data.Length > 0) data.Append('\n');
                    data.Append(value);
                    break;
            }
        }
    }

    private static SseEvent Flush(ref string? id, ref string? eventType, StringBuilder data)
    {
        var ev = new SseEvent(
            Id: id,
            EventType: string.IsNullOrWhiteSpace(eventType) ? "message" : eventType,
            Data: data.ToString());
        id = null;
        eventType = null;
        data.Clear();
        return ev;
    }
}
