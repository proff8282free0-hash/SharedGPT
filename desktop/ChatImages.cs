using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SharedChat;

internal static class InlinePng
{
    internal const int MaxBytes = 32 * 1024 * 1024;
    private const int MaxEdge = 16_384, MaxPixels = 24_000_000;

    internal static bool NamedPng(Attachment file) =>
        file.Name is { Length: > 4 and <= 180 } name && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
        name.IndexOfAny(['/', '\\', ':']) < 0 && !name.Any(ch => char.IsControl(ch) ||
            char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format);

    internal static bool Eligible(Attachment file) =>
        NamedPng(file) && file.Size is >= 57 and <= MaxBytes && Guid.TryParseExact(file.Id, "D", out _);

    internal static (int Width, int Height) Header(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 33 || bytes[0] != 0x89 || !bytes.Slice(1, 7).SequenceEqual("PNG\r\n\x1a\n"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) != 13 || !bytes.Slice(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException();
        int width = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
        if (width is <= 0 or > MaxEdge || height is <= 0 or > MaxEdge || width * height > MaxPixels ||
            bytes[26] != 0 || bytes[27] != 0 || bytes[28] > 1) throw new InvalidDataException();
        bool validDepth = bytes[25] switch
        {
            0 => bytes[24] is 1 or 2 or 4 or 8 or 16,
            2 or 4 or 6 => bytes[24] is 8 or 16,
            3 => bytes[24] is 1 or 2 or 4 or 8,
            _ => false
        };
        return validDepth ? (width, height) : throw new InvalidDataException();
    }

    // Only keep the static pixel stream, palette and transparency. Never pass compressed
    // text, colour profiles, animation frames or data after IEND to the Windows decoder.
    // The byte array belongs exclusively to this download and is compacted in place.
    private static int StripMetadata(byte[] bytes, CancellationToken token)
    {
        int position = 33, written = 33;
        bool pixels = false, palette = false, alpha = false;
        while (position <= bytes.Length - 12)
        {
            token.ThrowIfCancellationRequested();
            int length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(position));
            if (length < 0 || length > bytes.Length - position - 12) throw new InvalidDataException();
            var tag = bytes.AsSpan(position + 4, 4);
            bool end = tag.SequenceEqual("IEND"u8);
            if (end)
            {
                if (!pixels || length != 0 || position + 12 != bytes.Length) throw new InvalidDataException();
            }
            else if (tag.SequenceEqual("IDAT"u8)) pixels = true;
            else if (tag.SequenceEqual("PLTE"u8))
            {
                if (palette || pixels || length is 0 or > 768 || length % 3 != 0) throw new InvalidDataException();
                palette = true;
            }
            else if (tag.SequenceEqual("tRNS"u8))
            {
                if (alpha || pixels || length is 0 or > 256) throw new InvalidDataException();
                alpha = true;
            }
            else
            {
                if ((tag[0] & 32) == 0 || tag.SequenceEqual("acTL"u8) || tag.SequenceEqual("fcTL"u8) ||
                    tag.SequenceEqual("fdAT"u8)) throw new InvalidDataException();
                position += length + 12;
                continue;
            }
            if (position != written) Buffer.BlockCopy(bytes, position, bytes, written, length + 12);
            position += length + 12;
            written += length + 12;
            if (end) return written;
        }
        throw new InvalidDataException();
    }

    internal static BitmapSource Decode(byte[] bytes, long expected, bool thumbnail, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length != expected || bytes.Length > MaxBytes) throw new InvalidDataException();
        var (width, height) = Header(bytes);
        int size = StripMetadata(bytes, token);
        token.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream(bytes, 0, size, writable: false);
        var decoded = new BitmapImage();
        decoded.BeginInit();
        decoded.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        decoded.CacheOption = BitmapCacheOption.OnLoad;
        decoded.StreamSource = buffer;
        double scale = thumbnail ? Math.Min(1, Math.Min(600d / width, 336d / height)) : 1;
        int targetWidth = Math.Max(1, (int)Math.Round(width * scale));
        int targetHeight = Math.Max(1, (int)Math.Round(height * scale));
        if (thumbnail)
        {
            decoded.DecodePixelWidth = targetWidth;
            decoded.DecodePixelHeight = targetHeight;
        }
        decoded.EndInit();
        token.ThrowIfCancellationRequested();
        if (decoded.PixelWidth != targetWidth || decoded.PixelHeight != targetHeight) throw new InvalidDataException();
        if (!thumbnail)
        {
            decoded.Freeze();
            return decoded;
        }

        // Copy the small surface so a cached thumbnail never retains the original stream.
        var rgba = new FormatConvertedBitmap(decoded, PixelFormats.Pbgra32, null, 0);
        var pixels = new byte[targetWidth * targetHeight * 4];
        rgba.CopyPixels(pixels, targetWidth * 4, 0);
        var result = BitmapSource.Create(targetWidth, targetHeight, 96, 96, PixelFormats.Pbgra32, null, pixels, targetWidth * 4);
        result.Freeze();
        return result;
    }
}

internal sealed partial class ChatService
{
    internal async Task<byte[]> GetChatPng(Attachment file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!InlinePng.Eligible(file)) throw new InvalidDataException();
        // GetPart uses our existing authenticated, non-redirecting /api/files client. It
        // checks the exact response size on every part, including small single-part files.
        byte[] first = await GetPart(file.Id, 1, PartLength(file.Size, 0), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        InlinePng.Header(first);
        if (first.Length == file.Size) return first;
        byte[] result = new byte[(int)file.Size];
        first.CopyTo(result, 0);
        for (int offset = first.Length, part = 2; offset < result.Length; part++)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = await GetPart(file.Id, part, PartLength(file.Size, offset), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            chunk.CopyTo(result, offset);
            offset += chunk.Length;
        }
        return result;
    }
}

public partial class MainWindow
{
    private sealed class PreviewEntry(ChatMessage message)
    {
        internal readonly ChatMessage Message = message;
        internal Attachment File => Message.File!;
        internal BitmapSource? Thumb;
        internal Button? Button;
        internal bool Failed;
        internal long LastUsed;
    }

    private sealed class ImageSession(ChatService service, string room, string user)
    {
        internal readonly ChatService Service = service;
        internal readonly string Room = room, User = user;
        internal readonly Dictionary<string, PreviewEntry> Entries = [];
        internal readonly CancellationTokenSource Stop = new();
        internal long Tick;
        internal bool Queued;
        internal Task Pump = Task.CompletedTask;
    }

    private const int MaxThumbnails = 20;
    private ImageSession? chatImages;
    private readonly SemaphoreSlim imageDecoder = new(1, 1);
    private Grid? imageLayer;
    private PreviewEntry? viewedImage;
    private CancellationTokenSource? viewerStop;
    private Image? enlargedImage;
    private ImageViewport? imageViewport;

    // Keep the grab point in viewport coordinates. The picture itself moves under the mouse.
    private sealed class ImageViewport : IDisposable
    {
        private readonly Window owner;
        private readonly TextBlock info;
        private readonly string metadata;
        private readonly string hint = L.Pick("Зажмите левую кнопку мыши и тяните снимок. Можно использовать стрелки и колесо.",
            "Hold the left mouse button and drag the image. You can also use the arrow keys or mouse wheel.");
        private Point? anchor;
        private bool actual;
        internal ScrollViewer Scroll { get; }
        internal Button Zoom { get; }
        internal bool Dragging => anchor.HasValue;
        internal bool CanPan => actual && (Scroll.ScrollableWidth > 0 || Scroll.ScrollableHeight > 0);

        internal ImageViewport(Window owner, Grid layer, ScrollViewer scroll, Image picture,
            Button zoom, TextBlock info, int width, int height)
        {
            this.owner = owner;
            this.info = info;
            metadata = info.Text;
            Scroll = scroll;
            Zoom = zoom;
            zoom.IsEnabled = true;
            zoom.Click += (_, _) =>
            {
                Stop();
                actual = !actual;
                scroll.ScrollToHome();
                scroll.VerticalScrollBarVisibility = scroll.HorizontalScrollBarVisibility =
                    actual ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
                picture.Width = actual ? width : double.NaN;
                picture.Height = actual ? height : double.NaN;
                zoom.Content = actual ? L.Pick("Вписать", "Fit") : "100%";
                zoom.ToolTip = actual ? L.Pick("Вписать в окно", "Fit to window") : L.Pick("Исходный размер", "Actual size");
                AutomationProperties.SetName(zoom, (string)zoom.ToolTip);
                Refresh();
            };
            scroll.Background = Brushes.Transparent;
            scroll.ScrollChanged += (_, _) => Refresh();
            scroll.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (!CanPan) return;
                scroll.Focus();
                if (!scroll.CaptureMouse()) return;
                Begin(e.GetPosition(scroll));
                e.Handled = true;
            };
            scroll.PreviewMouseMove += (_, e) =>
            {
                if (!Dragging) return;
                if (!scroll.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) { Stop(); return; }
                Move(e.GetPosition(scroll));
                e.Handled = true;
            };
            scroll.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (!Dragging) return;
                e.Handled = true;
                Stop();
            };
            scroll.LostMouseCapture += (_, _) => anchor = null;
            scroll.LostKeyboardFocus += (_, _) => Stop();
            owner.Deactivated += Deactivated;
            scroll.PreviewMouseWheel += (_, e) =>
            {
                if (!CanPan) return;
                Stop();
                // Preserve normal vertical wheel behavior. A wide-only image still scrolls.
                if (scroll.ScrollableWidth > 0 && (scroll.ScrollableHeight == 0 || Keyboard.Modifiers == ModifierKeys.Shift))
                {
                    scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta * 0.4);
                    e.Handled = true;
                }
            };
            layer.PreviewKeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers == ModifierKeys.None && Navigate(e.Key)) e.Handled = true;
            };
        }

        private void Refresh()
        {
            if (!CanPan) Stop();
            if (Scroll.Focusable == CanPan) return;
            Scroll.Focusable = CanPan;
            Scroll.Cursor = CanPan ? Cursors.Hand : null;
            info.Text = CanPan ? metadata + L.Pick("  ·  Перетаскивание, стрелки, колесо", "  ·  Drag, arrows, wheel") : metadata;
            info.ToolTip = CanPan ? hint : null;
            AutomationProperties.SetHelpText(Scroll, CanPan ? hint : "");
        }

        internal void Begin(Point pointer)
        {
            if (!CanPan) { Stop(); return; }
            anchor = new Point(pointer.X + Scroll.HorizontalOffset, pointer.Y + Scroll.VerticalOffset);
        }

        internal void Move(Point pointer)
        {
            if (anchor is not Point origin || !CanPan) return;
            Scroll.ScrollToHorizontalOffset(Math.Clamp(origin.X - pointer.X, 0, Scroll.ScrollableWidth));
            Scroll.ScrollToVerticalOffset(Math.Clamp(origin.Y - pointer.Y, 0, Scroll.ScrollableHeight));
        }

        internal bool Navigate(Key key)
        {
            if (!CanPan) return false;
            switch (key)
            {
                case Key.Left: Scroll.LineLeft(); break;
                case Key.Right: Scroll.LineRight(); break;
                case Key.Up: Scroll.LineUp(); break;
                case Key.Down: Scroll.LineDown(); break;
                case Key.PageUp: Scroll.PageUp(); break;
                case Key.PageDown: Scroll.PageDown(); break;
                case Key.Home: Scroll.ScrollToHome(); break;
                case Key.End: Scroll.ScrollToEnd(); break;
                default: return false;
            }
            Stop();
            return true;
        }

        private void Stop()
        {
            anchor = null;
            if (Scroll.IsMouseCaptured) Scroll.ReleaseMouseCapture();
        }

        private void Deactivated(object? sender, EventArgs e) => Stop();

        public void Dispose()
        {
            owner.Deactivated -= Deactivated;
            actual = false;
            Refresh();
        }
    }

    private bool CurrentImage(ImageSession session, PreviewEntry entry) =>
        !closed && chatImages == session && session.Service == account && current?.Id == session.Room &&
        me?.Id == session.User && session.Entries.GetValueOrDefault(entry.Message.Id) == entry;

    private void ClearChatImages()
    {
        if (imageLayer != null) Dismiss();
        if (chatImages is not { } old) return;
        chatImages = null;
        Scroller.ScrollChanged -= ImageScrollChanged;
        old.Stop.Cancel();
        old.Stop.Dispose();
        foreach (var entry in old.Entries.Values)
        {
            if (entry.Button != null) entry.Button.Content = null;
            entry.Button = null;
            entry.Thumb = null;
        }
        old.Entries.Clear();
    }

    private void PrepareChatImages()
    {
        if (chatImages?.Service != account || chatImages?.Room != current?.Id || chatImages?.User != me?.Id)
            ClearChatImages();
        if (account == null || current == null || me == null || closed) return;
        if (chatImages == null)
        {
            chatImages = new ImageSession(account, current.Id, me.Id);
            Scroller.ScrollChanged += ImageScrollChanged;
        }
        var keep = messages.Where(m => m.File != null).ToHashSet();
        foreach (var entry in chatImages.Entries.Values)
        {
            if (!keep.Contains(entry.Message))
            {
                if (entry == viewedImage) Dismiss();
                if (entry.Button != null) entry.Button.Content = null;
                entry.Thumb = null;
                chatImages.Entries.Remove(entry.Message.Id);
            }
            entry.Button = null;
        }
    }

    private void AddChatImage(StackPanel body, ChatMessage message)
    {
        if (chatImages is not { } session || message.File is not { } file || !InlinePng.NamedPng(file) ||
            (message.RecipientId != null && message.RecipientId != session.User && message.SenderId != session.User)) return;
        if (!InlinePng.Eligible(file))
        {
            body.Children.Add(new TextBlock
            {
                Style = Look("Small"), Margin = new Thickness(0, 7, 0, 0),
                Text = L.Pick("Предпросмотр недоступен. Можно скачать файл.", "Preview unavailable. You can download the file.")
            });
            return;
        }
        if (!session.Entries.TryGetValue(message.Id, out var entry))
            session.Entries.Add(message.Id, entry = new PreviewEntry(message));
        var button = new Button
        {
            Style = Look("Soft"), MaxWidth = 308, MinWidth = 112, Height = 156, Padding = new Thickness(4),
            Margin = new Thickness(0, 6, 0, 0), Background = Color("Surface"), BorderBrush = Color("Outline"),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        button.Loaded += (_, _) => QueueImagePreviews();
        button.Click += async (_, _) =>
        {
            if (button != entry.Button || !CurrentImage(session, entry)) return;
            if (entry.Thumb != null) await OpenChatImage(session, entry);
            else
            {
                entry.Failed = false;
                DrawThumbnail(entry);
                QueueImagePreviews();
            }
        };
        entry.Button = button;
        DrawThumbnail(entry);
        body.Children.Add(button);
    }

    private void DrawThumbnail(PreviewEntry entry)
    {
        if (entry.Button is not { } button) return;
        if (entry.Thumb == null)
        {
            string label = entry.Failed
                ? L.Pick("Не удалось показать PNG. Нажмите, чтобы повторить, или скачайте файл.",
                    "Could not preview this PNG. Select to retry or download the file.")
                : L.Pick("Загрузка изображения…", "Loading image…");
            button.Content = new TextBlock
            {
                Text = label, TextAlignment = TextAlignment.Center, Margin = new Thickness(12),
                FontSize = 14, Foreground = Color("Muted")
            };
            AutomationProperties.SetName(button, entry.File.Name + " · " + label);
            button.IsEnabled = entry.Failed;
            button.ToolTip = entry.File.Name + " · " + label;
            return;
        }
        var grid = new Grid();
        var picture = new Image { Source = entry.Thumb, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        grid.Children.Add(picture);
        grid.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(200, 30, 34, 63)),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(7), Margin = new Thickness(6),
            Child = new TextBlock { Style = Look("Glyph"), Text = "\uE8A3", FontSize = 14, Foreground = Brushes.White }
        });
        button.Content = grid;
        button.ToolTip = L.Pick("Увеличить изображение", "Enlarge image");
        AutomationProperties.SetName(button, button.ToolTip + " · " + entry.File.Name);
        button.IsEnabled = true;
    }

    private void ImageScrollChanged(object sender, ScrollChangedEventArgs e) => QueueImagePreviews();

    private void QueueImagePreviews()
    {
        if (chatImages is not { } session || session.Queued || !session.Pump.IsCompleted) return;
        session.Queued = true;
        Dispatcher.InvokeAsync(() =>
        {
            session.Queued = false;
            if (session == chatImages && session.Pump.IsCompleted)
                session.Pump = PumpImages(session);
        }, DispatcherPriority.Background);
    }

    private bool InImageViewport(PreviewEntry entry)
    {
        if (entry.Button is not { ActualHeight: > 0 } button || !Scroller.IsAncestorOf(button)) return false;
        double top = button.TranslatePoint(new Point(), Scroller).Y;
        return top < Scroller.ActualHeight && top + button.ActualHeight > 0;
    }

    private async Task<BitmapSource> ReadChatImage(ImageSession session, Attachment file, bool preview, CancellationToken ct)
    {
        await imageDecoder.WaitAsync(ct);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            byte[] data = await session.Service.GetChatPng(file, timeout.Token);
            return await Task.Run(() => InlinePng.Decode(data, file.Size, preview, timeout.Token), timeout.Token);
        }
        finally { imageDecoder.Release(); }
    }

    private async Task PumpImages(ImageSession session)
    {
        // Only visible items, newest first. A re-render reuses both the current request
        // and completed thumbnails. Errors wait for an explicit retry.
        while (chatImages == session && !closed && imageLayer == null)
        {
            var entry = session.Entries.Values.LastOrDefault(x => x.Thumb == null && !x.Failed && InImageViewport(x));
            if (entry == null || !CurrentImage(session, entry)) return;
            try
            {
                var thumbnail = await ReadChatImage(session, entry.File, true, session.Stop.Token);
                if (!CurrentImage(session, entry)) continue;
                entry.Thumb = thumbnail;
                entry.LastUsed = ++session.Tick;
                if (session.Entries.Values.Count(x => x.Thumb != null) > MaxThumbnails)
                {
                    var oldest = session.Entries.Values.Where(x => x != entry && x.Thumb != null)
                        .OrderBy(InImageViewport).ThenBy(x => x.LastUsed).First();
                    oldest.Thumb = null;
                    // A very tall viewport may fit more than the cache. Avoid request
                    // churn by making that one image manual instead of evicting in a loop.
                    oldest.Failed = InImageViewport(oldest);
                    DrawThumbnail(oldest);
                }
            }
            catch (Exception)
            {
                if (!CurrentImage(session, entry)) continue;
                entry.Failed = true;
            }
            DrawThumbnail(entry);
        }
    }

    private async Task OpenChatImage(ImageSession session, PreviewEntry entry)
    {
        if (!CurrentImage(session, entry) || transfer != null || working || TutorialOpen || Shade.Visibility == Visibility.Visible)
            return;
        activePoll?.Cancel();
        HideNotice(null, EventArgs.Empty);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(session.Stop.Token);
        viewedImage = entry;
        viewerStop = request;
        var close = new Button
        {
            Style = Look("Soft"), Width = 40, Padding = new Thickness(5),
            Content = new TextBlock { Text = "\uE711", Style = Look("Glyph") },
            ToolTip = L.Pick("Закрыть (Esc)", "Close (Esc)")
        };
        AutomationProperties.SetName(close, (string)close.ToolTip);
        close.Click += (_, _) => Dismiss();
        var zoom = new Button
        {
            Style = Look("Bare"), Content = "100%", Margin = new Thickness(8, 0, 8, 0), IsEnabled = false,
            ToolTip = L.Pick("Исходный размер", "Actual size")
        };
        AutomationProperties.SetName(zoom, (string)zoom.ToolTip);
        var title = new TextBlock
        {
            Text = entry.File.Name, ToolTip = entry.File.Name, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis
        };
        var info = new TextBlock { Style = Look("Small"), Text = "PNG  ·  " + Bytes(entry.File.Size) };
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(zoom, Dock.Right);
        toolbar.Children.Add(close);
        toolbar.Children.Add(zoom);
        toolbar.Children.Add(new StackPanel { Children = { title, info } });
        var picture = new Image { Stretch = Stretch.Uniform };
        enlargedImage = picture;
        AutomationProperties.SetName(picture, entry.File.Name);
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        var scroll = new ScrollViewer
        {
            Content = picture, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
        AutomationProperties.SetName(scroll, L.Pick("Просмотр изображения", "Image viewer") + " · " + entry.File.Name);
        var status = new TextBlock
        {
            Text = L.Pick("Загрузка изображения…", "Loading image…"), Foreground = Color("Muted"),
            TextAlignment = TextAlignment.Center, Margin = new Thickness(18)
        };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var surface = new Border
        {
            Background = Color("Canvas"), CornerRadius = new CornerRadius(10), Padding = new Thickness(4),
            Child = new Grid { Children = { scroll, status } }
        };
        DockPanel.SetDock(toolbar, Dock.Top);
        var card = new Border
        {
            Background = Color("Surface"), Margin = new Thickness(14), Padding = new Thickness(12), CornerRadius = new CornerRadius(14),
            Child = new DockPanel { Children = { toolbar, surface } }
        };
        imageLayer = new Grid { Background = Brushes.Transparent, Children = { card } };
        imageLayer.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource == imageLayer) Dismiss(); };
        Shade.Children[0].Visibility = Visibility.Collapsed;
        Shade.Children.Add(imageLayer);
        Shade.Visibility = Visibility.Visible;
        SetEnabled();
        close.Focus();

        try
        {
            // Access is checked again by the server, even for an already cached thumbnail.
            var full = await ReadChatImage(session, entry.File, false, request.Token);
            if (!CurrentImage(session, entry) || viewerStop != request || request.IsCancellationRequested) return;
            status.Visibility = Visibility.Collapsed;
            picture.Source = full;
            info.Text = $"PNG  ·  {full.PixelWidth} × {full.PixelHeight}  ·  {Bytes(entry.File.Size)}";
            imageViewport = new ImageViewport(this, imageLayer, scroll, picture, zoom, info, full.PixelWidth, full.PixelHeight);
        }
        catch (Exception)
        {
            if (request.IsCancellationRequested || !CurrentImage(session, entry) || viewerStop != request) return;
            entry.Thumb = null;
            entry.Failed = true;
            DrawThumbnail(entry);
            status.Text = L.Pick("Не удалось открыть PNG. Закройте просмотр и повторите попытку или скачайте файл.",
                "Could not open this PNG. Close the preview and retry or download the file.");
        }
        finally
        {
            if (viewerStop == request) viewerStop = null;
        }
    }

    private void CloseChatImage()
    {
        if (imageLayer == null) return;
        imageViewport?.Dispose();
        imageViewport = null;
        viewerStop?.Cancel();
        viewerStop = null;
        viewedImage = null;
        if (enlargedImage != null) enlargedImage.Source = null;
        enlargedImage = null;
        Shade.Children.Remove(imageLayer);
        Shade.Children[0].Visibility = Visibility.Visible;
        imageLayer = null;
        QueueImagePreviews();
    }
}
