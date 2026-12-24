using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace IdleCare.Desktop;

internal sealed record IdleCareRelease(Version Version, Uri Download, long Size, string Sha256);

internal static class IdleCareUpdates
{
    private const string Repo = "AtakanBaba29/IdleCare";
    private const long MaxSize = 180 * 1024 * 1024;
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repo}/releases/latest");
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = 1024 * 1024,
        Timeout = TimeSpan.FromSeconds(45)
    };

    internal static Version Installed
    {
        get
        {
            var v = typeof(IdleCareUpdates).Assembly.GetName().Version!;
            return new(v.Major, v.Minor, v.Build);
        }
    }

    private static HttpRequestMessage Request(Uri url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("IdleCare/" + Installed);
        return request;
    }

    internal static async Task<IdleCareRelease?> CheckAsync(CancellationToken token)
    {
        using var request = Request(Latest);
        using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), Installed);
    }

    internal static IdleCareRelease? Parse(string body, Version installed)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString();
        if (tag is not ['v', ..] || !Version.TryParse(tag[1..], out var next)
            || next.Build < 0 || next.Revision != -1 || tag != "v" + next) throw new InvalidDataException();
        if (next <= installed) return null;
        var name = $"IdleCare-{next}-Setup.exe";
        var expected = $"https://github.com/{Repo}/releases/download/{tag}/{name}";
        foreach (var file in root.GetProperty("assets").EnumerateArray())
        {
            if (file.GetProperty("name").GetString() != name) continue;
            var digest = file.GetProperty("digest").GetString();
            if (file.GetProperty("browser_download_url").GetString() != expected
                || !file.GetProperty("size").TryGetInt64(out var size) || size is <= 0 or > MaxSize
                || digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal)
                || !digest[7..].All(Uri.IsHexDigit)) throw new InvalidDataException();
            return new(next, new Uri(expected), size, digest[7..]);
        }
        throw new InvalidDataException();
    }

    internal static bool AllowedRedirect(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static async Task<HttpResponseMessage> OpenAsync(Uri uri, CancellationToken token)
    {
        for (int i = 0; i <= 4; i++)
        {
            using var request = Request(uri);
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)
                    || response.Headers.Location is not { } location) throw new HttpRequestException();
                uri = new Uri(uri, location);
                if (!AllowedRedirect(uri)) throw new InvalidDataException();
            }
        }
        throw new InvalidDataException();
    }

    internal static async Task WriteAsync(Stream input, Stream output, long size, CancellationToken token)
    {
        var buffer = new byte[81920];
        long written = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            written += count;
            if (written > size) throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
        if (written != size) throw new InvalidDataException();
    }

    // Keep an exclusive-for-write read handle through ShellExecute so the checked file cannot be replaced.
    internal static async Task VerifyAsync(Stream stream, IdleCareRelease release, CancellationToken token)
    {
        if (stream.Length != release.Size) throw new InvalidDataException();
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        if (!Convert.ToHexString(hash).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
    }

    internal static async Task InstallAsync(IdleCareRelease release, Func<string, bool> launch, CancellationToken token)
    {
        using var response = await OpenAsync(release.Download, token);
        if (response.Content.Headers.ContentLength is long size && size != release.Size) throw new InvalidDataException();
        var folder = Directory.CreateTempSubdirectory("IdleCare-");
        var path = Path.Combine(folder.FullName, $"IdleCare-{release.Version}-Setup.exe");
        var started = false;
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await WriteAsync(input, output, release.Size, token);
            await using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            await VerifyAsync(locked, release, token);
            token.ThrowIfCancellationRequested();
            started = launch(path);
        }
        finally
        {
            if (!started)
            {
                try { File.Delete(path); folder.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
