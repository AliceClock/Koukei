using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Local;

internal static class NfoCredits
{
    internal static readonly XNamespace Namespace = "urn:koukei:metadata:v1";
    internal static readonly HashSet<string> StandardNames = new(StringComparer.OrdinalIgnoreCase)
        { "actor", "director", "writer", "credits", "artist", "albumartist", "author" };

    internal static bool IsStandard(XElement element) => element.Name.Namespace == XNamespace.None && StandardNames.Contains(element.Name.LocalName);

    private static string Canonical(XElement node) => node.Name.LocalName.ToLowerInvariant() + "[" +
        string.Join("", node.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal)
            .Select(a => a.Name + "=" + a.Value.Trim() + ";")) + "]" +
        (node.HasElements ? string.Join("", node.Elements().Select(Canonical)) : node.Value.Trim()) + "/";

    internal static string Fingerprint(XElement root) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join("", root.Elements().Where(IsStandard).Select(Canonical)))));

    internal static XElement Write(XElement root, IReadOnlyList<MetadataPerson> people)
    {
        var block = new XElement(Namespace + "credits", new XAttribute("version", "1"), new XAttribute("projectionHash", Fingerprint(root)));
        foreach (var person in people)
        {
            var row = new XElement(Namespace + "credit", new XAttribute("kind", person.Kind.ToString()),
                new XAttribute("order", person.SortOrder ?? 0), new XElement(Namespace + "name", person.Name),
                person.CreditedAs is null ? null : new XElement(Namespace + "creditedAs", person.CreditedAs),
                person.Role is null ? null : new XElement(Namespace + "role", person.Role));
            if (person.LocalDatabaseId is { } origin && person.LocalPersonId is { } id)
            {
                row.Add(new XAttribute("databaseId", origin), new XAttribute("personId", id));
            }
            foreach (var identity in (person.ProviderIds ?? new Dictionary<string, string>()).OrderBy(x => x.Key, StringComparer.Ordinal))
                row.Add(new XElement(Namespace + "identity", new XAttribute("provider", identity.Key), identity.Value));
            block.Add(row);
        }
        return block;
    }

    internal static MetadataValue Read(XElement root, out string? warning)
    {
        warning = null;
        var blocks = root.Elements().Where(x => x.Name.LocalName == "credits" && x.Name.NamespaceName.StartsWith("urn:koukei:metadata:", StringComparison.Ordinal)).ToArray();
        if (blocks.Length == 0) return MetadataValue.NotProvided;
        try
        {
            var block = blocks.Single();
            if (block.Name.Namespace != Namespace || (string?)block.Attribute("version") != "1") throw new FormatException();
            if (!string.Equals((string?)block.Attribute("projectionHash"), Fingerprint(root), StringComparison.OrdinalIgnoreCase))
            {
                warning = "CreditAssociation_NfoConflict";
                return MetadataValue.NotProvided;
            }
            var people = new List<MetadataPerson>();
            var seen = new HashSet<(string, MetadataPersonKind, string)>();
            foreach (var row in block.Elements())
            {
                if (row.Name != Namespace + "credit" || !Enum.TryParse<MetadataPersonKind>((string?)row.Attribute("kind"), out var kind) || !Enum.IsDefined(kind) || kind.ToString() != (string?)row.Attribute("kind")) throw new FormatException();
                var name = ((string?)row.Element(Namespace + "name"))?.Trim();
                var creditedAs = ((string?)row.Element(Namespace + "creditedAs"))?.Trim();
                var role = ((string?)row.Element(Namespace + "role"))?.Trim();
                if (string.IsNullOrEmpty(name) || name.Length > 256 || creditedAs?.Length > 256 || role?.Length > 512) throw new FormatException();
                var order = (int?)row.Attribute("order") ?? people.Count;
                if (order < 0) throw new FormatException();
                Guid? origin = row.Attribute("databaseId") is { } database ? Guid.Parse(database.Value) : null;
                Guid? id = row.Attribute("personId") is { } person ? Guid.Parse(person.Value) : null;
                if ((origin is null) != (id is null) || origin == Guid.Empty || id == Guid.Empty) throw new FormatException();
                var identities = row.Elements(Namespace + "identity").ToDictionary(x => (string)x.Attribute("provider")!, x => x.Value, StringComparer.OrdinalIgnoreCase);
                if (identities.Any(x => string.IsNullOrWhiteSpace(x.Key) || string.IsNullOrWhiteSpace(x.Value))) throw new FormatException();
                var identityKey = id is not null ? origin + ":" + id : identities.Count > 0
                    ? string.Join(";", identities.OrderBy(x => x.Key).Select(x => x.Key + "=" + x.Value)) : name;
                if (!seen.Add((identityKey, kind, role ?? ""))) throw new FormatException();
                people.Add(new(name, kind, role, order, identities, id, creditedAs, origin));
            }
            return MetadataValue.Provided(people);
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or ArgumentException or OverflowException)
        {
            warning = "CreditAssociation_NfoInvalid";
            return MetadataValue.NotProvided;
        }
    }
}
