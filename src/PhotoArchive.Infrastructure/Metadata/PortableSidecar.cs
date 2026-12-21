using System.Text;
using System.Xml;
using System.Xml.Linq;
using PhotoArchive.Application.Management;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Metadata;

internal static class PortableSidecar
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Iptc = "http://iptc.org/std/Iptc4xmpExt/2008-02-29/";
    private static readonly XNamespace Photoshop = "http://ns.adobe.com/photoshop/1.0/";
    private static readonly XNamespace Pa = "urn:photoarchive:metadata:1";

    internal static ReviewedDescription SelectFields(ReviewedDescription review, PortableFields fields) => review with
    {
        Title = fields.HasFlag(PortableFields.Title) ? review.Title : null,
        Description = fields.HasFlag(PortableFields.Description) ? review.Description : null,
        Keywords = fields.HasFlag(PortableFields.Keywords) ? review.Keywords : [],
        Rights = fields.HasFlag(PortableFields.Rights) ? review.Rights : null,
        Headline = fields.HasFlag(PortableFields.Headline) ? review.Headline : null,
        Creators = fields.HasFlag(PortableFields.Creators) ? review.Creators : [],
        Credit = fields.HasFlag(PortableFields.Credit) ? review.Credit : null
    };

    public static string Create(ReviewedDescription reviewed, IReadOnlyList<string> people, IReadOnlyList<string> events, IReadOnlyList<string> observedKeywords)
    {
        var description = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", ""),
            new XAttribute(XNamespace.Xmlns + "dc", Dc), new XAttribute(XNamespace.Xmlns + "Iptc4xmpExt", Iptc), new XAttribute(XNamespace.Xmlns + "photoshop", Photoshop), new XAttribute(XNamespace.Xmlns + "pa", Pa), new XElement(Pa + "SchemaVersion", "1"));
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
        if (!string.IsNullOrWhiteSpace(reviewed.Rights)) Add(Language(Dc + "rights", reviewed.Rights));
        if (!string.IsNullOrWhiteSpace(reviewed.Headline)) Add(new XElement(Photoshop + "Headline", reviewed.Headline));
        if (reviewed.Creators is { Length: > 0 }) Add(new XElement(Dc + "creator", new XElement(Rdf + "Seq", reviewed.Creators.Select(name => new XElement(Rdf + "li", name)))));
        if (!string.IsNullOrWhiteSpace(reviewed.Credit)) Add(new XElement(Photoshop + "Credit", reviewed.Credit));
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
        foreach (var (field, value) in new[] { ("rights", reviewed.Rights), ("Headline", reviewed.Headline), ("Credit", reviewed.Credit) })
            if (!string.IsNullOrWhiteSpace(value) && !parsed.Tags.Any(t => t.Tag.Equals(field, StringComparison.OrdinalIgnoreCase) && t.Raw.ValueKind == System.Text.Json.JsonValueKind.String && t.Raw.GetString() == value))
                throw new InvalidDataException("Additional reviewed field round-trip failed.");
        if (reviewed.Creators is { Length: > 0 } && !parsed.Tags.Any(t => t.Tag.Equals("creator", StringComparison.OrdinalIgnoreCase) &&
            t.Raw.ValueKind == System.Text.Json.JsonValueKind.Array && t.Raw.EnumerateArray().Select(v => v.GetString()).SequenceEqual(reviewed.Creators)))
            throw new InvalidDataException("Reviewed creator sequence round-trip failed.");
        return xml;
    }

    public static string Merge(Stream existing, ReviewedDescription reviewed, IReadOnlyList<string> people,
        IReadOnlyList<string> events, IReadOnlyList<string> observedKeywords, PortableFields replacements = PortableFields.None)
    {
        if (existing.Length > XmpReader.InputLimit) throw new InvalidDataException("Existing XMP exceeds qualified limits.");
        using var reader = XmlReader.Create(existing, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = XmpReader.InputLimit, MaxCharactersFromEntities = 0 });
        var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        var graphs = document.Descendants(Rdf + "RDF").ToArray();
        if (graphs.Length != 1 || graphs[0].Elements().Count() != 1 || graphs[0].Elements().First().Name != Rdf + "Description")
            throw new InventoryPolicyException("Existing XMP requires a single unambiguous RDF description for this merge profile.");
        var target = graphs[0].Elements().Single();
        if (target.Attribute(Rdf + "about") is { Value.Length: > 0 }) throw new InventoryPolicyException("External or non-default XMP subjects require separate review.");
        var existingVersion = target.Element(Pa + "SchemaVersion")?.Value;
        if (existingVersion is not null && existingVersion != "1") throw new InventoryPolicyException("Existing PhotoArchive XMP schema is incompatible.");
        var proposed = XDocument.Parse(Create(reviewed, people, events, observedKeywords)).Descendants(Rdf + "Description").Single();
        foreach (var property in proposed.Elements())
        {
            var old = target.Elements(property.Name).ToArray();
            var attribute = target.Attribute(property.Name);
            if (old.Length > 1 || attribute is not null && old.Length > 0) throw new InventoryPolicyException("Existing property encoding is ambiguous for the qualified merge profile.");
            var scalarField = property.Name == Photoshop + "Headline" ? PortableFields.Headline : property.Name == Photoshop + "Credit" ? PortableFields.Credit : PortableFields.None;
            if (attribute is not null)
            {
                if (scalarField == PortableFields.None) throw new InventoryPolicyException("Existing property encoding is ambiguous for the qualified merge profile.");
                if (attribute.Value != property.Value && !replacements.HasFlag(scalarField))
                    throw new InventoryPolicyException($"Existing {scalarField} conflicts. Explicitly approve replacement of that field.");
                attribute.Value = property.Value;
                continue;
            }
            if (old.Length == 0)
            {
                var addition = new XElement(property);
                var prefix = property.Name.Namespace == Dc ? "dc" : property.Name.Namespace == Iptc ? "Iptc4xmpExt" :
                    property.Name.Namespace == Photoshop ? "photoshop" : "pa";
                // Keep the existing subject's namespace context intact while ensuring
                // external XMP readers recognise new properties by their standard prefix.
                if (target.GetNamespaceOfPrefix(prefix) != property.Name.Namespace)
                    addition.SetAttributeValue(XNamespace.Xmlns + prefix, property.Name.NamespaceName);
                target.Add(addition);
                continue;
            }
            var current = old[0];
            if (property.Name == Pa + "SchemaVersion") continue;
            if (property.Element(Rdf + "Alt") is { } alternative)
            {
                var prior = current.Element(Rdf + "Alt");
                if (prior is null || current.Elements().Count() != 1 || current.Attributes().Any(a => !a.IsNamespaceDeclaration) || prior.Attributes().Any(a => !a.IsNamespaceDeclaration) || prior.Elements().Any(e => e.Name != Rdf + "li" || e.HasElements || e.Attribute(XNamespace.Xml + "lang") is null) ||
                    prior.Elements().GroupBy(e => (string?)e.Attribute(XNamespace.Xml + "lang"), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                    throw new InventoryPolicyException("Existing language alternatives need a separate merge review.");
                var replacement = new XElement(alternative.Elements().Single());
                var defaultText = prior.Elements().SingleOrDefault(e => string.Equals((string?)e.Attribute(XNamespace.Xml + "lang"), "x-default", StringComparison.OrdinalIgnoreCase));
                if (defaultText is null) prior.Add(replacement);
                else
                {
                    if (defaultText.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name != XNamespace.Xml + "lang") || defaultText.Nodes().Any(n => n is not XText))
                        throw new InventoryPolicyException("Existing default language value has qualifiers requiring separate review.");
                    defaultText.Value = replacement.Value;
                }
            }
            else if (property.Element(Rdf + "Bag") is { } bag)
            {
                var prior = current.Element(Rdf + "Bag");
                if (prior is null || current.Elements().Count() != 1 || current.Attributes().Any(a => !a.IsNamespaceDeclaration) || prior.Attributes().Any(a => !a.IsNamespaceDeclaration) || prior.Elements().Any(e => e.Name != Rdf + "li")) throw new InventoryPolicyException("Existing XMP list needs a separate merge review.");
                if (property.Name == Pa + "FieldProvenance")
                {
                    foreach (var entry in bag.Elements()) prior.Add(new XElement(entry));
                }
                else
                {
                    if (prior.Elements().Any(e => e.HasElements || e.Attributes().Any(a => !a.IsNamespaceDeclaration))) throw new InventoryPolicyException("Structured existing XMP list needs a separate merge review.");
                    var values = prior.Elements().Select(e => e.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in bag.Elements()) if (values.Add(entry.Value)) prior.Add(new XElement(entry));
                }
            }
            else if (property.Element(Rdf + "Seq") is { } sequence)
            {
                var prior = current.Element(Rdf + "Seq");
                if (prior is null || current.Elements().Count() != 1 || current.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
                    prior.Attributes().Any(a => !a.IsNamespaceDeclaration) || prior.Nodes().Any(n => n is not XElement && (n is not XText text || !string.IsNullOrWhiteSpace(text.Value))) || prior.Elements().Any(e => e.Name != Rdf + "li" || e.HasElements || e.Nodes().Any(n => n is not XText) || e.Attributes().Any(a => !a.IsNamespaceDeclaration)))
                    throw new InventoryPolicyException("Structured existing creator sequence needs separate review.");
                if (!prior.Elements().Select(e => e.Value).SequenceEqual(sequence.Elements().Select(e => e.Value), StringComparer.Ordinal))
                {
                    if (!replacements.HasFlag(PortableFields.Creators)) throw new InventoryPolicyException("Existing creator sequence conflicts. Explicitly approve replacement of that field.");
                    prior.ReplaceNodes(sequence.Elements().Select(e => new XElement(e)));
                }
            }
            else
            {
                if (current.HasElements || current.Nodes().Any(n => n is not XText) || current.Attributes().Any(a => !a.IsNamespaceDeclaration))
                    throw new InventoryPolicyException("An existing structured scalar needs separate review.");
                if (current.Value != property.Value)
                {
                    if (scalarField == PortableFields.None || !replacements.HasFlag(scalarField))
                        throw new InventoryPolicyException(scalarField == PortableFields.None ? "An existing scalar event or schema value conflicts with the proposed publication." : $"Existing {scalarField} conflicts. Explicitly approve replacement of that field.");
                    current.Value = property.Value;
                }
            }
        }
        var xml = document.ToString(SaveOptions.DisableFormatting);
        var bytes = Encoding.UTF8.GetBytes(xml);
        if (bytes.Length > XmpReader.InputLimit) throw new InvalidDataException("Merged XMP exceeds qualified reader limits.");
        using var verify = new MemoryStream(bytes); var decoded = XmpReader.Read(verify);
        if (decoded.Failed || decoded.Issue is not null) throw new InvalidDataException("Merged XMP round-trip failed.");
        return xml;
    }
}
