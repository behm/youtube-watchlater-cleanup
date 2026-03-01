using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YouTubeWatchLaterCleanup;

/// <summary>
/// Thread-safe, singleton cookie store. Initialized from config on first access,
/// then updated with <c>Set-Cookie</c> response headers so rotating session cookies
/// stay fresh across cleanup cycles.
/// </summary>
public sealed class CookieJar
{
    private readonly YouTubeSettings _settings;
    private readonly ILogger<CookieJar> _logger;

    private readonly Dictionary<string, string> _cookies = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private bool _initialized;

    public CookieJar(IOptions<YouTubeSettings> settings, ILogger<CookieJar> logger)
    {
        _settings = settings.Value;
        _logger = logger;
    }

    /// <summary>
    /// Returns a snapshot of the current cookies as a <c>Cookie</c> header string.
    /// </summary>
    public string GetCookieHeader()
    {
        EnsureInitialized();
        lock (_lock)
        {
            return string.Join("; ", _cookies.Select(kv => $"{kv.Key}={kv.Value}"));
        }
    }

    /// <summary>
    /// Returns a snapshot copy of the current cookies as a dictionary.
    /// </summary>
    public Dictionary<string, string> GetCookies()
    {
        EnsureInitialized();
        lock (_lock)
        {
            return new Dictionary<string, string>(_cookies, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Merges <c>Set-Cookie</c> header values into the live store, keeping
    /// rotating cookies (SIDCC, __Secure-*PSIDCC, __Secure-*PSIDTS, etc.) fresh.
    /// </summary>
    public void MergeSetCookieHeaders(IEnumerable<string> setCookieValues)
    {
        EnsureInitialized();
        int updated = 0;

        lock (_lock)
        {
            foreach (string header in setCookieValues)
            {
                // Set-Cookie format: "NAME=VALUE; Path=/; ..." — we only need NAME=VALUE
                string nameValue = header.Split(';', 2)[0].Trim();
                int eq = nameValue.IndexOf('=');
                if (eq <= 0) continue;

                string name = nameValue[..eq].Trim();
                string value = nameValue[(eq + 1)..].Trim();

                // Skip empty / deleted cookies
                if (string.IsNullOrEmpty(value) || value == "deleted") continue;

                _cookies[name] = value;
                updated++;
            }
        }

        if (updated > 0)
        {
            _logger.LogDebug("Refreshed {Count} cookie(s) from Set-Cookie headers", updated);
        }
    }

    private void EnsureInitialized()
    {
        lock (_lock)
        {
            if (_initialized) return;

            if (!string.IsNullOrWhiteSpace(_settings.CookieHeader))
            {
                foreach (string part in _settings.CookieHeader.Split(';',
                    StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = part.IndexOf('=');
                    if (eq > 0)
                    {
                        _cookies[part[..eq].Trim()] = part[(eq + 1)..].Trim();
                    }
                }
            }
            else if (_settings.Cookies is { Count: > 0 })
            {
                foreach (var kv in _settings.Cookies.Where(kv => !string.IsNullOrEmpty(kv.Value)))
                {
                    _cookies[kv.Key] = kv.Value;
                }
            }

            _logger.LogDebug("Cookie store initialized with {Count} cookie(s)", _cookies.Count);
            _initialized = true;
        }
    }
}
