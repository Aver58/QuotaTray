using System.Globalization;
using System.Text.Json;

namespace CodexQuotaCore;

public sealed class CodexQuotaReader
{
    private readonly string _codexHome;
    private readonly TimeZoneInfo _localTimeZone;
    private readonly LiveUsageReader _liveUsageReader;
    private readonly Dictionary<string, SessionUsage> _sessionCache = new(StringComparer.OrdinalIgnoreCase);

    public CodexQuotaReader(string? codexHome = null, TimeZoneInfo? localTimeZone = null)
    {
        _codexHome = ResolveCodexHome(codexHome);
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
        _liveUsageReader = new LiveUsageReader(_codexHome);
    }

    public CodexQuotaSnapshot ReadSnapshot(DateTimeOffset? now = null, bool includeLiveQuota = true)
    {
        var localNow = TimeZoneInfo.ConvertTime(now ?? DateTimeOffset.UtcNow, _localTimeZone);
        var dayTotals = SeedLastSevenDays(DateOnly.FromDateTime(localNow.DateTime));
        var recent = new RecentTokenUsage(localNow);
        var latest = default(TokenCountEvent);
        var latestFiveHour = default(QuotaSample);
        var latestWeek = default(QuotaSample);
        var sessions = ReadRecentSessions(localNow);

        foreach (var session in sessions)
        {
            foreach (var (timestamp, tokens) in session.Deltas)
            {
                var localEventTime = TimeZoneInfo.ConvertTime(timestamp, _localTimeZone);
                var eventDate = DateOnly.FromDateTime(localEventTime.DateTime);
                if (timestamp <= localNow && dayTotals.TryGetValue(eventDate, out var total))
                {
                    dayTotals[eventDate] = total + tokens;
                }
                recent.Add(timestamp.ToUnixTimeSeconds(), tokens);
            }

            if (session.Latest is { } sample && (latest is null || sample.Timestamp > latest.Timestamp)) latest = sample;
            latestFiveHour = Newest(latestFiveHour, session.FiveHour);
            latestWeek = Newest(latestWeek, session.Week);
        }

        var orderedDays = dayTotals
            .OrderBy(pair => pair.Key)
            .Select(pair => new DailyTokenUsage(pair.Key, pair.Value))
            .ToArray();
        var today = DateOnly.FromDateTime(localNow.DateTime);
        var liveUsage = includeLiveQuota
            ? _liveUsageReader.Read()
            : LiveUsageResult.Failed("已跳过 Codex 实时额度查询。");

        QuotaBucket primary;
        QuotaBucket secondary;
        int? availableResetCredits;
        DateTimeOffset? latestEventAt;
        string source;
        string status;

        if (liveUsage.IsSuccess)
        {
            primary = FindBucket(liveUsage.Buckets, IsFiveHourWindow) ?? QuotaBucket.Unavailable(300);
            secondary = FindBucket(liveUsage.Buckets, IsWeekWindow) ?? QuotaBucket.Unavailable(10080);
            availableResetCredits = liveUsage.AvailableResetCredits;
            latestEventAt = liveUsage.RetrievedAt;
            source = liveUsage.Source;
            status = BuildLiveStatus(liveUsage.Status, primary, secondary, sessions.Count);
        }
        else
        {
            primary = latestFiveHour?.Bucket ?? QuotaBucket.Unavailable(300);
            secondary = latestWeek?.Bucket ?? QuotaBucket.Unavailable(10080);
            availableResetCredits = null;
            latestEventAt = latest?.Timestamp;
            source = latest?.SourcePath ?? Path.Combine(_codexHome, "sessions");
            status = BuildFallbackStatus(liveUsage.Status, latest, sessions.Count);
        }

        return new CodexQuotaSnapshot(
            latestEventAt,
            primary,
            secondary,
            QuotaBucket.Unavailable(1440),
            QuotaBucket.Unavailable(43200),
            availableResetCredits,
            dayTotals.GetValueOrDefault(today),
            orderedDays,
            source,
            status
        )
        {
            Last24Hours = latest is null ? Array.Empty<TimedTokenUsage>() : recent.GetIntervals(),
            ResetCreditExpirations = liveUsage.ResetCreditExpirations
        };
    }

    private static string ResolveCodexHome(string? codexHome)
    {
        if (!string.IsNullOrWhiteSpace(codexHome))
        {
            return Environment.ExpandEnvironmentVariables(codexHome);
        }

        var envHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(envHome))
        {
            return Environment.ExpandEnvironmentVariables(envHome);
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, ".codex");
    }

    private Dictionary<DateOnly, long> SeedLastSevenDays(DateOnly today)
    {
        var result = new Dictionary<DateOnly, long>();
        for (var offset = 6; offset >= 0; offset--)
        {
            result[today.AddDays(-offset)] = 0;
        }

        return result;
    }

    private IEnumerable<string> EnumerateRecentSessionFiles(DateTimeOffset localNow)
    {
        var sessionsRoot = Path.Combine(_codexHome, "sessions");
        if (!Directory.Exists(sessionsRoot))
        {
            yield break;
        }

        var today = DateOnly.FromDateTime(localNow.DateTime);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var offset = 7; offset >= 0; offset--)
        {
            var day = today.AddDays(-offset);
            var path = Path.Combine(
                sessionsRoot,
                day.Year.ToString("0000", CultureInfo.InvariantCulture),
                day.Month.ToString("00", CultureInfo.InvariantCulture),
                day.Day.ToString("00", CultureInfo.InvariantCulture)
            );

            if (!Directory.Exists(path))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(path, "*.jsonl", SearchOption.TopDirectoryOnly))
            {
                if (seen.Add(file))
                {
                    yield return file;
                }
            }
        }
    }

    private List<SessionUsage> ReadRecentSessions(DateTimeOffset localNow)
    {
        // Callers can request snapshots concurrently. Network quota reads do not hold this lock.
        lock (_sessionCache)
        {
            var sessions = new List<SessionUsage>();
            var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in EnumerateRecentSessionFiles(localNow))
            {
                try
                {
                    var file = new FileInfo(path);
                    var stamp = (file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
                    if (!_sessionCache.TryGetValue(path, out var session) || session.Stamp != stamp)
                    {
                        session = ReadSession(path, stamp);
                        _sessionCache[path] = session;
                    }
                    observed.Add(path);
                    sessions.Add(session);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // Codex can archive a session between directory enumeration and opening it.
                }
            }

            foreach (var path in _sessionCache.Keys.Where(path => !observed.Contains(path)).ToArray())
                _sessionCache.Remove(path);
            return sessions;
        }
    }

    private static SessionUsage ReadSession(string path, (long, DateTime, DateTime) stamp)
    {
        var deltas = new List<TokenDelta>();
        TokenCountEvent? latest = null;
        QuotaSample? fiveHour = null, week = null;
        foreach (var tokenEvent in ReadTokenEvents(path))
        {
            if (tokenEvent.TokensSpent > 0) deltas.Add(new TokenDelta(tokenEvent.Timestamp, tokenEvent.TokensSpent));
            if (latest is null || tokenEvent.Timestamp > latest.Timestamp) latest = tokenEvent;
            foreach (var bucket in tokenEvent.RateLimitBuckets)
            {
                if (IsFiveHourWindow(bucket.WindowMinutes) && (fiveHour is null || tokenEvent.Timestamp > fiveHour.Timestamp))
                    fiveHour = new QuotaSample(tokenEvent.Timestamp, bucket);
                if (IsWeekWindow(bucket.WindowMinutes) && (week is null || tokenEvent.Timestamp > week.Timestamp))
                    week = new QuotaSample(tokenEvent.Timestamp, bucket);
            }
        }
        return new SessionUsage(stamp, deltas, latest, fiveHour, week);
    }

    private static QuotaSample? Newest(QuotaSample? previous, QuotaSample? next) =>
        next is not null && (previous is null || next.Timestamp > previous.Timestamp) ? next : previous;

    private static IEnumerable<TokenCountEvent> ReadTokenEvents(string path)
    {
        long? previousTotal = null;
        long countedWithoutTotal = 0;

        foreach (var line in CodexTokenLog.Read(path))
        {
            TokenCountEvent? tokenEvent;
            try
            {
                tokenEvent = ParseTokenEvent(line, path);
            }
            catch (JsonException)
            {
                tokenEvent = null;
            }
            catch (InvalidOperationException)
            {
                tokenEvent = null;
            }

            if (tokenEvent is null)
            {
                continue;
            }

            var tokens = tokenEvent.TokensSpent;
            if (tokenEvent.SessionTotal is long total)
            {
                if (previousTotal is long previous && total >= previous)
                {
                    // Quota-only events can repeat a request with an unchanged session total.
                    var increase = total - previous;
                    tokens = Math.Max(0, increase - countedWithoutTotal);
                    countedWithoutTotal = Math.Max(0, countedWithoutTotal - increase);
                }
                else
                {
                    countedWithoutTotal = 0;
                }
                previousTotal = total;
            }
            else if (previousTotal.HasValue)
            {
                countedWithoutTotal += tokens;
            }

            yield return tokenEvent with { TokensSpent = tokens };
        }
    }

    private static TokenCountEvent? ParseTokenEvent(ReadOnlyMemory<byte> jsonLine, string sourcePath)
    {
        using var doc = JsonDocument.Parse(jsonLine);
        var root = doc.RootElement;

        if (!root.TryGetProperty("timestamp", out var timestampElement) ||
            !DateTimeOffset.TryParse(timestampElement.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp))
        {
            return null;
        }

        if (!root.TryGetProperty("type", out var typeElement) || typeElement.GetString() != "event_msg")
        {
            return null;
        }

        if (!root.TryGetProperty("payload", out var payload) ||
            !payload.TryGetProperty("type", out var payloadType) ||
            payloadType.GetString() != "token_count")
        {
            return null;
        }

        var hasUsage = payload.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object;
        var lastTokens = hasUsage ? ReadTokenTotal(info, "last_token_usage") ?? 0 : 0;
        var sessionTotal = hasUsage ? ReadTokenTotal(info, "total_token_usage") : null;
        var buckets = ReadBuckets(payload);

        return new TokenCountEvent(timestamp, lastTokens, sessionTotal, buckets, sourcePath);
    }

    private static long? ReadTokenTotal(JsonElement info, string key)
    {
        if (!info.TryGetProperty(key, out var usage) || usage.ValueKind != JsonValueKind.Object ||
            !usage.TryGetProperty("total_tokens", out var count))
        {
            return null;
        }
        return count.ValueKind switch
        {
            JsonValueKind.Number when count.TryGetInt64(out var value) && value >= 0 => value,
            JsonValueKind.String when long.TryParse(count.GetString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var value) && value >= 0 => value,
            _ => null
        };
    }

    private static IReadOnlyList<QuotaBucket> ReadBuckets(JsonElement payload)
    {
        if (!payload.TryGetProperty("rate_limits", out var rateLimits) || rateLimits.ValueKind != JsonValueKind.Object)
        {
            return Array.Empty<QuotaBucket>();
        }

        var buckets = new List<QuotaBucket>();
        AddBucket(rateLimits, "primary", 300, buckets);
        AddBucket(rateLimits, "secondary", 10080, buckets);
        return buckets;
    }

    private static void AddBucket(JsonElement rateLimits, string name, int fallbackWindowMinutes, ICollection<QuotaBucket> buckets)
    {
        if (!rateLimits.TryGetProperty(name, out var bucket) || bucket.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var usedPercent = bucket.TryGetProperty("used_percent", out var usedElement)
            ? Math.Clamp(ReadDouble(usedElement), 0, 100)
            : 0;
        var windowMinutes = bucket.TryGetProperty("window_minutes", out var windowElement)
            ? (int)ReadInt64(windowElement)
            : fallbackWindowMinutes;
        var resetsAt = bucket.TryGetProperty("resets_at", out var resetElement)
            ? ReadUnixSeconds(resetElement)
            : null;

        buckets.Add(new QuotaBucket(usedPercent, 100 - usedPercent, windowMinutes, resetsAt));
    }

    private static QuotaBucket? FindBucket(IEnumerable<QuotaBucket> buckets, Func<int, bool> matches) =>
        buckets.FirstOrDefault(bucket => matches(bucket.WindowMinutes));

    private static bool IsFiveHourWindow(int minutes) => Math.Abs(minutes - 300) <= 2;

    private static bool IsWeekWindow(int minutes) => Math.Abs(minutes - 10080) <= 5;

    private static string BuildLiveStatus(string liveStatus, QuotaBucket primary, QuotaBucket secondary, int scannedFiles)
    {
        var missing = new List<string>();
        if (!primary.IsAvailable)
        {
            missing.Add("5 小时");
        }

        if (!secondary.IsAvailable)
        {
            missing.Add("周");
        }

        var availability = missing.Count == 0
            ? ""
            : $" Codex 未提供{string.Join("和", missing)}额度。";
        return $"{liveStatus}{availability} 已从 {scannedFiles} 个会话文件统计用量。";
    }

    private static string BuildFallbackStatus(string liveStatus, TokenCountEvent? latest, int scannedFiles)
    {
        if (latest is null)
        {
            return $"{liveStatus} 最近 {scannedFiles} 个会话文件中没有用量记录。";
        }

        return $"{liveStatus} 当前显示 {latest.Timestamp.LocalDateTime:MM/dd HH:mm} 的本地额度记录。";
    }

    private static long ReadInt64(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt64(out var value) => value,
            JsonValueKind.Number => (long)element.GetDouble(),
            JsonValueKind.String when long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) => value,
            _ => 0
        };

    private static double ReadDouble(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) => value,
            _ => 0
        };

    private static DateTimeOffset? ReadUnixSeconds(JsonElement element)
    {
        var seconds = ReadInt64(element);
        return seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }

    private sealed record TokenCountEvent(
        DateTimeOffset Timestamp,
        long TokensSpent,
        long? SessionTotal,
        IReadOnlyList<QuotaBucket> RateLimitBuckets,
        string SourcePath
    );

    private readonly record struct TokenDelta(DateTimeOffset Timestamp, long Tokens);

    private sealed record SessionUsage((long, DateTime, DateTime) Stamp, List<TokenDelta> Deltas,
        TokenCountEvent? Latest, QuotaSample? FiveHour, QuotaSample? Week);

    private sealed record QuotaSample(DateTimeOffset Timestamp, QuotaBucket Bucket);
}
