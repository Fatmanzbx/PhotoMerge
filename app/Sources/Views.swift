import SwiftUI
import AppKit
import ImageIO
import AVFoundation

// MARK: - sources

struct SourcesView: View {
    @EnvironmentObject var engine: Engine
    @State private var confirmClear = false

    var body: some View {
        VStack(spacing: 0) {
            if engine.sources.isEmpty {
                EmptyState(icon: "folder.badge.plus",
                           title: L("Add the folders that hold your photographs"),
                           message: L("A Google Takeout, an old library, a folder of phone dumps — anything. PhotoMerge reads them and reports what it finds. It never moves, changes or deletes a file.")) {
                    Button { pick() } label: {
                        Label(L("Choose folders…"), systemImage: "plus")
                    }
                    .buttonStyle(.bigProminent)
                    .controlSize(.extraLarge)
                    .padding(.top, D.Space.xs)
                }
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: D.Space.s) {
                        if !engine.progress.running, engine.sourceInfo.contains(where: { $0.unread > 0 }) {
                            ResumeBanner(unread: engine.sourceInfo.reduce(0) { $0 + $1.unread })
                        }
                        SectionLabel(text: L("\(engine.sources.count) source\(engine.sources.count == 1 ? "" : "s")"))
                            .padding(.top, D.Space.s)
                        ForEach(engine.sourceInfo) { SourceCard(info: $0) }
                    }
                    .padding(20)
                }
            }
        }
        .confirmationDialog(L("Forget all \(engine.sources.count) source\(engine.sources.count == 1 ? "" : "s")?"),
                            isPresented: $confirmClear) {
            Button(L("Forget all"), role: .destructive) { engine.removeAll() }
        } message: {
            Text(L("Everything read from them is forgotten, and reading them again takes as long as the first time. Your folders and photos are not touched."))
        }
        .toolbar {
            ToolbarItemGroup {
                Button { pick() } label: { Label(L("Add folder"), systemImage: "plus") }
                    .disabled(engine.progress.running)
                Button {
                    engine.analyse()
                } label: {
                    Label(L("Analyse"), systemImage: "sparkle.magnifyingglass")
                }
                .buttonStyle(.bigProminent)
                .disabled(engine.sources.isEmpty || engine.progress.running)
                // One click used to forget a whole analysed library, without a word.
                Button(role: .destructive) { confirmClear = true } label: {
                    Label(L("Clear"), systemImage: "trash")
                }
                .help(L("Forget every source and what was read from it. No folder is touched."))
                .disabled(engine.progress.running || engine.sources.isEmpty)
            }
        }
    }

    private func pick() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = true
        panel.prompt = L("Add")
        panel.message = L("Choose folders to analyse. They are only read, never changed.")
        if panel.runModal() == .OK { panel.urls.forEach(engine.addSource); engine.analyse() }
    }
}

struct ResumeBanner: View {
    @EnvironmentObject var engine: Engine
    let unread: Int
    var body: some View {
        HStack(spacing: D.Space.m) {
            Image(systemName: "pause.circle.fill").font(.system(size: 26)).foregroundStyle(D.attention)
            VStack(alignment: .leading, spacing: 2) {
                Text(L("\(unread) file\(unread == 1 ? "" : "s") found but not read yet"))
                    .font(.system(size: 22, weight: .semibold))
                Text(L("The last run stopped part-way. Everything read so far is kept; continuing reads only the rest."))
                    .font(.system(size: 15)).foregroundStyle(.secondary)
            }
            Spacer()
            Button(L("Continue")) { engine.analyse() }.buttonStyle(.bigProminent)
        }
        .padding(D.Space.m)
        .background(D.attention.opacity(0.08), in: RoundedRectangle(cornerRadius: D.Radius.card))
    }
}

struct SourceCard: View {
    @EnvironmentObject var engine: Engine
    let info: Engine.SourceInfo
    @State private var confirmRemove = false
    @State private var editing = false
    @State private var draft = ""
    static var presets: [String] { [L("Screenshots"), L("WhatsApp Images"), L("Thumbnails"), "*.png", "*.gif", ".trashed-*"] }

    var body: some View {
        Card {
          VStack(alignment: .leading, spacing: 0) {
            HStack(alignment: .top, spacing: D.Space.m) {
                Image(systemName: info.available ? "folder.fill" : "externaldrive.badge.xmark")
                    .font(.system(size: 22))
                    .foregroundStyle(info.available ? AnyShapeStyle(.tint) : AnyShapeStyle(D.attention))
                VStack(alignment: .leading, spacing: 4) {
                    Text((info.path as NSString).lastPathComponent)
                        .font(.system(size: 22, weight: .medium))
                    Text(info.path)
                        .font(.system(size: 15)).foregroundStyle(.secondary)
                        .lineLimit(1).truncationMode(.head)
                    if !info.available {
                        Text(L("Not found — unplugged or moved. Its files are kept until it is back or removed."))
                            .font(.system(size: 15)).foregroundStyle(D.attention)
                    }
                    if info.files > 0 {
                        HStack(spacing: D.Space.m) {
                            fact(info.images.formatted(), L("photos"))
                            fact(info.videos.formatted(), L("videos"))
                            fact(byteString(info.bytes), "")
                            if let a = info.earliest, let b = info.latest {
                                fact(String(a.prefix(4)) + (a.prefix(4) == b.prefix(4) ? "" : "–" + b.prefix(4)), "")
                            }
                            if info.unread > 0 { fact(info.unread.formatted(), L("not read yet"), D.attention) }
                            if info.unreadable > 0 {
                                fact("\(info.unreadable)", L("could not be opened"), D.attention)
                                    .help(L("Permissions, or a file that vanished while being read. It is tried again if it changes."))
                            }
                            if info.unrecognised > 0 {
                                fact(info.unrecognised.formatted(), L("not photos or videos the app reads"), D.attention)
                                    .help(L("Left out: \(info.unrecognisedKinds). PhotoMerge reads JPEG, PNG, GIF, WebP, HEIC/AVIF, TIFF and TIFF-based RAW, and MP4/MOV video. AVI, MKV, WMV and other formats are not included in a clean library."))
                            }
                        }
                        .padding(.top, 2)
                    }
                }
                Spacer()
                Button(info.exclude.isEmpty ? L("Exclude…") : L("Exclusions (\(info.exclude.split(whereSeparator: \.isNewline).count))")) {
                    draft = info.exclude; editing.toggle()
                }
                .buttonStyle(.link).font(.system(size: 15))
                .disabled(engine.progress.running)
                Button { if info.files > 0 { confirmRemove = true } else { engine.removeSource(info.id) } } label: {
                    Image(systemName: "minus.circle")
                }
                    .accessibilityLabel(L("Forget this source"))
                    .buttonStyle(.borderless)
                    .help(L("Forget this source. The folder is not touched."))
                    .disabled(engine.progress.running)
                    .confirmationDialog(L("Forget \((info.path as NSString).lastPathComponent)?"), isPresented: $confirmRemove) {
                        Button(L("Forget it"), role: .destructive) { engine.removeSource(info.id) }
                    } message: {
                        Text(L("The \(info.files) files read from it are forgotten. The folder is not touched."))
                    }
            }
            if editing {
                VStack(alignment: .leading, spacing: D.Space.s) {
                    Divider()
                    Text(L("Leave out — one per line. A name skips that folder or file anywhere inside; a pattern with * matches names or paths."))
                        .font(.system(size: 15)).foregroundStyle(.secondary)
                    TextEditor(text: $draft)
                        .font(.system(size: 21, design: .monospaced))
                        .frame(height: 70)
                        .overlay(RoundedRectangle(cornerRadius: D.Radius.small).strokeBorder(.quaternary))
                    HStack(spacing: 6) {
                        ForEach(Self.presets, id: \.self) { p in
                            Button(p) {
                                let lines = draft.split(whereSeparator: \.isNewline).map(String.init)
                                if !lines.contains(p) { draft = (lines + [p]).joined(separator: "\n") }
                            }
                            .controlSize(.regular)
                        }
                        Spacer()
                        Button(L("Cancel")) { editing = false }.controlSize(.regular)
                        Button(L("Save")) { engine.setExclusions(info.id, draft); editing = false }
                            .controlSize(.regular).buttonStyle(.bigProminent)
                    }
                    Text(L("Takes effect on the next analysis (⌘R). Files already read that match are forgotten; nothing on disk is touched."))
                        .font(.system(size: 18)).foregroundStyle(.tertiary)
                }
                .padding(.top, D.Space.s)
            }
          }
        }
    }

    private func fact(_ v: String, _ label: String, _ tint: Color = .secondary) -> some View {
        HStack(spacing: 3) {
            Text(v).font(.system(size: 20, weight: .semibold)).monospacedDigit()
            if !label.isEmpty { Text(label).font(.system(size: 20)) }
        }
        .foregroundStyle(tint)
    }
}

// MARK: - duplicate groups

struct GroupsView: View {
    @EnvironmentObject var engine: Engine
    @State private var selected: Int?
    @State private var mode: Mode = .groups

    enum Mode: Hashable { case groups, review }

    private var undecided: Int { engine.reviewPairs.filter { !$0.decided }.count }

    var body: some View {
        if engine.groups.isEmpty && engine.reviewPairs.isEmpty {
            EmptyState(icon: engine.stats.files == 0 ? "questionmark.folder" : "checkmark.seal.fill",
                       title: engine.stats.files == 0 ? L("Nothing analysed yet")
                                                      : L("No duplicates found"),
                       message: engine.stats.files == 0
                            ? L("Add a folder and press Analyse.")
                            : L("All \(engine.stats.files) files are distinct at the current similarity setting. Widen the radius in Dials to look harder."))
        } else {
            VStack(spacing: 0) {
                if !engine.reviewPairs.isEmpty {
                    Segments(selection: $mode, items: [(Mode.groups, engine.groupsTotal > engine.groups.count
                                                            ? L("Groups  \(engine.groups.count) of \(engine.groupsTotal.formatted())") : L("Groups  \(engine.groups.count)")),
                                                       (Mode.review, undecided > 0 ? L("Edited copies  \(undecided)") : L("Edited copies ✓"))])
                    .padding(.vertical, D.Space.s)
                    Divider()
                }
                if mode == .review && !engine.reviewPairs.isEmpty {
                    ReviewList()
                } else {
                    groups
                }
            }
            .onAppear { if undecided > 0 && engine.groups.isEmpty { mode = .review } }
        }
    }

    @ViewBuilder private var groups: some View {
        if engine.groups.isEmpty {
            EmptyState(icon: "checkmark.seal.fill", title: L("No duplicates yet"),
                       message: L("Nothing was merged automatically. The pairs under Edited copies are ones the app would not decide on its own."))
        } else {
            HSplitView {
                List(selection: $selected) {
                    ForEach(engine.groups) { g in
                        GroupRow(group: g).tag(g.id)
                    }
                }
                .listStyle(.inset)
                .frame(minWidth: 280, idealWidth: 320, maxWidth: 360)

                if let id = selected, let g = engine.groups.first(where: { $0.id == id }) {
                    GroupDetail(group: g).frame(minWidth: 420)
                } else {
                    EmptyState(icon: "sidebar.right",
                               title: L("Select a group"),
                               message: L("Each group is one photograph the app believes it has more than one copy of. Open one to see why, and which copy it would keep."))
                }
            }
            // ←/→ move between groups without leaving the keyboard (PLAN §5)
            .onAppear { if selected == nil { selected = engine.groups.first?.id } }
            .focusable()
            .focusEffectDisabled()      // the ring outlined the whole pane, sidebar included
            .onMoveCommand { dir in
                guard let cur = selected,
                      let i = engine.groups.firstIndex(where: { $0.id == cur }) else { return }
                if dir == .down || dir == .right, i + 1 < engine.groups.count {
                    selected = engine.groups[i + 1].id
                } else if dir == .up || dir == .left, i > 0 {
                    selected = engine.groups[i - 1].id
                }
            }
        }
    }
}

/// The boundary cases: pairs that are clearly one frame but not identical — a
/// re-grade, a filter, an export with different colour. Whether that is "the same
/// photograph" is a matter of taste, so the app asks rather than guesses.
struct ReviewList: View {
    @EnvironmentObject var engine: Engine

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: D.Space.l) {
                Text(L("Pairs that may be one photo: an edit, another format, or a frame of a burst. The app never merges these on its own — say for each."))
                    .font(.system(size: 18)).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: 640, alignment: .leading)
                if engine.reviewPairs.contains(where: \.isVideo) {
                    Text(L("For video clips the app compares only three frames: play both before you say."))
                        .font(.system(size: 18)).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                        .frame(maxWidth: 640, alignment: .leading)
                }
                ForEach(engine.reviewPairs) { ReviewCard(pair: $0) }
            }
            .padding(20)
        }
    }
}

struct ReviewCard: View {
    @EnvironmentObject var engine: Engine
    let pair: Engine.ReviewPair

    var body: some View {
        // Photos on the left, the question on the right: stacked, a card was taller
        // than the list at the default window size and its buttons sat out of sight.
        Card {
            HStack(alignment: .top, spacing: D.Space.l) {
                side(pair.a)
                side(pair.b)
                VStack(alignment: .leading, spacing: D.Space.m) {
                Text(explanation)
                    .font(.system(size: 15)).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                VStack(alignment: .leading, spacing: D.Space.s) {
                    if pair.decided {
                        Label(pair.outcome == .youSame ? (pair.isVideo ? L("You said: the same recording") : L("You said: the same photograph"))
                                                       : (pair.isVideo ? L("You said: different recordings") : L("You said: different photographs")),
                              systemImage: "checkmark.circle.fill")
                            .font(.system(size: 18).weight(.medium))
                            .foregroundStyle(D.keep)
                        Button(L("Undo")) { engine.decide(pair, same: nil) }
                    } else {
                        Button { engine.decide(pair, same: true) } label: {
                            Label(pair.isVideo ? L("Same recording — keep one") : L("Same photograph — keep one"), systemImage: "square.on.square")
                        }
                        .buttonStyle(.bigProminent)
                        Button { engine.decide(pair, same: false) } label: {
                            Label(L("Different — keep both"), systemImage: "square.split.2x1")
                        }
                    }
                }
                .disabled(engine.progress.running)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
    }

    private func side(_ s: Engine.ReviewPair.Side) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Thumb(path: s.path, side: 180)
                .overlay(alignment: .topLeading) {
                    if !pair.decided || pair.outcome == .youSame, s.id == keeps.id {
                        Badge(text: pair.decided ? L("KEPT") : L("WOULD KEEP"), color: D.keep)
                            .background(.regularMaterial, in: Capsule())
                            .padding(6)
                    }
                }
            Text((s.path as NSString).lastPathComponent)
                .font(.system(size: 20, weight: .medium)).lineLimit(1).truncationMode(.middle)
                .frame(width: 180, alignment: .leading)
            Text("\(s.w)×\(s.h) · \(byteString(s.bytes))" + (s.seconds.map { String(format: " · %.1f s", $0) } ?? ""))
                .font(.system(size: 18)).monospacedDigit().foregroundStyle(.secondary)
            if let t = s.capturedAt {
                Text(pretty(t)).font(.system(size: 18)).monospacedDigit().foregroundStyle(.tertiary)
            }
            HStack(spacing: D.Space.m) {
                if s.seconds != nil {
                    Button(L("Play")) { NSWorkspace.shared.open(URL(fileURLWithPath: s.path)) }
                        .help(L("Opens the clip in your video player"))
                }
                Button(L("Show in Finder")) {
                    NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: s.path)])
                }
            }
            .buttonStyle(.link).font(.system(size: 18))
        }
    }

    private var explanation: String {
        if pair.isVideo {
            return pair.decided ? L("You decided this pair.")
                : L("The same length, and the three frames sampled from each agree. That is what one recording saved twice looks like — and also what two takes from a fixed camera look like.")
        }
        guard let hi = pair.maeHi, let lo = pair.maeLo else {
            return L("You decided this pair by hand.")
        }
        if hi - lo > Clusterer.maxSlope {
            return L("Taken in the same second and nearly alike, but the fine detail differs. That is what two frames of a burst look like — and also one shot saved in another format. Look at both, then say.")
        }
        return String(format: L("Taken at the same instant, and they differ evenly across the frame — %.1f on a 0–255 scale in the fine detail, %.1f in the broad shapes — the way an edit, a filter or a crop does. Two different photographs would differ more in the detail than in the shapes; two saves of one photograph would differ by under %.0f."),
                      hi, lo, Clusterer.confirmMAE)
    }

    /// The copy "same photograph" would keep, by the cascade's own order: most pixels,
    /// the one that names its camera, a first-hand format, then the larger file.
    private var keeps: Engine.ReviewPair.Side {
        let a = pair.a, b = pair.b
        if a.w * a.h != b.w * b.h { return a.w * a.h > b.w * b.h ? a : b }
        if !pair.isVideo {
            if a.hasCamera != b.hasCamera { return a.hasCamera ? a : b }
            if a.firstHand != b.firstHand { return a.firstHand ? a : b }
        }
        return a.bytes >= b.bytes ? a : b
    }
}

struct GroupRow: View {

    @Environment(\.languageTick) private var languageTick   // redrawn in a new language
    let group: Engine.Group

    var body: some View {
        HStack(spacing: D.Space.m) {
            Thumb(path: group.files.first?.path, side: 46)
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: D.Space.s) {
                    Text(L("\(group.size) copies"))
                        .font(.system(size: 22, weight: .medium))
                    Badge(text: methodLabel, color: .secondary).help(methodHelp)
                }
                HStack(spacing: D.Space.s) {
                    Text(byteString(group.wasted))
                        .font(.system(size: 15).weight(.medium))
                        .foregroundStyle(D.attention)
                    if let t = group.localTime {
                        // a file's own date is when it was copied, not taken: said so
                        Text(group.timeSource?.hasPrefix("mtime") == true ? L("file date \(pretty(t))") : pretty(t))
                            .font(.system(size: 15)).foregroundStyle(.secondary)
                    }
                }
            }
            Spacer(minLength: 0)
        }
        .padding(.vertical, 3)
    }

    private var methodLabel: String {
        switch group.method {
        case "exact":          return L("IDENTICAL")
        case "same image":     return L("RE-ENCODED")
        case "same recording": return L("VIDEO")
        case "chosen":         return L("YOUR CALL")
        default:               return L("SIMILAR")
        }
    }

    private var methodHelp: String {
        switch group.method {
        case "exact":          return L("Every byte the same.")
        case "same image":     return L("The same pixels, saved in another file format or with other metadata.")
        case "same recording": return L("The same video in every file.")
        case "chosen":         return L("You said these are one photo.")
        default:               return L("The same picture, resized or re-compressed; checked pixel by pixel and by when it was taken.")
        }
    }
}

struct GroupDetail: View {
    @EnvironmentObject var engine: Engine
    let group: Engine.Group
    @State private var compare = false
    /// Too narrow for a copy's button beside it (the advanced pane, a small window).
    @State private var narrow = false
    /// A choice that would leave the Live Photo behind, waiting for a yes.
    @State private var pending: Engine.FileRow?

    /// "2 copies of one photograph" misled when the extra was not a photograph
    /// at all but a second copy of the Live Photo's clip, as Photos sometimes keeps.
    private var headline: String {
        let dups = group.files.filter { $0.role == "duplicate" }
        let clips = dups.filter(\.isClip).count
        if clips > 0, clips == dups.count {
            return L("One photograph, with \(clips == 1 ? L("an extra copy") : L("\(clips) extra copies")) of its Live Photo clip")
        }
        return group.method == "same recording" ? L("\(group.size) copies of one recording") : L("\(group.size) copies of one photograph")
    }

    /// Everything that stays — the photo and, for a Live Photo, its clip — and
    /// everything left out. Shown apart, so the clip does not look discarded.
    private var kept: [Engine.FileRow] {
        group.files.filter { $0.role == "canonical" } + group.files.filter { $0.role == "companion" }
    }
    private var leftOut: [Engine.FileRow] { group.files.filter { $0.role == "duplicate" } }
    /// This group's extras, now: to the Trash, ⌘Z puts them back.
    @ViewBuilder private var trashButton: some View {
        if !trashable.isEmpty {
            Button { engine.tidy(only: Set(trashable.map(\.fileID))) } label: {
                Label(trashable.count == leftOut.count ? L("Move this group's extras to the Trash")
                                                       : L("Move \(trashable.count) of them to the Trash"),
                      systemImage: "trash")
            }
            .disabled(engine.progress.running)
            .help(L("The copy being kept stays where it is. ⌘Z or the Trash puts them back."))
        }
    }
    /// The extras Tidy will move: never one in a Photos library, or one holding what
    /// its kept copy lacks.
    private var trashable: [Tidy.Candidate] {
        let ids = Set(leftOut.map(\.id))
        return engine.tidyPlan.candidates.filter { ids.contains($0.fileID) }
    }
    private var clip: Engine.FileRow? { group.files.first { $0.role == "companion" } }

    /// The copies a person can choose between, in a fixed order: the number beside
    /// each is its key, and it stays with that copy whichever is kept.
    private var choosable: [Engine.FileRow] { group.files.filter { !$0.isClip }.sorted { $0.id < $1.id } }
    private func number(_ f: Engine.FileRow) -> Int? {
        guard !f.isClip, choosable.count > 1, let i = choosable.firstIndex(where: { $0.id == f.id }), i < 9 else { return nil }
        return i + 1
    }

    private var summary: String {
        let k = clip == nil ? L("Keeping 1 file.") : L("Keeping 2 files — the photo and its Live Photo clip.")
        let n = leftOut.count
        let out = n == 1 ? L("Leaving out 1 extra copy (\(byteString(group.wasted))).")
                         : L("Leaving out \(n) extra copies (\(byteString(group.wasted))).")
        return k + L(" ") + out
    }

    /// Choosing a copy that is not the Live Photo's still keeps the clip only as a
    /// video of its own: Photos pairs the two by an identifier only the still carries.
    private func choose(_ f: Engine.FileRow) {
        guard f.role != "canonical", !f.isClip else { return }
        if let cid = clip?.contentID,
           group.files.first(where: { $0.role == "canonical" })?.contentID == cid, f.contentID != cid {
            pending = f
        } else {
            engine.keep(f.id, in: group)
        }
    }

    var body: some View {
        // the width offered, not the width taken: a wide layout must not hold
        // itself in place by pushing the pane wider
        GeometryReader { g in
        ScrollView {
            VStack(alignment: .leading, spacing: D.Space.l) {
                // headline
                VStack(alignment: .leading, spacing: D.Space.xs) {
                    Text(headline)
                        .font(.system(size: 28, weight: .semibold))
                    Text(summary)
                        .font(.system(size: 18)).foregroundStyle(.secondary)
                }

                // the copies first: choosing one is what this screen is for
                HStack {
                    SectionLabel(text: L("Kept"))
                    Spacer()
                    if choosable.count > 1 {
                        Button { compare = true } label: { Label(L("Compare"), systemImage: "rectangle.split.2x1") }
                            .controlSize(.regular)
                            .help(L("Side by side at the same size, or flip between them (space)"))
                    }
                }
                VStack(spacing: 0) {
                    ForEach(kept, id: \.id) { f in
                        CopyRow(file: f, group: group, number: number(f), choose: choose, narrow: narrow)
                    }
                }
                .background(D.keep.opacity(0.06), in: RoundedRectangle(cornerRadius: D.Radius.card))
                .overlay(RoundedRectangle(cornerRadius: D.Radius.card).strokeBorder(D.keep.opacity(0.45), lineWidth: 1))

                if !leftOut.isEmpty {
                    // narrow: the button under the heading, not squeezed beside it
                    if narrow {
                        VStack(alignment: .leading, spacing: D.Space.s) {
                            SectionLabel(text: L("Left out · \(byteString(group.wasted))"))
                            trashButton
                        }
                    } else {
                        HStack {
                            SectionLabel(text: L("Left out · \(byteString(group.wasted))"))
                            Spacer()
                            trashButton
                        }
                    }
                    // not while a rescan is under way: what was just moved is not counted yet
                    if trashable.count < leftOut.count, !engine.progress.running {
                        Text(trashable.isEmpty
                             ? L("These stay where they are: each is in your Photos library, or holds a date, a place or a camera name the kept copy lacks. Saving a clean library carries that over.")
                             : L("The others stay where they are: each is in your Photos library, or holds a date, a place or a camera name the kept copy lacks."))
                            .font(.system(size: 15)).foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    VStack(spacing: D.Space.s) {
                        ForEach(leftOut, id: \.id) { f in
                            CopyRow(file: f, group: group, number: number(f), choose: choose, narrow: narrow)
                                .overlay(RoundedRectangle(cornerRadius: D.Radius.card).strokeBorder(.quaternary, lineWidth: 0.5))
                        }
                    }
                }
                if choosable.count > 1 {
                    TipBanner(id: "keep-keys", icon: "keyboard",
                              text: L("Press 1–9 to keep a different copy, or space to compare them side by side."))
                }

                // what the resolver decided, and on what evidence
                Card {
                    VStack(alignment: .leading, spacing: D.Space.s) {
                        HStack {
                            SectionLabel(text: L("What this photograph is"))
                            Spacer()
                            Button(L("Why?")) { engine.inspect(group.id) }
                                .buttonStyle(.link).font(.system(size: 15))
                        }
                        FactRow(label: L("When"),
                                value: group.localTime.map {
                                    pretty($0) + (group.utcOffset.map { " (\($0))" } ?? "")
                                } ?? L("unknown"),
                                source: [group.timeSource, group.zoneSource]
                                    .compactMap { $0 }.filter { $0 != "none" }
                                    .joined(separator: " · "))
                        FactRow(label: L("Where"),
                                value: group.lat.map { placeLabel($0, group.lon ?? 0) } ?? L("unknown"),
                                source: group.placeSource == "none" ? "" : (group.placeSource ?? ""))
                    }
                }
            }
            .padding(20)
        }
        .onAppear { narrow = g.size.width < 640 }
        .onChange(of: g.size.width < 640) { _, n in narrow = n }
        }
        .sheet(isPresented: $compare) { CompareView(files: choosable) }
        .alert(L("This copy is not the Live Photo"),
               isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } })) {
            Button(L("Keep this one anyway")) {
                if let p = pending { engine.keep(p.id, in: group) }
                pending = nil
            }
            Button(L("Cancel"), role: .cancel) { pending = nil }
        } message: {
            Text(L("Its motion clip will be kept as a separate video, so the photo will no longer move in Photos."))
        }
        // keyboard-first (PLAN §5): 1–9 keeps that copy, space compares
        .focusable()
        .focusEffectDisabled()
        .onKeyPress(.space) { if choosable.count > 1 { compare = true }; return .handled }
        .onKeyPress(characters: .decimalDigits) { press in
            guard let n = Int(press.characters), n >= 1, n <= min(9, choosable.count), choosable.count > 1 else { return .ignored }
            // the key of the copy already kept changes nothing: it used to withdraw a
            // choice the person had made
            choose(choosable[n - 1])
            return .handled
        }
    }
}

/// Two copies at the same size, side by side — or flipped in one frame, which is
/// how a difference in crop, colour or sharpness actually becomes visible.
struct CompareView: View {
    @Environment(\.languageTick) private var languageTick   // redrawn in a new language
    @Environment(\.dismiss) private var dismiss
    let files: [Engine.FileRow]
    @State private var a = 0
    @State private var b = 1
    @State private var flipped = false
    @State private var showB = false

    var body: some View {
        VStack(spacing: D.Space.m) {
            HStack {
                Segments(selection: $flipped, items: [(false, L("Side by side")), (true, L("Flip"))])
                if flipped {
                    Text(L("Space or ←/→ flips between them"))
                        .font(.system(size: 15)).foregroundStyle(.secondary)
                }
                Spacer()
                Button(L("Done")) { dismiss() }.keyboardShortcut(.cancelAction)
            }
            if flipped {
                pane(showB ? b : a, big: true)
            } else {
                HStack(spacing: D.Space.m) { pane(a, big: false); pane(b, big: false) }
            }
        }
        .padding(20)
        .frame(minWidth: 900, minHeight: 620)
        .focusable()
        .focusEffectDisabled()
        .onKeyPress(.space) { showB.toggle(); return .handled }
        .onKeyPress(.leftArrow) { showB = false; return .handled }
        .onKeyPress(.rightArrow) { showB = true; return .handled }
        .onAppear { b = min(1, files.count - 1) }
    }

    private func pane(_ i: Int, big: Bool) -> some View {
        let f = files[max(0, min(i, files.count - 1))]
        return VStack(alignment: .leading, spacing: D.Space.s) {
            LargeImage(path: f.path)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            HStack(spacing: D.Space.s) {
                if files.count > 2 {
                    Picker("", selection: i == a ? $a : $b) {
                        ForEach(Array(files.enumerated()), id: \.offset) { n, x in
                            Text("\(n + 1). \((x.path as NSString).lastPathComponent)").tag(n)
                        }
                    }
                    .labelsHidden().frame(maxWidth: 260)
                } else {
                    Text((f.path as NSString).lastPathComponent)
                        .font(.system(size: 21, weight: .medium)).lineLimit(1).truncationMode(.middle)
                }
                if f.role == "canonical" { Badge(text: L("KEEP"), color: D.keep) }
                Spacer()
                Text("\(f.w)×\(f.h) · \(byteString(f.bytes)) · \((f.path as NSString).pathExtension.uppercased())")
                    .font(.system(size: 15).monospacedDigit()).foregroundStyle(.secondary)
            }
        }
    }
}

/// A full-size image, fitted. Decoded at up to 2400 px so detail is comparable.
struct LargeImage: View {
    let path: String
    @State private var image: NSImage?
    var body: some View {
        ZStack {
            Rectangle().fill(.quinary)
            if let image {
                Image(nsImage: image).resizable().aspectRatio(contentMode: .fit)
            } else {
                ProgressView().controlSize(.regular)
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: D.Radius.card))
        .task(id: path) {
            image = nil
            image = await Thumbnails.image(path, side: 1200)
        }
    }
}

struct FactRow: View {
    let label: String, value: String, source: String
    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: D.Space.s) {
            Text(label)
                .font(.system(size: 15).weight(.semibold)).foregroundStyle(.secondary)
                .frame(width: 66, alignment: .leading)
            Text(value)
                .font(.system(size: 22, design: .rounded)).monospacedDigit()
            if !source.isEmpty {
                SourcePill(text: source, inferred: isInferred(source))
            }
            Spacer(minLength: 0)
        }
    }
}

struct CopyRow: View {
    @EnvironmentObject var engine: Engine
    let file: Engine.FileRow
    var group: Engine.Group? = nil
    var number: Int? = nil
    var choose: ((Engine.FileRow) -> Void)? = nil
    /// Too narrow for the button at the right: it goes under the text.
    var narrow = false
    @State private var hovering = false

    private var chosenByYou: Bool { file.reason == "kept: you chose this copy" }

    private var size: some View {
        HStack(spacing: D.Space.s) {
            Text("\(file.w) × \(file.h)")
            Text(byteString(file.bytes))
        }
        .font(.system(size: 15).monospacedDigit()).foregroundStyle(.secondary)
        .lineLimit(1).fixedSize()
    }

    @ViewBuilder private var keepButton: some View {
        if file.role == "duplicate", !file.isClip, let choose {
            Button(L("Keep this one instead")) { choose(file) }
                .controlSize(.large).fixedSize()
                .disabled(engine.progress.running)
        }
    }

    /// What this file is, in a line.
    private var detail: String? {
        if file.role == "companion" { return L("Saved with the photo above, as one Live Photo") }
        if file.isClip { return L("Another copy of the same clip — nothing to choose") }
        return file.reason.map(Ldyn)
    }

    var body: some View {
        HStack(alignment: .center, spacing: D.Space.m) {
            Thumb(path: file.path, side: 104)
            VStack(alignment: .leading, spacing: D.Space.xs) {
                HStack(spacing: D.Space.s) {
                    if file.role == "canonical" {
                        Badge(text: chosenByYou ? L("KEEP · YOUR CHOICE") : L("KEEP"), color: D.keep)
                    } else if file.role == "companion" {
                        Badge(text: L("KEEP"), color: D.keep)
                        Badge(text: L("LIVE PHOTO CLIP"), color: .blue)
                    } else if file.isClip {
                        Badge(text: L("EXTRA CLIP"), color: .secondary)
                    } else {
                        Badge(text: L("DUPLICATE"), color: .secondary)
                    }
                    if !narrow { size }
                }
                if narrow { size }   // its own line: beside the badge it was too wide
                Text((file.path as NSString).lastPathComponent)
                    .font(.system(size: 21, weight: .medium))
                    .textSelection(.enabled)
                    .lineLimit(1).truncationMode(.middle)
                Text((file.path as NSString).deletingLastPathComponent)
                    .font(.system(size: 18)).foregroundStyle(.tertiary)
                    .lineLimit(1).truncationMode(.head)
                if let detail {
                    Text(detail).font(.system(size: 15)).foregroundStyle(.secondary)
                }
                HStack(spacing: D.Space.m) {
                    Button {
                        NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: file.path)])
                    } label: {
                        Label(L("Show in Finder"), systemImage: "arrow.up.forward.app")
                            .font(.system(size: 15))
                    }
                    .buttonStyle(.link)
                    if let group, file.role == "canonical", chosenByYou {
                        Button(L("Let the app choose")) { engine.keep(nil, in: group) }
                            .buttonStyle(.link).font(.system(size: 15))
                            .disabled(engine.progress.running)
                    }
                }
                .padding(.top, 1)
                if narrow { keepButton.padding(.top, D.Space.xs) }
            }
            Spacer(minLength: 0)
            if !narrow { keepButton }
            if let number {
                Text("\(number)")
                    .font(.system(size: 18, weight: .semibold, design: .rounded))
                    .foregroundStyle(.tertiary)
                    .frame(width: 22, height: 22)
                    .background(.quinary, in: RoundedRectangle(cornerRadius: 4))
                    .help(L("Press \(number) to keep this copy"))
            }
        }
        .padding(D.Space.m)
        .background(hovering ? AnyShapeStyle(.quinary) : AnyShapeStyle(.clear),
                    in: RoundedRectangle(cornerRadius: D.Radius.card))
        .onHover { hovering = $0 }
    }
}

// MARK: - dates & places

struct TimelineView: View {
    @EnvironmentObject var engine: Engine

    var body: some View {
        let s = engine.stats
        if s.assets == 0 {
            EmptyState(icon: "calendar.badge.clock",
                       title: L("Nothing analysed yet"),
                       message: L("Once a folder has been analysed, this is where the dates and places end up — and how each one was arrived at."))
        } else {
            ScrollView {
                VStack(alignment: .leading, spacing: D.Space.l) {
                    SectionLabel(text: L("Coverage"))
                    HStack(spacing: D.Space.m) {
                        CoverageCard(title: L("Dated"), have: s.dated, total: s.assets,
                                     note: s.guessedTime > 0 ? L("\(s.guessedTime) from the file's timestamp only") : L("all read from the photograph"))
                        CoverageCard(title: L("Timezone"), have: s.zoned, total: s.assets,
                                     note: L("a date without a zone cannot be ordered against another zone"))
                        CoverageCard(title: L("Located"), have: s.located, total: s.assets,
                                     note: s.inferredPlace > 0 ? L("\(s.inferredPlace) inferred from the same day") : L("all measured"))
                    }

                    if engine.months.count > 1 {
                        SectionLabel(text: L("Over time"))
                        Card { TimelineChart(months: engine.months) }
                    }

                    if !engine.audit.isEmpty || engine.corrected > 0 {
                        ChecksSection()
                    }

                    if !engine.ballots.isEmpty { BallotsSection() }

                    if !engine.settled.isEmpty {
                        HStack(alignment: .firstTextBaseline) {
                            SectionLabel(text: L("Settled by you"))
                            Badge(text: engine.settled.count == 1 ? "1 DAY" : L("\(engine.settled.count) DAYS"),
                                  color: D.keep)
                            Spacer()
                        }
                        Card {
                            VStack(alignment: .leading, spacing: D.Space.s) {
                                ForEach(engine.settled) { s in
                                    HStack(spacing: D.Space.s) {
                                        Text(s.label).font(.system(size: 18))
                                        Text(s.offset)
                                            .font(.system(size: 21, design: .monospaced))
                                            .foregroundStyle(D.keep)
                                        Text(L("\(s.photographs) photograph\(s.photographs == 1 ? "" : "s")"))
                                            .font(.system(size: 15)).foregroundStyle(.tertiary)
                                        Spacer()
                                        Button(L("Take it back")) { engine.choose(day: s.day, offset: nil) }
                                            .controlSize(.regular)
                                    }
                                }
                            }
                        }
                        Text(L("Your choices live in PhotoMerge's own catalog. Your photographs are untouched either way."))
                            .font(.system(size: 15)).foregroundStyle(.secondary)
                    }

                    if !engine.placeRules.isEmpty {
                        SectionLabel(text: L("Your place rules"))
                        Card {
                            VStack(alignment: .leading, spacing: D.Space.s) {
                                ForEach(engine.placeRules, id: \.id) { rule in
                                    HStack {
                                        Image(systemName: "mappin.and.ellipse").foregroundStyle(D.keep)
                                        Text(rule.label).font(.system(size: 18))
                                        Text(placeLabel(rule.lat, rule.lon)).font(.system(size: 15)).foregroundStyle(.tertiary)
                                        Spacer()
                                        Button(L("Remove")) { engine.deleteRule(rule.id) }
                                            .controlSize(.regular).disabled(engine.progress.running)
                                    }
                                }
                                Text(L("Used only for photographs no evidence could place. Add one from any located photograph in Decisions."))
                                    .font(.system(size: 15)).foregroundStyle(.secondary)
                            }
                        }
                    }

                    SectionLabel(text: L("How places were decided"))
                    Card {
                        VStack(alignment: .leading, spacing: D.Space.s) {
                            ForEach(engine.placeBreakdown, id: \.0) { row in
                                HStack {
                                    SourcePill(text: row.0, inferred: isInferred(row.0))
                                    Spacer()
                                    Text("\(row.1)").font(.system(size: 18).monospacedDigit())
                                }
                            }
                        }
                    }

                    Text(L("Anything not read straight off the photograph is shown in orange, here and everywhere else. A guess that looks like a measurement is worse than a gap."))
                        .font(.system(size: 15)).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .padding(20)
            }
        }
    }
}

/// Contradictions in the result: photographs whose timezone disagrees with where
/// and when they were taken. The instant is kept; only the zone — and so the local
/// clock — would change, and only if you say so.
struct ChecksSection: View {
    @EnvironmentObject var engine: Engine
    @State private var open: String?

    private var groups: [(key: String, rows: [Engine.AuditRow])] {
        Dictionary(grouping: engine.audit, by: { "\($0.finding.offset) → \($0.finding.expected)" })
            .map { ($0.key, $0.value.sorted { $0.before < $1.before }) }
            .sorted { $0.rows.count > $1.rows.count }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: D.Space.s) {
            HStack(alignment: .firstTextBaseline) {
                SectionLabel(text: L("Checks"))
                if !engine.audit.isEmpty {
                    Badge(text: L("\(engine.audit.count) CONTRADICTIONS"), color: D.attention)
                }
                Spacer()
                if engine.corrected > 0 {
                    Text(L("\(engine.corrected) corrected by you")).font(.system(size: 15)).foregroundStyle(D.keep)
                    Button(L("Undo corrections")) { engine.undoCorrections() }
                        .controlSize(.regular).disabled(engine.progress.running)
                }
            }
            if !engine.audit.isEmpty {
                Text(LocalizedStringKey(L("These photographs record a time zone that cannot be right: the clocks where they were taken showed another, or the photographs around them say otherwise. Two things could be wrong, and only you know which. **Correct** treats the moment as right and moves the clock shown — for a photo whose time was converted under the wrong zone. **Keep the clock** treats the clock as right and moves the moment — for a camera that showed local time while the import stamped its home zone; the times you see stay as they are. Look at a few before pressing either for a whole group. Your files are not changed; a clean library carries the correction.")))
                    .font(.system(size: 15)).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            ForEach(groups, id: \.key) { g in
                Card {
                    VStack(alignment: .leading, spacing: D.Space.s) {
                        HStack(alignment: .firstTextBaseline) {
                            Text(g.key).font(.system(size: 22, weight: .semibold, design: .monospaced))
                            Text(L("\(g.rows.count) photograph\(g.rows.count == 1 ? "" : "s")"))
                                .font(.system(size: 15)).foregroundStyle(.secondary)
                            Spacer()
                            Button(L("Keep the clock")) { engine.correct(g.rows, keepClock: true) }
                                .disabled(engine.progress.running)
                                .help(L("The clock shown was right; only the zone was wrong. Sets \(g.rows[0].finding.expected) and leaves every time as it reads."))
                            Button(g.rows.count == 1 ? L("Correct it") : L("Correct all \(g.rows.count)")) { engine.correct(g.rows) }
                                .buttonStyle(.bigProminent).controlSize(.regular)
                                .disabled(engine.progress.running)
                                .help(L("The moment was right; the clock shown was not. Moves each clock to \(g.rows[0].finding.expected)."))
                        }
                        ForEach(g.rows.prefix(open == g.key ? g.rows.count : 2)) { AuditRowView(row: $0) }
                        if g.rows.count > 2 {
                            Button(open == g.key ? L("Show fewer") : L("Review all \(g.rows.count) one by one")) {
                                open = open == g.key ? nil : g.key
                            }
                            .buttonStyle(.link).font(.system(size: 15))
                        }
                    }
                }
            }
        }
    }
}

struct AuditRowView: View {
    @EnvironmentObject var engine: Engine
    let row: Engine.AuditRow
    var body: some View {
        HStack(spacing: D.Space.m) {
            Thumb(path: row.path, side: 40)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(pretty(row.before)).strikethrough().foregroundStyle(.secondary)
                    Image(systemName: "arrow.right").font(.system(size: 15)).foregroundStyle(.tertiary)
                    Text(pretty(row.after)).foregroundStyle(D.keep)
                    if row.before.prefix(10) != row.after.prefix(10) {
                        Badge(text: L("DIFFERENT DAY"), color: D.attention)
                    }
                }
                .font(.system(size: 21)).monospacedDigit()
                Text(row.finding.note).font(.system(size: 15)).foregroundStyle(.tertiary)
            }
            Spacer()
            Button(L("Why?")) { engine.inspect(row.finding.clusterID) }.buttonStyle(.link).font(.system(size: 15))
            Button(L("Correct")) { engine.correct([row]) }.controlSize(.regular).disabled(engine.progress.running)
        }
    }
}

/// Days whose timezone the evidence cannot settle, each with its ballot.
struct BallotsSection: View {
    @EnvironmentObject var engine: Engine
    var body: some View {
        VStack(alignment: .leading, spacing: D.Space.l) {

                        HStack(alignment: .firstTextBaseline) {
                            SectionLabel(text: L("Which time zone was each day?"))
                            Badge(text: engine.ballots.count == 1 ? "1 DAY" : L("\(engine.ballots.count) DAYS"),
                                  color: D.attention)
                            Spacer()
                        }
                        Text(L("These days carry a clock but no timezone, so their times cannot be ordered against photographs from anywhere else. The app will not guess one. Below is what each day's own evidence implies — choose, or leave it blank."))
                            .font(.system(size: 15)).foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                        ForEach(engine.ballots, id: \.day) { b in
                            BallotCard(ballot: b)
                        }
                    
        }
    }
}

/// One day's ballot. The point of this view is the *evidence*, not the ranking:
/// a person can only sensibly choose a timezone if they can see why each one is
/// on the list (PLAN §3, the trust ladder — understand before you tune).
struct BallotCard: View {
    @EnvironmentObject var engine: Engine
    let ballot: Resolver.DayBallot
    @State private var showWorking = false

    private var b: Ballot.Result { ballot.ballot }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: D.Space.m) {
                HStack(alignment: .firstTextBaseline, spacing: D.Space.s) {
                    Text(ballot.dateLabel).font(.system(size: 22, weight: .semibold))
                    Text(L("\(ballot.photographs) photograph\(ballot.photographs == 1 ? "" : "s")"))
                        .font(.system(size: 15)).foregroundStyle(.secondary)
                    Spacer()
                    if b.indistinguishable {
                        Badge(text: L("UNSURE"), color: D.attention)
                    }
                }

                if b.indistinguishable, b.ranked.count > 1 {
                    Text(L("The evidence cannot separate \(b.ranked[0].offsetString) from \(b.ranked[1].offsetString). Both are offered; neither is recommended."))
                        .font(.system(size: 15)).foregroundStyle(D.attention)
                        .fixedSize(horizontal: false, vertical: true)
                }

                VStack(spacing: D.Space.xs) {
                    ForEach(Array(b.ranked.enumerated()), id: \.offset) { i, cand in
                        CandidateRow(candidate: cand,
                                     leading: i == 0 && !b.indistinguishable,
                                     showWorking: showWorking) {
                            engine.choose(day: ballot.day, offset: cand.offsetString)
                        }
                    }
                }

                // A DisclosureGroup only takes a click on its chevron, which is a
                // 12-point target for the one control that explains the whole card.
                Button { withAnimation(.snappy(duration: 0.18)) { showWorking.toggle() } } label: {
                    HStack(spacing: D.Space.xs) {
                        Image(systemName: "chevron.right")
                            .font(.system(size: 16, weight: .semibold))
                            .rotationEffect(.degrees(showWorking ? 90 : 0))
                        Text(showWorking ? L("Evidence") : L("What is this based on?"))
                            .font(.system(size: 15).weight(.medium))
                        Spacer()
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .foregroundStyle(.secondary)

                if showWorking {
                    VStack(alignment: .leading, spacing: D.Space.xs) {
                        ForEach(b.signals, id: \.self) { line in
                            Text("• " + line)
                                .font(.system(size: 20)).foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                        Text(L("Signals are scored separately and averaged with equal weight, never blended into one confident number. Back-tested on days whose zone is known: when this ballot commits to an answer it is right 97% of the time, and the truth is among the three offered 95% of the time."))
                            .font(.system(size: 18)).foregroundStyle(.tertiary)
                            .fixedSize(horizontal: false, vertical: true)
                            .padding(.top, 2)
                    }
                    .transition(.opacity)
                }
            }
        }
    }
}

struct CandidateRow: View {

    @Environment(\.languageTick) private var languageTick   // redrawn in a new language
    let candidate: Ballot.Candidate
    let leading: Bool
    let showWorking: Bool
    let choose: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: D.Space.s) {
                Text(candidate.offsetString)
                    .font(.system(size: 22, weight: leading ? .semibold : .regular,
                                  design: .monospaced))
                    .frame(width: 62, alignment: .leading)
                Capsule().fill(.quaternary).frame(height: 5)
                    .overlay(alignment: .leading) {
                        GeometryReader { geo in
                            Capsule()
                                .fill(leading ? D.keep : D.attention)
                                .frame(width: geo.size.width * candidate.score, height: 5)
                        }
                    }
                    .frame(height: 5)
                Text(String(format: "%.0f%%", candidate.score * 100))
                    .font(.system(size: 18, design: .monospaced))
                    .foregroundStyle(.tertiary)
                    .frame(width: 34, alignment: .trailing)
                Button(L("Use this"), action: choose)
                    .controlSize(.regular)
                    .buttonStyle(leading ? AnyButtonStyle(.bigProminent)
                                         : AnyButtonStyle(.bigBordered))
            }
            // Per-signal, never a blended number: the reason this offset is here.
            // With one signal the breakdown only repeats the total, so it is hidden.
            if showWorking, candidate.perSignal.count > 1 {
                HStack(spacing: D.Space.m) {
                    ForEach(Array(candidate.perSignal.enumerated()), id: \.offset) { _, s in
                        Text(L("\(s.0) \(String(format: "%.0f%%", s.1 * 100))"))
                            .font(.system(size: 16))
                            .foregroundStyle(.tertiary)
                    }
                }
                .padding(.leading, 70)
            }
        }
    }
}

/// SwiftUI's button styles are distinct types; this lets one call site pick.
struct AnyButtonStyle: PrimitiveButtonStyle {
    private let make: (Configuration) -> AnyView
    init<S: PrimitiveButtonStyle>(_ style: S) {
        make = { AnyView(Button($0).buttonStyle(style)) }
    }
    init<S: ButtonStyle>(_ style: S) {
        make = { AnyView(Button($0).buttonStyle(style)) }
    }
    func makeBody(configuration: Configuration) -> some View { make(configuration) }
}

struct CoverageCard: View {

    @Environment(\.languageTick) private var languageTick   // redrawn in a new language
    let title: String, have: Int, total: Int, note: String
    private var pct: Int { total > 0 ? have * 100 / total : 0 }

    var body: some View {
        Card {
            HStack(alignment: .center, spacing: D.Space.l) {
                Ring(fraction: total > 0 ? Double(have) / Double(total) : 0)
                VStack(alignment: .leading, spacing: 3) {
                    Text(title).font(.system(size: 20, weight: .semibold))
                        .lineLimit(1).fixedSize()   // "Timezone" broke in two
                    Text(L("\(have.formatted()) of \(total.formatted())"))
                        .font(.system(size: 16).monospacedDigit()).foregroundStyle(.secondary)
                        .lineLimit(1).fixedSize()
                    Text(note).font(.system(size: 15)).foregroundStyle(.tertiary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 0)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}

// MARK: - dials

// MARK: - thumbnails

/// Thumbnails. Three choices, each made after the simpler one failed:
///
/// * **ImageIO, not QuickLook.** Requesting only `.thumbnail` fails whenever
///   QuickLook cannot produce a high-quality one quickly, and that failure looks
///   exactly like "still loading" — most rows stayed permanently blank.
/// * **`NSCache`, not an `actor`.** An actor serialises its methods, so one slow
///   video decode stalled every thumbnail behind it. `NSCache` is already
///   thread-safe and evicts under memory pressure, so no serialisation is needed.
/// * **A global queue, not `Task.detached`.** Awaiting a detached task inside
///   `.task(id:)` meant that when SwiftUI rebuilt the list and cancelled the view's
///   task, execution stopped at the await — so neither the image nor the failure
///   state was ever set, and the row stayed blank forever.
enum Thumbnails {
    private static let cache: NSCache<NSString, NSImage> = {
        let c = NSCache<NSString, NSImage>()
        c.countLimit = 600
        return c
    }()
    private static let queue = DispatchQueue(label: "thumbnails",
                                             qos: .userInitiated, attributes: .concurrent)

    static func image(_ path: String, side: CGFloat) async -> NSImage? {
        let key = "\(path)|\(Int(side))" as NSString
        if let hit = cache.object(forKey: key) { return hit }
        let img: NSImage? = await withCheckedContinuation { cont in
            queue.async { cont.resume(returning: render(path, side * 2)) }
        }
        if let img { cache.setObject(img, forKey: key) }
        return img
    }

    static func render(_ path: String, _ maxPixel: CGFloat) -> NSImage? {
        let url = URL(fileURLWithPath: path)
        if ["mov", "mp4", "m4v"].contains(url.pathExtension.lowercased()) {
            // ImageIO cannot open a movie container. Take a frame 10% in, which
            // avoids the black or partial first frame many containers carry.
            let asset = AVURLAsset(url: url)
            let gen = AVAssetImageGenerator(asset: asset)
            gen.appliesPreferredTrackTransform = true
            gen.maximumSize = CGSize(width: maxPixel, height: maxPixel)
            gen.requestedTimeToleranceBefore = CMTime(seconds: 1, preferredTimescale: 600)
            gen.requestedTimeToleranceAfter  = CMTime(seconds: 1, preferredTimescale: 600)
            let dur = CMTimeGetSeconds(asset.duration)
            let t = CMTime(seconds: dur.isFinite && dur > 0 ? dur * 0.1 : 0,
                           preferredTimescale: 600)
            guard let cg = try? gen.copyCGImage(at: t, actualTime: nil) else { return nil }
            return NSImage(cgImage: cg, size: NSSize(width: cg.width, height: cg.height))
        }
        guard let src = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
        let opts: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceThumbnailMaxPixelSize: Int(maxPixel),
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceShouldCache: false,
        ]
        guard let cg = CGImageSourceCreateThumbnailAtIndex(src, 0, opts as CFDictionary) else { return nil }
        return NSImage(cgImage: cg, size: NSSize(width: cg.width, height: cg.height))
    }
}

struct Thumb: View {
    let path: String?
    let side: CGFloat
    @State private var image: NSImage?
    @State private var failed = false

    var body: some View {
        ZStack {
            if let image {
                Image(nsImage: image).resizable().aspectRatio(contentMode: .fill)
            } else {
                Rectangle().fill(.quinary)
                Image(systemName: failed ? (isVideo ? "play.rectangle" : "photo") : "")
                    .font(.system(size: side * 0.26, weight: .light))
                    .foregroundStyle(.quaternary)
            }
        }
        .frame(width: side, height: side)
        .clipped()
        .clipShape(RoundedRectangle(cornerRadius: side > 60 ? D.Radius.card : D.Radius.small))
        .overlay(
            RoundedRectangle(cornerRadius: side > 60 ? D.Radius.card : D.Radius.small)
                .strokeBorder(.quaternary, lineWidth: 0.5)
        )
        .task(id: path) {
            debugLog("thumb start \(Int(side)) \(path ?? "nil")")
            guard let path, image == nil else { return }
            if let img = await Thumbnails.image(path, side: side) {
                debugLog("thumb done \(Int(side)) cancelled=\(Task.isCancelled)")
                image = img
            } else {
                failed = true
            }
        }
    }

    private var isVideo: Bool {
        guard let p = path?.lowercased() else { return false }
        return p.hasSuffix(".mov") || p.hasSuffix(".mp4") || p.hasSuffix(".m4v")
    }
}
