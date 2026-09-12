using ARSS.Core.Directories;

namespace ARSS.Core.Guide;

/// <summary>UI-independent search and clock policy for the Czech programme guide.</summary>
public static class GuidePresentation
{
    public static TimeZoneInfo PragueTimeZone { get; } = ResolvePragueTimeZone();

    public static DateOnly LocalDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, PragueTimeZone).DateTime);

    public static bool MatchesStation(string query, GuideStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        return DirectorySearch.Matches(query, [station.DisplayName, .. station.Aliases]);
    }

    public static bool IsCurrentlyAiring(GuideProgram program, DateOnly selectedDate, DateTimeOffset now)
    {
        // An absent/invalid end is not evidence that a programme is still on air.
        // In particular, never extend the final item until the next day.
        var timestamp = now.ToUnixTimeMilliseconds();
        return selectedDate == LocalDate(now) &&
               program.EndMillis is { } end && end > program.StartMillis &&
               program.StartMillis <= timestamp && timestamp < end;
    }

    public static int PreferredProgramIndex(
        IReadOnlyList<GuideProgram> programs, DateOnly selectedDate, DateTimeOffset now)
    {
        if (programs.Count == 0)
        {
            return -1;
        }

        if (selectedDate == LocalDate(now))
        {
            for (var index = 0; index < programs.Count; index++)
            {
                if (IsCurrentlyAiring(programs[index], selectedDate, now))
                {
                    return index;
                }
            }

            var timestamp = now.ToUnixTimeMilliseconds();
            for (var index = 0; index < programs.Count; index++)
            {
                if (programs[index].StartMillis >= timestamp)
                {
                    return index;
                }
            }
        }

        return 0;
    }

    public static TimeSpan NextRefreshDelay(IReadOnlyList<GuideProgram> programs, DateTimeOffset now)
    {
        // A bounded recheck also catches a clock/time-zone correction after sleep.
        var timestamp = now.ToUnixTimeMilliseconds();
        var delay = 60_000L;
        foreach (var program in programs)
        {
            foreach (var boundary in new long?[] { program.StartMillis, program.EndMillis })
            {
                if (boundary is { } value && value > timestamp && value - timestamp < delay)
                {
                    delay = value - timestamp;
                }
            }
        }

        return TimeSpan.FromMilliseconds(delay + 100);
    }

    public static GuideAudioDescriptionState AudioDescriptionState(GuideProgram program) =>
        program.AudioDescription ? GuideAudioDescriptionState.Available :
        program.AudioDescriptionKnown ? GuideAudioDescriptionState.NotAvailable :
        GuideAudioDescriptionState.Unknown;

    private static TimeZoneInfo ResolvePragueTimeZone()
    {
        foreach (var id in new[] { "Europe/Prague", "Central Europe Standard Time" })
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
            {
                return zone;
            }
        }

        // Do not silently interpret Czech schedules in the computer's time zone.
        throw new TimeZoneNotFoundException("The Europe/Prague time zone is unavailable.");
    }
}

public enum GuideAudioDescriptionState
{
    Available,
    NotAvailable,
    Unknown,
}
