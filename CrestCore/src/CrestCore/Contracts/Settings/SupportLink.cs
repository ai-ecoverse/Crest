namespace CrestCore.Contracts;

/// A community or support page outside Crest that About links to, as the Mac's
/// `BrowserAboutLinks` names them, each carrying its address so no interface
/// keeps a copy of its own. A link travels as its index in `All`, so `All` is
/// append-only.
public sealed class SupportLink {
    #region Static Variables

    /// SLICC's site, where every community and support link goes.
    private const string SliccSite = "https://www.sliccy.com";

    /// Where people share feedback: SLICC's site, which this fork's browser
    /// is built for.
    public static readonly SupportLink Feedback = new(name: "feedback", url: SliccSite);

    /// Where people report problems: SLICC's site.
    public static readonly SupportLink Issues = new(name: "issues", url: SliccSite);

    /// Where the plans for SLICC are: SLICC's site.
    public static readonly SupportLink Roadmap = new(name: "roadmap", url: SliccSite);

    public static IReadOnlyList<SupportLink> All { get; } = [Feedback, Issues, Roadmap];

    #endregion

    #region Variables

    public string Name { get; }

    /// The page's address.
    public string Url { get; }

    #endregion

    #region Constructors

    private SupportLink(string name, string url) {
        Name = name;
        Url = url;
    }

    #endregion

    #region Actions - Lookup

    public static SupportLink? Named(string? name) => All.FirstOrDefault(link => link.Name == name);

    #endregion
}
