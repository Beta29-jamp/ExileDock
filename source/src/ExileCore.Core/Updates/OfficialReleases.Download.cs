using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace ExileCore.Core.Updates;

public static partial class OfficialReleases
{
    private const long MaxBytes = 256 * 1024 * 1024;
    private const string Assets = "https://api.github.com/repos/PathOfBuildingCommunity/PathOfBuilding-PoE2/releases/assets/";

    public static bool CanDownload(OfficialAsset asset) => asset.Id > 0 && asset.Bytes is > 0 and <= MaxBytes &&
        asset.Digest is { Length: 71 } value && value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
        RuntimeBundle.IsHash(value[7..]);

    public static async Task<string> DownloadAsync(OfficialAsset asset, string directory, IProgress<int>? progress,
        CancellationToken token)
    {
        if (!CanDownload(asset)) throw new InvalidDataException("Для файла нужен SHA-256 из официального каталога.");
        var destination = Path.GetFullPath(directory);
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        RuntimeBundle.NoLink(parent);
        Directory.CreateDirectory(destination);
        RuntimeBundle.NoLink(destination);
        if (new DriveInfo(Path.GetPathRoot(destination)!).AvailableFreeSpace < asset.Bytes + 8 * 1024 * 1024)
            throw new IOException("Недостаточно места для загрузки.");
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ExileDock-UpdateCenter/2.12");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        var ct = deadline.Token;
        var key = asset.Id.ToString(CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        var temporary = Path.Combine(destination, key + ".partial");
        var final = Path.Combine(destination, key + ".download");
        try
        {
            using var response = await OpenDownloadAsync(client, new Uri(Assets + asset.Id.ToString(CultureInfo.InvariantCulture)), ct).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is long bytes && bytes != asset.Bytes)
                throw new InvalidDataException("Размер файла в ответе GitHub не совпадает с каталогом.");
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                long total = 0;
                var previous = -1;
                var buffer = new byte[128 * 1024];
                while (await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) is var read && read > 0)
                {
                    total += read;
                    if (total > asset.Bytes) throw new InvalidDataException("Получено больше заявленного размера.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    var percent = (int)(total * 100 / asset.Bytes);
                    if (percent != previous) progress?.Report(previous = percent);
                }
                if (total != asset.Bytes || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()),
                    asset.Digest![7..], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 или размер загрузки не совпадает с каталогом.");
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, final);
            return final;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppPaths.Log("release download cleanup: " + ex.Message); }
        }
    }

    private static async Task<HttpResponseMessage> OpenDownloadAsync(HttpClient client, Uri uri, CancellationToken token)
    {
        for (var redirects = 0; redirects <= 3; redirects++)
        {
            var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.SeeOther or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.MovedPermanently))
                    throw new HttpRequestException($"GitHub вернул HTTP {(int)response.StatusCode}.");
                var target = response.Headers.Location;
                if (!IsTrustedAssetRedirect(target)) throw new InvalidDataException("Переадресация GitHub ведёт вне разрешённых источников.");
                uri = target!;
            }
        }
        throw new HttpRequestException("Превышено число перенаправлений GitHub.");
    }

    public static bool IsTrustedAssetRedirect(Uri? uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } &&
        uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";
}
