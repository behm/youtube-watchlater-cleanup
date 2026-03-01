namespace YouTubeWatchLaterCleanup;

/// <summary>
/// Represents a video in the Watch Later playlist.
/// </summary>
/// <param name="VideoId">The YouTube video ID (e.g. "dQw4w9WgXcQ").</param>
/// <param name="SetVideoId">The playlist-specific item ID required for removal.</param>
/// <param name="Title">The video title.</param>
/// <param name="PlaybackStatus">
/// The playback status text from YouTube's <c>thumbnailOverlayPlaybackStatusRenderer</c>.
/// Known values: "WATCHED" for fully-watched videos, or <c>null</c> when absent.
/// </param>
/// <param name="PercentDurationWatched">
/// Percentage from <c>thumbnailOverlayResumePlaybackRenderer</c> (0–100), or <c>null</c>.
/// Note: YouTube may report stale/low values even for fully-watched videos.
/// The <paramref name="PlaybackStatus"/> badge is the authoritative signal.
/// </param>
public sealed record WatchLaterVideo(
    string VideoId,
    string SetVideoId,
    string Title,
    string? PlaybackStatus,
    int? PercentDurationWatched);
