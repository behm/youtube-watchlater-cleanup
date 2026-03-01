# YouTube Watch Later Cleanup

A .NET console application that automatically removes watched videos from your YouTube **Watch Later** playlist.

YouTube's official Data API v3 has blocked access to the Watch Later playlist since 2016, so this tool uses YouTube's internal InnerTube API with your browser session cookies for authentication.

## How It Works

1. Authenticates to YouTube using cookies you export from your browser
2. Fetches all videos in your Watch Later playlist
3. Fetches your Watch History (paginated, configurable depth) and cross-references it against the Watch Later list
4. For each Watch Later video that appears in your history, checks per-video watch progress via the InnerTube `/next` endpoint
5. Videos whose progress meets the threshold (default ≥90%) are removed — videos in history with no progress data are treated as fully watched (100%)
6. Repeats on a configurable interval (default: every 6 hours)

> **Why two phases?** YouTube's playlist API does not return watch-progress data. The app first does a cheap bulk cross-reference against Watch History, then only makes expensive per-video `/next` calls for the candidates that actually appear in your history.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later
- A YouTube account with videos in your Watch Later playlist
- Browser cookies exported from an active YouTube session

## Setup

### 1. Export YouTube Cookies

1. Open **Chrome** (or Edge) and go to [youtube.com](https://www.youtube.com)
2. Make sure you are **signed in** to the YouTube account you want to clean up
3. Press **F12** to open Developer Tools
4. Go to the **Network** tab
5. Reload the page (F5)
6. Click on any request to `www.youtube.com` (e.g. the first document request)
7. In the **Headers** pane, find the **Cookie** request header
8. **Right-click** the `Cookie` header value → **Copy value**

   This copies the entire raw cookie string containing all cookies YouTube needs.

### 2. Configure the Application

Open `appsettings.json` and paste the entire Cookie header value:

```json
{
  "YouTube": {
    "CookieHeader": "paste-entire-cookie-header-string-here",
    "WatchPercentageThreshold": 90,
    "PollIntervalMinutes": 360,
    "DryRun": false
  }
}
```

> **Tip:** The cookie string will be very long (thousands of characters). That's normal — it includes all the cookies YouTube needs for authentication.

#### Configuration Options

| Setting | Default | Description |
|---|---|---|
| `CookieHeader` | `""` | Raw Cookie header string from browser DevTools (preferred method) |
| `WatchPercentageThreshold` | `90` | Minimum % watched to consider a video "watched" (0–100) |
| `PollIntervalMinutes` | `360` | How often to run cleanup (in minutes). Default is 6 hours. |
| `DryRun` | `false` | When `true`, logs which videos would be removed without actually removing them |
| `RemovalBatchSize` | `20` | Number of videos to remove per API call |
| `HistoryMaxPages` | `10` | Number of Watch History pages to fetch (more pages = deeper history, but slower) |
| `ClientVersion` | `2.20260114.08.00` | YouTube WEB client version string. Update if requests start failing. |

### 3. First Run — Dry Run Recommended

Set `"DryRun": true` in `appsettings.json`, then run:

```bash
dotnet run --project YouTubeWatchLaterCleanup
```

Review the log output to confirm:
- Authentication is working (no 401/403 errors)
- Your Watch Later videos are listed
- The correct videos are identified as "watched"

### 4. Run for Real

Set `"DryRun": false` and run again:

```bash
dotnet run --project YouTubeWatchLaterCleanup
```

The application will run continuously:
- Clean up watched videos immediately on startup
- Sleep for the configured interval
- Repeat until stopped with `Ctrl+C`

## Log Output

A typical run looks like:

```
info: WatchLaterCleanupService[0]
      Watch Later cleanup service started. Threshold: 90%, Interval: 360 min, DryRun: False
info: WatchLaterCleanupService[0]
      ── Starting cleanup cycle ──
info: YouTubeInnerTubeClient[0]
      Fetching Watch Later playlist…
info: YouTubeInnerTubeClient[0]
      Found 75 total video(s) in Watch Later
info: YouTubeInnerTubeClient[0]
      Fetching Watch History…
info: YouTubeInnerTubeClient[0]
      Collected 1709 video IDs from Watch History (10 page(s))
info: WatchLaterCleanupService[0]
      8 of 75 Watch Later video(s) appear in Watch History
info: YouTubeInnerTubeClient[0]
      Checking watch progress for 8 video(s) via /next endpoint…
info: WatchLaterCleanupService[0]
      5 of 8 candidate(s) meet the ≥90% watched threshold
info: WatchLaterCleanupService[0]
      Successfully removed 5 of 5 watched video(s)
info: WatchLaterCleanupService[0]
      ── Cleanup cycle complete ──
info: WatchLaterCleanupService[0]
      Next cleanup cycle in 06:00:00
```

## Cookie Expiration

YouTube cookies **expire periodically** (hours to days, depending on Google's security policies). When they expire, you'll see authentication errors in the logs:

```
fail: Authentication failed (401). Your YouTube cookies have likely expired.
      Please re-export them from your browser and update appsettings.json, then restart the service.
```

When this happens, repeat the cookie export steps and restart the application.

## Important Notes

- **Unofficial API**: This tool uses YouTube's undocumented internal InnerTube API, which could change at any time. It is not endorsed by Google.
- **Terms of Service**: Automated access to YouTube outside the official API may violate YouTube's ToS. Use at your own risk.
- **Cookie Security**: Your `appsettings.json` contains sensitive session cookies. Do not commit it to source control. Consider adding it to `.gitignore` or better yet, just configure your cookie using .NET User Secrets.
