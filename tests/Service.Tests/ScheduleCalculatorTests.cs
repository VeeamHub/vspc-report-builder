using System;
using System.Collections.Generic;
using System.Linq;
using ReportBuilder.Service.Reports;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class ScheduleCalculatorTests
{
    private static readonly DateTime Now = new(2026, 10, 2, 14, 30, 0, DateTimeKind.Utc); // Friday

    [Fact]
    public void Disabled_ReturnsNull()
    {
        var schedule = new ReportSchedule { Enabled = false, Frequency = ScheduleFrequency.Daily, Time = "08:00" };
        Assert.Null(ScheduleCalculator.GetNextRunUtc(schedule, Now));
    }

    [Fact]
    public void Hourly_UsesMinuteOfTime()
    {
        var schedule = new ReportSchedule { Enabled = true, Frequency = ScheduleFrequency.Hourly, Time = "00:45" };
        Assert.Equal(new DateTime(2026, 10, 2, 14, 45, 0, DateTimeKind.Utc), ScheduleCalculator.GetNextRunUtc(schedule, Now));
    }

    [Fact]
    public void Daily_LaterToday_And_Tomorrow()
    {
        var later = new ReportSchedule { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "15:00" };
        Assert.Equal(new DateTime(2026, 10, 2, 15, 0, 0, DateTimeKind.Utc), ScheduleCalculator.GetNextRunUtc(later, Now));

        var earlier = new ReportSchedule { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "08:00" };
        Assert.Equal(new DateTime(2026, 10, 3, 8, 0, 0, DateTimeKind.Utc), ScheduleCalculator.GetNextRunUtc(earlier, Now));
    }

    [Fact]
    public void Weekly_PicksNextSelectedDay()
    {
        var schedule = new ReportSchedule
        {
            Enabled = true,
            Frequency = ScheduleFrequency.Weekly,
            Time = "09:00",
            DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Wednesday },
        };
        Assert.Equal(new DateTime(2026, 10, 5, 9, 0, 0, DateTimeKind.Utc), ScheduleCalculator.GetNextRunUtc(schedule, Now));
    }

    [Fact]
    public void Monthly_ClampsToLastDayOfMonth()
    {
        var schedule = new ReportSchedule { Enabled = true, Frequency = ScheduleFrequency.Monthly, Time = "06:00", DayOfMonth = 31 };
        var first = ScheduleCalculator.GetNextRunUtc(schedule, Now);
        Assert.Equal(new DateTime(2026, 10, 31, 6, 0, 0, DateTimeKind.Utc), first);
        Assert.Equal(new DateTime(2026, 11, 30, 6, 0, 0, DateTimeKind.Utc), ScheduleCalculator.GetNextRunUtc(schedule, first!.Value));
    }

    [Fact]
    public void TimeZone_IsApplied()
    {
        var zoneId = TimeZoneInfo.GetSystemTimeZones().Any(z => z.Id == "America/New_York") ? "America/New_York" : "Eastern Standard Time";
        var schedule = new ReportSchedule { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "08:00", TimeZoneId = zoneId };
        // 08:00 EDT (UTC-4) on 2026-10-03.
        Assert.Equal(new DateTime(2026, 10, 3, 12, 0, 0, DateTimeKind.Utc), ScheduleCalculator.GetNextRunUtc(schedule, Now));
    }

    [Fact]
    public void InvalidTime_ReturnsNull()
    {
        var schedule = new ReportSchedule { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "25:00" };
        Assert.Null(ScheduleCalculator.GetNextRunUtc(schedule, Now));
    }
}
