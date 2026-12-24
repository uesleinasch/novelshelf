using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace NovelShelf.Core.Import;

internal static class SafeZip
{
    public static T Open<T>(string path, string invalid, Func<ZipArchive, T> read)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return read(zip);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException)
        {
            throw new InvalidOperationException(invalid, e);
        }
    }

    // O tamanho declarado no zip pode mentir, por isso o limite vale para os bytes lidos.
    public static byte[] Read(ZipArchiveEntry entry, int limit)
    {
        using var input = entry.Open();
        return Read(input, entry.FullName, limit);
    }

    public static byte[] Read(Stream input, string name, int limit)
    {
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            if (output.Length + read > limit)
                throw new InvalidOperationException($"'{name}' passa do tamanho permitido.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    public static XElement? ReadXml(byte[] xml)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
