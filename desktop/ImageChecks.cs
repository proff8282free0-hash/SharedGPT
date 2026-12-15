#if SHARED_GPT_SMOKE
using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SharedChat;

public partial class MainWindow
{
    private static void CheckPngValidation(Attachment file, byte[] png)
    {
        if (!InlinePng.Eligible(file) || !InlinePng.Eligible(file with { Name = "screenshot.PNG", Size = InlinePng.MaxBytes }) ||
            InlinePng.Eligible(file with { Size = InlinePng.MaxBytes + 1L }) || InlinePng.Eligible(file with { Size = 56 }) ||
            InlinePng.Eligible(file with { Id = "../missing" })) throw new Exception("PNG size, name or ID guard");
        foreach (string bad in new[] { "../shot.png", @"C:\folder\shot.png", "https://example.invalid/shot.png",
                     "shot.png.exe", "shot.svg", ".png", "hidden\u202e.png" })
            if (InlinePng.Eligible(file with { Name = bad })) throw new Exception("unsafe image name");

        static void Reject(byte[] data, long? expected = null)
        {
            try
            {
                InlinePng.Decode(data, expected ?? data.Length, true, CancellationToken.None);
                throw new Exception("invalid PNG reached preview");
            }
            catch (InvalidDataException) { }
        }
        Reject(png, png.Length + 1);
        Reject(png[..32]);
        Reject(png[..^1]);
        Reject([.. png, 0]);
        var badHeader = (byte[])png.Clone();
        badHeader[0] = 0;
        Reject(badHeader);
        foreach (var (w, h) in new[] { (0, 1), (16_385, 1), (1, 16_385), (6_000, 4_001), (int.MaxValue, int.MaxValue) })
        {
            var resized = (byte[])png.Clone();
            BinaryPrimitives.WriteInt32BigEndian(resized.AsSpan(16), w);
            BinaryPrimitives.WriteInt32BigEndian(resized.AsSpan(20), h);
            Reject(resized);
        }
        var invalidChunk = (byte[])png.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(invalidChunk.AsSpan(33), uint.MaxValue);
        Reject(invalidChunk);
        var animated = (byte[])png.Clone();
        "acTL"u8.CopyTo(animated.AsSpan(37));
        Reject(animated);
    }

    private async Task CheckChatImages(ChatMessage posted, byte[] expectedPng, ChatService recipient,
        ChatService other, Action<string> snapshot)
    {
        Attachment file = posted.File!;
        CheckPngValidation(file, expectedPng);
        var received = await recipient.GetChatPng(file, CancellationToken.None);
        if (!received.SequenceEqual(expectedPng)) throw new Exception("PNG preview transport changed the bytes");
        try { await other.GetChatPng(file, CancellationToken.None); throw new Exception("unauthorized thumbnail"); }
        catch (ChatError) { }
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { await recipient.GetChatPng(file, canceled.Token); throw new Exception("canceled PNG loaded"); }
        catch (OperationCanceledException) { }

        var session = chatImages ?? throw new Exception("missing image session");
        var hidden = new StackPanel();
        AddChatImage(hidden, posted with { SenderId = "other", RecipientId = "someone" });
        if (hidden.Children.Count != 0) throw new Exception("client accepted another user's private preview");
        var tooLarge = new StackPanel();
        AddChatImage(tooLarge, posted with { File = file with { Size = InlinePng.MaxBytes + 1L } });
        if (tooLarge.Children.Count != 1 || tooLarge.Children[0] is not TextBlock)
            throw new Exception("missing download hint for oversized image");

        // The smoke window is never shown. Arrange its real elements, then trigger
        // the same visible-region check that Loaded and ScrollChanged normally queue.
        async Task InView()
        {
            var root = (FrameworkElement)Content;
            root.Measure(new Size(1034, 670));
            root.Arrange(new Rect(0, 0, 1034, 670));
            root.UpdateLayout();
            Scroller.ScrollToEnd();
            root.UpdateLayout();
            await session.Pump;
            session.Pump = PumpImages(session);
            await session.Pump;
        }

        await InView();
        if (!session.Entries.TryGetValue(posted.Id, out var entry) ||
            entry.Thumb is not { IsFrozen: true, PixelWidth: 320, PixelHeight: 180 } thumb ||
            entry.Button is not { IsEnabled: true, Content: Grid } || !InImageViewport(entry))
            throw new Exception("inline PNG missing from visible chat history");
        long count = session.Tick;
        RenderFeed(true);
        await InView();
        if (entry.Thumb != thumb || session.Tick != count) throw new Exception("redraw reloaded the PNG");
        snapshot("chat-image");
        await OpenChatImage(session, entry);
        if (Shade.Visibility != Visibility.Visible || Shell.IsEnabled || imageLayer == null ||
            enlargedImage?.Source is not System.Windows.Media.Imaging.BitmapSource { PixelWidth: 320, PixelHeight: 180 })
            throw new Exception("enlarged PNG or modal isolation failed");
        snapshot("chat-image-large");
        Dismiss();
        if (imageLayer != null || enlargedImage != null || Shade.Children.Count != 1 ||
            Shade.Children[0].Visibility != Visibility.Visible || !Shell.IsEnabled)
            throw new Exception("PNG did not close");
        var opening = OpenChatImage(session, entry);
        ClearChatImages();
        await opening;
        if (chatImages != null || imageLayer != null || enlargedImage != null || entry.Thumb != null ||
            entry.Button != null || CurrentImage(session, entry) || session.Entries.Count != 0)
            throw new Exception("room reset retained a PNG or accepted a late preview");
        RenderFeed(true);
        if (posted.RecipientId == null) throw new Exception("expected a direct PNG test fixture");
        await CheckMultipartPng(session.Service, session.Room, posted.RecipientId, recipient, other);
        Console.WriteLine("OK PNG validation, single + multipart, recipient isolation, preview cache, zoom, dismiss, cancellation and reset");
    }

    private static async Task CheckMultipartPng(ChatService sender, string room, string target,
        ChatService recipient, ChatService other)
    {
        // Deterministic noise does not compress below the 5 MiB part boundary.
        const int width = 1600, height = 1200;
        var pixels = new byte[width * height * 3];
        new Random(170).NextBytes(pixels);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3)));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        var data = buffer.ToArray();
        if (data.Length <= ChatService.Limit) throw new Exception("expected multipart PNG");
        var thumb = InlinePng.Decode((byte[])data.Clone(), data.Length, true, CancellationToken.None);
        if (thumb.PixelWidth != 448 || thumb.PixelHeight != 336) throw new Exception("thumbnail was not scaled");
        var outgoing = new Outgoing(room, target, "", new LocalFile(data, thumb, width, height), Guid.NewGuid());
        var sent = await sender.Upload(outgoing, _ => { }, CancellationToken.None);
        if (sent.File is not { } attachment || sent.RecipientId != target ||
            !(await recipient.GetChatPng(attachment, CancellationToken.None)).SequenceEqual(data))
            throw new Exception("multipart PNG download mismatch");
        try { await other.GetChatPng(attachment, CancellationToken.None); throw new Exception("multipart PNG leaked"); }
        catch (ChatError) { }
    }
}
#endif
