import AppKit

/// Switching language from the menu: the app side of `Lang`.
extension Lang {
    /// Ask, remember the choice, and start PhotoMerge again in it. The new copy is
    /// opened only once this one has quit, so the two never share the catalog.
    @MainActor static func switchTo(_ c: Choice, busy: Bool) {
        guard changes(c) else { set(c); return }
        let a = NSAlert()
        // in both languages: the person may not read the one on screen
        a.messageText = "Restart PhotoMerge to change the language?\n重新启动 PhotoMerge 以切换语言？"
        a.informativeText = busy
            ? L("PhotoMerge is working. Stop it first, or wait until it finishes.")
            : L("Nothing is lost: your choices are kept in the catalog.")
        if busy { a.addButton(withTitle: L("OK")); a.runModal(); return }
        a.addButton(withTitle: L("Restart")); a.addButton(withTitle: L("Cancel"))
        guard a.runModal() == .alertFirstButtonReturn else { return }
        set(c)
        UserDefaults.standard.synchronize()
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/sh")
        p.arguments = ["-c", "while kill -0 \(getpid()) 2>/dev/null; do sleep 0.2; done; /usr/bin/open \"$0\"",
                       Bundle.main.bundlePath]
        try? p.run()
        NSApp.terminate(nil)
    }
}
