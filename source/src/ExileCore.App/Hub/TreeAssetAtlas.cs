using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public readonly record struct TreeSprite(int X, int Y, int W, int H);

public sealed class TreeAtlasImage
{
    public BitmapImage Image { get; init; } = null!;
    public Dictionary<string, TreeSprite> Frames { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public double AtlasScale { get; init; } = 1.0;
    private readonly Dictionary<(TreeSprite Frame, double Opacity, double ClipRadius), BitmapSource> _sprites = new();
    private byte[]? _atlasPixels;

    public BitmapSource Sprite(TreeSprite frame, double opacity = 1, double clipRadius = 0)
    {
        var key = (frame, opacity, clipRadius);
        if (_sprites.TryGetValue(key, out var cached)) return cached;
        var atlasStride = Image.PixelWidth * 4;
        if (_atlasPixels is null)
        {
            var source = new FormatConvertedBitmap(Image, PixelFormats.Pbgra32, null, 0);
            _atlasPixels = new byte[atlasStride * Image.PixelHeight];
            source.CopyPixels(_atlasPixels, atlasStride, 0);
        }
        var stride = frame.W * 4;
        var pixels = new byte[stride * frame.H];
        for (var y = 0; y < frame.H; y++)
            Buffer.BlockCopy(_atlasPixels, (frame.Y + y) * atlasStride + frame.X * 4, pixels, y * stride, stride);
        if (clipRadius > 0 || opacity < 1)
        {
            for (var y = 0; y < frame.H; y++)
            {
                for (var x = 0; x < frame.W; x++)
                {
                    var alpha = opacity;
                    if (clipRadius > 0)
                    {
                        var dx = (x + 0.5) / frame.W - 0.5;
                        var dy = (y + 0.5) / frame.H - 0.5;
                        var distance = Math.Sqrt(dx * dx + dy * dy);
                        alpha *= Math.Clamp((clipRadius - distance) * Math.Min(frame.W, frame.H) + 0.5, 0, 1);
                    }
                    var offset = y * stride + x * 4;
                    for (var channel = 0; channel < 4; channel++)
                        pixels[offset + channel] = (byte)Math.Round(pixels[offset + channel] * alpha);
                }
            }
        }
        var sprite = BitmapSource.Create(frame.W, frame.H, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        sprite.Freeze();
        _sprites[key] = sprite;
        return sprite;
    }
}

public sealed class TreeAssetAtlas
{
    private static TreeAssetAtlas? _instance;
    private readonly Dictionary<string, TreeAtlasImage?> _portraits = new(StringComparer.OrdinalIgnoreCase);

    public TreeAtlasImage? Skills { get; private set; }
    public TreeAtlasImage? Frames { get; private set; }

    public static string Root => Path.Combine(AppContext.BaseDirectory, "hub", "site", "tree");

    public static TreeAssetAtlas? Instance => _instance;

    public static TreeAssetAtlas Load()
    {
        if (_instance is not null) return _instance;
        return _instance = LoadUncached();
    }

    internal static TreeAssetAtlas LoadUncached()
    {
        var atlas = new TreeAssetAtlas();
        try
        {
            atlas.Skills = LoadAtlas("skills.json", "skills.png");
            atlas.Frames = LoadAtlas("frame.json", "frame.png");
        }
        catch (Exception ex)
        {
            AppPaths.Log("tree atlas: " + ex);
        }
        return atlas;
    }

    private static TreeAtlasImage? LoadAtlas(string metaFile, string imageFile)
    {
        var metaPath = Path.Combine(Root, metaFile);
        var imagePath = Path.Combine(Root, imageFile);
        if (!File.Exists(metaPath) || !File.Exists(imagePath) || new FileInfo(imagePath).Length < 100) return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
        var root = doc.RootElement;
        var frames = new Dictionary<string, TreeSprite>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("frames", out var frameObject))
        {
            foreach (var property in frameObject.EnumerateObject())
            {
                if (!property.Value.TryGetProperty("frame", out var frame)) continue;
                frames[property.Name] = new TreeSprite(
                    frame.GetProperty("x").GetInt32(),
                    frame.GetProperty("y").GetInt32(),
                    frame.GetProperty("w").GetInt32(),
                    frame.GetProperty("h").GetInt32());
            }
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri(imagePath, UriKind.Absolute);
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bitmap.EndInit();
        bitmap.Freeze();
        var atlasScale = 1.0;
        if (root.TryGetProperty("meta", out var meta) &&
            meta.TryGetProperty("scale", out var scaleElement))
        {
            if (scaleElement.ValueKind == JsonValueKind.Number) atlasScale = scaleElement.GetDouble();
            else if (scaleElement.ValueKind == JsonValueKind.String &&
                     double.TryParse(scaleElement.GetString(), System.Globalization.NumberStyles.Float,
                         System.Globalization.CultureInfo.InvariantCulture, out var parsed)) atlasScale = parsed;
        }
        if (atlasScale <= 0) atlasScale = 1;
        return new TreeAtlasImage { Image = bitmap, Frames = frames, AtlasScale = atlasScale };
    }

    public bool TryGetFrame(string key, out TreeAtlasImage image, out TreeSprite sprite)
    {
        if (Frames is not null && Frames.Frames.TryGetValue(key, out sprite))
        {
            image = Frames;
            return true;
        }
        image = null!;
        sprite = default;
        return false;
    }

    public bool TryGetSkill(HubTreeNode node, out TreeAtlasImage image, out TreeSprite sprite, string? variant = null)
    {
        sprite = default;
        image = null!;
        var path = variant ?? node.Icon;
        if (Skills is null || string.IsNullOrWhiteSpace(path)) return false;
        var icon = path.Replace('\\', '/')
            .Replace(".dds", ".png", StringComparison.OrdinalIgnoreCase)
            .Replace(".webp", ".png", StringComparison.OrdinalIgnoreCase);
        var primary = node.IsKeystone ? "keystone" : node.IsNotable ? "notable" : "normal";
        foreach (var type in new[] { primary, "normal", "notable", "keystone" }.Distinct())
        {
            if (!Skills.Frames.TryGetValue(type + "Active:" + icon, out sprite)) continue;
            image = Skills;
            return true;
        }
        return false;
    }

    public bool TryGetClassFrame(string className, int index, out TreeAtlasImage image, out TreeSprite sprite)
    {
        sprite = default;
        image = null!;
        var key = className.ToLowerInvariant() + "-" + index;
        if (_portraits.TryGetValue(key, out var cached))
        {
            if (cached is null) return false;
            image = cached;
            sprite = cached.Frames["full"];
            return true;
        }

        var path = Path.Combine(Root, "class-" + key + ".png");
        if (!File.Exists(path))
        {
            _portraits[key] = null;
            return false;
        }
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.EndInit();
            bitmap.Freeze();
            var atlas = new TreeAtlasImage
            {
                Image = bitmap,
                AtlasScale = 1.0,
                Frames = new Dictionary<string, TreeSprite>(StringComparer.OrdinalIgnoreCase)
                {
                    ["full"] = new TreeSprite(0, 0, bitmap.PixelWidth, bitmap.PixelHeight)
                }
            };
            _portraits[key] = atlas;
            image = atlas;
            sprite = atlas.Frames["full"];
            return true;
        }
        catch (Exception ex)
        {
            AppPaths.Log("class portrait " + key + ": " + ex);
            _portraits[key] = null;
            return false;
        }
    }
}
