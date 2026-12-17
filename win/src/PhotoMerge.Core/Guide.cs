using System.Globalization;

namespace PhotoMerge;

/// The guided path: Add photos → Duplicates → Time & place → Save. Duplicates and
/// Time & place can be taken in either order and revisited; Save opens as soon as
/// photographs are read — dates and places are welcome, never required.
/// The cards below summarise what needs attention, as a testable model; the
/// advanced panes remain for those who want them.
public static class Guide
{
    /// Raw values 0…3, as in Swift (`(int)step`, `(Guide.Step)n`).
    public enum Step { Add, Duplicates, Places, Save }

    /// `Step.allCases`.
    public static readonly List<Step> StepAllCases = new() { Step.Add, Step.Duplicates, Step.Places, Step.Save };

    public static int RawValue(this Step s) => (int)s;
    public static Step? StepFrom(int rawValue) => rawValue >= 0 && rawValue <= 3 ? (Step)rawValue : null;
    public static int Id(this Step s) => (int)s;

    public static string Title(this Step s) => s switch
    {
        Step.Add => L("Add photos"),
        Step.Duplicates => L("Duplicates"),
        Step.Places => L("Time & place"),
        _ => L("Save"),
    };

    public sealed record Inputs
    {
        public int Duplicates { get; set; } = 0;
        public long WastedBytes { get; set; } = 0;
        public int EditedCopies { get; set; } = 0;
        public int WrongZones { get; set; } = 0;
        public int WrongZoneDays { get; set; } = 0;
        public int UnclearDays { get; set; } = 0;
        public int MissingDate { get; set; } = 0;
        public int MissingPlace { get; set; } = 0;
        public int MissingEither { get; set; } = 0;
        public int Unreadable { get; set; } = 0;
        public int UnavailableSources { get; set; } = 0;
    }

    public sealed record Card
    {
        public enum Kind { WrongTime, Duplicates, Edited, UnclearDay, Missing, Unreadable, Unavailable }

        /// Swift's `kind`. C# does not allow a member to share the name of a type
        /// nested beside it, so it takes the `Value` suffix.
        public Kind KindValue { get; init; }
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public string Action { get; init; } = "";            // the one obvious button
        public string? Secondary { get; init; }              // "Show me", "Leave them"…
        /// Changes whenever the underlying items change, so a card acknowledged
        /// once returns when something new needs attention.
        public string Signature { get; init; } = "";
        public string Id => KindValue.RawValue();
    }

    public static string RawValue(this Card.Kind k) => k switch
    {
        Card.Kind.WrongTime => "wrongTime",
        Card.Kind.Duplicates => "duplicates",
        Card.Kind.Edited => "edited",
        Card.Kind.UnclearDay => "unclearDay",
        Card.Kind.Missing => "missing",
        Card.Kind.Unreadable => "unreadable",
        _ => "unavailable",
    };

    public static Card.Kind? KindFrom(string? s) => s switch
    {
        "wrongTime" => Card.Kind.WrongTime,
        "duplicates" => Card.Kind.Duplicates,
        "edited" => Card.Kind.Edited,
        "unclearDay" => Card.Kind.UnclearDay,
        "missing" => Card.Kind.Missing,
        "unreadable" => Card.Kind.Unreadable,
        "unavailable" => Card.Kind.Unavailable,
        _ => null,
    };

    public static List<Card> Cards(Inputs i)
    {
        // `n.formatted()`: grouped thousands, as an English-language Mac shows them.
        static string s(int n, string one, string many) =>
            L($"{n.ToString("#,0", CultureInfo.InvariantCulture)} {(n == 1 ? one : many)}");
        var @out = new List<Card>();
        if (i.UnavailableSources > 0)
        {
            @out.Add(new Card
            {
                KindValue = Card.Kind.Unavailable, Title = s(i.UnavailableSources, L("folder can't be found"), L("folders can't be found")),
                Detail = L("An unplugged drive, or a folder that moved. Nothing from it is forgotten; plug it back in and analyse again."),
                Action = "OK", Secondary = null, Signature = $"{i.UnavailableSources}",
            });
        }
        if (i.WrongZones > 0)
        {
            @out.Add(new Card
            {
                KindValue = Card.Kind.WrongTime, Title = s(i.WrongZones, L("photo shows the wrong time"), L("photos show the wrong time")),
                Detail = L("Their time zone contradicts where and when they were taken")
                    + (i.WrongZoneDays > 0 ? L($" — {i.WrongZoneDays} of them land on the wrong day") : "")
                    + L(". Correcting keeps the moment they were taken and fixes the clock."),
                Action = L("Correct all"), Secondary = L("Show me"), Signature = $"{i.WrongZones}",
            });
        }
        if (i.Duplicates > 0)
        {
            @out.Add(new Card
            {
                KindValue = Card.Kind.Duplicates, Title = s(i.Duplicates, L("duplicate copy found"), L("duplicate copies found")),
                Detail = L($"The best copy of each photo is kept. The extra copies take {ByteString(i.WastedBytes)}."),
                Action = L("Looks right"), Secondary = L("Show me"), Signature = $"{i.Duplicates}:{i.WastedBytes}",
            });
        }
        if (i.EditedCopies > 0)
        {
            @out.Add(new Card
            {
                KindValue = Card.Kind.Edited, Title = s(i.EditedCopies, L("edited copy"), L("edited copies")),
                Detail = L("The same shot, but cropped, filtered or brightened. Keep both, or treat them as one photo? Your call — nothing is merged without you."),
                Action = L("Decide…"), Secondary = L("Keep them all"), Signature = $"{i.EditedCopies}",
            });
        }
        if (i.UnclearDays > 0)
        {
            @out.Add(new Card
            {
                KindValue = Card.Kind.UnclearDay, Title = s(i.UnclearDays, L("day's time zone is unclear"), L("days' time zones are unclear")),
                Detail = L("Photos from these days record a clock but not where in the world it was. The app suggests the likeliest zones; you choose."),
                Action = L("Decide…"), Secondary = L("Leave them"), Signature = $"{i.UnclearDays}",
            });
        }
        if (i.MissingEither > 0)
        {
            var parts = string.Join(", ", new[]
            {
                i.MissingDate > 0 ? s(i.MissingDate, L("without a date"), L("without a date")) : null,
                i.MissingPlace > 0 ? s(i.MissingPlace, L("without a place"), L("without a place")) : null,
            }.Where(x => x != null));
            @out.Add(new Card
            {
                KindValue = Card.Kind.Missing, Title = s(i.MissingEither, L("photo is missing a date or place"), L("photos are missing a date or place")),
                Detail = L($"{parts}. Nothing inside them says, and nothing nearby could fill it in. Add the day and place yourself, many at once — or leave them."),
                Action = L("Fill in…"), Secondary = L("Leave them"), Signature = $"{i.MissingEither}",
            });
        }
        if (i.Unreadable > 0)
        {
            @out.Add(new Card
            {
                KindValue = Card.Kind.Unreadable, Title = s(i.Unreadable, L("file couldn't be opened"), L("files couldn't be opened")),
                Detail = L("Usually a permissions problem, or a file that was being written. It is tried again if it changes."),
                Action = "OK", Secondary = null, Signature = $"{i.Unreadable}",
            });
        }
        return @out;
    }
}
