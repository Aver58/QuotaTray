using System.Net.Http.Headers;
using System.Text.Json;

namespace CodexQuotaCore;

internal sealed class LiveUsageReader
{
    internal const string UsageEndpoint = "https://chatgpt.com/backend-api/wham/usage";
    private const string ResetCreditsEndpoint = "https://chatgpt.com/backend-api/wham/rate-limit-reset-credits";

    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private readonly string _authPath;

    public LiveUsageReader(string codexHome)
    {
        _authPath = Path.Combine(codexHome, "auth.json");
    }

    public LiveUsageResult Read()
    {
        try
        {
            var auth = ReadAuth();
            using var response = SendGet(auth, UsageEndpoint);
            if (!response.IsSuccessStatusCode)
            {
                return LiveUsageResult.Failed($"实时额度请求返回 HTTP {(int)response.StatusCode}。");
            }

            using var document = JsonDocument.Parse(response.Content.ReadAsStream());
            var buckets = ReadBuckets(document.RootElement);
            var retrievedAt = DateTimeOffset.UtcNow;
            var availableResetCredits = ReadAvailableResetCredits(document.RootElement);
            var expirations = Array.Empty<DateTimeOffset?>();
            if (availableResetCredits is > 0)
            {
                var details = ReadResetCreditDetails(auth);
                availableResetCredits = details.AvailableCount ?? availableResetCredits;
                expirations = details.Expirations;
            }
            return new LiveUsageResult(
                true,
                retrievedAt,
                buckets,
                availableResetCredits,
                UsageEndpoint,
                "Codex 实时额度。"
            ) { ResetCreditExpirations = expirations };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            return LiveUsageResult.Failed($"暂时无法获取实时额度。{ex.Message}");
        }
    }

    private static HttpResponseMessage SendGet(AuthInfo auth, string endpoint, CancellationToken token = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        request.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", auth.AccountId);
        request.Headers.UserAgent.ParseAdd("CodexQuotaTray/1.0");
        return HttpClient.Send(request, token);
    }

    private static (int? AvailableCount, DateTimeOffset?[] Expirations) ReadResetCreditDetails(AuthInfo auth)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var response = SendGet(auth, ResetCreditsEndpoint, timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                using var document = JsonDocument.Parse(response.Content.ReadAsStream());
                return ParseResetCreditDetails(document.RootElement);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            // The detail request is optional. The usage response still supplies the count and quota.
        }

        return (null, Array.Empty<DateTimeOffset?>());
    }

    private static (int? AvailableCount, DateTimeOffset?[] Expirations) ParseResetCreditDetails(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return (null, Array.Empty<DateTimeOffset?>());

        var count = ReadResetCreditCount(root);
        var expirations = new List<DateTimeOffset?>();
        if (root.TryGetProperty("credits", out var credits) && credits.ValueKind == JsonValueKind.Array)
        {
            foreach (var credit in credits.EnumerateArray())
            {
                if (credit.ValueKind != JsonValueKind.Object || ReadString(credit, "status") != "available" ||
                    !credit.TryGetProperty("expires_at", out var expiry)) continue;

                if (expiry.ValueKind == JsonValueKind.Null) expirations.Add(null);
                else if (expiry.ValueKind == JsonValueKind.String && expiry.TryGetDateTimeOffset(out var date)) expirations.Add(date);
            }
        }
        return (count, expirations.ToArray());
    }

    private AuthInfo ReadAuth()
    {
        using var stream = new FileStream(_authPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (!root.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("未找到 Codex 登录凭据。");
        }

        var accessToken = ReadString(tokens, "access_token");
        var accountId = ReadString(tokens, "account_id");
        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(accountId))
        {
            throw new InvalidOperationException("Codex 登录凭据不完整。");
        }

        return new AuthInfo(accessToken, accountId);
    }

    private static IReadOnlyList<QuotaBucket> ReadBuckets(JsonElement root)
    {
        if (!root.TryGetProperty("rate_limit", out var rateLimit) || rateLimit.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<QuotaBucket>();
        }

        var buckets = new List<QuotaBucket>();
        AddWindow(rateLimit, "primary_window", buckets);
        AddWindow(rateLimit, "secondary_window", buckets);
        return buckets;
    }

    private static int? ReadAvailableResetCredits(JsonElement root)
    {
        return root.TryGetProperty("rate_limit_reset_credits", out var resetCredits) && resetCredits.ValueKind == JsonValueKind.Object
            ? ReadResetCreditCount(resetCredits)
            : null;
    }

    private static int? ReadResetCreditCount(JsonElement credits) =>
        credits.TryGetProperty("available_count", out var count) && count.ValueKind is JsonValueKind.Number or JsonValueKind.String
            ? (int)Math.Clamp(ReadInt64(count), 0, int.MaxValue)
            : null;

    private static void AddWindow(JsonElement rateLimit, string name, ICollection<QuotaBucket> buckets)
    {
        if (!rateLimit.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var usedPercent = window.TryGetProperty("used_percent", out var usedElement)
            ? Math.Clamp(ReadDouble(usedElement), 0, 100)
            : 0;
        var windowMinutes = window.TryGetProperty("limit_window_seconds", out var durationElement)
            ? Math.Max(0, (int)Math.Round(ReadInt64(durationElement) / 60.0, MidpointRounding.AwayFromZero))
            : 0;
        var resetsAt = window.TryGetProperty("reset_at", out var resetElement)
            ? ReadUnixSeconds(resetElement)
            : null;

        if (windowMinutes > 0)
        {
            buckets.Add(new QuotaBucket(usedPercent, 100 - usedPercent, windowMinutes, resetsAt));
        }
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static long ReadInt64(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt64(out var value) => value,
            JsonValueKind.Number => (long)element.GetDouble(),
            JsonValueKind.String when long.TryParse(element.GetString(), out var value) => value,
            _ => 0
        };

    private static double ReadDouble(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.String when double.TryParse(element.GetString(), out var value) => value,
            _ => 0
        };

    private static DateTimeOffset? ReadUnixSeconds(JsonElement element)
    {
        var seconds = ReadInt64(element);
        return seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }

    private sealed record AuthInfo(string AccessToken, string AccountId);
}

internal sealed record LiveUsageResult(
    bool IsSuccess,
    DateTimeOffset? RetrievedAt,
    IReadOnlyList<QuotaBucket> Buckets,
    int? AvailableResetCredits,
    string Source,
    string Status
)
{
    public DateTimeOffset?[] ResetCreditExpirations { get; init; } = Array.Empty<DateTimeOffset?>();

    public static LiveUsageResult Failed(string status) =>
        new(false, null, Array.Empty<QuotaBucket>(), null, string.Empty, status);
}
