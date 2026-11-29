namespace WarpXray.Core;

/// <summary>Расписание автообновления подписок: интервал в минутах и момент следующего запуска.</summary>
public static class SubscriptionSchedule
{
    public static readonly int[] Intervals = { 15, 30, 60, 180, 360, 720, 1440 };

    public static TimeSpan Interval(AppSettings settings) =>
        TimeSpan.FromMinutes(settings.SubscriptionUpdateMinutes > 0 ? settings.SubscriptionUpdateMinutes : 60);

    public static bool IsDue(AppSettings settings, DateTime now) =>
        settings.AutoUpdateSubscriptions &&
        (settings.LastSubscriptionUpdate == null ||
         now - settings.LastSubscriptionUpdate.Value >= Interval(settings));

    public static DateTime? NextRun(AppSettings settings)
    {
        if (!settings.AutoUpdateSubscriptions) return null;
        return (settings.LastSubscriptionUpdate ?? DateTime.Now) + Interval(settings);
    }

    public static string IntervalText(AppSettings settings) => settings.SubscriptionUpdateMinutes switch
    {
        <= 15 => "каждые 15 минут",
        30 => "каждые 30 минут",
        60 => "каждый час",
        180 => "каждые 3 часа",
        360 => "каждые 6 часов",
        720 => "каждые 12 часов",
        _ => "раз в сутки"
    };

    public static string Label(int minutes) => minutes switch
    {
        15 => "15 минут",
        30 => "30 минут",
        60 => "1 час",
        180 => "3 часа",
        360 => "6 часов",
        720 => "12 часов",
        1440 => "24 часа",
        _ => $"{minutes} минут"
    };
}