import SwiftUI

/// Tidy in place: the extra copies to the Trash, restorable.
struct TidyView: View {
    @EnvironmentObject var engine: Engine
    @State private var confirm = false

    var body: some View {
        let p = engine.tidyPlan
        Card {
            VStack(alignment: .leading, spacing: D.Space.m) {
                if p.candidates.isEmpty && p.inPhotosLibrary == 0 && p.richer == 0 {
                    Label(engine.tidied > 0 ? L("No extra copies are left to move.") : L("There are no extra copies to move."),
                          systemImage: "checkmark.circle.fill").foregroundStyle(D.keep)
                } else if !p.candidates.isEmpty {
                    Text(L("\(p.candidates.count) extra cop\(p.candidates.count == 1 ? "y" : "ies") · \(byteString(p.bytes))"))
                        .font(.system(size: 26, weight: .semibold))
                    Text(L("Each goes to the Trash only if the copy being kept is still there and unchanged — the last copy of a photo is never moved. You can put them back from here, with ⌘Z, or from the Trash itself."))
                        .font(.system(size: 18)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    Button { confirm = true } label: {
                        Label(L("Move \(p.candidates.count) to the Trash…"), systemImage: "trash")
                    }
                    .buttonStyle(.bigProminent).controlSize(.extraLarge)
                    .disabled(engine.progress.running)
                    .confirmationDialog(L("Move \(p.candidates.count) extra cop\(p.candidates.count == 1 ? "y" : "ies") to the Trash?"),
                                        isPresented: $confirm, titleVisibility: .visible) {
                        Button(L("Move to the Trash")) { engine.tidy() }
                        Button(L("Cancel"), role: .cancel) {}
                    } message: {
                        Text(L("\(byteString(p.bytes)) in \(p.candidates.count) file\(p.candidates.count == 1 ? "" : "s"). The copy being kept of each stays where it is. You can put them back from here until the Trash is emptied."))
                    }
                }
                if p.inPhotosLibrary > 0 {
                    Label {
                        Text(L("\(p.inPhotosLibrary) extra cop\(p.inPhotosLibrary == 1 ? "y is" : "ies are") inside your Photos library and cannot be tidied from here — moving files out of a Photos library damages it. Delete them in Photos, or save a clean library instead."))
                            .fixedSize(horizontal: false, vertical: true)
                    } icon: { Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(D.attention) }
                    .font(.system(size: 18))
                }
                if p.richer > 0 {
                    Label {
                        Text(L("\(p.richer) extra cop\(p.richer == 1 ? "y holds" : "ies hold") a date, a place or a camera name that the copy being kept does not, so \(p.richer == 1 ? "it stays" : "they stay") where \(p.richer == 1 ? "it is" : "they are"). Choose that copy as the one to keep, or save a clean library, which writes the date and place into the kept copy."))
                            .fixedSize(horizontal: false, vertical: true)
                    } icon: { Image(systemName: "info.circle.fill").foregroundStyle(D.attention) }
                    .font(.system(size: 18))
                }
                if engine.tidied > 0 {
                    Divider()
                    HStack {
                        Text(L("\(engine.tidied) file\(engine.tidied == 1 ? "" : "s") put in the Trash by PhotoMerge — extra copies, and originals of a move")).font(.system(size: 18)).foregroundStyle(.secondary)
                        Spacer()
                        Button(L("Put them all back")) { engine.putBack() }.disabled(engine.progress.running)
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}
