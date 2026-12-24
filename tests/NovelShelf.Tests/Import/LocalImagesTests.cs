using System.IO.Compression;
using System.Security.Cryptography;
using NovelShelf.Core.Books;
using NovelShelf.Ebook;
using NovelShelf.Ebook.Epub;

namespace NovelShelf.Tests.Import;

public sealed class LocalImagesTests
{
    [Fact]
    public void Books_without_images_keep_the_same_bytes()
    {
        var content = new BookContent("urn:uuid:1", "Livro", "Autora", "pt-BR", "Sinopse", DateTimeOffset.UnixEpoch.AddYears(50), null,
            [new("Um", "<p>Olá <em>mundo</em></p>\n<p>img/x.jpg</p>"), new("Dois", "<p>Fim</p>")]);
        using var azw3 = new MemoryStream();
        BookExporter.ToMobi(content, 42).Write(azw3);
        using var epub = new MemoryStream();
        EpubWriter.Write(content, epub);
        using var zip = new ZipArchive(epub);
        using var entries = new MemoryStream();
        foreach (var entry in zip.Entries)
        {
            entries.Write(System.Text.Encoding.UTF8.GetBytes(entry.FullName));
            using var stream = entry.Open();
            stream.CopyTo(entries);
        }

        Assert.Equal(("F7367C8C6F28E632455E87F24B0820DA", "588721C099938E3CFB163CF7BDA95F27"),
            (Convert.ToHexString(SHA256.HashData(azw3.ToArray()))[..32], Convert.ToHexString(SHA256.HashData(entries.ToArray()))[..32]));
    }
}
