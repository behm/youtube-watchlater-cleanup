using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using YouTubeWatchLaterCleanup;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

// Bind settings
builder.Services.Configure<YouTubeSettings>(
    builder.Configuration.GetSection(YouTubeSettings.SectionName));

// Register the InnerTube auth handler and its cookie store
builder.Services.AddSingleton<CookieJar>();
builder.Services.AddTransient<InnerTubeAuthHandler>();

// Register the typed HTTP client with the auth handler
builder.Services
    .AddHttpClient<YouTubeInnerTubeClient>()
    .AddHttpMessageHandler<InnerTubeAuthHandler>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        // Disable automatic cookie handling so our manual Cookie header is not stripped
        UseCookies = false
    });

// Register the background cleanup service
builder.Services.AddHostedService<WatchLaterCleanupService>();

var app = builder.Build();
await app.RunAsync();
