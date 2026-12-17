import Foundation

/// A save, file by file: every photo and the name it gets in the clean library, and
/// every extra copy left out with the photo it is a copy of. Shown as a list before
/// anything is written, and saved, before or after, as a CSV only where the person
/// chooses — never into the library itself, which holds one file per photo.
enum PlanList {

    enum Kind: String { case photo, clip, leftOut, parked }

    struct Row: Equatable {
        let kind: Kind
        /// Where the file is now (before a save) or was read from (after one).
        let source: String
        /// Its path inside the clean library; empty for an extra copy left out.
        let target: String
        /// For an extra copy: the copy that is kept of the same photo.
        let kept: String
    }

    /// What a save would do now. Writes nothing.
    static func preview(_ c: Catalog) -> [Row] {
        Act.plan(c).map { Row(kind: $0.role == "companion" ? .clip : .photo,
                              source: $0.source, target: $0.target, kept: "") }
            + leftOut(c)
    }

    /// What has been saved into `root`: each file verified there, the extra copies
    /// left out, and look-alikes a move set aside beside the library.
    static func done(_ c: Catalog, root: String) -> [Row] {
        let r = Act.canonicalRoot(root)
        var rows: [Row] = []
        if let st = try? c.prepare("""
            SELECT role, source, target FROM output WHERE root = ? AND state = 'verified'
            ORDER BY target;
            """) {
            st.bind(1, r)
            while st.step() {
                rows.append(Row(kind: st.text(0) == "companion" ? .clip : .photo,
                                source: st.text(1) ?? "", target: st.text(2) ?? "", kept: ""))
            }
            st.finalize()
        }
        rows += leftOut(c)
        if let st = try? c.prepare("SELECT original, path, COALESCE(partner,'') FROM parked WHERE root = ? ORDER BY path;") {
            st.bind(1, r)
            while st.step() {
                rows.append(Row(kind: .parked, source: st.text(0) ?? "", target: st.text(1) ?? "", kept: st.text(2) ?? ""))
            }
            st.finalize()
        }
        return rows
    }

    static func leftOut(_ c: Catalog) -> [Row] {
        var rows: [Row] = []
        guard let st = try? c.prepare("""
            SELECT d.path, k.path
            FROM member m JOIN file d ON d.id = m.file_id
            JOIN member km ON km.cluster_id = m.cluster_id AND km.role = 'canonical'
            JOIN file k ON k.id = km.file_id
            WHERE m.role = 'duplicate'
            ORDER BY k.path, d.path;
            """) else { return rows }
        while st.step() {
            rows.append(Row(kind: .leftOut, source: st.text(0) ?? "", target: "", kept: st.text(1) ?? ""))
        }
        st.finalize()
        return rows
    }

    static func label(_ k: Kind) -> String {
        switch k {
        case .photo:   return L("photo")
        case .clip:    return L("Live Photo clip")
        case .leftOut: return L("extra copy, left out")
        case .parked:  return L("look-alike, set aside to check")
        }
    }

    static func csv(_ rows: [Row]) -> String {
        var out = [L("what"), L("file"), L("in the clean library"), L("copy of")]
            .map { Export.field($0) }.joined(separator: ",") + "\r\n"
        for r in rows {
            out += [Export.field(label(r.kind)), Export.field(r.source, defuse: true),
                    Export.field(r.target, defuse: true), Export.field(r.kept, defuse: true)]
                .joined(separator: ",") + "\r\n"
        }
        return out
    }
}
