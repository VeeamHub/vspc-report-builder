using System;
using System.Globalization;
using System.Linq;

namespace ReportBuilder.Service.Reports;

public static class ScheduleCalculator
{
    public static bool TryParseTime(string? value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static bool TryFindTimeZone(string? id, out TimeZoneInfo timeZone)
    {
        timeZone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }

    /// <summary>Returns the first scheduled occurrence strictly after <paramref name="afterUtc"/>, or null if scheduling is disabled.</summary>
    public static DateTime? GetNextRunUtc(ReportSchedule schedule, DateTime afterUtc)
    {
        if (!schedule.Enabled || !TryParseTime(schedule.Time, out var time) || !TryFindTimeZone(schedule.TimeZoneId, out var zone))
        {
            return null;
        }

        afterUtc = DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(afterUtc, zone);

        if (schedule.Frequency == ScheduleFrequency.Hourly)
        {
            var hourStart = new DateTime(localNow.Year, localNow.Month, localNow.Day, localNow.Hour, 0, 0, DateTimeKind.Unspecified);
            for (var i = 0; i <= 48; i++)
            {
                var candidate = ToUtc(hourStart.AddHours(i).AddMinutes(time.Minute), zone);
                if (candidate > afterUtc)
                {
                    return candidate;
                }
            }
            return null;
        }

        var daysOfWeek = schedule.DaysOfWeek.Count > 0 ? schedule.DaysOfWeek : Enum.GetValues<DayOfWeek>().ToList();
        for (var i = 0; i <= 400; i++)
        {
            var date = localNow.Date.AddDays(i);
            var matches = schedule.Frequency switch
            {
                ScheduleFrequency.Daily => true,
                ScheduleFrequency.Weekly => daysOfWeek.Contains(date.DayOfWeek),
                ScheduleFrequency.Monthly => date.Day == Math.Min(schedule.DayOfMonth, DateTime.DaysInMonth(date.Year, date.Month)),
                _ => false,
            };
            if (!matches)
            {
                continue;
            }

            var candidate = ToUtc(date.Add(time.ToTimeSpan()), zone);
            if (candidate > afterUtc)
            {
                return candidate;
            }
        }

        return null;
    }

    private static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // Times skipped by a DST transition are moved forward to the first valid time.
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(15);
        }
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
