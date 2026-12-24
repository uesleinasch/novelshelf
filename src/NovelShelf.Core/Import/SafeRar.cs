using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;

namespace NovelShelf.Core.Import;

internal delegate bool ArchiveVisitor(int index, string name, Func<int, byte[]> read);

internal static class SafeRar
{
    private const string Locked = "Este arquivo tem senha. Tire a senha dele e importe de novo.";
    private const string Split = "Este arquivo é uma parte de um RAR dividido. Junte as partes num arquivo só e importe de novo.";

    public static bool IsRar(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> start = stackalloc byte[6];
        return stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual("Rar!\x1a\x07"u8);
    }

    public static void Walk(string path, string invalid, long maxTotal, ArchiveVisitor visit)
    {
        T Guard<T>(Func<T> action)
        {
            try
            {
                return action();
            }
            catch (CryptographicException e)
            {
                throw new InvalidOperationException(Locked, e);
            }
            catch (MultipartStreamRequiredException e)
            {
                throw new InvalidOperationException(Split, e);
            }
            // O decodificador confia no arquivo: dado corrompido também sai como índice fora da faixa ou memória demais.
            catch (Exception e) when (e is SharpCompressException or IndexOutOfRangeException or ArgumentException or NullReferenceException
                or ArithmeticException or InvalidCastException or NotSupportedException or InvalidDataException or EndOfStreamException or OutOfMemoryException)
            {
                throw new InvalidOperationException(invalid, e);
            }
        }

        using var stream = File.OpenRead(path);
        using var reader = Guard(() => RarReader.OpenReader(stream, new ReaderOptions()));
        var solidTotal = 0L;
        for (var index = 0; Guard(reader.MoveToNextEntry); index++)
        {
            var entry = reader.Entry;
            if (entry.IsEncrypted)
                throw new InvalidOperationException(Locked);
            if (entry.IsSplitAfter)
                throw new InvalidOperationException(Split);
            if (entry.IsDirectory)
                continue;
            var name = (entry.Key ?? "").Replace('\\', '/');
            // Num RAR sólido, pular um item também o descompacta, e fechar um item pela metade descompacta o resto.
            if (entry.IsSolid && (entry.Size < 0 || (solidTotal += entry.Size) > maxTotal))
                throw new InvalidOperationException($"'{name}' passa do tamanho permitido.");
            var more = visit(index, name, limit =>
            {
                if (entry.Size < 0 || entry.Size > limit)
                    throw new InvalidOperationException($"'{name}' passa do tamanho permitido.");
                return Guard(() =>
                {
                    using var input = reader.OpenEntryStream();
                    return SafeZip.Read(input, name, limit);
                });
            });
            if (!more)
                return;
        }
    }
}
