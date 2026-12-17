#if SLICCY
    /// Sliccy Browser's name where the app names itself, in About, print jobs
    /// and sign-in prompts, in a build made with `Fork/Sliccy/Sliccy.xcconfig`.
    /// Everything that finds the app's data keeps Crest's names, so the
    /// folders, keychain entries and logs stay where Crest keeps them.
    enum ProductIdentity {
        static let name = "Sliccy Browser"
        static let bundleIdentifier = "com.pauldavis.crest"
        static let serviceNamespace = bundleIdentifier
        static let storageDirectoryName = "Crest"
    }
#endif
