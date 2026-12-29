using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace Lacr;

internal static class DailyQrImage
{
    internal static BitmapSource Render(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        using var qr = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M, forceUtf8: true);
        const int scale = 8;
        var matrix = qr.ModuleMatrix;
        int side = matrix.Count * scale;
        var pixels = new byte[side * side];
        try
        {
            for (int y = 0; y < matrix.Count; y++)
            {
                var rows = pixels.AsSpan(y * scale * side, scale * side);
                var row = rows[..side];
                for (int x = 0; x < matrix.Count; x++)
                    if (!matrix[y][x]) row.Slice(x * scale, scale).Fill(byte.MaxValue);
                for (int i = 1; i < scale; i++)
                    row.CopyTo(rows.Slice(i * side, side));
            }
            var image = BitmapSource.Create(side, side, 96, 96, PixelFormats.Gray8, null, pixels, side);
            image.Freeze();
            return image;
        }
        finally { Array.Clear(pixels); }
    }
}
