using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace XLightsMcp.Remap;

/// <summary>
/// lxml's view of an XML tree, over <see cref="System.Xml.Linq"/>: how upstream's code reads, changes and writes
/// sequences. In lxml an element's <c>text</c> is the text before its first child, its <c>tail</c> the text after it,
/// and its children include comments and processing instructions.
/// </summary>
internal static class Lxml
{
    /// <summary>
    /// Parses as lxml's default parser does: whitespace kept, an internal DTD and its entities allowed, nothing fetched
    /// from the network or disk. CDATA sections stay separate nodes here but are read and written as text, as lxml's
    /// <c>strip_cdata</c> makes them.
    /// </summary>
    public static XDocument Load(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            MaxCharactersFromEntities = 10_000_000,
        };
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    /// <summary>
    /// lxml's <c>.text</c>: for an element the text before its first child node of any kind (null when there is none);
    /// for a comment or processing instruction its content.
    /// </summary>
    public static string? Text(XNode node)
    {
        switch (node)
        {
            case XElement element:
                string? text = null;
                foreach (var child in element.Nodes())
                {
                    if (child is not XText t)
                    {
                        break;
                    }

                    text += t.Value;
                }

                return text;
            case XComment comment:
                return comment.Value;
            case XProcessingInstruction instruction:
                return instruction.Data;
            default:
                return null;
        }
    }

    /// <summary>lxml's <c>.text = value</c>: an element's leading text is replaced; a comment's or PI's content is set.</summary>
    public static void SetText(XNode node, string value)
    {
        switch (node)
        {
            case XElement element:
                while (element.FirstNode is XText leading)
                {
                    leading.Remove();
                }

                element.AddFirst(new XText(value));
                break;
            case XComment comment:
                comment.Value = value;
                break;
            case XProcessingInstruction instruction:
                instruction.Data = value;
                break;
        }
    }

    /// <summary>lxml's <c>.get(name)</c>: an element's attribute; comments and PIs have none.</summary>
    public static string? Get(XNode node, string name) => node is XElement element ? element.Attribute(name)?.Value : null;

    /// <summary>lxml's children of an element: elements, comments and processing instructions, not text.</summary>
    public static List<XNode> Children(XElement element) =>
        [.. element.Nodes().Where(n => n is XElement or XComment or XProcessingInstruction)];

    /// <summary>lxml's <c>len(element)</c>.</summary>
    public static long ChildCount(XElement element) =>
        element.Nodes().LongCount(n => n is XElement or XComment or XProcessingInstruction);

    /// <summary>lxml's <c>findtext</c>: the first such child's text, "" when it has none, null when there is no such child.</summary>
    public static string? FindText(XElement parent, string name) =>
        parent.Element(name) is { } child ? Text(child) ?? "" : null;

    /// <summary>lxml's <c>parent.remove(node)</c>: the node goes, and its tail (the text after it) goes with it.</summary>
    public static void Remove(XNode node)
    {
        foreach (var text in Tail(node))
        {
            text.Remove();
        }

        node.Remove();
    }

    /// <summary>
    /// <c>parent.append(copy.deepcopy(node))</c>: a deep copy of the node, with a copy of its tail, added at the end of
    /// <paramref name="parent"/>. Returns the copy.
    /// </summary>
    public static XElement AppendCopy(XElement parent, XElement node)
    {
        var copy = new XElement(node);
        parent.Add(copy);
        parent.Add(Tail(node).Select(t => new XText(t.Value)).ToArray<object>());
        return copy;
    }

    private static List<XText> Tail(XNode node)
    {
        var tail = new List<XText>();
        for (var next = node.NextNode; next is XText text; next = next.NextNode)
        {
            tail.Add(text);
        }

        return tail;
    }

    /// <summary>
    /// <c>etree.tostring(element, xml_declaration=True, encoding="utf-8", pretty_print=True)</c>, as lxml 6.1.3 (libxml2
    /// 2.11) writes it. Things outside the root element (DOCTYPE, comments, PIs) are left out. An element whose children
    /// are all elements, comments or PIs gets them on their own lines, indented two spaces a level (at most 30 levels);
    /// below an element with any text, nothing is reformatted.
    /// </summary>
    public static byte[] ToBytes(XElement root)
    {
        var sb = new StringBuilder("<?xml version='1.0' encoding='utf-8'?>\n");
        Write(sb, root, 0, format: true, isRoot: true);
        sb.Append('\n');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static void Write(StringBuilder sb, XNode node, int level, bool format, bool isRoot)
    {
        switch (node)
        {
            case XElement element:
                if (!isRoot && format)
                {
                    Indent(sb, level);
                }

                var name = QualifiedName(element, element.Name);
                sb.Append('<').Append(name);
                // libxml2 writes namespace declarations before the other attributes.
                foreach (var attribute in element.Attributes().Where(a => a.IsNamespaceDeclaration)
                    .Concat(element.Attributes().Where(a => !a.IsNamespaceDeclaration)))
                {
                    sb.Append(' ').Append(AttributeName(element, attribute)).Append("=\"");
                    EscapeAttribute(sb, attribute.Value);
                    sb.Append('"');
                }

                if (element.FirstNode is null)
                {
                    sb.Append("/>");
                    break;
                }

                bool childFormat = format && !element.Nodes().Any(n => n is XText);
                sb.Append('>');
                if (childFormat)
                {
                    sb.Append('\n');
                }

                foreach (var child in element.Nodes())
                {
                    Write(sb, child, level + 1, childFormat, isRoot: false);
                    if (childFormat)
                    {
                        sb.Append('\n');
                    }
                }

                if (childFormat)
                {
                    Indent(sb, level);
                }

                sb.Append("</").Append(name).Append('>');
                break;
            case XText text:
                EscapeText(sb, text.Value);
                break;
            case XComment comment:
                if (!isRoot && format)
                {
                    Indent(sb, level);
                }

                sb.Append("<!--").Append(comment.Value).Append("-->");
                break;
            case XProcessingInstruction instruction:
                if (!isRoot && format)
                {
                    Indent(sb, level);
                }

                sb.Append("<?").Append(instruction.Target);
                if (instruction.Data.Length > 0)
                {
                    sb.Append(' ').Append(instruction.Data);
                }

                sb.Append("?>");
                break;
        }
    }

    private static void Indent(StringBuilder sb, int level) => sb.Append(' ', 2 * Math.Min(level, 30));

    private static string QualifiedName(XElement scope, XName name)
    {
        if (name.Namespace == XNamespace.None)
        {
            return name.LocalName;
        }

        var prefix = scope.GetPrefixOfNamespace(name.Namespace);
        return string.IsNullOrEmpty(prefix) ? name.LocalName : $"{prefix}:{name.LocalName}";
    }

    private static string AttributeName(XElement scope, XAttribute attribute)
    {
        var name = attribute.Name;
        if (attribute.IsNamespaceDeclaration)
        {
            return name.Namespace == XNamespace.None ? "xmlns" : $"xmlns:{name.LocalName}";
        }

        if (name.Namespace == XNamespace.Xml)
        {
            return $"xml:{name.LocalName}";
        }

        return name.Namespace == XNamespace.None ? name.LocalName : QualifiedName(scope, name);
    }

    // libxml2's xmlEscapeContent.
    private static void EscapeText(StringBuilder sb, string value) => Escape(sb, value, attribute: false);

    // libxml2's xmlBufAttrSerializeTxtContent, for a document in UTF-8.
    private static void EscapeAttribute(StringBuilder sb, string value) => Escape(sb, value, attribute: true);

    private static void Escape(StringBuilder sb, string value, bool attribute)
    {
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            var replacement = value[i] switch
            {
                '<' => "&lt;",
                '>' => "&gt;",
                '&' => "&amp;",
                '\r' => "&#13;",
                '"' when attribute => "&quot;",
                '\n' when attribute => "&#10;",
                '\t' when attribute => "&#9;",
                _ => null,
            };
            if (replacement is not null)
            {
                sb.Append(value, start, i - start).Append(replacement);
                start = i + 1;
            }
        }

        sb.Append(value, start, value.Length - start);
    }
}
