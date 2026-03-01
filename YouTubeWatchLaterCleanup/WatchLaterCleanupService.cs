using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YouTubeWatchLaterCleanup;

/// <summary>
/// Background service that periodically fetches the Watch Later playlist,
/// cross-references with Watch History progress data, and removes videos
/// that have been sufficiently watched.
/// </summary>
public sealed class WatchLaterCleanupService : BackgroundService
{
    private readonly YouTubeInnerTubeClient _client;
    private readonly YouTubeSettings _settings;
    private readonly ILogger<WatchLaterCleanupService> _logger;
    private readonly IHostApplicationLifetime _lifetime;

    /// <summary>Maximum back-off delay when consecutive cycles fail.</summary>
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    public WatchLaterCleanupService(
        YouTubeInnerTubeClient client,
        IOptions<YouTubeSettings> settings,
        ILogger<WatchLaterCleanupService> logger,
        IHostApplicationLifetime lifetime)
    {
        _client = client;
        _settings = settings.Value;
        _logger = logger;
        _lifetime = lifetime;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Watch Later cleanup service started. Threshold: {Threshold}%, Interval: {Interval} min, DryRun: {DryRun}",
            _settings.WatchPercentageThreshold,
            _settings.PollIntervalMinutes,
            _settings.DryRun);

        int consecutiveFailures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunCleanupCycleAsync(stoppingToken);
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized
                                                                 or System.Net.HttpStatusCode.Forbidden)
            {
                _logger.LogError(ex,
                    "Authentication failed ({StatusCode}). Your YouTube cookies have likely expired. " +
                    "Please re-export them from your browser and update appsettings.json, then restart the service.",
                    ex.StatusCode);
                consecutiveFailures++;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                _logger.LogError(ex, "Cleanup cycle failed (consecutive failures: {Failures})", consecutiveFailures);
            }

            // Determine how long to wait before the next cycle
            TimeSpan delay = consecutiveFailures > 0
                ? CalculateBackoff(consecutiveFailures)
                : TimeSpan.FromMinutes(_settings.PollIntervalMinutes);

            _logger.LogInformation("Next cleanup cycle in {Delay}", delay);

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("Watch Later cleanup service stopped.");
    }

    private async Task RunCleanupCycleAsync(CancellationToken ct)
    {
        _logger.LogInformation("── Starting cleanup cycle - {currentTime} ──", DateTimeOffset.Now);

        // 0. Refresh session cookies by fetching a YouTube page (rotates SIDCC / PSIDTS)
        await _client.RefreshCookiesAsync(ct);

        // 1. Fetch all Watch Later videos
        List<WatchLaterVideo> allVideos = await _client.GetWatchLaterVideosAsync(ct);

        if (allVideos.Count == 0)
        {
            _logger.LogInformation("Watch Later playlist is empty. Nothing to do.");
            return;
        }

        _logger.LogInformation("Found {Count} video(s) in Watch Later", allVideos.Count);

        // 2. Fetch Watch History with startPercent progress data
        Dictionary<string, int> historyProgress =
            await _client.GetWatchHistoryAsync(_settings.HistoryMaxPages, ct);

        _logger.LogInformation("Collected progress data for {Count} video(s) from Watch History",
            historyProgress.Count);

        // 3. Cross-reference: WL videos whose history startPercent >= threshold
        var candidates = new List<(WatchLaterVideo Video, int StartPercent)>();

        foreach (var video in allVideos)
        {
            if (historyProgress.TryGetValue(video.VideoId, out int startPercent)
                && startPercent >= _settings.WatchPercentageThreshold)
            {
                candidates.Add((video, startPercent));
            }
        }

        _logger.LogInformation(
            "{CandidateCount} of {TotalCount} Watch Later video(s) have startPercent >= {Threshold}%",
            candidates.Count, allVideos.Count, _settings.WatchPercentageThreshold);

        if (candidates.Count == 0)
        {
            _logger.LogInformation("No videos meet the watch threshold. Nothing to remove.");
            return;
        }

        // 4. Log candidates (include WATCHED badge for context)
        foreach (var (v, pct) in candidates)
        {
            _logger.LogInformation(
                "  [{Badge}] startPercent={Pct}% — {Title} (https://youtu.be/{VideoId})",
                v.PlaybackStatus ?? "—", pct, v.Title, v.VideoId);
        }

        // 5. Remove (or simulate)
        var toRemove = candidates.Select(c => c.Video).ToList();

        if (_settings.DryRun)
        {
            _logger.LogWarning("DRY RUN enabled — skipping actual removal of {Count} video(s)", toRemove.Count);
        }
        else
        {
            int removed = await _client.RemoveVideosAsync(toRemove, ct);
            _logger.LogInformation("Successfully removed {Removed} of {Total} video(s)",
                removed, toRemove.Count);
        }

        _logger.LogInformation("── Cleanup cycle complete ──");
    }

    private static TimeSpan CalculateBackoff(int failures)
    {
        // Exponential back-off: 1 min, 2 min, 4 min, 8 min, … capped at MaxBackoff
        double minutes = Math.Pow(2, failures - 1);
        var delay = TimeSpan.FromMinutes(minutes);
        return delay > MaxBackoff ? MaxBackoff : delay;
    }
}
