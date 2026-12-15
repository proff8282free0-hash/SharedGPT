using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SharedChat;

public partial class MainWindow
{
    // One user gesture, one clipboard snapshot. The smoke tests inject an in-memory DataObject.
    private async void PasteAnswer(object sender, RoutedEventArgs e) =>
        await PasteDraft(Clipboard.GetDataObject);

    private Task PasteDraft(Func<IDataObject?> read)
    {
        if (current == null || account == null || transfer != null || Shade.Visibility == Visibility.Visible)
            return Task.CompletedTask;
        return Run(async () =>
        {
            var room = current;
            var client = account;
            var recipient = selected?.Id;
            var data = read();
            if (data == null) throw EmptyClipboard();
            var format = ChatClipboard.ImageFormat(data);
            if (format == null)
            {
                if (!data.TryGetData<string>(DataFormats.UnicodeText, true, out var text))
                    data.TryGetData<string>(DataFormats.Text, true, out text);
                if (string.IsNullOrEmpty(text)) throw EmptyClipboard();
                if (Draft.Text.Length - Draft.SelectionLength + (long)text.Length > Draft.MaxLength)
                    throw new ChatError(L.Pick("Текст не поместится в сообщение. Разделите его или прикрепите файлом.",
                        "This text is too long. Split it into messages or attach it as a file."));
                int position = Draft.SelectionStart;
                Draft.SelectedText = text;
                Draft.CaretIndex = Math.Min(Draft.Text.Length, position + text.Length);
                return;
            }

            if (attachment != null) throw ExistingAttachment();
            var image = await ChatClipboard.ReadImage(data, format);
            if (closed || room != current || client != account || recipient != selected?.Id) return;
            if (attachment != null) throw ExistingAttachment();
            long saved = drafts.Values.Sum(d => d.File?.Preview == null ? 0L : d.File.Size);
            if (saved + image.Size > 64L * 1024 * 1024)
                throw new ChatError(L.Pick("Скриншоты в черновиках занимают больше 64 МиБ. Отправьте или уберите один из них.",
                    "Screenshots in drafts would exceed 64 MiB. Send or remove one first."));
            attachment = image;
            retry = null;
            DisplayFile();
        }, true);
    }

    private static ChatError EmptyClipboard() => new(L.Pick("Сначала скопируйте скриншот или текст.",
        "Copy a screenshot or some text first."));

    private static ChatError ExistingAttachment() => new(L.Pick(
        "В сообщении уже есть файл. Чтобы добавить другой, сначала уберите вложение.",
        "This message already has a file. Remove it before adding another."));
}

internal static class ChatClipboard
{
    private const int MaxPixels = 24_000_000;
    private const int MaxPng = 32 * 1024 * 1024;
    private const int MaxEdge = 16_384;
    private static readonly string[] Formats =
        ["PNG", "image/png", DataFormats.Dib, DataFormats.GetDataFormat(17).Name, DataFormats.Bitmap];

    internal static string? ImageFormat(IDataObject data) =>
        Formats.FirstOrDefault(name => data.GetDataPresent(name, false));

    private static ChatError TooLarge() => new(L.Pick(
        "Уменьшите скриншот до 24 млн пикселей и 32 МиБ в PNG. Каждая сторона должна быть до 16 384 пикселей.",
        "Reduce the screenshot to 24 million pixels and 32 MiB as PNG. Each side can be up to 16,384 pixels."));

    private static ChatError InvalidImage() => new(L.Pick(
        "Не удалось прочитать изображение. Скопируйте скриншот заново или прикрепите файл.",
        "Could not read the image. Copy the screenshot again or attach the file."));

    private static void CheckDimensions(long width, long height)
    {
        if (width <= 0 || height <= 0) throw InvalidImage();
        if (width > MaxEdge || height > MaxEdge || width * height > MaxPixels) throw TooLarge();
    }

    internal static async Task<LocalFile> ReadImage(IDataObject data, string format)
    {
        try
        {
            // Access OLE only on the UI thread. Move compression and decoding to a worker.
            if (format != DataFormats.Bitmap)
            {
                bool png = format is "PNG" or "image/png";
                byte[]? bytes = ReadBytes(data, format, png ? MaxPng : MaxPixels * 4 + 4096);
                if (bytes != null)
                {
                    if (png) return await Task.Run(() => FromPng(bytes));
                    var result = await Task.Run(() => FromDib(bytes));
                    if (result != null) return result;
                }
            }

            // CF_BITMAP is also the fallback for unusual DIB palettes and bit masks.
            if (!data.TryGetData<BitmapSource>(DataFormats.Bitmap, true, out var source) || source == null)
                throw InvalidImage();
            int width = source.PixelWidth, height = source.PixelHeight;
            CheckDimensions(width, height);
            if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
                source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixelFormat = source.Format;
            byte[] pixels = new byte[width * height * 4];
            source.CopyPixels(pixels, width * 4, 0);
            return await Task.Run(() =>
            {
                // Some Windows screen grabbers leave the unused alpha byte zero on every pixel.
                // Fix only the bitmap fallback. An explicitly transparent PNG stays transparent.
                bool emptyAlpha = true;
                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] != 0) { emptyAlpha = false; break; }
                var bitmap = BitmapSource.Create(width, height, 96, 96,
                    emptyAlpha ? PixelFormats.Bgr32 : pixelFormat, null, pixels, width * 4);
                return Encode(bitmap);
            });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or FormatException or InvalidOperationException
                                   or NotSupportedException or COMException or OverflowException)
        {
            throw InvalidImage();
        }
    }

    private static byte[]? ReadBytes(IDataObject data, string format, int limit)
    {
        if (!data.TryGetData<MemoryStream>(format, false, out var stream) || stream == null)
        {
            if (!data.TryGetData<byte[]>(format, false, out var bytes) || bytes == null) return null;
            if (bytes.Length > limit) throw TooLarge();
            return bytes.ToArray();
        }
        // The stream is owned by the data object. Restore its position and keep no reference.
        if (!stream.CanRead || !stream.CanSeek) throw InvalidImage();
        if (stream.Length > limit) throw TooLarge();
        var copy = new byte[(int)stream.Length];
        long position = stream.Position;
        try { stream.Position = 0; stream.ReadExactly(copy); }
        finally { stream.Position = position; }
        return copy;
    }

    private static LocalFile FromPng(byte[] bytes)
    {
        if (bytes.Length < 33 || bytes[0] != 0x89 || !bytes.AsSpan(1, 7).SequenceEqual("PNG\r\n\x1a\n"u8) ||
            !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw InvalidImage();
        uint width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20));
        CheckDimensions(width, height);
        using var buffer = new MemoryStream(bytes, writable: false);
        var decoder = new PngBitmapDecoder(buffer, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var image = decoder.Frames[0];
        if (image.PixelWidth != width || image.PixelHeight != height) throw InvalidImage();
        return Encode(new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0));
    }

    // Packed Windows DIB has no BMP file header. Handle common 24/32-bit captures,
    // including the bottom-up rows and DWORD padding used by the snipping tools.
    private static LocalFile? FromDib(byte[] data)
    {
        if (data.Length < 40) return null;
        int header = BitConverter.ToInt32(data, 0);
        if (header is not (40 or 52 or 56 or 108 or 124) || header > data.Length) return null;
        int width = BitConverter.ToInt32(data, 4), rows = BitConverter.ToInt32(data, 8);
        CheckDimensions(width, Math.Abs((long)rows));
        int height = Math.Abs(rows), bits = BitConverter.ToUInt16(data, 14);
        if (BitConverter.ToUInt16(data, 12) != 1 || bits is not (24 or 32) ||
            BitConverter.ToInt32(data, 32) != 0 || (header == 124 && BitConverter.ToInt32(data, 116) != 0)) return null;
        int compression = BitConverter.ToInt32(data, 16);
        int start = header;
        if (compression == 3)
        {
            if (bits != 32 || data.Length < 52 || BitConverter.ToInt32(data, 40) != 0xff0000 ||
                BitConverter.ToInt32(data, 44) != 0xff00 || BitConverter.ToInt32(data, 48) != 0xff) return null;
            if (header == 40) start += 12;
        }
        else if (compression != 0) return null;
        int stride = ((width * bits + 31) / 32) * 4;
        if (data.Length - start < height * stride) throw InvalidImage();
        byte[] pixels = new byte[height * stride];
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(data, start + (rows > 0 ? height - 1 - y : y) * stride, pixels, y * stride, stride);
        var pixelFormat = bits == 24 ? PixelFormats.Bgr24 : PixelFormats.Bgr32;
        return Encode(BitmapSource.Create(width, height, 96, 96, pixelFormat, null, pixels, stride));
    }

    private static LocalFile Encode(BitmapSource bitmap)
    {
        // A new frame drops clipboard metadata, text chunks and unrelated trailing bytes.
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        if (output.Length > MaxPng) throw TooLarge();
        byte[] png = output.ToArray();
        using var stream = new MemoryStream(png, writable: false);
        var preview = new BitmapImage();
        preview.BeginInit();
        preview.CacheOption = BitmapCacheOption.OnLoad;
        preview.StreamSource = stream;
        if (bitmap.PixelWidth >= bitmap.PixelHeight) preview.DecodePixelWidth = Math.Min(176, bitmap.PixelWidth);
        else preview.DecodePixelHeight = Math.Min(112, bitmap.PixelHeight);
        preview.EndInit();
        preview.Freeze();
        return new LocalFile(png, preview, bitmap.PixelWidth, bitmap.PixelHeight);
    }
}
