using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValleyLauncher.App.Nexus;

public static class ImageHelper
{
    // OnLoad + Freeze 使结果可以安全地在 UI 线程使用。
    public static Task<ImageSource?> DecodeAsync(byte[]? bytes, int decodeWidth, CancellationToken token) =>
        bytes is { Length: > 0 } ? Task.Run(() => FromBytes(bytes, decodeWidth), token)
            : Task.FromResult<ImageSource?>(null);

    public static ImageSource? FromBytes(byte[]? bytes, int decodeWidth = 320)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.DecodePixelWidth = decodeWidth;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
