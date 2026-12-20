using System.Text;
using System.Xml.Linq;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Metadata;

internal static class PortableSidecar
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Iptc = "http://iptc.org/std/Iptc4xmpExt/2008-02-29/";
    private static readonly XNamespace Pa = "urn:photoarchive:metadata:1";

    public static string Create(ReviewedDescription reviewed, IReadOnlyList<string> people, IReadOnlyList<string> events, IReadOnlyList<string> observedKeywords)
    {
        var description = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", ""),
            new XAttribute(XNamespace.Xmlns + "dc", Dc), new XAttribute(XNamespace.Xmlns + "Iptc4xmpExt", Iptc), new XAttribute(XNamespace.Xmlns + "pa", Pa), new XElement(Pa + "SchemaVersion", "1"));
        var provenance = new XElement(Rdf + "Bag");
        void Add(XElement property)
        {
            description.Add(property);
            provenance.Add(new XElement(Rdf + "li", new XAttribute(Rdf + "parseType", "Resource"), new XElement(Pa + "Field", property.Name.ToString()), new XElement(Pa + "Verification", "confirmed"), new XElement(Pa + "Origin", "human review")));
        }
        XElement Language(XName tag, string value) => new(tag, new XElement(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", "x-default"), value)));
        XElement List(XName tag, IEnumerable<string> values) => new(tag, new XElement(Rdf + "Bag", values.Select(v => new XElement(Rdf + "li", v))));
        if (!string.IsNullOrWhiteSpace(reviewed.Title)) Add(Language(Dc + "title", reviewed.Title));
        if (!string.IsNullOrWhiteSpace(reviewed.Description)) Add(Language(Dc + "description", reviewed.Description));
        if (reviewed.Keywords.Length > 0)
        {
            description.Add(List(Dc + "subject", observedKeywords.Concat(reviewed.Keywords).Distinct(StringComparer.OrdinalIgnoreCase)));
            foreach (var term in reviewed.Keywords.Distinct(StringComparer.OrdinalIgnoreCase))
                provenance.Add(new XElement(Rdf + "li", new XAttribute(Rdf + "parseType", "Resource"), new XElement(Pa + "Field", "keyword"), new XElement(Pa + "Member", term), new XElement(Pa + "Verification", "confirmed"), new XElement(Pa + "Origin", "human review")));
        }
        if (people.Count > 0) Add(List(Iptc + "PersonInImage", people));
        if (events.Count == 1) Add(new XElement(Iptc + "Event", events[0]));
        if (events.Count > 1) Add(List(Pa + "Events", events));
        description.Add(new XElement(Pa + "FieldProvenance", provenance));
        XNamespace xmp = "adobe:ns:meta/";
        var document = new XDocument(new XElement(xmp + "xmpmeta", new XAttribute(XNamespace.Xmlns + "x", xmp), new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf), description)));
        var xml = document.ToString(SaveOptions.DisableFormatting);
        var bytes = Encoding.UTF8.GetBytes(xml);
        if (bytes.Length > XmpReader.InputLimit) throw new InvalidDataException("Sidecar exceeds qualified reader limits.");
        using var stream = new MemoryStream(bytes); var parsed = XmpReader.Read(stream);
        if (parsed.Failed || parsed.Issue is not null || parsed.Tags.Count == 0) throw new InvalidDataException("Sidecar round-trip failed.");
        if (!string.IsNullOrEmpty(reviewed.Title) && !parsed.Tags.Any(t => t.Tag.Equals("title", StringComparison.OrdinalIgnoreCase) && t.Raw.GetString() == reviewed.Title) ||
            !string.IsNullOrEmpty(reviewed.Description) && !parsed.Tags.Any(t => t.Tag.Equals("description", StringComparison.OrdinalIgnoreCase) && t.Raw.GetString() == reviewed.Description))
            throw new InvalidDataException("Sidecar language alternative round-trip failed.");
        return xml;
    }
}
