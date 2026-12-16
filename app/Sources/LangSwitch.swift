import AppKit
import SwiftUI

/// Switching language from the menu: the app side of `Lang`.
extension Lang {
    /// Switch at once, whatever is under way: nothing restarts, work in progress
    /// carries on, and every view keeps its state — the group selected, a form half
    /// filled in. Views that watch the engine redraw when it announces a change;
    /// the few that do not depend on `languageTick`.
    @MainActor static func switchTo(_ c: Choice, engine: Engine) {
        if set(c) { LanguageWatch.shared.tick += 1; HelpController.shared.retitle() }
        engine.objectWillChange.send()   // the menu's tick moves either way
    }
}

/// Moves when the language changes.
@MainActor final class LanguageWatch: ObservableObject {
    static let shared = LanguageWatch()
    @Published var tick = 0
}

private struct LanguageTickKey: EnvironmentKey { static let defaultValue = 0 }
extension EnvironmentValues {
    /// A view that shows text but does not watch the engine declares this, so that
    /// a language switch redraws it.
    var languageTick: Int {
        get { self[LanguageTickKey.self] }
        set { self[LanguageTickKey.self] = newValue }
    }
}

/// Hands the language tick to everything below it.
struct LanguageScope<Content: View>: View {
    @ObservedObject private var watch = LanguageWatch.shared
    let content: Content
    init(@ViewBuilder _ content: () -> Content) { self.content = content() }
    var body: some View { content.environment(\.languageTick, watch.tick) }
}
