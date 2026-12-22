using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RemoteAgent.Core;

public sealed record UpdateStatus(
    string CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    string? ReleaseUrl,
    DateTimeOffset? LastCheckedAt);

public sealed class UpdateCheckerService : BackgroundService
{
    public const string CurrentVersion = "2.0.0";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/ardauca/remote-control-suite/releases/latest";

    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly ILogger<UpdateCheckerService> _logger;
    private readonly HttpClient _httpClient;
    private volatile UpdateStatus _status = new(CurrentVersion, null, false, null, null);

    public event Action<UpdateStatus>? StatusChanged;

    public UpdateStatus Status => _status;

    public UpdateCheckerService(ILogger<UpdateCheckerService> logger)
    {
        _logger = logger;
        _httpClient = new HttpClient
        {
            Timeout = RequestTimeout
        };
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RemoteControlSuite", CurrentVersion));
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await CheckOnceAsync(stoppingToken).ConfigureAwait(false);

            try
            {
                await Task.Delay(CheckInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task CheckOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(LatestReleaseApiUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("Update check returned HTTP {StatusCode}.", (int)response.StatusCode);
                UpdateStatusNoRelease();
                return;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            var root = doc.RootElement;
            string? tagName = root.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
                ? tagProp.GetString()?.Trim()
                : null;
            string? htmlUrl = root.TryGetProperty("html_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString()?.Trim()
                : null;

            string? safeUrl = null;
            if (!string.IsNullOrWhiteSpace(htmlUrl) &&
                Uri.TryCreate(htmlUrl, UriKind.Absolute, out var parsedUri) &&
                string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                safeUrl = parsedUri.ToString();
            }

            string? normalizedLatest = string.IsNullOrWhiteSpace(tagName)
                ? null
                : tagName.TrimStart('v', 'V');

            bool isNewer = TryParseVersion(normalizedLatest, out var latestVer) &&
                           TryParseVersion(CurrentVersion, out var currentVer) &&
                           latestVer > currentVer;

            var next = new UpdateStatus(
                CurrentVersion,
                normalizedLatest,
                isNewer,
                isNewer ? safeUrl : null,
                DateTimeOffset.UtcNow);

            _status = next;
            if (isNewer)
            {
                _logger.LogInformation("New version available: {LatestVersion} (current: {CurrentVersion})", normalizedLatest, CurrentVersion);
            }
            StatusChanged?.Invoke(next);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Host shutting down
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Passive update check skipped (offline or unreachable).");
        }
    }

    private void UpdateStatusNoRelease()
    {
        var prev = _status;
        _status = new UpdateStatus(CurrentVersion, prev.LatestVersion, prev.UpdateAvailable, prev.ReleaseUrl, DateTimeOffset.UtcNow);
    }

    private static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim().TrimStart('v', 'V');
        var dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0)
        {
            cleaned = cleaned[..dashIdx];
        }

        var plusIdx = cleaned.IndexOf('+');
        if (plusIdx >= 0)
        {
            cleaned = cleaned[..plusIdx];
        }

        if (!Version.TryParse(cleaned, out var parsed) || parsed == null)
        {
            return false;
        }

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build));
        return true;
    }

    public override void Dispose()
    {
        _httpClient.Dispose();
        base.Dispose();
    }
}
