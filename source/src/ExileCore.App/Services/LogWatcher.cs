using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using ExileCore.Core;

namespace ExileCore.App.Services;

public sealed class TradeWhisper
{
    public string Name { get; set; } = "";
    public string Message { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string Price { get; set; } = "";
    public string League { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    public bool IsTrade { get; set; }
    public string TimeLabel => Time.ToString("HH:mm");
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.TrimStart('<').FirstOrDefault().ToString().ToUpperInvariant();
    public string Summary => IsTrade && !string.IsNullOrWhiteSpace(ItemName)
        ? $"{ItemName}  ·  {Price}"
        : Message;
}

public sealed class LogWatcher : IDisposable
{
    // Only the first bracket group of a line (written by the game) may precede "@From".
    private static readonly Regex WhisperHeader = new(
        @"^(?:[^\[\]]*\[[A-Z]+ Client \d+\] )?@From ", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly System.Threading.Timer _timer;
    private readonly object _lock = new();
    private string? _path;
    private long _position;
    private string _partial = "";
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly byte[] _bytes = new byte[64 * 1024];
    private readonly char[] _chars = new char[Encoding.UTF8.GetMaxCharCount(64 * 1024)];
    private DateTime? _creationTime;
    private bool _accessErrorReported;
    private bool _disposed;

    public event Action<TradeWhisper>? Whisper;
    public event Action<string>? Error;

    public string? Path => _path;
    public bool IsRunning { get; private set; }

    public LogWatcher()
    {
        _timer = new System.Threading.Timer(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start(string? path)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _path = path;
            ResetReadState();
            _creationTime = null;
            _accessErrorReported = false;
            IsRunning = !string.IsNullOrWhiteSpace(path);
            if (IsRunning)
            {
                try
                {
                    var file = new FileInfo(path!);
                    _position = file.Length;
                    _creationTime = file.CreationTimeUtc;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    ResetReadState();
                }
            }
            _timer.Change(IsRunning ? 500 : Timeout.Infinite, 500);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (_disposed) return;
            IsRunning = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void Poll()
    {
        if (!Monitor.TryEnter(_lock)) return;
        try
        {
            var path = _path;
            if (!IsRunning || string.IsNullOrWhiteSpace(path)) return;

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var created = File.GetCreationTimeUtc(stream.SafeFileHandle);
            if (stream.Length < _position || _creationTime != created)
                ResetReadState();
            _creationTime = created;
            _accessErrorReported = false;
            stream.Position = _position;
            var read = stream.Read(_bytes);
            if (read == 0) return;
            _position = stream.Position;
            var chars = _decoder.GetChars(_bytes, 0, read, _chars, 0, flush: false);
            ProcessChunk(new string(_chars, 0, chars));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            ResetReadState();
            _creationTime = null;
        }
        catch (IOException)
        {
            // Client.txt is being rotated or written to; try again next tick.
        }
        catch (UnauthorizedAccessException ex)
        {
            if (!_accessErrorReported)
            {
                _accessErrorReported = true;
                Error?.Invoke("Нет доступа к Client.txt: " + ex.Message);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            Stop();
            Error?.Invoke("Некорректный путь к Client.txt: " + ex.Message);
        }
        catch (Exception ex)
        {
            AppPaths.Log("log watcher: " + ex);
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }

    private void ResetReadState()
    {
        _position = 0;
        _partial = "";
        _decoder.Reset();
    }

    private void ProcessChunk(string chunk)
    {
        var text = _partial + chunk;
        var lines = text.Split('\n');
        _partial = lines.LastOrDefault() ?? "";
        if (_partial.Length > 64_000) _partial = "";
        foreach (var raw in lines.Take(lines.Length - 1))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var header = WhisperHeader.Match(line);
            if (!header.Success) continue;
            var payload = line[header.Length..];
            var colon = payload.IndexOf(':');
            if (colon <= 0) continue;
            var name = payload[..colon].Trim();
            var message = payload[(colon + 1)..].Trim();
            if (name.Length == 0 || message.Length == 0) continue;
            name = Regex.Replace(name, @"^<[^>]+>\s*", "").Trim();
            var whisper = new TradeWhisper
            {
                Name = name,
                Message = message,
                IsTrade = IsTradeMessage(message),
                Time = DateTime.Now
            };
            ParseTrade(message, whisper);
            Whisper?.Invoke(whisper);
        }
    }

    private static bool IsTradeMessage(string message)
    {
        var lower = message.ToLowerInvariant();
        return lower.Contains("would like to buy") || lower.Contains("i want to buy") ||
               lower.Contains("offer") || lower.Contains("trade") || lower.Contains("buy your") ||
               lower.Contains("хочу купить") || lower.Contains("куплю") || lower.Contains("обмен");
    }

    private static void ParseTrade(string message, TradeWhisper whisper)
    {
        var m = Regex.Match(message,
            @"I would like to buy your (?<item>.+?) listed for (?<price>.+?) in (?<league>.+?)(?:\s*\(stash tab|\s*$)",
            RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            m = Regex.Match(message,
                @"(?:buy|buying)\s+(?:your\s+)?(?<item>.+?)\s+for\s+(?<price>.+?)(?:\s+in\s+(?<league>.+?))?(?:\s*\(|$)",
                RegexOptions.IgnoreCase);
        }
        if (!m.Success) return;
        whisper.IsTrade = true;
        whisper.ItemName = m.Groups["item"].Value.Trim();
        whisper.Price = m.Groups["price"].Value.Trim();
        whisper.League = m.Groups["league"].Success ? m.Groups["league"].Value.Trim() : "";
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            IsRunning = false;
            _disposed = true;
            _timer.Dispose();
        }
    }
}

