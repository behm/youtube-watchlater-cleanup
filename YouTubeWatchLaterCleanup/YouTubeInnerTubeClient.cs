using System.Net.Http.Json;
using System.Text.Json.Nodes;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YouTubeWatchLaterCleanup;

/// <summary>
/// Typed HTTP client that communicates with YouTube's InnerTube API to browse
/// and edit the Watch Later playlist.
/// </summary>
public sealed class YouTubeInnerTubeClient
{
    private readonly HttpClient _http;
    private readonly YouTubeSettings _settings;
    private readonly ILogger<YouTubeInnerTubeClient> _logger;

    public YouTubeInnerTubeClient(
        HttpClient httpClient,
        IOptions<YouTubeSettings> settings,
        ILogger<YouTubeInnerTubeClient> logger)
    {
        _http = httpClient;
        _settings = settings.Value;
        _logger = logger;
    }

    // ──────────────────────────────────────────────
    //  Fetch all Watch Later videos (with pagination)
    // ──────────────────────────────────────────────

    /// <summary>
    /// Retrieves every video in the authenticated user's Watch Later playlist,
    /// following continuation tokens to paginate through the full list.
    /// </summary>
    public async Task<List<WatchLaterVideo>> GetWatchLaterVideosAsync(CancellationToken ct = default)
    {
        var videos = new List<WatchLaterVideo>();

        // First page
        var body = new
        {
            context = BuildClientContext(),
            browseId = "VLWL"
        };

        _logger.LogInformation("Fetching Watch Later playlist…");
        var root = await PostInnerTubeAsync("browse", body, ct);


        ParseInitialBrowseResponse(root, videos, out string? continuationToken);
        _logger.LogDebug("First page returned {Count} video(s)", videos.Count);

        // Subsequent pages
        while (!string.IsNullOrEmpty(continuationToken))
        {
            var contBody = new
            {
                context = BuildClientContext(),
                continuation = continuationToken
            };

            root = await PostInnerTubeAsync("browse", contBody, ct);
            continuationToken = ParseContinuationResponse(root, videos);
            _logger.LogDebug("Continuation page returned {TotalCount} cumulative video(s)", videos.Count);
        }

        _logger.LogInformation("Found {Count} total video(s) in Watch Later", videos.Count);
        return videos;
    }

    // ──────────────────────────────────────────────
    //  Refresh session cookies via page request
    // ──────────────────────────────────────────────

    /// <summary>
    /// Fetches a YouTube page to trigger <c>Set-Cookie</c> response headers for
    /// rotating cookies (<c>SIDCC</c>, <c>__Secure-*PSIDTS</c>, etc.) that YouTube
    /// only refreshes on HTML page loads, not on InnerTube API calls.
    /// </summary>
    public async Task RefreshCookiesAsync(CancellationToken ct = default)
    {
        _logger.LogDebug("Refreshing session cookies via page request…");

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "https://www.youtube.com/playlist?list=WL");
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            // We only care about the Set-Cookie headers (captured by InnerTubeAuthHandler).
            // Dispose the content immediately — we don't need the HTML body.
            response.Content?.Dispose();

            _logger.LogDebug("Cookie refresh request returned {StatusCode}", (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cookie refresh request failed — session may expire sooner");
        }
    }

    // ──────────────────────────────────────────────
    //  Fetch Watch History with progress data
    // ──────────────────────────────────────────────

    /// <summary>
    /// Fetches recent videos from the user's Watch History, extracting the
    /// <c>startPercent</c> from each entry's <c>thumbnailOverlayProgressBarViewModel</c>.
    /// Returns a dictionary mapping video ID → watch percentage (0–100).
    /// Videos at 100 are clearly fully watched; ~10 indicates barely started (YouTube's floor).
    /// </summary>
    public async Task<Dictionary<string, int>> GetWatchHistoryAsync(
        int maxPages = 10, CancellationToken ct = default)
    {
        var historyProgress = new Dictionary<string, int>(StringComparer.Ordinal);

        var body = new
        {
            context = BuildClientContext(),
            browseId = "FEhistory"
        };

        _logger.LogInformation("Fetching Watch History…");
        var root = await PostInnerTubeAsync("browse", body, ct);

        var sections = root
            ?["contents"]
            ?["twoColumnBrowseResultsRenderer"]
            ?["tabs"]?[0]
            ?["tabRenderer"]?["content"]
            ?["sectionListRenderer"]?["contents"]
            ?.AsArray();

        if (sections is null)
        {
            _logger.LogWarning("Could not parse Watch History response structure");
            return historyProgress;
        }

        string? continuationToken = null;

        foreach (var section in sections)
        {
            var contToken = section
                ?["continuationItemRenderer"]
                ?["continuationEndpoint"]
                ?["continuationCommand"]
                ?["token"]
                ?.GetValue<string>();

            if (contToken is not null)
            {
                continuationToken = contToken;
                continue;
            }

            var sectionItems = section
                ?["itemSectionRenderer"]?["contents"]
                ?.AsArray();

            if (sectionItems is null) continue;

            foreach (var item in sectionItems)
            {
                ExtractHistoryItemProgress(item, historyProgress);
            }
        }

        _logger.LogDebug("History page 1: {Count} video(s)", historyProgress.Count);

        int page = 1;
        while (!string.IsNullOrEmpty(continuationToken) && page < maxPages)
        {
            page++;
            var contBody = new
            {
                context = BuildClientContext(),
                continuation = continuationToken
            };

            root = await PostInnerTubeAsync("browse", contBody, ct);
            continuationToken = ParseHistoryContinuationResponse(root, historyProgress);
            _logger.LogDebug("History page {Page}: {Count} cumulative video(s)", page, historyProgress.Count);

            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }

        _logger.LogInformation("Collected {Count} video(s) from Watch History ({Pages} page(s))",
            historyProgress.Count, page);
        return historyProgress;
    }

    // ──────────────────────────────────────────────
    //  Remove videos from Watch Later
    // ──────────────────────────────────────────────

    /// <summary>
    /// Removes the specified videos from the Watch Later playlist in batches.
    /// </summary>
    public async Task<int> RemoveVideosAsync(IReadOnlyList<WatchLaterVideo> videos, CancellationToken ct = default)
    {
        if (videos.Count == 0)
        {
            return 0;
        }

        int removed = 0;
        int batchSize = Math.Max(1, _settings.RemovalBatchSize);

        for (int i = 0; i < videos.Count; i += batchSize)
        {
            var batch = videos.Skip(i).Take(batchSize).ToList();

            var actions = batch.Select(v => new
            {
                setVideoId = v.SetVideoId,
                action = "ACTION_REMOVE_VIDEO"
            }).ToArray();

            var body = new
            {
                context = BuildClientContext(),
                playlistId = "WL",
                actions
            };

            _logger.LogInformation("Removing batch of {BatchCount} video(s) ({Start}–{End} of {Total})…",
                batch.Count, i + 1, i + batch.Count, videos.Count);

            var root = await PostInnerTubeAsync("browse/edit_playlist", body, ct);
            string? status = root?["status"]?.GetValue<string>();

            if (status == "STATUS_SUCCEEDED")
            {
                removed += batch.Count;
                foreach (var v in batch)
                {
                    _logger.LogInformation("  Removed: {Title} ({VideoId}, status={Status})",
                        v.Title, v.VideoId, v.PlaybackStatus ?? "(none)");
                }
            }
            else
            {
                _logger.LogError("Removal batch failed. Status: {Status}. Response: {Response}",
                    status ?? "(null)", root?.ToJsonString());
            }

            // Small delay between batches to be polite
            if (i + batchSize < videos.Count)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }

        return removed;
    }

    // ──────────────────────────────────────────────
    //  Helpers
    // ──────────────────────────────────────────────

    private async Task<JsonNode?> PostInnerTubeAsync(string endpoint, object body, CancellationToken ct)
    {
        var response = await _http.PostAsJsonAsync(
            $"https://www.youtube.com/youtubei/v1/{endpoint}?prettyPrint=false",
            body,
            ct);

        if (!response.IsSuccessStatusCode)
        {
            string errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("InnerTube {Endpoint} returned {StatusCode}: {Body}",
                endpoint, (int)response.StatusCode, errorBody);
            response.EnsureSuccessStatusCode(); // throws
        }

        string json = await response.Content.ReadAsStringAsync(ct);
        return JsonNode.Parse(json);
    }

    /// <summary>
    /// Parses the first-page browse response for Watch Later.
    /// </summary>
    private void ParseInitialBrowseResponse(JsonNode? root, List<WatchLaterVideo> videos, out string? continuationToken)
    {
        continuationToken = null;

        if (root is null)
        {
            _logger.LogWarning("Browse response is null");
            return;
        }

        // Check authentication status
        bool loggedOut = root["responseContext"]
            ?["mainAppWebResponseContext"]
            ?["loggedOut"]
            ?.GetValue<bool>() ?? true;

        if (loggedOut)
        {
            string? alertText = root["alerts"]?[0]
                ?["alertRenderer"]?["text"]?["runs"]?[0]?["text"]
                ?.GetValue<string>();

            _logger.LogError(
                "YouTube rejected the session (loggedOut=true). Alert: \"{Alert}\". " +
                "Your cookies are expired or invalid. Please re-export fresh cookies from your browser " +
                "and update appsettings.json.",
                alertText ?? "(none)");
            return;
        }

        // Navigate the playlist response tree
        var playlistContents = root
            ?["contents"]
            ?["twoColumnBrowseResultsRenderer"]
            ?["tabs"]?[0]
            ?["tabRenderer"]?["content"]
            ?["sectionListRenderer"]?["contents"]?[0]
            ?["itemSectionRenderer"]?["contents"]?[0]
            ?["playlistVideoListRenderer"]?["contents"]
            ?.AsArray();

        if (playlistContents is null)
        {
            var topKeys = root is JsonObject ro ? string.Join(", ", ro.Select(kv => kv.Key)) : "(not an object)";
            _logger.LogWarning(
                "Could not find playlistVideoListRenderer in browse response. " +
                "The response structure may have changed. Top-level keys: {Keys}", topKeys);
            return;
        }

        ExtractVideosAndContinuation(playlistContents, videos, out continuationToken);
    }

    /// <summary>
    /// Parses a continuation (subsequent page) response for Watch Later.
    /// </summary>
    private string? ParseContinuationResponse(JsonNode? root, List<WatchLaterVideo> videos)
    {
        var items = root
            ?["onResponseReceivedActions"]?[0]
            ?["appendContinuationItemsAction"]
            ?["continuationItems"]
            ?.AsArray();

        items ??= root
            ?["continuationContents"]
            ?["playlistVideoListContinuation"]
            ?["contents"]
            ?.AsArray();

        if (items is null)
        {
            return null;
        }

        ExtractVideosAndContinuation(items, videos, out string? continuationToken);
        return continuationToken;
    }

    /// <summary>
    /// Parses a continuation response for Watch History, extracting video IDs and progress.
    /// </summary>
    private string? ParseHistoryContinuationResponse(JsonNode? root, Dictionary<string, int> historyProgress)
    {
        string? continuationToken = null;

        var actions = root?["onResponseReceivedActions"]?.AsArray();
        if (actions is null) return null;

        foreach (var action in actions)
        {
            var items = action
                ?["appendContinuationItemsAction"]
                ?["continuationItems"]
                ?.AsArray();

            if (items is null) continue;

            foreach (var item in items)
            {
                var contToken = item
                    ?["continuationItemRenderer"]
                    ?["continuationEndpoint"]
                    ?["continuationCommand"]
                    ?["token"]
                    ?.GetValue<string>();

                if (contToken is not null)
                {
                    continuationToken = contToken;
                    continue;
                }

                // History items grouped by date
                var sectionItems = item?["itemSectionRenderer"]?["contents"]?.AsArray();
                if (sectionItems is not null)
                {
                    foreach (var sectionItem in sectionItems)
                    {
                        ExtractHistoryItemProgress(sectionItem, historyProgress);
                    }
                }

                // Direct item
                ExtractHistoryItemProgress(item, historyProgress);
            }
        }

        return continuationToken;
    }

    /// <summary>
    /// Extracts a video ID and its <c>startPercent</c> from a Watch History item.
    /// Supports both legacy <c>videoRenderer</c> and newer <c>lockupViewModel</c> formats.
    /// The <c>startPercent</c> is found at:
    /// <c>lockupViewModel.contentImage.thumbnailViewModel.overlays[].thumbnailBottomOverlayViewModel
    /// .progressBar.thumbnailOverlayProgressBarViewModel.startPercent</c>.
    /// </summary>
    private static void ExtractHistoryItemProgress(JsonNode? item, Dictionary<string, int> historyProgress)
    {
        if (item is null) return;

        // Legacy format
        string? videoId = item["videoRenderer"]?["videoId"]?.GetValue<string>();
        if (videoId is not null)
        {
            historyProgress.TryAdd(videoId, 0);
            return;
        }

        // New format: lockupViewModel
        var lockup = item["lockupViewModel"];
        if (lockup is null) return;

        string? contentType = lockup["contentType"]?.GetValue<string>();
        if (contentType is not "LOCKUP_CONTENT_TYPE_VIDEO") return;

        videoId = lockup["contentId"]?.GetValue<string>();
        if (videoId is null) return;

        int startPercent = 0;
        var overlays = lockup
            ?["contentImage"]?["thumbnailViewModel"]?["overlays"]
            ?.AsArray();

        if (overlays is not null)
        {
            foreach (var overlay in overlays)
            {
                var pct = overlay
                    ?["thumbnailBottomOverlayViewModel"]
                    ?["progressBar"]
                    ?["thumbnailOverlayProgressBarViewModel"]
                    ?["startPercent"];

                if (pct is not null)
                {
                    startPercent = pct.GetValue<int>();
                    break;
                }
            }
        }

        // Keep the highest startPercent if a video appears multiple times in history
        if (historyProgress.TryGetValue(videoId, out int existing))
        {
            if (startPercent > existing)
            {
                historyProgress[videoId] = startPercent;
            }
        }
        else
        {
            historyProgress[videoId] = startPercent;
        }
    }

    /// <summary>
    /// Iterates over a JSON array of playlist items, extracting <see cref="WatchLaterVideo"/>
    /// records and (optionally) a continuation token from the last element.
    /// Each <c>playlistVideoRenderer</c> is inspected for:
    /// <list type="bullet">
    ///   <item><c>thumbnailOverlayPlaybackStatusRenderer</c> → "WATCHED" badge</item>
    ///   <item><c>thumbnailOverlayResumePlaybackRenderer</c> → <c>percentDurationWatched</c></item>
    /// </list>
    /// </summary>
    private void ExtractVideosAndContinuation(
        JsonArray items,
        List<WatchLaterVideo> videos,
        out string? continuationToken)
    {
        continuationToken = null;

        foreach (var item in items)
        {
            // Check for continuation sentinel
            var contToken = item
                ?["continuationItemRenderer"]
                ?["continuationEndpoint"]
                ?["continuationCommand"]
                ?["token"]
                ?.GetValue<string>();

            if (contToken is not null)
            {
                continuationToken = contToken;
                continue;
            }

            var renderer = item?["playlistVideoRenderer"];
            if (renderer is null)
            {
                continue;
            }

            string? videoId = renderer["videoId"]?.GetValue<string>();
            string? setVideoId = renderer["setVideoId"]?.GetValue<string>();
            string? title = renderer["title"]?["runs"]?[0]?["text"]?.GetValue<string>();

            if (videoId is null || setVideoId is null)
            {
                _logger.LogDebug("Skipping item with missing videoId or setVideoId");
                continue;
            }

            // Extract playback status and progress from thumbnail overlays
            string? playbackStatus = null;
            int? percentDurationWatched = null;

            var overlays = renderer["thumbnailOverlays"]?.AsArray();
            if (overlays is not null)
            {
                foreach (var overlay in overlays)
                {
                    // "WATCHED" badge: thumbnailOverlayPlaybackStatusRenderer.texts[0].runs[0].text
                    var statusText = overlay
                        ?["thumbnailOverlayPlaybackStatusRenderer"]
                        ?["texts"]?[0]?["runs"]?[0]?["text"]
                        ?.GetValue<string>();

                    if (statusText is not null)
                    {
                        playbackStatus = statusText;
                    }

                    // Progress bar: thumbnailOverlayResumePlaybackRenderer.percentDurationWatched
                    var pct = overlay
                        ?["thumbnailOverlayResumePlaybackRenderer"]
                        ?["percentDurationWatched"];

                    if (pct is not null)
                    {
                        percentDurationWatched = pct.GetValue<int>();
                    }
                }
            }

            videos.Add(new WatchLaterVideo(videoId, setVideoId, title ?? "(unknown)",
                playbackStatus, percentDurationWatched));
        }
    }

    private object BuildClientContext() => new
    {
        client = new
        {
            clientName = "WEB",
            clientVersion = _settings.ClientVersion,
            hl = "en",
            timeZone = "UTC",
            utcOffsetMinutes = 0
        }
    };
}
