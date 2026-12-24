using NovelShelf.Comics;
using SkiaSharp;

namespace NovelShelf.Ebook.Tests;

public sealed class CoverImageTests
{
    [Theory]
    [InlineData(1, 40, 20)]
    [InlineData(3, 40, 20)]
    [InlineData(6, 20, 40)]
    [InlineData(8, 20, 40)]
    public void Photo_is_turned_upright(byte orientation, int width, int height)
    {
        using var bitmap = new SKBitmap(40, 20);
        bitmap.Erase(SKColors.White);
        for (var y = 0; y < 20; y++)
            for (var x = 0; x < 10; x++)
                bitmap.SetPixel(x, y, SKColors.Black);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        var plain = encoded.ToArray();
        byte[] exif = [0xFF, 0xE1, 0, 34, .. "Exif\0\0MM\0*"u8, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, 0, 0, 0, 0];

        using var result = SKBitmap.Decode(CoverImage.ToJpegWithin([.. plain[..2], .. exif, .. plain[2..]], 100, 100)!);

        Assert.Equal((width, height), (result.Width, result.Height));
        var (darkX, darkY) = orientation switch { 1 => (3, 10), 3 => (36, 10), 6 => (10, 3), _ => (10, 36) };
        Assert.True(result.GetPixel(darkX, darkY).Red < 40);
        Assert.True(result.GetPixel(width - 1 - darkX, height - 1 - darkY).Red > 215);
    }

    [Fact]
    public void Broken_jpeg_is_not_an_image() =>
        Assert.Null(CoverImage.ToJpegWithin([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3], 100, 100));

    private static byte[] Encode(SKEncodedImageFormat format, int width = 40, int height = 60, SKColor? color = null)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(color ?? SKColors.DarkRed);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    [Fact]
    public void ToJpeg_converts_webp_covers()
    {
        var jpeg = CoverImage.ToJpeg(Encode(SKEncodedImageFormat.Webp));

        Assert.NotNull(jpeg);
        Assert.True(CoverImage.IsJpeg(jpeg));
        using var decoded = SKBitmap.Decode(jpeg);
        Assert.Equal(40, decoded.Width);
        Assert.Equal(60, decoded.Height);
    }

    [Fact]
    public void ToJpeg_keeps_jpeg_bytes_and_rejects_garbage()
    {
        var original = Encode(SKEncodedImageFormat.Jpeg);

        Assert.Same(original, CoverImage.ToJpeg(original));
        Assert.Null(CoverImage.ToJpeg([1, 2, 3, 4, 5]));
    }

    [Fact]
    public void Volume_badge_darkens_the_bottom_and_keeps_the_top_and_size()
    {
        var cover = Encode(SKEncodedImageFormat.Jpeg, 600, 900, SKColors.LightSkyBlue);

        var badged = CoverImage.WithVolumeBadge(cover, 3);

        Assert.True(CoverImage.IsJpeg(badged));
        using var decoded = SKBitmap.Decode(badged);
        Assert.Equal((600, 900), (decoded.Width, decoded.Height));
        Assert.True(decoded.GetPixel(20, 880).Red < 60);
        Assert.True(decoded.GetPixel(300, 100).Blue > 200);
        var white = 0;
        for (var x = 150; x < 450; x++)
            for (var y = 790; y < 890; y++)
                if (decoded.GetPixel(x, y).Red > 200)
                    white++;
        Assert.True(white > 500, $"texto do volume não apareceu ({white} pixels claros)");

        if (Environment.GetEnvironmentVariable("NOVELSHELF_DUMP_DIR") is { Length: > 0 } dump)
            File.WriteAllBytes(Path.Combine(dump, "capa-volume-exemplo.jpg"), badged);
    }

    [Fact]
    public void Volume_badge_leaves_invalid_images_alone()
    {
        byte[] garbage = [1, 2, 3, 4, 5];

        Assert.Same(garbage, CoverImage.WithVolumeBadge(garbage, 1));
    }
}
