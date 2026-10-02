using System.Globalization;

namespace Organizer.Presentation.Tests;

public sealed class DateTextsTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public DateTextsTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB"); // month names are the culture's
    }

    public void Dispose() => CultureInfo.CurrentCulture = _culture;

    private static readonly DateTimeOffset Now = new(2026, 10, 1, 15, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 1, 15, 0, 0)));

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(0.5, "just now")]
    [InlineData(5, "5 min ago")]
    [InlineData(59, "59 min ago")]
    [InlineData(61, "1 h ago")]
    [InlineData(14 * 60, "14 h ago")]
    public void Recent_times_count_minutes_and_hours(double minutesAgo, string expected)
    {
        DateTexts.Relative(Now.AddMinutes(-minutesAgo), Now).Should().Be(expected);
    }

    [Fact]
    public void Older_times_count_calendar_days_then_show_the_date()
    {
        DateTexts.Relative(Now.AddDays(-1), Now).Should().Be("yesterday");
        DateTexts.Relative(Now.AddDays(-4), Now).Should().Be("4 days ago");
        DateTexts.Relative(Now.AddDays(-20), Now).Should().Be("11 Sept");
        DateTexts.Relative(Now.AddYears(-1), Now).Should().Be("1 Oct 2025");
    }

    [Fact]
    public void A_time_in_the_future_reads_as_just_now()
    {
        DateTexts.Relative(Now.AddHours(2), Now).Should().Be("just now");
    }

    [Fact]
    public void Due_dates_name_the_days_around_today()
    {
        var today = new DateOnly(2026, 10, 1);

        DateTexts.Due(today, today).Should().Be("Today");
        DateTexts.Due(today.AddDays(1), today).Should().Be("Tomorrow");
        DateTexts.Due(today.AddDays(-1), today).Should().Be("Yesterday");
        DateTexts.Due(new DateOnly(2026, 12, 24), today).Should().Be("24 Dec");
        DateTexts.Due(new DateOnly(2027, 1, 5), today).Should().Be("5 Jan 2027");
        DateTexts.Due(null, today).Should().BeEmpty();
    }
}
