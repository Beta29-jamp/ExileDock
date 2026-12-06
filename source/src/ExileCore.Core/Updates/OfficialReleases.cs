using System.Net.Http.Headers;
using System.Text.Json;

namespace ExileCore.Core.Updates;

public sealed record OfficialAsset(long Id, string Name, long Bytes, string? Digest);
public sealed record OfficialRelease(string Tag, DateTimeOffset? Published, bool Prerelease, string? Notes, OfficialAsset[] Assets);

public static partial class OfficialReleases
{
    public const string Repository = "https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2";
    private const string Listing = "https://api.github.com/repos/PathOfBuildingCommunity/PathOfBuilding-PoE2/releases?per_page=8";

    public static async Task<IReadOnlyList<OfficialRelease>> DiscoverAsync(bool preview, CancellationToken token)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ExileDock-UpdateCenter/2.12");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await client.GetAsync(Listing, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var bounded = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) is var count && count > 0)
        {
            if (bounded.Length + count > 2 * 1024 * 1024) throw new InvalidDataException("Каталог GitHub превысил лимит.");
            bounded.Write(buffer, 0, count);
        }
        return Parse(bounded.ToArray(), preview);
    }

    public static IReadOnlyList<OfficialRelease> Parse(byte[] json, bool preview)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray().Take(8)
            .Where(item => !item.GetProperty("draft").GetBoolean() &&
                (preview || !item.GetProperty("prerelease").GetBoolean()))
            .Select(item => new OfficialRelease(item.GetProperty("tag_name").GetString() ?? "",
                item.GetProperty("published_at").ValueKind is JsonValueKind.String ? item.GetProperty("published_at").GetDateTimeOffset() : null,
                item.GetProperty("prerelease").GetBoolean(),
                item.TryGetProperty("body", out var body) && body.GetString() is { } notes
                    ? notes[..Math.Min(notes.Length, 1200)] : null,
                item.GetProperty("assets").EnumerateArray().Take(30).Select(asset =>
                    new OfficialAsset(asset.GetProperty("id").GetInt64(), asset.GetProperty("name").GetString() ?? "",
                        asset.GetProperty("size").GetInt64(),
                        asset.TryGetProperty("digest", out var digest) ? digest.GetString() : null)).ToArray()))
            .ToArray();
    }
}
