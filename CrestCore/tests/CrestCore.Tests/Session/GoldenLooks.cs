using System.Text.Json.Nodes;

using CrestCore.Contracts;

namespace CrestCore.Tests.Session;

/// The looks the Space paint goldens are worked out for: every house as it ships, then each
/// variant the fixture's recipe describes applied to every house. A variant names only what it changes;
/// a gradient's kind is picked by the house's index from the kinds it lists, and a kind of null runs
/// along a line, as a branding keeps it. The colour-goldens generator compiles this file too and gives
/// the Mac's Swift the looks it builds, so the Mac and the core work from the same looks.
internal sealed class GoldenLooks {
    #region Variables

    /// The houses the goldens are worked out for: every house but the Ice
    /// Cream Parlor, the fork's own, which isn't in the Mac's goldens.
    internal static IReadOnlyList<SpaceHouse> Houses { get; } = [.. SpaceHouse.All.Where(house => house != SpaceHouse.Parlor)];

    /// Each look with the house and variant it was built from, houses within variants.
    internal IReadOnlyList<(string Name, SpaceBranding Look)> Looks { get; }

    #endregion

    #region Constructors

    internal GoldenLooks(JsonNode recipe) {
        ArgumentNullException.ThrowIfNull(recipe);
        var variants = recipe["looks"]!["variants"]!.AsArray();
        Looks = [.. variants.SelectMany(variant => GoldenLooks.Houses.Select((house, index) =>
            ($"{house.Name}, {variant!["name"]!.GetValue<string>()}", Applying(variant!, house.Look, index))))];
    }

    #endregion

    #region Actions - Building

    /// `look` with what `variant` changes, for the house at `house`.
    private static SpaceBranding Applying(JsonNode variant, SpaceBranding look, int house) {
        if (variant["colorCount"] is { } count) {
            int kept = count.GetValue<int>();
            var slots = look.ColorGradients?.Slots.Take(kept).ToList() ?? [];
            look = look with {
                Colors = new([.. look.Colors.Colors.Take(kept)]),
                ColorGradients = slots.All(IsPlain) ? null : new(slots)
            };
        }
        if (variant["themeMode"] is { } theme) look = look with { ThemeMode = SpaceThemeMode.Named(theme.GetValue<string>())! };
        if (variant["bannerPattern"] is { } pattern)
            look = look with { BannerPattern = SpaceBannerPattern.Named(pattern.GetValue<string>())! };
        if (variant["gradientKinds"] is { } kinds) look = look with { GradientKind = Kind(kinds, house) };
        if (variant["gradientAngle"] is { } angle) look = look with { GradientAngle = angle.GetValue<double>() };
        if (variant["bannerStrength"] is { } strength) look = look with { BannerStrength = strength.GetValue<double>() };
        if (variant["readabilityFade"] is { } fade) look = look with { ReadabilityFade = fade.GetValue<double>() };
        if (variant["textColorMode"] is { } mode) look = look with { TextColorMode = SpaceTextColorMode.Named(mode.GetValue<string>())! };
        if (variant["colorGradients"] is { } gradients) look = look with { ColorGradients = Gradients(gradients, house) };
        if (variant["symbolColor"] is { } symbol) {
            look = look with { SymbolColor = Color(symbol), SymbolGradient = Gradient(variant["symbolGradient"], house) };
        }
        if (variant["iconStyle"] is { } iconStyle)
            look = look with { IconStyle = SpaceIconStyle.Named(iconStyle.GetValue<string>())! };
        if (variant["startingPresetIds"] is { } presets) {
            var listed = presets.AsArray();
            look = look with { Crest = look.Crest with { StartingPresetId = listed[house % listed.Count]?.GetValue<string>() } };
        }
        if (variant["backplates"] is { } backplates) {
            var listed = backplates.AsArray();
            look = look with { Crest = look.Crest with { Backplate = CrestBackplate.Named(listed[house % listed.Count]!.GetValue<string>())! } };
        }
        if (variant["fieldDivisions"] is { } divisions) {
            var listed = divisions.AsArray();
            look = look with {
                Crest = look.Crest with { FieldDivision = CrestFieldDivision.Named(listed[house % listed.Count]!.GetValue<string>())! }
            };
        }
        if (variant["ordinaries"] is { } ordinaries) {
            var listed = ordinaries.AsArray();
            look = look with { Crest = look.Crest with { Ordinary = CrestOrdinary.Named(listed[house % listed.Count]!.GetValue<string>())! } };
        }
        if (variant["trims"] is { } trims) {
            var listed = trims.AsArray();
            look = look with { Crest = look.Crest with { Trim = CrestTrim.Named(listed[house % listed.Count]!.GetValue<string>())! } };
        }
        if (variant["edgeWidths"] is { } edgeWidths) {
            var listed = edgeWidths.AsArray();
            look = look with { Crest = look.Crest with { EdgeWidth = listed[house % listed.Count]!.GetValue<double>() } };
        }
        if (variant["showsOutlines"] is { } outlines) {
            var listed = outlines.AsArray();
            look = look with { Crest = look.Crest with { ShowsOutline = listed[house % listed.Count]!.GetValue<bool>() } };
        }
        if (variant["chargeKinds"] is { } charges) {
            var listed = charges.AsArray();
            var kind = listed[house % listed.Count] is { } name ? CrestChargeKind.Named(name.GetValue<string>()) : null;
            look = look with { Crest = look.Crest with { Charge = kind is null ? null : new CrestCharge(kind) } };
        }
        if (variant["finishes"] is { } finishes) {
            var listed = finishes.AsArray();
            look = look with { Crest = look.Crest with { Finish = CrestFinish.Named(listed[house % listed.Count]!.GetValue<string>())! } };
        }
        if (variant["depths"] is { } depths) {
            var listed = depths.AsArray();
            look = look with { Crest = look.Crest with { Depth = CrestDepth.Named(listed[house % listed.Count]!.GetValue<string>())! } };
        }
        if (variant["crestPalette"] is { } palette) {
            int[] layers = [.. variant["crestLayers"]!.AsArray().Select(layer => layer!.GetValue<int>())];
            look = look with {
                Crest = look.Crest with {
                    Palette = new([.. palette.AsArray().Select(color => Color(color!))]),
                    PaletteGradients = Gradients(variant["crestPaletteGradients"]!, house),
                    BackplateColorIndex = layers[0],
                    SecondaryFieldColorIndex = layers[1],
                    OrdinaryColorIndex = layers[2],
                    TrimColorIndex = layers[3],
                    SymbolColorIndex = layers[4],
                    EdgeColorIndex = layers[5]
                }
            };
        }
        return look;
    }

    /// The gradients `slots` lists, a null slot plain, or null when every slot is.
    private static PaletteGradients? Gradients(JsonNode slots, int house) {
        var gradients = slots.AsArray().Select(slot => Gradient(slot, house) ?? new BrandGradient(new([]), Kind: null, Angle: 0)).ToList();
        return gradients.All(IsPlain) ? null : new(gradients);
    }

    private static BrandGradient? Gradient(JsonNode? gradient, int house) => gradient is null
        ? null
        : new(new([.. gradient["colors"]!.AsArray().Select(color => Color(color!))]), Kind(gradient["kinds"]!, house),
            gradient["angle"]!.GetValue<double>());

    /// The kind `kinds` lists for the house at `house`, by its index round the list.
    private static SpaceGradientKind? Kind(JsonNode kinds, int house) {
        var listed = kinds.AsArray();
        return listed[house % listed.Count] is { } name ? SpaceGradientKind.Named(name.GetValue<string>()) : null;
    }

    /// Whether `gradient` runs on into no color. The generator builds the looks with the core's public
    /// surface alone, so this spells out what the core's own rule says.
    private static bool IsPlain(BrandGradient gradient) => gradient.Colors.Colors.Count == 0;

    private static BrandColor Color(JsonNode color) {
        var channels = color.AsArray();
        return new(channels[0]!.GetValue<double>(), channels[1]!.GetValue<double>(), channels[2]!.GetValue<double>());
    }

    #endregion
}
