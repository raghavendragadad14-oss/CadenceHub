namespace CadenceHub.Core.Common;

/// <summary>Adds working days (Monday to Friday) to a date. Cadence delays count working days.</summary>
public static class BusinessDays
{
    public static DateTime Add(DateTime start, int days)
    {
        if (days <= 0)
        {
            return start;
        }

        var result = start;
        var added = 0;
        while (added < days)
        {
            result = result.AddDays(1);
            if (result.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                added++;
            }
        }

        return result;
    }
}
