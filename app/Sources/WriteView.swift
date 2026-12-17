import SwiftUI
import AppKit

/// Write a clean, merged copy: one file per photograph, dated and placed, in a
/// folder you choose. The summary is computed before anything is written, so the
/// consequences are visible first (PLAN §3: understand, then act).
struct WriteView: View {
    @EnvironmentObject var engine: Engine
    @State private var confirmUndo = false
    @State private var confirmMove = false

    var body: some View {
        // After a complete move there is nothing left to analyse, but there is a library:
        // Undo and Show in Finder must still be reachable (review 3, 10).
        if engine.stats.assets == 0 && engine.writtenCount == 0 && engine.actReport == nil {
            EmptyState(icon: "square.and.arrow.down.on.square", title: L("Nothing to write yet"),
                       message: L("Analyse a folder first. The merged copy is built from what the analysis found."))
        } else {
            ScrollView {
                VStack(alignment: .leading, spacing: D.Space.l) {
                    intro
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
            .onAppear { engine.loadAct() }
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
                    row(m.move && m.removal == .delete, L("Move — remove each original once its copy is checked"),
                        L("Uses the least space: the space in use stays about level, and ends lower by the extra copies. Removed originals do not go to the Trash and cannot be brought back.")) { set(true, .delete) }
                    row(m.move && m.removal == .trash, L("Move — send originals to the Trash"),
                        L("You can put them back. The Trash keeps their space until you empty it, so this needs about as much free space as a copy.")) { set(true, .trash) }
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
                        Text(L("Needs about \(byteString(engine.actSpace.need)) free here; \(byteString(engine.actSpace.free)) is free."))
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
                        line("clock.badge.questionmark", L("\(s.inUTC) are named in UTC (…Z) — their instant is exact, their zone unknown"),
                             show: s.inUTC > 0)
                        line("checkmark.seal", L("every date field is written, so no reader finds a stale one"), show: true)
                    }
                    if !s.sample.isEmpty {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(L("First files, as they will be named")).font(.system(size: 15).weight(.medium)).foregroundStyle(.secondary)
                            ForEach(s.sample, id: \.self) {
                                Text($0).font(.system(size: 20, design: .monospaced)).foregroundStyle(.secondary)
                            }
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

            if let r = engine.outputRoot, engine.writtenCount > 0 {
                Button(L("Show in Finder")) { NSWorkspace.shared.open(URL(fileURLWithPath: r)) }
                Spacer()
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
