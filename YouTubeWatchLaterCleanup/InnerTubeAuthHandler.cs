using System.Security.Cryptography;
using System.Text;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YouTubeWatchLaterCleanup;

/// <summary>
/// A <see cref="DelegatingHandler"/> that attaches YouTube InnerTube authentication
/// headers and cookies to every outgoing request.
/// Captures <c>Set-Cookie</c> response headers via a shared <see cref="CookieJar"/>
/// to keep the session alive across cycles.
/// </summary>
public sealed class InnerTubeAuthHandler : DelegatingHandler
{
    private const string Origin = "https://www.youtube.com";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly YouTubeSettings _settings;
    private readonly CookieJar _cookieJar;
    private readonly ILogger<InnerTubeAuthHandler> _logger;

    public InnerTubeAuthHandler(
        IOptions<YouTubeSettings> settings,
        CookieJar cookieJar,
        ILogger<InnerTubeAuthHandler> logger)
    {
        _settings = settings.Value;
        _cookieJar = cookieJar;
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        // Authorization
        string authorization = BuildAuthorization();
        request.Headers.TryAddWithoutValidation("Authorization", authorization);

        // Standard InnerTube headers
        request.Headers.TryAddWithoutValidation("X-Origin", Origin);
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("Referer", "https://www.youtube.com/playlist?list=WL");
        request.Headers.TryAddWithoutValidation("X-Goog-AuthUser", "0");
        request.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "1");
        request.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", _settings.ClientVersion);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        // Cookies — built from the live cookie store
        string cookieHeader = _cookieJar.GetCookieHeader();
        request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);

        var response = await base.SendAsync(request, cancellationToken);

        // Capture any Set-Cookie headers to keep the session alive
        if (response.Headers.TryGetValues("Set-Cookie", out var setCookieValues))
        {
            _cookieJar.MergeSetCookieHeaders(setCookieValues);
        }

        return response;
    }

    /// <summary>
    /// Builds the compound Authorization header containing SAPISIDHASH (and optionally
    /// SAPISID1PHASH / SAPISID3PHASH) values.
    /// </summary>
    private string BuildAuthorization()
    {
        var cookies = _cookieJar.GetCookies();
        var parts = new List<string>();

        if (cookies.TryGetValue("SAPISID", out string? sapisid) && !string.IsNullOrEmpty(sapisid))
        {
            parts.Add(GenerateHash("SAPISIDHASH", sapisid));
        }

        if (cookies.TryGetValue("__Secure-1PSAPISID", out string? sapisid1p) && !string.IsNullOrEmpty(sapisid1p))
        {
            parts.Add(GenerateHash("SAPISID1PHASH", sapisid1p));
        }

        if (cookies.TryGetValue("__Secure-3PSAPISID", out string? sapisid3p) && !string.IsNullOrEmpty(sapisid3p))
        {
            parts.Add(GenerateHash("SAPISID3PHASH", sapisid3p));
        }

        if (parts.Count == 0)
        {
            _logger.LogWarning("No SAPISID cookie found — authentication will fail. " +
                "Ensure your CookieHeader or Cookies config contains SAPISID.");
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// Computes <c>{scheme} {timestamp}_{sha1hex}</c> where sha1 is over
    /// <c>"{timestamp} {sapisid} {origin}"</c>.
    /// </summary>
    private static string GenerateHash(string scheme, string sapisid)
    {
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string input = $"{timestamp} {sapisid} {Origin}";
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(input));
        string hex = Convert.ToHexStringLower(hash);
        return $"{scheme} {timestamp}_{hex}";
    }
}
