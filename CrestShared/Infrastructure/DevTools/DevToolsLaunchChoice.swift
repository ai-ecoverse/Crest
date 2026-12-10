import Foundation

/// Whether the DevTools port opens as Crest launches. It does until the person
/// turns it off, and Crest remembers each time they turn it off or on.
struct DevToolsLaunchChoice {
    // MARK: - Static Variables

    private static let key = "devTools.isOn"

    // MARK: - Variables

    private let defaults: UserDefaults

    /// Whether the port opens at launch: it does unless the person last
    /// turned it off.
    var opensAtLaunch: Bool { defaults.object(forKey: Self.key) as? Bool ?? true }

    // MARK: - Initializers

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
    }

    // MARK: - Mutators

    /// Remembers that the person turned the port on or off.
    func remember(_ isOn: Bool) {
        defaults.set(isOn, forKey: Self.key)
    }
}
