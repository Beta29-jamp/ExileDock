using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExileCore.Core.Localization;

/// <summary>The categories a game language pack carries, one JSON file each. Ids are the game's own technical ids.</summary>
public static class GameCategory
{
    public const string Bases = "bases";
    public const string ItemClasses = "item-classes";
    public const string Currencies = "currencies";
    public const string Uniques = "uniques";
    public const string RareWords = "rare-words";
    public const string Passives = "passives";
    public const string Ascendancies = "ascendancies";
    public const string Characters = "characters";
    public const string Skills = "skills";
    public const string Gems = "gems";
    public const string GemTags = "gem-tags";
    public const string Buffs = "buffs";
    public const string Keywords = "keywords";
    public const string ModNames = "mod-names";
    public const string ModTags = "mod-tags";
    public const string Strings = "client-strings";
    public const string Areas = "areas";
    public const string Flavour = "flavour";

    public static readonly string[] All =
    [
        Bases, ItemClasses, Currencies, Uniques, RareWords, Passives, Ascendancies, Characters, Skills, Gems, GemTags, Buffs,
        Keywords, ModNames, ModTags, Strings, Areas, Flavour
    ];
}

public sealed record StatValue(string Stat, int Value);

/// <summary>One game entity in both languages, taken from the same row of the same client tables.</summary>
public sealed class GameEntry
{
    public string Id { get; set; } = "";
    /// <summary>The original English name — kept for matching, copying and bilingual search.</summary>
    public string En { get; set; } = "";
    /// <summary>The official Russian name; empty when the client has none.</summary>
    public string Ru { get; set; } = "";
    public string? TextEn { get; set; }
    public string? TextRu { get; set; }
    public string? NoteEn { get; set; }
    public string? NoteRu { get; set; }
    /// <summary>A parent id or kind: item class of a base, ascendancy of a passive, "support" for a gem.</summary>
    public string? Group { get; set; }
    /// <summary>Passive tree node id (PassiveSkillGraphId).</summary>
    public int? Number { get; set; }
    /// <summary>Grammatical gender of a Russian noun (MS, FS, NS, MP, FP, NP).</summary>
    public string? Gender { get; set; }
    public List<StatValue>? Stats { get; set; }
}

public sealed class PackBranch
{
    public string C { get; set; } = "";
    public string T { get; set; } = "";
    public string? F { get; set; }
    public bool Q { get; set; }
    public bool B { get; set; }
}

public sealed class PackDescription
{
    public string[] Stats { get; set; } = [];
    public List<PackBranch> En { get; set; } = [];
    public List<PackBranch> Ru { get; set; } = [];
}

public sealed class PackStatFile
{
    public List<string> Includes { get; set; } = [];
    public List<PackDescription> Descriptions { get; set; } = [];
}

public sealed class CategoryCoverage
{
    public int Total { get; set; }
    /// <summary>Russian text from the client that differs from the English one.</summary>
    public int Official { get; set; }
    /// <summary>The client's Russian table repeats the English text (names GGG leaves untranslated).</summary>
    public int SameAsEnglish { get; set; }
    /// <summary>No Russian text in the client.</summary>
    public int Missing { get; set; }
    public double Percent => Total == 0 ? 0 : Math.Round(100.0 * Official / Total, 2);
}

public sealed class PackFileInfo
{
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class PackManifest
{
    public const int CurrentSchema = 1;
    public string Language { get; set; } = "ru-RU";
    public int SchemaVersion { get; set; } = CurrentSchema;
    /// <summary>Client build the texts came from ("steam:26744644").</summary>
    public string GameVersion { get; set; } = "";
    /// <summary>Passive tree version of the calculation core the pack was matched against.</summary>
    public string TreeVersion { get; set; } = "";
    public string Source { get; set; } = "";
    public DateTimeOffset GeneratedAt { get; set; }
    /// <summary>Checksum over all content files: two packs with the same texts have the same version.</summary>
    public string ContentVersion { get; set; } = "";
    public long TableSchemaCreatedAt { get; set; }
    public Dictionary<string, PackFileInfo> Files { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, CategoryCoverage> Coverage { get; set; } = new(StringComparer.Ordinal);
    public List<string> Warnings { get; set; } = [];
}

/// <summary>A loaded, verified language pack. Immutable after loading; entries are read lazily per category.</summary>
public sealed class LanguagePack
{
    public const string ManifestFile = "manifest.json";
    public const string StatsFile = "stat-descriptions.json";

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Dictionary<string, Lazy<IReadOnlyList<GameEntry>>> _entries = new(StringComparer.Ordinal);
    private readonly Lazy<IReadOnlyDictionary<string, StatDescriptionFile>> _stats;

    public string Folder { get; }
    public PackManifest Manifest { get; }

    private LanguagePack(string folder, PackManifest manifest)
    {
        (Folder, Manifest) = (folder, manifest);
        foreach (var category in GameCategory.All)
            _entries[category] = new Lazy<IReadOnlyList<GameEntry>>(() => Read<List<GameEntry>>(category + ".json") ?? []);
        _stats = new Lazy<IReadOnlyDictionary<string, StatDescriptionFile>>(ReadStats);
    }

    public IReadOnlyList<GameEntry> Entries(string category) => _entries[category].Value;
    public IReadOnlyDictionary<string, StatDescriptionFile> StatFiles => _stats.Value;

    /// <summary>
    /// Opens a pack only when it is complete and compatible: a known schema version and every file present with the
    /// recorded checksum. Otherwise returns null and says why — a damaged or foreign pack is never half-used.
    /// </summary>
    public static LanguagePack? TryLoad(string folder, out string problem)
    {
        problem = "";
        try
        {
            var manifestPath = Path.Combine(folder, ManifestFile);
            if (!File.Exists(manifestPath)) { problem = "в папке нет manifest.json"; return null; }
            var manifest = JsonSerializer.Deserialize<PackManifest>(File.ReadAllText(manifestPath), Json);
            if (manifest is null) { problem = "manifest.json пуст"; return null; }
            if (manifest.SchemaVersion != PackManifest.CurrentSchema)
            {
                problem = $"версия формата {manifest.SchemaVersion} не поддерживается (нужна {PackManifest.CurrentSchema})";
                return null;
            }
            if (manifest.Language != "ru-RU") { problem = "язык пакета " + manifest.Language + " не поддерживается"; return null; }
            foreach (var name in GameCategory.All.Select(c => c + ".json").Append(StatsFile))
            {
                if (!manifest.Files.TryGetValue(name, out var info)) { problem = "в манифесте нет файла " + name; return null; }
                var path = Path.Combine(folder, name);
                if (!File.Exists(path) || new FileInfo(path).Length != info.Size || Checksum(path) != info.Sha256)
                {
                    problem = "файл " + name + " отсутствует или изменён";
                    return null;
                }
            }
            return new LanguagePack(folder, manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            problem = ex.Message;
            return null;
        }
    }

    public static string Checksum(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private T? Read<T>(string file)
    {
        using var stream = File.OpenRead(Path.Combine(Folder, file));
        return JsonSerializer.Deserialize<T>(stream, Json);
    }

    private IReadOnlyDictionary<string, StatDescriptionFile> ReadStats()
    {
        var packed = Read<Dictionary<string, PackStatFile>>(StatsFile) ?? [];
        var result = new Dictionary<string, StatDescriptionFile>(StringComparer.Ordinal);
        foreach (var (path, file) in packed)
            result[path] = new StatDescriptionFile
            {
                Path = path, Includes = file.Includes,
                Descriptions = file.Descriptions.Select(d => new StatDescription
                {
                    Stats = d.Stats,
                    Languages = new Dictionary<string, List<StatBranch>>(StringComparer.Ordinal)
                    {
                        [StatDescriptionFile.English] = d.En.Select(Unpack).ToList(),
                        [StatDescriptionFile.Russian] = d.Ru.Select(Unpack).ToList()
                    }
                }).ToList()
            };
        return result;
    }

    internal static PackBranch Pack(StatBranch branch) => new()
    {
        C = string.Join(' ', branch.Limits.Select(l => l.ToString())),
        T = branch.Text,
        F = branch.Formats.Length == 0 ? null : string.Join(' ', branch.Formats.Select(f => f.Name + ":" + f.Index)),
        Q = branch.GemQuality, B = branch.TableOnly
    };

    private static StatBranch Unpack(PackBranch branch) => new()
    {
        Limits = branch.C.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(StatLimit.Parse).ToArray(),
        Text = branch.T,
        Formats = branch.F?.Split(' ').Select(f =>
        {
            var at = f.LastIndexOf(':');
            return new StatFormat(f[..at], int.Parse(f[(at + 1)..], System.Globalization.CultureInfo.InvariantCulture));
        }).ToArray() ?? [],
        GemQuality = branch.Q, TableOnly = branch.B
    };
}
