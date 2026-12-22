using System.IO.Compression;
using System.Xml.Linq;

namespace DocsRagMcp.Ingestion;

public static partial class DocumentReader
{
    private static IReadOnlyList<DocumentPart> ReadEpub(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        XNamespace container = "urn:oasis:names:tc:opendocument:xmlns:container";
        XNamespace opf = "http://www.idpf.org/2007/opf";
        var rootfile = LoadPart(zip, "META-INF/container.xml")?.Root?
            .Element(container + "rootfiles")?.Elements(container + "rootfile").FirstOrDefault();
        var packagePath = (string?)rootfile?.Attribute("full-path")
            ?? throw new InvalidDataException("The EPUB container has no package path.");
        var package = LoadPart(zip, packagePath)?.Root
            ?? throw new InvalidDataException($"The EPUB package {packagePath} is missing.");
        var manifest = package.Element(opf + "manifest")
            ?? throw new InvalidDataException("The EPUB package has no manifest.");
        var spine = package.Element(opf + "spine")
            ?? throw new InvalidDataException("The EPUB package has no spine.");

        var chapters = manifest.Elements(opf + "item")
            .Where(item => (string?)item.Attribute("media-type") == "application/xhtml+xml"
                && item.Attribute("id") != null && item.Attribute("href") != null)
            .ToDictionary(item => item.Attribute("id")!.Value, item => item.Attribute("href")!.Value);
        // Resolve manifest URLs relative to the package, reading only entries inside this archive.
        var packageUri = new Uri("https://epub.invalid/" + string.Join("/", packagePath.Split('/').Select(Uri.EscapeDataString)));
        var toc = ReadEpub3Toc(zip, manifest, packageUri) ?? ReadEpub2Toc(zip, manifest, spine, packageUri);
        var parts = new List<DocumentPart>();
        long remainingBytes = MaxArchivePartBytes;
        foreach (var item in spine.Elements(opf + "itemref"))
        {
            if ((string?)item.Attribute("idref") is not { } id || !chapters.TryGetValue(id, out var href))
            {
                continue;
            }

            if (ResolveEpubUri(packageUri, href) is not { } uri)
            {
                continue;
            }

            var path = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
            var entry = zip.GetEntry(path) ?? throw new InvalidDataException($"The EPUB chapter {path} is missing.");
            if (entry.Length > remainingBytes)
            {
                throw new InvalidDataException("The EPUB chapters are too large once decompressed.");
            }

            remainingBytes -= entry.Length;
            using var reader = new StreamReader(entry.Open());
            parts.AddRange(SplitHtml(reader.ReadToEnd(), toc.GetValueOrDefault(path)));
        }

        return parts;
    }

    // The EPUB 3 table of contents: the manifest item marked properties="nav", whose toc nav links
    // name each chapter. Chapter paths are resolved like the spine's and stripped of any fragment.
    private static Dictionary<string, string>? ReadEpub3Toc(ZipArchive zip, XElement manifest, Uri packageUri)
    {
        var toc = new Dictionary<string, string>(StringComparer.Ordinal);
        var opf = manifest.Name.Namespace;
        var navHref = manifest.Elements(opf + "item")
            .Where(item => ((string?)item.Attribute("properties"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("nav") == true)
            .Select(item => (string?)item.Attribute("href"))
            .FirstOrDefault(href => href is not null);
        if (ResolveEpubUri(packageUri, navHref) is not { } navUri)
        {
            return null;
        }

        var navPath = Uri.UnescapeDataString(navUri.AbsolutePath[1..]);
        var nav = LoadPart(zip, navPath);
        if (nav?.Root is null)
        {
            return null;
        }

        XNamespace xhtml = "http://www.w3.org/1999/xhtml";
        XNamespace epub = "http://www.idpf.org/2007/ops";
        var tocNav = nav.Root.Descendants(xhtml + "nav").FirstOrDefault(navElement =>
            ((string?)navElement.Attribute(epub + "type"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("toc") == true);
        if (tocNav is null)
        {
            return null;
        }

        foreach (var link in tocNav.Descendants(xhtml + "a"))
        {
            AddEpubTocLink(toc, navUri, (string?)link.Attribute("href"), link.Value);
        }

        return toc;
    }

    // EPUB 2 uses an NCX document, identified by the spine's toc attribute or by its media type.
    private static Dictionary<string, string> ReadEpub2Toc(ZipArchive zip, XElement manifest, XElement spine, Uri packageUri)
    {
        var toc = new Dictionary<string, string>(StringComparer.Ordinal);
        var opf = manifest.Name.Namespace;
        var tocId = (string?)spine.Attribute("toc");
        var ncxHref = manifest.Elements(opf + "item")
            .Where(item => (string?)item.Attribute("media-type") == "application/x-dtbncx+xml"
                && (tocId is null || (string?)item.Attribute("id") == tocId))
            .Select(item => (string?)item.Attribute("href"))
            .FirstOrDefault(href => href is not null);
        if (ResolveEpubUri(packageUri, ncxHref) is not { } ncxUri)
        {
            return toc;
        }

        var ncxPath = Uri.UnescapeDataString(ncxUri.AbsolutePath[1..]);
        XNamespace ncx = "http://www.daisy.org/z3986/2005/ncx/";
        var navMap = LoadPart(zip, ncxPath)?.Root?.Element(ncx + "navMap");
        if (navMap is null)
        {
            return toc;
        }

        foreach (var point in navMap.Descendants(ncx + "navPoint"))
        {
            AddEpubTocLink(toc, ncxUri, (string?)point.Element(ncx + "content")?.Attribute("src"),
                point.Element(ncx + "navLabel")?.Element(ncx + "text")?.Value);
        }

        return toc;
    }

    private static Uri? ResolveEpubUri(Uri baseUri, string? href)
    {
        return href is not null && Uri.TryCreate(baseUri, href, out var uri)
            && uri.Scheme == baseUri.Scheme && uri.Authority == baseUri.Authority ? uri : null;
    }

    private static void AddEpubTocLink(Dictionary<string, string> toc, Uri baseUri, string? href, string? label)
    {
        var name = label?.Trim();
        if (string.IsNullOrEmpty(name) || ResolveEpubUri(baseUri, href) is not { } uri)
        {
            return;
        }

        // Several links can point into one chapter: the first name stays.
        toc.TryAdd(Uri.UnescapeDataString(uri.AbsolutePath[1..]), name);
    }
}
