namespace YouTubeWatchLaterCleanup;

public sealed class YouTubeSettings
{
    public const string SectionName = "YouTube";

    /// <summary>
    /// Raw Cookie header string copied from browser DevTools (Network tab → any youtube.com request → Cookie header).
    /// This is the preferred authentication method as it includes ALL cookies YouTube expects.
    /// When set, the <see cref="Cookies"/> dictionary is ignored.
    /// </summary>
    public string CookieHeader { get; set; } = "";

    /// <summary>
    /// YouTube cookies exported from the browser as individual name/value pairs.
    /// Only used if <see cref="CookieHeader"/> is empty.
    /// Keys are cookie names (e.g. "SAPISID", "__Secure-1PSAPISID"), values are cookie values.
    /// </summary>
    public Dictionary<string, string> Cookies { get; set; } = new();

    /// <summary>
    /// How often (in minutes) to poll and clean the Watch Later playlist.
    /// </summary>
    public int PollIntervalMinutes { get; set; } = 360;

    /// <summary>
    /// Minimum <c>startPercent</c> from Watch History (0–100) for a video to be eligible for removal.
    /// Videos below this threshold are kept even if YouTube shows a “WATCHED” badge.
    /// YouTube reports <c>startPercent ≈ 10</c> for barely-started videos, so 90 is a safe default.
    /// </summary>
    public int WatchPercentageThreshold { get; set; } = 90;

    /// <summary>
    /// Maximum number of Watch History pages to fetch when cross-referencing with Watch Later.
    /// Each page contains ~20 videos. More pages = deeper history search but slower.
    /// </summary>
    public int HistoryMaxPages { get; set; } = 10;

    /// <summary>
    /// YouTube WEB client version string sent in InnerTube requests.
    /// Update this if YouTube rejects requests due to an outdated client version.
    /// </summary>
    public string ClientVersion { get; set; } = "2.20260114.08.00";

    /// <summary>
    /// When true, the service logs which videos would be removed without actually removing them.
    /// </summary>
    public bool DryRun { get; set; }

    /// <summary>
    /// Number of videos to remove per API call (the edit_playlist endpoint accepts batched actions).
    /// </summary>
    public int RemovalBatchSize { get; set; } = 20;
}
