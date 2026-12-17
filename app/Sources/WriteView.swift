import SwiftUI
import AppKit

/// Write a clean, merged copy: one file per photograph, dated and placed, in a
/// folder you choose. The summary is computed before anything is written, so the
/// consequences are visible first (PLAN §3: understand, then act).
struct WriteView: View {
    @EnvironmentObject var engine: Engine
    /// Off in the guided Save step, whose card above already says the same.
    var showIntro = true
    @State private var confirmUndo = false
    @State private var confirmMove = false
    /// The move choices, folded away: a copy is what most people want, and the two
    /// moves are for a disk too full for one (UX G8).
    @State private var showMove = false
    /// The whole save, file by file: before (`false`) or after (`true`).
    @State private var listing: Bool? = nil

    var body: some View {
        // After a complete move there is nothing left to analyse, but there is a library:
        // Undo and Show in Finder must still be reachable (review 3, 10).
        if engine.stats.assets == 0 && engine.writtenCount == 0 && engine.actReport == nil {
            EmptyState(icon: "square.and.arrow.down.on.square", title: L("Nothing to write yet"),
                       message: L("Analyse a folder first. The merged copy is built from what the analysis found."))
        } else {
            ScrollView {
                VStack(alignment: .leading, spacing: D.Space.l) {
                    if let r = engine.actReport, !engine.progress.running { results(r) }
                    if showIntro { intro }
                    originals
                    destination
                    if let s = engine.actSummary { summary(s) }
                    options
                    actions
                    if let r = engine.actReport, !r.failures.isEmpty { failures(r) }
                }
                .padding(20)
                .frame(maxWidth: 1150, alignment: .leading)
            }
            .onAppear {
                engine.loadAct(); if engine.actMode.move { showMove = true }
                // dev aid: `PM_LIST=before` or `after` opens the file-by-file list
                switch ProcessInfo.processInfo.environment["PM_LIST"] {
                case "before": listing = false
                case "after": listing = true
                default: break
                }
            }
            .sheet(isPresented: Binding(get: { listing != nil }, set: { if !$0 { listing = nil } })) {
                PlanSheet(done: listing ?? false)
            }
        }
    }

    /// What the save just did, in one place (UX G5): the status line alone was easy
    /// to miss and said nothing about what was left out or where originals went.
    private func results(_ r: Act.Report) -> some View {
        let last = engine.lastSave
        let move = last?.mode.move ?? false
        let n = r.written + r.moved
        let title = r.stopped ? L("Stopped — \(n) saved so far. Continue whenever you like.")
            : r.failed > 0 ? L("Saved \(n) photo\(n == 1 ? "" : "s"); \(r.failed) could not be")
            : L("Your clean library is ready")
        return Card {
            VStack(alignment: .leading, spacing: D.Space.m) {
                Label(title, systemImage: r.failed > 0 || r.stopped ? "exclamationmark.circle.fill" : "checkmark.circle.fill")
                    .font(.system(size: 26, weight: .semibold))
                    .foregroundStyle(r.failed > 0 || r.stopped ? D.attention : D.keep)
                HStack(spacing: 22) {
                    Metric(value: "\(n)", label: move ? L("files moved in") : L("files written and checked"), tint: D.keep)
                    if let l = last, l.leftOut > 0 {
                        Metric(value: "\(l.leftOut)", label: L("extra copies left out"))
                        Metric(value: byteString(l.leftOutBytes), label: L("not copied"))
                    }
                    if r.failed > 0 { Metric(value: "\(r.failed)", label: L("not written"), tint: D.attention) }
                }
                VStack(alignment: .leading, spacing: 6) {
                    if !move {
                        line("lock.shield", L("Your originals were not touched."), show: true)
                    } else if last?.mode.removal == .trash {
                        line("trash", L("\(r.released + r.extras.moved) originals and extra copies are in the Trash. Put them back under Tidy in place, or from the Trash."), show: r.released + r.extras.moved > 0)
                    } else {
                        line("xmark.bin", L("\(r.released + r.extras.moved) originals and extra copies were removed, each only after its copy was checked."), show: r.released + r.extras.moved > 0)
                    }
                    line("questionmark.folder", L("\(r.parked) look-alike\(r.parked == 1 ? "" : "s") set aside in “\(((r.parkFolder ?? "") as NSString).lastPathComponent)” for you to check."), show: r.parked > 0)
                    line("photo.on.rectangle", L("\(r.leftInPhotos) copied out of your Photos library, which is never changed."), show: r.leftInPhotos > 0)
                    line("exclamationmark.triangle", L("\(r.notReleased) original\(r.notReleased == 1 ? "" : "s") could not be removed and \(r.notReleased == 1 ? "is" : "are") in both places."), show: r.notReleased > 0)
                    line("arrow.uturn.backward", move ? L("Undo removes what this save wrote and puts moved photos back.")
                                                      : L("Undo removes the files this save wrote, and nothing else."), show: n > 0)
                }
                HStack(spacing: D.Space.m) {
                    if let root = engine.outputRoot, n > 0 {
                        Button(L("Show in Finder")) { NSWorkspace.shared.open(URL(fileURLWithPath: root)) }
                            .buttonStyle(.bigProminent)
                    }
                    Button(L("See every file…")) { listing = true }
                    if engine.writtenCount > 0 { Spacer(); undoControl }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private var intro: some View {
        VStack(alignment: .leading, spacing: D.Space.xs) {
            Text(L("A merged copy of your library"))
                .font(.system(size: 28, weight: .semibold))
            Text(L("One file per photograph — the best copy, with every duplicate left out — named by when it was taken, with the dates, timezones and places worked out here written into it. It is a new folder, and every file in it is read back and checked against its original before it counts as written. Below, you choose what happens to the originals."))
                .font(.system(size: 18)).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    /// Copy or move. A copy needs the library's size again; a nearly full disk has no
    /// such room, so the originals can instead leave as their clean copies arrive.
    private var originals: some View {
        let m = engine.actMode
        func set(_ move: Bool, _ removal: Act.Removal) {
            var n = m; n.move = move; n.removal = removal; n.lookAlikes = false; engine.setActMode(n)
        }
        func row(_ on: Bool, _ title: String, _ text: String, _ pick: @escaping () -> Void) -> some View {
            Button(action: pick) {
                HStack(alignment: .firstTextBaseline, spacing: D.Space.s) {
                    Image(systemName: on ? "largecircle.fill.circle" : "circle")
                        .foregroundStyle(on ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(.secondary))
                    VStack(alignment: .leading, spacing: 1) {
                        Text(title).font(.system(size: 20, weight: .medium)).foregroundStyle(.primary)
                        Text(text).font(.system(size: 15)).foregroundStyle(.secondary)
                            .multilineTextAlignment(.leading).fixedSize(horizontal: false, vertical: true)
                    }
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
        }
        let x = engine.moveExtras
        return VStack(alignment: .leading, spacing: D.Space.s) {
            SectionLabel(text: L("Your originals"))
            Card {
                VStack(alignment: .leading, spacing: D.Space.m) {
                    row(!m.move, L("Keep them — make a copy"),
                        L("Nothing in your folders changes. Needs free space for the whole clean library.")) { set(false, .trash) }
                    // a plain button, not a DisclosureGroup: whether a click on that
                    // control's label toggles it differs between macOS releases
                    Button { withAnimation(.easeOut(duration: 0.15)) { showMove.toggle() } } label: {
                        Label(m.move ? L("More options for a full disk — a move is chosen") : L("More options for a full disk"),
                              systemImage: showMove ? "chevron.down" : "chevron.right")
                            .font(.system(size: 17, weight: .medium)).foregroundStyle(.secondary)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    if showMove {
                    VStack(alignment: .leading, spacing: D.Space.m) {
                    row(m.move && m.removal == .trash, L("Move — send originals to the Trash"),
                        L("You can put them back. The Trash keeps their space until you empty it, so this needs about as much free space as a copy.")) { set(true, .trash) }
                    row(m.move && m.removal == .delete, L("Move — remove each original once its copy is checked"),
                        L("Uses the least space: the space in use stays about level, and ends lower by the extra copies. Removed originals do not go to the Trash and cannot be brought back.")) { set(true, .delete) }
                    if m.move {
                        Divider()
                        VStack(alignment: .leading, spacing: 6) {
                            line("doc.on.doc", L("\(x.identical) identical extra cop\(x.identical == 1 ? "y is" : "ies are") removed first (\(byteString(x.bytes)))"), show: x.identical > 0)
                            if x.lookAlikes > 0 {
                                Toggle(isOn: Binding(get: { engine.actMode.lookAlikes },
                                                     set: { var n = engine.actMode; n.lookAlikes = $0; engine.actMode = n; engine.refreshActSummary() })) {
                                    VStack(alignment: .leading, spacing: 1) {
                                        Text(L("Also remove \(x.lookAlikes) extra cop\(x.lookAlikes == 1 ? "y that only looks" : "ies that only look") the same (\(byteString(x.lookAlikeBytes)))"))
                                        Text(L("Resized or re-compressed versions of a photo whose best copy is kept. Left off, they are moved — not removed — to a folder beside the library, “… look-alikes to check”, each named after the photo it resembles."))
                                            .font(.system(size: 15)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                                    }
                                }
                                .toggleStyle(.switch)
                            }
                            line("photo.on.rectangle", L("\(x.inPhotos) extra cop\(x.inPhotos == 1 ? "y" : "ies") inside a Photos library stay there — nothing is ever taken out of one"), show: x.inPhotos > 0)
                            line("arrow.triangle.2.circlepath", L("A move that is stopped can be continued: every step is recorded before it is taken."), show: true)
                        }
                    }
                    }
                    .padding(.leading, D.Space.l)
                    }
                }
                .disabled(engine.progress.running)
            }
        }
    }

    private var destination: some View {
        Card {
            HStack(spacing: D.Space.m) {
                Image(systemName: "folder.badge.plus").font(.system(size: 22)).foregroundStyle(.tint)
                VStack(alignment: .leading, spacing: 2) {
                    Text(engine.outputRoot.map { ($0 as NSString).lastPathComponent } ?? L("No destination chosen"))
                        .font(.system(size: 22, weight: .medium))
                    if let r = engine.outputRoot {
                        Text(r).font(.system(size: 15)).foregroundStyle(.secondary).lineLimit(1).truncationMode(.head)
                    }
                    if let e = engine.actError {
                        Text(e).font(.system(size: 15)).foregroundStyle(D.attention)
                            .fixedSize(horizontal: false, vertical: true)
                    } else if engine.outputRoot != nil, engine.actSpace.need > 0 {
                        Text(L("Needs about \(byteString(engine.actSpace.need)) free here, including 1 GB kept spare so your Mac keeps running; \(byteString(engine.actSpace.free)) is free."))
                            .font(.system(size: 15)).foregroundStyle(.secondary)
                    }
                    if let other = engine.actOtherLibrary, !engine.actReplacing {
                        Text(L("This catalog already keeps track of a clean library in \((other as NSString).lastPathComponent). Starting another here stops tracking that one: its files stay, but it can no longer be continued or removed from here."))
                            .font(.system(size: 15)).foregroundStyle(D.attention).fixedSize(horizontal: false, vertical: true)
                        Button(L("Start a new library here")) { engine.replaceLibrary() }
                    }
                }
                Spacer()
                Button(engine.outputRoot == nil ? L("Choose…") : L("Change…")) { engine.chooseDestination() }
                    .disabled(engine.progress.running)
            }
        }
    }

    private func summary(_ s: Act.Summary) -> some View {
        VStack(alignment: .leading, spacing: D.Space.s) {
            SectionLabel(text: L("What will be written"))
            Card {
                VStack(alignment: .leading, spacing: D.Space.m) {
                    HStack(spacing: 22) {
                        Metric(value: "\(s.photographs)", label: L("photographs"))
                        Metric(value: "\(s.clips)", label: L("live clips"))
                        Metric(value: "\(engine.stats.duplicates)", label: L("duplicates left out"),
                               tint: engine.stats.duplicates > 0 ? D.keep : nil)
                        Metric(value: byteString(s.bytes), label: L("to write"))
                        if engine.writtenCount > 0 {
                            Metric(value: "\(engine.writtenCount)", label: L("already written"), tint: D.keep,
                                   fraction: s.files > 0 ? Double(engine.writtenCount) / Double(s.files) : nil)
                        }
                    }
                    Divider()
                    VStack(alignment: .leading, spacing: 6) {
                        line("calendar", L("\(s.datesFilled) photographs gain a capture date they had only outside the file"),
                             show: s.datesFilled > 0)
                        line("location", L("\(s.placesRead) gain a place from their Takeout sidecar"), show: s.placesRead > 0)
                        line("location.fill.viewfinder", L("\(s.placesWorkedOut) gain a place estimated from other photographs"),
                             show: s.placesWorkedOut > 0, inferred: true)
                        line("globe", L("\(s.zonesWorkedOut) gain a time zone estimated from other photographs"),
                             show: s.zonesWorkedOut > 0, inferred: true)
                        line("questionmark.folder", L("\(s.undated) go to Undated/ under their own names — no date to go by"),
                             show: s.undated > 0)
                        line("clock.badge.questionmark", L("\(s.inUTC) \(s.inUTC == 1 ? "has" : "have") no known time zone, so \(s.inUTC == 1 ? "its name uses" : "their names use") UTC time, ending in Z"),
                             show: s.inUTC > 0)
                        line("textformat", L("Every file is renamed by when it was taken: \(s.exampleFrom) becomes \(s.exampleTo)"),
                             show: !s.exampleFrom.isEmpty)
                        line("checkmark.seal", L("every date field is written, so no reader finds a stale one"), show: true)
                    }
                    if !s.sample.isEmpty {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(L("First files, as they will be named")).font(.system(size: 15).weight(.medium)).foregroundStyle(.secondary)
                            ForEach(s.sample, id: \.self) {
                                Text($0).font(.system(size: 20, design: .monospaced)).foregroundStyle(.secondary)
                            }
                            Button(L("See every file, and every copy left out…")) { listing = false }
                                .buttonStyle(.link).font(.system(size: 17)).padding(.top, 4)
                        }
                    }
                }
            }
        }
    }

    @ViewBuilder
    private func line(_ icon: String, _ text: String, show: Bool, inferred: Bool = false) -> some View {
        if show {
            Label {
                Text(text).font(.system(size: 18))
            } icon: {
                Image(systemName: icon).foregroundStyle(inferred ? AnyShapeStyle(D.attention) : AnyShapeStyle(.secondary))
            }
        }
    }

    private var options: some View {
        VStack(alignment: .leading, spacing: D.Space.s) {
            SectionLabel(text: L("What to write"))
            Card {
                VStack(alignment: .leading, spacing: D.Space.s) {
                    Toggle(isOn: Binding(get: { engine.actOptions.writePlaces },
                                         set: { var o = engine.actOptions; o.writePlaces = $0; engine.setActOptions(o) })) {
                        VStack(alignment: .leading, spacing: 1) {
                            Text(L("Write places estimated from other photographs"))
                            Text(L("Places read from a file or its sidecar are always written. A file's own GPS is never replaced."))
                                .font(.system(size: 15)).foregroundStyle(.secondary)
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)   // switches line up at the right
                    }
                    Toggle(isOn: Binding(get: { engine.actOptions.writeInferredZones },
                                         set: { var o = engine.actOptions; o.writeInferredZones = $0; engine.setActOptions(o) })) {
                        VStack(alignment: .leading, spacing: 1) {
                            Text(L("Write time zones estimated from other photographs"))
                            Text(L("Timezones read from the file, derived exactly, or chosen by you are always written."))
                                .font(.system(size: 15)).foregroundStyle(.secondary)
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)   // switches line up at the right
                    }
                }
                .toggleStyle(.switch)
                .disabled(engine.progress.running)
            }
        }
    }

    /// Everything is written and nothing is waiting: no "Continue moving…" to press.
    private var allDone: Bool {
        engine.writtenCount > 0 && (engine.actSummary?.photographs ?? 0) == 0 && !engine.progress.running
    }

    private var actions: some View {
        HStack(spacing: D.Space.m) {
            if allDone {
                Label(L("Everything is in the library"), systemImage: "checkmark.circle.fill")
                    .font(.system(size: 18, weight: .medium)).foregroundStyle(D.keep)
            } else {
            Button {
                if engine.actMode.move { confirmMove = true } else { engine.startWrite() }
            } label: {
                Label(engine.actMode.move ? (engine.writtenCount > 0 ? L("Continue moving…") : L("Move into the clean library…"))
                                          : (engine.writtenCount > 0 ? L("Continue writing") : L("Write merged copy")),
                      systemImage: "square.and.arrow.down")
            }
            .buttonStyle(.bigProminent).controlSize(.extraLarge)
            .disabled(engine.outputRoot == nil || engine.actError != nil || engine.progress.running
                      || (engine.actOtherLibrary != nil && !engine.actReplacing))
            .confirmationDialog(moveQuestion, isPresented: $confirmMove, titleVisibility: .visible) {
                Button(engine.actMode.removal == .delete ? L("Move and remove originals") : L("Move, originals to the Trash"),
                       role: .destructive) { engine.startWrite() }
                Button(L("Cancel"), role: .cancel) {}
            } message: { Text(moveDetail) }
            }

            // with the results card showing, Show in Finder and Undo live there
            if let r = engine.outputRoot, engine.writtenCount > 0, !showingResults {
                Button(L("Show in Finder")) { NSWorkspace.shared.open(URL(fileURLWithPath: r)) }
                Spacer()
                undoControl
            }
        }
    }

    private var showingResults: Bool { engine.actReport != nil && !engine.progress.running }

    /// Undo, asked twice: the button, then what it will remove.
    @ViewBuilder private var undoControl: some View {
        if confirmUndo {
            Text(L("Remove the \(engine.writtenCount) written files?")).font(.system(size: 18))
            Button(L("Remove"), role: .destructive) { confirmUndo = false; engine.undoWrite() }
            Button(L("Keep")) { confirmUndo = false }
        } else {
            Button(L("Undo…")) { confirmUndo = true }
                .help(engine.writtenCount > 0 && engine.stats.assets == 0
                      ? L("Photos moved in unchanged go back where they came from. A rewritten copy is removed only while its original is back in place — put originals back from the Trash first.")
                      : L("Removes the files this wrote — only those still exactly as written. Your originals are not involved."))
                .disabled(engine.progress.running)
        }
    }

    private var moveQuestion: String {
        L("Move your photos into \(engine.outputRoot.map { ($0 as NSString).lastPathComponent } ?? "the clean library")?")
    }

    private var moveDetail: String {
        let m = engine.actMode, x = engine.moveExtras
        let extras = x.identical + (m.lookAlikes ? x.lookAlikes : 0)
        var t = m.removal == .delete
            ? L("Each original is removed for good once its clean copy has been written and checked. This cannot be undone.")
            : L("Each original goes to the Trash once its clean copy has been written and checked. You can put them back until the Trash is emptied.")
        if extras > 0 { t += L(" \(extras) extra cop\(extras == 1 ? "y goes" : "ies go") first.") }
        if !m.lookAlikes, x.lookAlikes > 0 { t += L(" \(x.lookAlikes) look-alike\(x.lookAlikes == 1 ? " is" : "s are") moved to a folder beside the library for you to check.") }
        t += L(" Sidecar and other files that are not photos are left in place.")
        return t
    }

    private func failures(_ r: Act.Report) -> some View {
        VStack(alignment: .leading, spacing: D.Space.s) {
            SectionLabel(text: L("Not written — \(r.failed)"))
            Card {
                VStack(alignment: .leading, spacing: 4) {
                    ForEach(Array(r.failures.prefix(20).enumerated()), id: \.offset) { _, f in
                        HStack(alignment: .firstTextBaseline) {
                            Text((f.0 as NSString).lastPathComponent).font(.system(size: 20, weight: .medium))
                            Text(f.1).font(.system(size: 20)).foregroundStyle(.secondary)
                        }
                    }
                    Text(L("Nothing half-written was left behind. Continuing tries these again."))
                        .font(.system(size: 15)).foregroundStyle(.tertiary)
                }
            }
        }
    }
}

/// Every file of a save, before or after: each photo and its name in the clean
/// library, each extra copy left out and the photo it copies (UX G6). Read from the
/// catalog; writes nothing unless the person saves the list as a CSV.
struct PlanSheet: View {
    @EnvironmentObject var engine: Engine
    @Environment(\.dismiss) private var dismiss
    let done: Bool
    @State private var rows: [PlanList.Row]? = nil
    @State private var part: Part = .photos
    enum Part { case photos, leftOut, parked }

    private struct Line: Identifiable { let id: Int; let row: PlanList.Row }

    var body: some View {
        let all = rows ?? []
        let photos = all.filter { $0.kind == .photo || $0.kind == .clip }
        let left = all.filter { $0.kind == .leftOut }
        let parked = all.filter { $0.kind == .parked }
        let shown = part == .photos ? photos : part == .leftOut ? left : parked
        VStack(alignment: .leading, spacing: D.Space.m) {
            Text(done ? L("What this save did") : L("What saving will do"))
                .font(.system(size: 26, weight: .semibold))
            Text(done ? L("Every file now in the clean library, and every extra copy that was left out.")
                      : L("Nothing has been written yet. Each photo, and the name it will have in the clean library; each extra copy, and the photo it is a copy of."))
                .font(.system(size: 16)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if rows == nil {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                Picker("", selection: $part) {
                    // photos as counted everywhere else; a Live Photo's clip is listed, not counted
                    Text(L("Photos  \(photos.filter { $0.kind == .photo }.count)")).tag(Part.photos)
                    Text(L("Extra copies left out  \(left.count)")).tag(Part.leftOut)
                    if !parked.isEmpty { Text(L("Set aside to check  \(parked.count)")).tag(Part.parked) }
                }
                .pickerStyle(.segmented).labelsHidden().fixedSize()
                Table(shown.enumerated().map { Line(id: $0.offset, row: $0.element) }) {
                    TableColumn(L("File")) { l in
                        VStack(alignment: .leading, spacing: 1) {
                            Text((l.row.source as NSString).lastPathComponent)
                            Text((l.row.source as NSString).deletingLastPathComponent)
                                .font(.system(size: 11)).foregroundStyle(.secondary).lineLimit(1).truncationMode(.head)
                        }
                        .help(l.row.source)
                    }
                    TableColumn(part == .leftOut ? L("Copy of (kept)") : part == .parked ? L("Set aside as") : L("In the clean library")) { l in
                        if part == .leftOut {
                            Text((l.row.kept as NSString).lastPathComponent).help(l.row.kept)
                        } else {
                            Text(part == .parked ? (l.row.target as NSString).lastPathComponent : l.row.target)
                                .font(.system(size: 13, design: .monospaced))
                                .foregroundStyle(l.row.kind == .clip ? .secondary : .primary)
                                .help(l.row.kind == .clip ? L("Live Photo clip, beside its still") : l.row.target)
                        }
                    }
                }
                if part == .leftOut, !left.isEmpty {
                    Text(done && engine.lastSave?.mode.move == true
                         ? L("In a move, identical extra copies are removed or sent to the Trash as chosen; look-alikes are set aside unless you chose otherwise.")
                         : L("Extra copies are not copied into the clean library. They stay where they are."))
                        .font(.system(size: 14)).foregroundStyle(.secondary)
                }
            }
            HStack {
                Button(L("Save the list as a spreadsheet (CSV)…")) { engine.saveList(all, done: done) }
                    .disabled(all.isEmpty)
                Spacer()
                Button(L("Done")) { dismiss() }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(24)
        .frame(minWidth: 820, idealWidth: 920, minHeight: 560, idealHeight: 640)
        .task { rows = await engine.planRows(done: done) }
    }
}
