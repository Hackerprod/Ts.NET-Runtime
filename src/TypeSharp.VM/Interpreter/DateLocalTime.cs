namespace TypeSharp.VM.Interpreter;

// Only the zone-less static Date.parse path uses this inverse of the CLR
// UTC timeline. Local IsInvalidTime/IsAmbiguousTime do not describe all
// base-offset discontinuities (e.g. a skipped civil day).
internal static class DateLocalTime
{
    private const long Min = -62_135_596_800_000L;
    private const long Max = 253_402_300_799_999L;
    private const long Ms = TimeSpan.TicksPerMillisecond;
    private const long Day = TimeSpan.TicksPerDay;
    private const long Epoch = 621_355_968_000_000_000L;

    internal static double Resolve(TimeZoneInfo zone, long civil, Action charge)
    {
        if (civil is < Min or > Max) return double.NaN;
        var rules = zone.GetAdjustmentRules();
        var offsets = new HashSet<long> { zone.BaseUtcOffset.Ticks / Ms };
        foreach (var rule in rules)
        {
            charge();
            var standard = zone.BaseUtcOffset + rule.BaseUtcOffsetDelta;
            offsets.Add(standard.Ticks / Ms);
            offsets.Add((standard + rule.DaylightDelta).Ticks / Ms);
        }

        long Offset(long utc)
        {
            charge();
            return zone.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds(utc)).Ticks / Ms;
        }

        long first = long.MaxValue;
        long extrapolated = long.MaxValue;
        foreach (long offset in offsets)
        {
            long utc = civil - offset;
            // Endpoint extrapolation is only an offset witness for an
            // unrepresentable UTC projection, never a transition witness.
            if (Offset(Math.Clamp(utc, Min, Max)) != offset) continue;
            if (utc is >= Min and <= Max) first = Math.Min(first, utc);
            else extrapolated = Math.Min(extrapolated, utc);
        }
        if (first != long.MaxValue) return first;

        long lower = Math.Max(Min + 1, civil - offsets.Max());
        long upper = Math.Min(Max, civil - offsets.Min());
        double gap = lower > upper ? double.NaN
            : FindGap(zone, rules, offsets, civil, lower, upper, Offset, charge, out _);
        return double.IsNaN(gap) && extrapolated != long.MaxValue ? extrapolated : gap;
    }

    internal static double FindGap(TimeZoneInfo zone, TimeZoneInfo.AdjustmentRule[] rules,
        HashSet<long> offsets, long civil, long lower, long upper, Func<long, long> offset, Action charge,
        out bool fromTerminal)
    {
        var boundaries = Candidates(zone, rules, offsets, lower, upper, charge);
        long best = long.MinValue, bestUtc = long.MaxValue;
        long projected = 0;
        bool terminal = false;
        void Consider(long t, bool fromEnvelope)
        {
            long p = offset(t - 1), q = offset(t), start = t + p;
            if (p >= q || civil < start || civil >= t + q) return;
            if (start > best || (start == best && t < bestUtc))
            {
                best = start;
                bestUtc = t;
                projected = civil - p;
                terminal = fromEnvelope;
            }
        }
        foreach (long t in boundaries) Consider(t, false);

        // The audited Unix CLR rule export preserves both ends of every
        // non-base explicit interval. The only possible missing selector
        // is the start of the single POSIX tail; its public date survives.
        // Never search a cell before partitioning on every known threshold.
        if (OperatingSystem.IsLinux() && Environment.Version.Major is 8 or 9)
        {
            long baseTicks = zone.BaseUtcOffset.Ticks;
            foreach (var rule in rules)
            {
                charge();
                if (rule.DateEnd.Year != 9999) continue;
                long day = (rule.DateStart.Date.Ticks - baseTicks - Epoch) / Ms;
                long begin = Math.Max(lower, day), end = Math.Min(upper, day + Day / Ms - 1);
                if (begin > end) continue;
                // Compare the lower boundary too: there may be a change
                // exactly at the first UTC millisecond in this envelope.
                if (!boundaries.Contains(begin)) Consider(begin, true);
                long left = begin;
                foreach (long split in boundaries.Where(t => t > begin && t <= end).Order())
                {
                    SearchCell(left, split - 1);
                    left = split; // the split itself was already checked
                }
                SearchCell(left, end);
            }
        }

        fromTerminal = terminal;
        return best == long.MinValue ? double.NaN : projected;

        void SearchCell(long left, long right)
        {
            if (left >= right) return;
            long before = offset(left);
            if (before == offset(right)) return;
            // At most one unenumerated terminal selector in this cell.
            while (right - left > 1)
            {
                long mid = left + (right - left) / 2;
                if (offset(mid) == before) left = mid;
                else right = mid;
            }
            Consider(right, true);
        }
    }

    internal static HashSet<long> Candidates(TimeZoneInfo zone, TimeZoneInfo.AdjustmentRule[] rules,
        HashSet<long> offsets, long lower, long upper, Action charge)
    {
        var points = new HashSet<long>();
        long baseTicks = zone.BaseUtcOffset.Ticks;
        int first = DateTimeOffset.FromUnixTimeMilliseconds(lower).Year;
        int last = DateTimeOffset.FromUnixTimeMilliseconds(upper).Year;
        int startYear = Math.Max(1, first - 2);
        int endYear = Math.Min(9999, last + 2);

        // Represent both strict and inclusive tick comparisons on the
        // integer-ms script timeline, including projected .999 endpoints.
        void Add(long ticks)
        {
            long millis = (ticks - Epoch) / Ms;
            if (millis >= lower && millis <= upper) points.Add(millis);
            if (millis + 1 >= lower && millis + 1 <= upper) points.Add(millis + 1);
        }
        points.Add(lower);
        points.Add(upper);
        Add(new DateTime(1, 1, 2).Ticks);
        Add(new DateTime(9999, 12, 31).Ticks);

        var shifts = offsets.Select(p => p * Ms).ToHashSet();
        shifts.Add(0);
        foreach (var rule in rules)
        {
            charge();
            long start = rule.DateStart.Ticks, end = rule.DateEnd.Ticks;
            Add(start);
            Add(end);
            Add(rule.DateStart.Date.Ticks - baseTicks);
            Add(rule.DateEnd.Date.Ticks + Day - baseTicks);
            Add(rule.DateStart.Date.Ticks + rule.DaylightTransitionStart.TimeOfDay.TimeOfDay.Ticks - baseTicks);
            Add(rule.DateEnd.Date.Ticks + rule.DaylightTransitionEnd.TimeOfDay.TimeOfDay.Ticks
                - baseTicks - rule.DaylightDelta.Ticks);

            if (rule.DateEnd.Year < startYear || rule.DateStart.Year > endYear) continue;
            long unixEndShift = baseTicks + rule.DaylightDelta.Ticks;
            for (int year = startYear; year <= endYear; year++)
            {
                charge();
                long january = new DateTime(year, 1, 1).Ticks;
                long december = new DateTime(year, 12, 31).Ticks;
                Project(january);
                Project(january - 1);
                Project(december);
                Project(december + Day - 1);
                if (Transition(year, rule.DaylightTransitionStart) is long from) Project(from);
                if (Transition(year, rule.DaylightTransitionEnd) is long to) Project(to);
            }

            void Project(long local)
            {
                Shift(local - unixEndShift);
                foreach (long shift in shifts)
                {
                    charge();
                    Shift(local - shift);
                }
            }

            void Shift(long utc)
            {
                Add(utc);
                if (utc < 0 || utc > DateTime.MaxValue.Ticks) return;
                var projected = new DateTime(utc);
                // CLR can normalize the comparison year after computing
                // the UTC threshold. Materializing only the recurrence in
                // the query year would lose floating-date thresholds here.
                for (int year = first; year <= last; year++)
                {
                    long moved = projected.AddYears(year - projected.Year).Ticks;
                    Add(moved);
                    var date = new DateTime(moved);
                    if (date.Month == 2 && date.Day == 28 && DateTime.IsLeapYear(year))
                        Add(moved + Day);
                }
            }
        }
        return points;
    }

    private static long? Transition(int year, TimeZoneInfo.TransitionTime transition)
    {
        int month = transition.Month;
        if (month == 0) return null; // default marker, not a calendar rule
        int days = DateTime.DaysInMonth(year, month);
        int day;
        if (transition.IsFixedDateRule)
            day = Math.Min(days, transition.Day);
        else if (transition.Week < 5)
            day = 1 + ((int)transition.DayOfWeek - (int)new DateTime(year, month, 1).DayOfWeek + 7) % 7
                + 7 * (transition.Week - 1);
        else
            day = days - ((int)new DateTime(year, month, days).DayOfWeek - (int)transition.DayOfWeek + 7) % 7;
        return new DateTime(year, month, day).Ticks + transition.TimeOfDay.TimeOfDay.Ticks;
    }
}
