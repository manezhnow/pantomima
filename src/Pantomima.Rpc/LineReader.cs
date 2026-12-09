namespace Pantomima.Rpc;

/// Reads newline-delimited byte lines from a stream, without decoding them: bad UTF-8 is the
/// protocol layer's to report, not the reader's to crash on.
internal sealed class LineReader(Stream input, int maxLineBytes = 64 * 1024 * 1024)
{
    private readonly byte[] _buffer = new byte[64 * 1024];
    private int _start;
    private int _end;

    /// The next line without its '\n' (and a trailing '\r'), or null at end of input. A line longer
    /// than the limit is returned cut, and parses as invalid JSON.
    public byte[]? ReadLine()
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (_start == _end)
            {
                _start = 0;
                _end = input.Read(_buffer, 0, _buffer.Length);
                if (_end == 0) return line.Length > 0 ? Trim(line.ToArray()) : null;
            }
            var nl = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            var stop = nl >= 0 ? nl : _end;
            if (line.Length < maxLineBytes) line.Write(_buffer, _start, Math.Min(stop - _start, maxLineBytes - (int)line.Length));
            _start = nl >= 0 ? nl + 1 : _end;
            if (nl >= 0) return Trim(line.ToArray());
        }
    }

    private static byte[] Trim(byte[] line) => line.Length > 0 && line[^1] == '\r' ? line[..^1] : line;
}
