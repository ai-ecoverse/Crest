#if SLICCY
    import SwiftUI

    /// Sliccy Browser's house colors, which stand in for Crest's in a build
    /// made with `Fork/Sliccy/Sliccy.xcconfig`. The names are Crest's, so the
    /// design system reads them unchanged; the values come from SLICC's
    /// website and its cone: the website's near-blacks and warm off-white for
    /// grounds and text, SLICC red for anything a person can press or select,
    /// and the flavors, mint, strawberry, blueberry and mango, for setup's
    /// steps, gradients and marketing, never for actions.
    enum CrestBrandPalette {
        /// The website's dark containers, which setup's paper and the mark's
        /// tile lie on, and the text on light grounds.
        static let inkComponents = CrestColorComponents(red: 26, green: 26, blue: 26)
        /// Something raised on ink.
        static let slateComponents = CrestColorComponents(red: 46, green: 46, blue: 46)
        /// A raised card or panel on cinder.
        static let charcoalComponents = CrestColorComponents(red: 36, green: 36, blue: 36)
        /// The website's page, which a dark page lies on.
        static let cinderComponents = CrestColorComponents(red: 12, green: 12, blue: 12)
        /// The website's light ground.
        static let creamComponents = CrestColorComponents(red: 250, green: 249, blue: 247)
        static let paperComponents = CrestColorComponents(red: 255, green: 255, blue: 255)
        /// The light ground a room of color softens toward; slate is its dark.
        static let parchmentComponents = CrestColorComponents(red: 242, green: 239, blue: 234)
        /// The hairline round a card on cream.
        static let hairlineComponents = CrestColorComponents(red: 228, green: 224, blue: 217)
        /// SLICC red, the website's action color. It keeps Crest's name so
        /// every surface that leads with the accent takes it.
        static let crestBlueComponents = CrestColorComponents(red: 224, green: 36, blue: 79)
        /// Mango, the website's highlight orange.
        static let butterComponents = CrestColorComponents(red: 255, green: 154, blue: 0)
        /// Strawberry, the cone's scoop.
        static let coralComponents = CrestColorComponents(red: 242, green: 138, blue: 170)
        /// Mint, the website's code green.
        static let skyComponents = CrestColorComponents(red: 51, green: 230, blue: 160)
        /// Blueberry.
        static let sageComponents = CrestColorComponents(red: 183, green: 164, blue: 255)
        /// The deep mango of small caps labels on cream (5.3:1).
        static let goldComponents = CrestColorComponents(red: 163, green: 82, blue: 0)
        /// The black the mark casts its shadow in.
        static let markShadowComponents = CrestColorComponents(red: 0, green: 0, blue: 0)

        static let ink = inkComponents.color
        static let cinder = cinderComponents.color
        static let paper = paperComponents.color
        static let crestBlue = crestBlueComponents.color
        static let butter = butterComponents.color
        static let coral = coralComponents.color
        static let sky = skyComponents.color
        static let sage = sageComponents.color
        static let markShadow = markShadowComponents.color
    }
#endif
