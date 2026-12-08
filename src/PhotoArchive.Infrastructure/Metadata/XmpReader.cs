using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using PhotoArchive.Application.Metadata;

namespace PhotoArchive.Infrastructure.Metadata;

public static class XmpReader
{
    public const int InputLimit = 1024 * 1024;
    private const int MaximumDepth = 24;
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    public static ProviderRead Read(Stream stream)
    {
        try
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = InputLimit, MaxCharactersFromEntities = 0
            });
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (document.Descendants().Any(element => element.Ancestors().Take(MaximumDepth).Count() == MaximumDepth))
            {
                return new ProviderRead([], "CompanionStructureLimit");
            }
            var tags = new List<MetadataTag>();
            var descriptions = document.Descendants(Rdf + "RDF").SelectMany(graph => graph.Elements(Rdf + "Description"));
            foreach (var description in descriptions)
            {
                foreach (var attribute in description.Attributes().Where(item =>
                             !item.IsNamespaceDeclaration && item.Name.Namespace != Rdf && item.Name.Namespace != XNamespace.Xml))
                {
                    tags.Add(Tag(attribute.Name, Prefix(description, attribute.Name), null, attribute.Value, null));
                }
                foreach (var property in description.Elements())
                {
                    var prefix = Prefix(property, property.Name);
                    var representation = property.ToString(SaveOptions.DisableFormatting);
                    if (property.Element(Rdf + "Alt") is { } alternatives)
                    {
                        foreach (var item in alternatives.Elements(Rdf + "li"))
                        {
                            tags.Add(Tag(property.Name, prefix, (string?)item.Attribute(XNamespace.Xml + "lang"),
                                Structured(item, 0), null));
                        }
                    }
                    else
                    {
                        tags.Add(Tag(property.Name, prefix, (string?)property.Attribute(XNamespace.Xml + "lang"),
                            Structured(property, 0), representation.Length <= 16_384 ? representation : null));
                    }
                    if (tags.Count > 4096)
                    {
                        return new ProviderRead(tags.Take(4096).ToArray(), "CompanionTagLimit");
                    }
                }
            }
            return new ProviderRead(tags, descriptions.Any() ? null : "UnsupportedXmpStructure");
        }
        catch (XmlException)
        {
            return new ProviderRead([], "MalformedOrUnsafeXmp");
        }
        catch (InvalidDataException)
        {
            return new ProviderRead([], "CompanionStructureLimit");
        }
    }

    private static MetadataTag Tag(XName name, string prefix, string? language, object value, string? representation) =>
        new("xmp", "XMP-" + prefix, name.NamespaceName, name.LocalName == "Regions" && prefix == "mwg-rs" ? "RegionInfo" :
            name.LocalName, name.ToString(), language, JsonSerializer.SerializeToElement(value), representation);

    private static string Prefix(XElement element, XName name) =>
        name.NamespaceName switch
        {
            "http://purl.org/dc/elements/1.1/" => "dc",
            "http://www.metadataworkinggroup.com/schemas/regions/" => "mwg-rs",
            "http://ns.adobe.com/exif/1.0/" => "exif",
            "http://cipa.jp/exif/1.0/" => "exifEX",
            "http://ns.adobe.com/tiff/1.0/" => "tiff",
            "http://ns.adobe.com/xap/1.0/" => "xmp",
            "http://ns.adobe.com/xap/1.0/rights/" => "xmpRights",
            "http://ns.adobe.com/photoshop/1.0/" => "photoshop",
            "http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/" => "iptcCore",
            "http://iptc.org/std/Iptc4xmpExt/2008-02-29/" => "iptcExt",
            _ => "unknown-" + (element.GetPrefixOfNamespace(name.Namespace) ?? "")
        };

    private static object Structured(XElement element, int depth)
    {
        if (depth >= MaximumDepth)
        {
            throw new InvalidDataException("XMP nesting limit.");
        }
        var child = element.Elements().SingleOrDefaultIfOne();
        if (child is not null && (child.Name == Rdf + "Bag" || child.Name == Rdf + "Seq" || child.Name == Rdf + "Alt"))
        {
            return child.Elements(Rdf + "li").Select(item => Structured(item, depth + 1)).ToArray();
        }
        if (child?.Name == Rdf + "Description")
        {
            return Structured(child, depth + 1);
        }
        if (element.Attribute(Rdf + "resource") is { } resource)
        {
            return resource.Value;
        }
        var members = element.Attributes().Where(item => !item.IsNamespaceDeclaration &&
                item.Name.Namespace != Rdf && item.Name.Namespace != XNamespace.Xml)
            .Select(item => (item.Name.LocalName, Value: (object)item.Value))
            .Concat(element.Elements().Select(item => (item.Name.LocalName, Value: Structured(item, depth + 1))))
            .GroupBy(item => item.LocalName).ToDictionary(group => group.Key,
                group => group.Count() == 1 ? group.First().Value : group.Select(item => item.Value).ToArray());
        return members.Count > 0 ? members : element.Value;
    }

    private static XElement? SingleOrDefaultIfOne(this IEnumerable<XElement> elements)
    {
        using var items = elements.GetEnumerator();
        if (!items.MoveNext())
        {
            return null;
        }
        var first = items.Current;
        return items.MoveNext() ? null : first;
    }
}
