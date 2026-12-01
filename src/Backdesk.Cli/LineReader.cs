using System.Text;

namespace Backdesk.Cli;

/// <summary>Reads UTF-8 lines from a stream and refuses any line longer than a byte cap. Also linked into the desktop tests.</summary>
internal sealed class LineReader(Stream stream, int maxBytes)
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly byte[] _buffer = new byte[4096];
    private int _pos;
    private int _len;

    /// <summary>The next line without its terminator, or null at end of stream. Throws InvalidDataException past the cap.</summary>
    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (_pos == _len)
            {
                _len = await stream.ReadAsync(_buffer, ct);
                _pos = 0;
                if (_len == 0)
                {
                    return line.Length > 0 ? Decode(line) : null;
                }
            }

            var nl = Array.IndexOf(_buffer, (byte)'\n', _pos, _len - _pos);
            var end = nl < 0 ? _len : nl;
            if (line.Length + end - _pos > maxBytes)
            {
                throw new InvalidDataException($"Request line exceeds {maxBytes} bytes.");
            }

            line.Write(_buffer, _pos, end - _pos);
            _pos = nl < 0 ? _len : nl + 1;
            if (nl >= 0)
            {
                return Decode(line);
            }
        }
    }

    private static string Decode(MemoryStream line) => Utf8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
}
