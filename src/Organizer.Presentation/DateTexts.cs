namespace Organizer.Presentation;

/// <summary>The short date texts of lists and pages, in the current culture's month names.</summary>
public static class DateTexts
{
    /// <summary>Short human form of a timestamp: "just now", "5 min ago", "3 h ago", "yesterday", "4 days ago", "12 Mar", "12 Mar 2024".</summary>
    public static string Relative(DateTimeOffset time, DateTimeOffset now)
    {
        TimeSpan age = now - time;
        if (age < TimeSpan.FromMinutes(1))
        {
            return "just now";
        }

        if (age < TimeSpan.FromHours(1))
        {
            return $"{(int)age.TotalMinutes} min ago";
        }

        DateTime local = time.ToLocalTime().Date;
        DateTime today = now.ToLocalTime().Date;
        int days = (today - local).Days;
        return days switch
        {
            <= 0 => $"{Math.Max(1, (int)age.TotalHours)} h ago",
            1 => "yesterday",
            < 7 => $"{days} days ago",
            _ => local.Year == today.Year ? local.ToString("d MMM") : local.ToString("d MMM yyyy"),
        };
    }

    /// <summary>Due date as "Today", "Tomorrow", "Yesterday", "12 Mar" or "12 Mar 2024"; empty without one.</summary>
    public static string Due(DateOnly? due, DateOnly today)
    {
        if (due is not { } date)
        {
            return "";
        }

        int days = date.DayNumber - today.DayNumber;
        return days switch
        {
            0 => "Today",
            1 => "Tomorrow",
            -1 => "Yesterday",
            _ => date.Year == today.Year ? date.ToString("d MMM") : date.ToString("d MMM yyyy"),
        };
    }
}
