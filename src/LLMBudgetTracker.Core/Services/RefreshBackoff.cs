namespace LLMBudgetTracker.Core.Services;

public static class RefreshBackoff
{
    public const int BaseSeconds = 30;
    public const int MaxShortSeconds = 300;
    public const int LongDelaySeconds = 3600;
    public const int LongDelayThreshold = 8;

    public static int DelaySeconds(int consecutiveFailures, int intervalSeconds = LongDelaySeconds)
    {
        var ceiling = Math.Max(BaseSeconds, Math.Min(intervalSeconds, LongDelaySeconds));
        if (consecutiveFailures > LongDelayThreshold)
        {
            return ceiling;
        }

        var exponent = Math.Max(consecutiveFailures - 1, 0);
        var doubled = BaseSeconds << Math.Min(exponent, 8);
        return Math.Min(Math.Min(doubled, MaxShortSeconds), ceiling);
    }
}
