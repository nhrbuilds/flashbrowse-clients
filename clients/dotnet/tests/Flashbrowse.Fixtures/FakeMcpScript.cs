using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Flashbrowse.Fixtures;

/// <summary>
/// A scripted MCP server, so a case can make the protocol misbehave in exactly
/// one way without any of the fake's normal answers getting in the way.
/// </summary>
/// <remarks>
/// The script is a text file of one directive per line:
/// <list type="bullet">
/// <item><description><c>expect</c> reads one client line and remembers its id and text.</description></item>
/// <item><description><c>capture PATH</c> writes the last line the client sent to PATH.</description></item>
/// <item><description><c>line PAYLOAD</c> writes the payload and a newline, with <c>%ID%</c> replaced by the last request id.</description></item>
/// <item><description><c>emit PAYLOAD</c> writes the payload exactly, without adding a newline.</description></item>
/// <item><description><c>sleep MS</c> waits.</description></item>
/// <item><description><c>close</c> exits, and <c>hang</c> never answers again.</description></item>
/// </list>
/// </remarks>
internal sealed class FakeMcpScript
{
    private readonly string[] _steps;

    private readonly Stream _input = Console.OpenStandardInput();

    private readonly Stream _output = Console.OpenStandardOutput();

    private readonly List<byte> _pending = new();

    private string _lastId = "0";

    private string _lastLine = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="FakeMcpScript"/> class.</summary>
    /// <param name="path">The script's path.</param>
    internal FakeMcpScript(string path)
    {
        _steps = File.ReadAllLines(path)
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToArray();
    }

    /// <summary>Runs the script.</summary>
    /// <returns>The exit code.</returns>
    internal int Run()
    {
        foreach (string step in _steps)
        {
            int space = step.IndexOf(' ', StringComparison.Ordinal);
            string directive = space < 0 ? step : step[..space];
            string payload = space < 0 ? string.Empty : step[(space + 1)..];
            switch (directive)
            {
                case "expect":
                    Expect();
                    break;
                case "line":
                    Write(payload.Replace("%ID%", _lastId, StringComparison.Ordinal) + "\n");
                    break;
                case "emit":
                    Write(Unescape(payload).Replace("%ID%", _lastId, StringComparison.Ordinal));
                    break;
                case "capture":
                    File.WriteAllText(payload, _lastLine);
                    break;
                case "sleep":
                    Thread.Sleep(int.Parse(payload, CultureInfo.InvariantCulture));
                    break;
                case "close":
                    return 0;
                case "hang":
                    Thread.Sleep(Timeout.Infinite);
                    break;
                default:
                    throw new InvalidOperationException($"unknown script directive: {step}");
            }
        }
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    /// <summary>Reads one client line and remembers its request id.</summary>
    private void Expect()
    {
        string line = ReadLine();
        _lastLine = line;
        try
        {
            if (JsonNode.Parse(line) is JsonObject message && message["id"] is JsonNode id)
            {
                _lastId = id.ToJsonString();
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // A malformed request is the client's problem, and the script does
            // not need its id.
        }
    }

    /// <summary>Reads one line from standard input.</summary>
    /// <returns>The line, without its newline.</returns>
    private string ReadLine()
    {
        byte[] buffer = new byte[1];
        while (true)
        {
            while (_pending.Count > 0)
            {
                int index = _pending.IndexOf((byte)'\n');
                if (index < 0)
                {
                    break;
                }
                string line = Encoding.UTF8.GetString(_pending.ToArray(), 0, index);
                _pending.RemoveRange(0, index + 1);
                return line.TrimEnd('\r');
            }
            int read = _input.Read(buffer, 0, 1);
            if (read == 0)
            {
                return string.Empty;
            }
            _pending.Add(buffer[0]);
        }
    }

    /// <summary>Writes bytes and flushes them.</summary>
    /// <param name="text">The text to write.</param>
    private void Write(string text)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);
        _output.Write(payload, 0, payload.Length);
        _output.Flush();
    }

    /// <summary>Turns a script payload's escapes into the bytes they name.</summary>
    /// <param name="payload">The payload as the script wrote it.</param>
    /// <returns>The text to write.</returns>
    private static string Unescape(string payload)
    {
        StringBuilder text = new(payload.Length);
        for (int index = 0; index < payload.Length; index++)
        {
            if (payload[index] != '\\' || index + 1 >= payload.Length)
            {
                text.Append(payload[index]);
                continue;
            }
            index++;
            text.Append(payload[index] switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                '0' => '\0',
                _ => payload[index],
            });
        }
        return text.ToString();
    }
}
