namespace PokeTokenBar.Core;

public sealed class EggPrayerRefreshGate
{
    public const int PrayersPerRefresh = 30;
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(30);
    private long _lastCount;
    private long _refreshedMilestone;
    private DateTimeOffset? _lastRefresh;

    public bool TryRequestRefresh(long count, DateTimeOffset now)
    {
        if (count < _lastCount) _refreshedMilestone = 0;
        _lastCount = Math.Max(0, count);
        var milestone = _lastCount / PrayersPerRefresh;
        if (milestone <= _refreshedMilestone || (_lastRefresh is { } last && now - last < MinimumInterval)) return false;
        _refreshedMilestone = milestone;
        _lastRefresh = now;
        return true;
    }
}

public static class EggPrayerInteraction
{
    private static readonly string[] Quips =
    [
        "어떤 친구가 기다리고 있을까요?", "응원이 알 속까지 전해졌어요.", "조금씩 가까워지는 만남이에요.",
        "알도 이 정성을 알고 있을 거예요.", "함께 작업하며 기다려 볼까요?", "응원이 차곡차곡 쌓이고 있어요.",
        "부화하는 순간이 더 기대되네요.", "아주 든든한 응원단이에요.", "알에게 들려줄 이야기가 많겠어요.",
        "이 만남을 정말 기다리고 있군요.", "기다림에도 마음이 가득해요."
    ];

    public static string HoverLine(long count) => $"기도 {Math.Max(0, count):N0}회 · "
        + Quips[(int)Math.Min(Math.Max(0, count) / EggPrayerRefreshGate.PrayersPerRefresh, Quips.Length - 1)];
}
