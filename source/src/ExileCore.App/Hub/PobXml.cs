using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ExileCore.App.Hub;

internal static class PobXml
{
    // Native PoB2 stores multiline configuration in literal attribute values.
    // Its Lua XML reader drops numeric character references.
    internal static XDocument Read(Stream stream)
    {
        using var reader = Create(new XmlTextReader(stream), preserveWhitespace: false);
        return XDocument.Load(reader);
    }

    internal static XElement Parse(string xml, LoadOptions options = LoadOptions.None)
    {
        using var text = new StringReader(xml);
        using var reader = Create(new XmlTextReader(text), (options & LoadOptions.PreserveWhitespace) != 0);
        return XElement.Load(reader, options);
    }

    internal static string Write(XElement root, bool indent = false)
    {
        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings
        {
            Indent = indent,
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.None,
        }))
            root.WriteTo(writer);
        return text.ToString();
    }

    private static XmlTextReader Create(XmlTextReader reader, bool preserveWhitespace)
    {
        reader.DtdProcessing = DtdProcessing.Prohibit;
        reader.XmlResolver = null;
        reader.Normalization = false;
        reader.WhitespaceHandling = preserveWhitespace ? WhitespaceHandling.All : WhitespaceHandling.Significant;
        return reader;
    }
}
