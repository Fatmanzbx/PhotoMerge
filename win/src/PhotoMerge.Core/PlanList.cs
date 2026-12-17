namespace PhotoMerge;

/// A save, file by file: every photo and the name it gets in the clean library, and
/// every extra copy left out with the photo it is a copy of. Shown as a list before
/// anything is written, and saved, before or after, as a CSV only where the person
/// chooses — never into the library itself, which holds one file per photo.
public static class PlanList
{
    public enum Kind { Photo, Clip, LeftOut, Parked }

    public static string RawValue(this Kind k) => k switch
    {
        Kind.Photo => "photo",
        Kind.Clip => "clip",
        Kind.LeftOut => "leftOut",
        _ => "parked",
    };

    public static Kind? KindFrom(string? s) => s switch
    {
        "photo" => Kind.Photo,
        "clip" => Kind.Clip,
        "leftOut" => Kind.LeftOut,
        "parked" => Kind.Parked,
        _ => null,
    };

    public sealed record Row
    {
        /// Swift's `kind`. C# does not allow a member to share the name of a type
        /// nested beside it, so it takes the `Value` suffix.
        public Kind KindValue { get; init; }
        /// Where the file is now (before a save) or was read from (after one).
        public string Source { get; init; } = "";
        /// Its path inside the clean library; empty for an extra copy left out.
        public string Target { get; init; } = "";
        /// For an extra copy: the copy that is kept of the same photo.
        public string Kept { get; init; } = "";
    }

    /// What a save would do now. Writes nothing.
    public static List<Row> Preview(Catalog c) =>
        Act.Plan(c).Select(x => new Row { KindValue = x.Role == "companion" ? Kind.Clip : Kind.Photo,
                                          Source = x.Source, Target = x.Target, Kept = "" })
            .Concat(LeftOut(c)).ToList();

    /// What has been saved into `root`: each file verified there, the extra copies
    /// left out, and look-alikes a move set aside beside the library.
    public static List<Row> Done(Catalog c, string root)
    {
        var r = Act.CanonicalRoot(root);
        var rows = new List<Row>();
        using (var st = c.TryPrepare("""
            SELECT role, source, target FROM output WHERE root = ? AND state = 'verified'
            ORDER BY target;
            """))
        {
            if (st != null)
            {
                st.Bind(1, r);
                while (st.Step())
                {
                    rows.Add(new Row { KindValue = st.Text(0) == "companion" ? Kind.Clip : Kind.Photo,
                                       Source = st.Text(1) ?? "", Target = st.Text(2) ?? "", Kept = "" });
                }
            }
        }
        rows.AddRange(LeftOut(c));
        using (var st = c.TryPrepare("SELECT original, path, COALESCE(partner,'') FROM parked WHERE root = ? ORDER BY path;"))
        {
            if (st != null)
            {
                st.Bind(1, r);
                while (st.Step())
                {
                    rows.Add(new Row { KindValue = Kind.Parked, Source = st.Text(0) ?? "", Target = st.Text(1) ?? "", Kept = st.Text(2) ?? "" });
                }
            }
        }
        return rows;
    }

    public static List<Row> LeftOut(Catalog c)
    {
        var rows = new List<Row>();
        using var st = c.TryPrepare("""
            SELECT d.path, k.path
            FROM member m JOIN file d ON d.id = m.file_id
            JOIN member km ON km.cluster_id = m.cluster_id AND km.role = 'canonical'
            JOIN file k ON k.id = km.file_id
            WHERE m.role = 'duplicate'
            ORDER BY k.path, d.path;
            """);
        if (st == null) return rows;
        while (st.Step())
        {
            rows.Add(new Row { KindValue = Kind.LeftOut, Source = st.Text(0) ?? "", Target = "", Kept = st.Text(1) ?? "" });
        }
        return rows;
    }

    public static string Label(Kind k) => k switch
    {
        Kind.Photo => L("photo"),
        Kind.Clip => L("Live Photo clip"),
        Kind.LeftOut => L("extra copy, left out"),
        _ => L("look-alike, set aside to check"),
    };

    public static string Csv(IReadOnlyList<Row> rows)
    {
        var @out = string.Join(",", new[] { L("what"), L("file"), L("in the clean library"), L("copy of") }
            .Select(x => Export.Field(x))) + "\r\n";
        foreach (var r in rows)
        {
            @out += string.Join(",", new[] { Export.Field(Label(r.KindValue)), Export.Field(r.Source, defuse: true),
                                             Export.Field(r.Target, defuse: true), Export.Field(r.Kept, defuse: true) }) + "\r\n";
        }
        return @out;
    }
}
