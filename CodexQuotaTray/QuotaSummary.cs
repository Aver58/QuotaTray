using CodexQuotaCore;

namespace CodexQuotaTray;

internal sealed record QuotaSummary(string Value, double? Fraction, string Details)
{
    internal static QuotaSummary Unavailable(string details) => new("—", null, details);

    internal static QuotaSummary FromSnapshot(QuotaSource source, CodexQuotaSnapshot snapshot, AntigravityPool antigravityPool)
    {
        var (bucket, label) = source == QuotaSource.Antigravity
            ? GetAntigravityReading(snapshot, antigravityPool)
            : GetStandardReading(source, snapshot);
        var hasCards = source == QuotaSource.Codex && snapshot.AvailableResetCredits.HasValue;
        var cardDetails = hasCards ? $"重置卡 {snapshot.AvailableResetCredits} 张" : null;
        if (hasCards && QuotaText.NextResetCardExpiry(snapshot) is { } expiry) cardDetails += $"\n最近到期 {expiry}";
        var balance = snapshot.VolcanoBalance is { } account
            ? $"可用余额 {account.AvailableBalance:N2} {account.Currency}"
            : null;

        if (!bucket.IsAvailable || !double.IsFinite(bucket.RemainingPercent))
        {
            if (hasCards)
            {
                var count = snapshot.AvailableResetCredits.GetValueOrDefault();
                return new($"{count} 张", null, cardDetails!);
            }

            return Unavailable(balance is null ? snapshot.Status : $"{snapshot.Status}\n{balance}");
        }

        var remaining = Math.Clamp(bucket.RemainingPercent, 0, 100);
        var value = $"{remaining:0}%";
        var details = $"{label}剩余 {value}";
        if (bucket.ResetsAt is { } reset)
        {
            details += $"\n重置 {reset.LocalDateTime:MM/dd HH:mm}";
        }
        if (QuotaText.ShowResetCards(snapshot, source))
        {
            details += $"\n{cardDetails}";
        }
        if (balance is not null)
        {
            details += $"\n{balance}";
        }

        return new(value, remaining / 100, details);
    }

    private static (QuotaBucket Bucket, string Label) GetStandardReading(
        QuotaSource source, CodexQuotaSnapshot snapshot)
    {
        var showCards = source == QuotaSource.Codex && snapshot.AvailableResetCredits.HasValue &&
                        snapshot.Primary.ResetsAt is null;
        if (snapshot.Primary.IsAvailable && !showCards)
        {
            return (snapshot.Primary, "5 小时额度");
        }
        if (snapshot.Secondary.IsAvailable || source == QuotaSource.Codex)
        {
            return (snapshot.Secondary, "周额度");
        }
        return snapshot.Daily.IsAvailable
            ? (snapshot.Daily, "日额度")
            : (snapshot.Monthly, "月额度");
    }

    // Setting options, indexed by AntigravityPool.
    internal static readonly string[] AntigravityPoolOptions =
        ["自动（最低）", "Gemini 5 小时", "Gemini 周", "Claude+GPT 5 小时", "Claude+GPT 周"];

    // The bucket drawn on the taskbar tray icon.
    internal static QuotaBucket TrayBucket(QuotaSource source, CodexQuotaSnapshot snapshot,
        AntigravityPool pool = AntigravityPool.Lowest) =>
        source == QuotaSource.Antigravity
            ? GetAntigravityReading(snapshot, pool).Bucket
            : snapshot.Primary.IsAvailable ? snapshot.Primary : snapshot.Secondary;

    internal static (QuotaBucket Bucket, string Label) GetAntigravityReading(CodexQuotaSnapshot snapshot,
        AntigravityPool pool = AntigravityPool.Lowest)
    {
        (QuotaBucket Bucket, string Label)[] buckets =
        [
            (snapshot.Primary, "Gemini 5 小时额度"),
            (snapshot.Secondary, "Gemini 周额度"),
            (snapshot.Daily, "Claude + GPT 5 小时额度"),
            (snapshot.Monthly, "Claude + GPT 周额度")
        ];
        // A pinned pool wins while it is readable; otherwise fall back to the automatic choice.
        if (pool != AntigravityPool.Lowest && buckets[(int)pool - 1] is var pinned &&
            pinned.Bucket.IsAvailable && double.IsFinite(pinned.Bucket.RemainingPercent))
        {
            return pinned;
        }

        // Gemini and Claude + GPT each have a 5-hour and a weekly pool; any empty pool blocks that model
        // group, so show the pool with the least remaining quota. Ties prefer the shorter window.
        return buckets.Where(reading => reading.Bucket.IsAvailable && double.IsFinite(reading.Bucket.RemainingPercent))
            .OrderBy(reading => reading.Bucket.RemainingPercent)
            .ThenBy(reading => reading.Bucket.WindowMinutes)
            .FirstOrDefault(buckets[0]);
    }
}
