using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExileCore.Core;
using SkiaSharp;

namespace ExileCore.App.Services;

internal sealed record ArtworkAsset(string Path, string Revision, Uri Url, string Match);
internal sealed record InventoryArtwork(ArtworkAsset Asset, string LocalPath, int OriginalWidth, int OriginalHeight,
    BitmapSource Bitmap, string CacheMode);

internal sealed class InventoryArtworkService
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxPixels = 2048 * 2048;
    private static readonly Uri ArtRoot = new("https://art.pobredux.com/poe2/");
    private static readonly HttpClient Remote = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly Lazy<ArtworkCatalog> Catalog = new(ReadCatalog);
    private readonly string _root;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _downloads = new(4);
    private readonly ConcurrentDictionary<(string Key, int Generation), Lazy<Task<InventoryArtwork?>>> _inFlight = new();
    private readonly Dictionary<string, InventoryArtwork> _memory = new();
    private readonly object _gate = new();
    private int _generation;
    private DateTime _cacheMinTime;

    internal static InventoryArtworkService Shared { get; } = new();

    internal InventoryArtworkService(string? root = null, HttpClient? http = null)
    {
        _root = root ?? Path.Combine(AppPaths.CacheDir, "item-artwork", "inventory-full-v1");
        _http = http ?? Remote;
    }

    internal static ArtworkAsset? FindAsset(string name, string baseType, string rarity)
    {
        var catalog = Catalog.Value;
        var normalizedName = Normalize(name);
        var isUnique = rarity.ToUpperInvariant() is "UNIQUE" or "УНИКАЛЬНЫЙ" or "RELIC";
        string? path = null;
        var match = "база";
        if (isUnique)
        {
            catalog.Uniques.TryGetValue(normalizedName, out path);
            // A unique with its own art may look different from the default base.
            if (path is null) return null;
            match = "уникальный предмет";
        }
        else
        {
            catalog.Bases.TryGetValue(Normalize(baseType), out path);
            if (path is null && (rarity.ToUpperInvariant() is "MAGIC" or "ВОЛШЕБНЫЙ"))
            {
                var words = normalizedName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                for (var count = words.Length; count > 0 && path is null; count--)
                    for (var start = 0; start + count <= words.Length && path is null; start++)
                        catalog.Bases.TryGetValue(string.Join(" ", words, start, count), out path);
            }
        }
        if (path is null || !catalog.Files.TryGetValue(path, out var hash)) return null;
        var url = new Uri(ArtRoot, string.Join("/", path.Split('/').Select(Uri.EscapeDataString)) +
            "?v=" + Uri.EscapeDataString(hash));
        return new(path, $"{catalog.Version}/{hash}", url, match);
    }

    internal async Task<InventoryArtwork?> GetAsync(ArtworkAsset asset, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(asset.Path + "\n" + asset.Revision)));
        int generation;
        DateTime cacheMinTime;
        lock (_gate)
        {
            if (_memory.TryGetValue(key, out var cached)) return cached with { CacheMode = "память" };
            generation = _generation;
            cacheMinTime = _cacheMinTime;
        }
        var request = (key, generation);
        var task = _inFlight.GetOrAdd(request, _ => new(() => Task.Run(LoadTrackedAsync))).Value;
        return await task.WaitAsync(token).ConfigureAwait(false);

        async Task<InventoryArtwork?> LoadTrackedAsync()
        {
            try { return await LoadAsync(asset, key, generation, cacheMinTime).ConfigureAwait(false); }
            finally { _inFlight.TryRemove(request, out _); }
        }
    }

    internal void Refresh()
    {
        lock (_gate)
        {
            _generation++;
            _cacheMinTime = DateTime.UtcNow;
            _memory.Clear();
        }
    }

    private async Task<InventoryArtwork?> LoadAsync(ArtworkAsset asset, string key, int generation, DateTime cacheMinTime)
    {
        await _downloads.WaitAsync().ConfigureAwait(false);
        InventoryArtwork? disk = null;
        try
        {
            var path = Path.Combine(_root, key + ".webp");
            if (File.Exists(path) && new FileInfo(path).Length <= MaxBytes)
            {
                var data = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                disk = Decode(asset, path, data, "диск");
                if (disk is not null && File.GetLastWriteTimeUtc(path) >= cacheMinTime)
                    return Remember(key, generation, disk);
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await _http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes) return UseDisk();
            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var dataStream = new MemoryStream();
            var buffer = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) != 0)
            {
                if (dataStream.Length + read > MaxBytes) return UseDisk();
                dataStream.Write(buffer, 0, read);
            }
            var bytes = dataStream.ToArray();
            var artwork = Decode(asset, path, bytes, "CDN");
            if (artwork is null) return UseDisk();
            try
            {
                Directory.CreateDirectory(_root);
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllBytesAsync(temporary, bytes).ConfigureAwait(false);
                    File.Move(temporary, path, overwrite: true);
                }
                finally { File.Delete(temporary); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                artwork = artwork with { LocalPath = "" };
            }
            return Remember(key, generation, artwork);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or
                                   OperationCanceledException or TypeInitializationException)
        {
            AppPaths.Log("equipment artwork: " + ex.GetType().Name);
            return UseDisk();
        }
        finally { _downloads.Release(); }

        InventoryArtwork? UseDisk() => disk is null ? null : Remember(key, generation, disk);
    }

    private InventoryArtwork Remember(string key, int generation, InventoryArtwork value)
    {
        lock (_gate)
        {
            if (generation != _generation) return value;
            if (_memory.Count >= 48) _memory.Remove(_memory.Keys.First());
            _memory[key] = value;
        }
        return value;
    }

    private static InventoryArtwork? Decode(ArtworkAsset asset, string path, byte[] bytes, string mode)
    {
        using var encoded = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(encoded);
        if (codec is null) return null;
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaxPixels) return null;
        using var colorSpace = SKColorSpace.CreateSrgb();
        using var decoded = SKBitmap.Decode(codec, new SKImageInfo(info.Width, info.Height,
            SKColorType.Bgra8888, SKAlphaType.Premul, colorSpace));
        if (decoded is null) return null;
        var pixels = new byte[checked(decoded.RowBytes * decoded.Height)];
        Marshal.Copy(decoded.GetPixels(), pixels, 0, pixels.Length);
        var bitmap = BitmapSource.Create(decoded.Width, decoded.Height, 96, 96,
            PixelFormats.Pbgra32, null, pixels, decoded.RowBytes);
        var cropped = CropAlpha(bitmap, pixels, decoded.RowBytes);
        return cropped is null ? null : new(asset, path, info.Width, info.Height, cropped, mode);
    }

    internal static BitmapSource? CropAlpha(BitmapSource bitmap)
    {
        var source = bitmap.Format == PixelFormats.Pbgra32
            ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
        var stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        return CropAlpha(source, pixels, stride);
    }

    private static BitmapSource? CropAlpha(BitmapSource source, byte[] pixels, int stride)
    {
        var (left, top, right, bottom) = (source.PixelWidth, source.PixelHeight, -1, -1);
        for (var y = 0; y < source.PixelHeight; y++)
        for (var x = 0; x < source.PixelWidth; x++)
        {
            if (pixels[y * stride + x * 4 + 3] == 0) continue;
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
        if (right < left) return null;
        var cropped = new CroppedBitmap(source, new Int32Rect(left, top, right - left + 1, bottom - top + 1));
        cropped.Freeze();
        return cropped;
    }

    private static string Normalize(string? name) => (name ?? "").Trim().Replace('’', '\'').ToLowerInvariant();

    private static ArtworkCatalog ReadCatalog()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("ExileCore.App.Assets.equipment-artwork-catalog.json")
            ?? throw new FileNotFoundException("Equipment artwork catalog");
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        return new(root.GetProperty("version").GetString()!, Read("bases"), Read("uniques"), Read("files"));
        Dictionary<string, string> Read(string key)
        {
            var dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in root.GetProperty(key).EnumerateObject())
                if (entry.Value.GetString() is { } value)
                    dictionary.TryAdd(key == "files" ? entry.Name : Normalize(entry.Name), value);
            return dictionary;
        }
    }

    private sealed record ArtworkCatalog(string Version, Dictionary<string, string> Bases,
        Dictionary<string, string> Uniques, Dictionary<string, string> Files);
}
