using System.Globalization;
using CodexQuotaCore;

namespace CodexQuotaTray;

internal static class QuotaText
{
    internal static string Tooltip(CodexQuotaSnapshot snapshot, ResetTimeWindow resetTimeWindow, QuotaSource source,
        AntigravityPool antigravityPool = AntigravityPool.Lowest)
    {
        var sourceName = source switch
        {
            QuotaSource.VolcengineAgentPlan => "火山引擎",
            QuotaSource.Antigravity => "Antigravity",
            _ => "Codex"
        };
        if (source == QuotaSource.Antigravity) return AntigravityTooltip(snapshot, antigravityPool);
        var hasFiveHourReset = snapshot.Primary.IsAvailable && snapshot.Primary.ResetsAt is not null;
        var primary = hasFiveHourReset
            ? $"5小时 {snapshot.Primary.RemainingPercent:0}%" + (resetTimeWindow == ResetTimeWindow.FiveHour
                ? $" 重置 {snapshot.Primary.ResetsAt!.Value.LocalDateTime:HH:mm}"
                : string.Empty)
            : string.Empty;
        var week = snapshot.Secondary.IsAvailable
            ? $"周 {snapshot.Secondary.RemainingPercent:0}%" + (resetTimeWindow == ResetTimeWindow.Week && snapshot.Secondary.ResetsAt is not null
                ? $" 重置 {snapshot.Secondary.ResetsAt.Value.LocalDateTime:MM/dd HH:mm}"
                : string.Empty)
            : string.Empty;
        var resetCards = string.Empty;
        if (ShowResetCards(snapshot, source))
        {
            resetCards = $"重置卡 {snapshot.AvailableResetCredits}";
            if (NextResetCardExpiry(snapshot) is { } expiry) resetCards += $" 到期 {expiry}";
        }
        var details = string.Join(" ", new[] { primary, week, resetCards }.Where(value => value.Length > 0));
        var today = source switch
        {
            QuotaSource.VolcengineAgentPlan => "",
            QuotaSource.Antigravity when snapshot.LastSevenDays.Count == 0 => " 今日 --",
            _ => $" 今日 {FormatTokens(snapshot.TodayTokens)}"
        };
        var text = (details.Length == 0 ? sourceName : $"{sourceName} {details}") + today;
        return text.Length <= 63 ? text : text[..63];
    }

    private static string AntigravityTooltip(CodexQuotaSnapshot snapshot, AntigravityPool pool)
    {
        var (bucket, label) = QuotaSummary.GetAntigravityReading(snapshot, pool);
        var today = snapshot.LastSevenDays.Count == 0 ? " 今日 --" : $" 今日 {FormatTokens(snapshot.TodayTokens)}";
        if (!bucket.IsAvailable) return "Antigravity" + today;

        var reset = bucket.ResetsAt is { } time
            ? " 重置 " + time.LocalDateTime.ToString(bucket.WindowMinutes <= 300 ? "HH:mm" : "MM/dd HH:mm", CultureInfo.InvariantCulture)
            : string.Empty;
        var text = $"Antigravity {label.Replace(" 小时额度", "小时").Replace(" 周额度", " 周").Replace(" + ", "+")} {bucket.RemainingPercent:0}%{reset}{today}";
        return text.Length <= 63 ? text : text[..63];
    }

    internal static bool ShowResetCards(CodexQuotaSnapshot snapshot, QuotaSource source) =>
        source == QuotaSource.Codex && snapshot.AvailableResetCredits is int count &&
        (count > 0 || snapshot.Primary.ResetsAt is null);

    internal static string? NextResetCardExpiry(CodexQuotaSnapshot snapshot) =>
        snapshot.ResetCreditExpirations.Min() is { } expiry ? FormatExpiry(expiry) : null;

    internal static IReadOnlyList<string> ResetCardExpiryRows(CodexQuotaSnapshot snapshot)
    {
        if (snapshot.AvailableResetCredits is not int count || count <= 0) return [];

        var lines = snapshot.ResetCreditExpirations
            .OrderBy(expiry => expiry is null)
            .ThenBy(expiry => expiry)
            .Select(expiry => expiry is { } time ? $"到期 {FormatExpiry(time)}" : "无到期时间")
            .ToList();
        var unknown = count - lines.Count;
        if (unknown > 0) lines.Add($"{unknown} 张到期时间暂不可用");
        return lines;
    }

    private static string FormatExpiry(DateTimeOffset expiry) =>
        expiry.LocalDateTime.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);

    private static string FormatTokens(long tokens)
    {
        if (tokens >= 1_000_000)
        {
            return $"{tokens / 1_000_000.0:0.#}M";
        }

        if (tokens >= 1_000)
        {
            return $"{tokens / 1_000.0:0.#}K";
        }

        return tokens.ToString("0");
    }
}
