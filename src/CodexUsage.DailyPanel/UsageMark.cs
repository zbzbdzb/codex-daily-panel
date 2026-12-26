using System;
using System.Globalization;

namespace CodexUsage.DailyPanel;

// Keep only the counters and provenance of the selected reading for this window's lifetime.
internal sealed record UsageMark(DateOnly Day, DateTimeOffset UpdatedAt, long Input, long Output, bool IsPartial)
{
    internal static UsageMark? From(DailyPresentationProjection view, TimeZoneInfo zone)
    {
        if (view.IsStale || view.State.IsExiting ||
            view.Snapshot is not { InputTokens: long input, OutputTokens: long output } snapshot ||
            DailyFormatting.TotalTokens(input, output) is null ||
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(snapshot.UpdatedAt, zone).DateTime) != view.CurrentDay)
            return null;

        return new(snapshot.Day, snapshot.UpdatedAt, input, output, DailyPresentationFormatting.TokenWarning(view));
    }

    internal bool CanFollow(UsageMark? start) =>
        start is null || (Day == start.Day && UpdatedAt >= start.UpdatedAt);

    internal UsageChange Compare(UsageMark? current, TimeZoneInfo zone, DailyStrings strings)
    {
        var start = TimeZoneInfo.ConvertTime(UpdatedAt, zone);
        var partial = IsPartial || current?.IsPartial == true;
        var note = partial ? strings["UsageSubtotal"] : "";
        if (current is null || current.Day != Day)
        {
            var since = strings.Format("UsageMarkedAt", DailyPresentationFormatting.Stamp(UpdatedAt, zone));
            return new(since, strings["Unavailable"], "", "", note);
        }

        var end = TimeZoneInfo.ConvertTime(current.UpdatedAt, zone);
        var format = start.Offset == end.Offset ? "HH:mm:ss" : "HH:mm:ss zzz";
        var range = start.ToString(format, CultureInfo.InvariantCulture) + " → " + end.ToString(format, CultureInfo.InvariantCulture);
        if (!current.CanFollow(this))
            return new(range, strings["Unavailable"], "", "", strings["UsageTimeReversed"]);

        // Both endpoints have nonnegative, representable totals, so their signed difference also fits.
        var input = current.Input - Input;
        var output = current.Output - Output;
        if (input < 0 || output < 0)
            note = (note + " " + strings["UsageRevision"]).TrimStart();
        return new(range, Signed(input + output), strings.Format("UsageInput", Signed(input)),
            strings.Format("UsageOutput", Signed(output)), note);
    }

    private static string Signed(long value) => value.ToString("+#,0;-#,0;0", CultureInfo.InvariantCulture);
}

internal sealed record UsageChange(string Range, string Total, string Input, string Output, string Note)
{
    internal string CopyText(DailyStrings strings, bool combined = false)
    {
        var text = strings["UsageChange"] + ": " + Total + Environment.NewLine + Range;
        if (Input.Length > 0) text += Environment.NewLine + Input + " · " + Output;
        if (Note.Length > 0) text += Environment.NewLine + Note;
        return text + Environment.NewLine + strings[combined ? "MarkedCombinedScope" : "UsageScope"];
    }
}
