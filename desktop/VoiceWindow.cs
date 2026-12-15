using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SharedChat;

public partial class MainWindow
{
    private async void OnVoice(object sender, RoutedEventArgs e)
    {
        if (working || closed || !VoiceButton.IsEnabled || transfer != null || Shade.Visibility == Visibility.Visible ||
            current == null || account == null) return;
        if (attachment != null) { ShowNotice(ExistingAttachment().Message); return; }
        await Run(() =>
        {
            long saved = drafts.Values.Sum(d => d.File is { FullPath: null, Preview: null } voice ? voice.Size : 0L);
            if (saved + VoiceWave.HeaderSize + VoiceWave.MaxBytes > 64L * 1024 * 1024)
                throw new ChatError(L.Pick("Мало места для новой записи в черновиках. Отправьте или уберите одно из голосовых сообщений.",
                    "There is not enough room for a new recording in drafts. Send or remove a voice message first."));
            var room = current;
            var client = account;
            var recipient = selected?.Id;
            var draft = Draft.Text;
            var target = room.IsVault ? L.Pick("Файлы для ИИ", "AI Files")
                : room.Name + "  ·  " + (selected == null ? L.Pick("Всем в чате", "Everyone") : Display(selected));
            var window = new VoiceWindow(target, draft, Draft.MaxLength, TranscribeVoice) { Owner = this };
            if (window.ShowDialog() == true && window.Wav is byte[] wav && !closed &&
                client == account && room.Id == current?.Id && recipient == selected?.Id && Draft.Text == draft)
            {
                if (attachment != null) throw ExistingAttachment();
                attachment = LocalFile.Voice(wav);
                retry = null;
                Draft.Text = window.Caption;
                Draft.CaretIndex = Draft.Text.Length;
                DisplayFile();
            }
            return Task.CompletedTask;
        }, true);
    }

    private void AddVoicePlayback(StackPanel body, Attachment file)
    {
        if (!VoiceWave.Fits(file.Size) || !file.Name.StartsWith("Voice-", StringComparison.Ordinal) ||
            !file.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) return;
        var duration = VoiceWave.DisplayDuration((int)file.Size);
        var listen = new Button
        {
            Content = "▶   " + L.Pick("Прослушать", "Play voice message") + "   " + duration,
            Margin = new Thickness(0, 7, 0, 0)
        };
        listen.Click += async (_, _) => await Run(async () =>
        {
            if (account == null || current == null || transfer != null || Shade.IsVisible) return;
            var client = account;
            var room = current;
            var data = await client.Download(file.Id);
            if (closed || client != account || room.Id != current?.Id) return;
            if (data.Name != file.Name || data.Data.LongLength != file.Size || !VoiceWave.Valid(data.Data))
                throw new ChatError(L.Pick("Файл не соответствует формату голосовых сообщений.",
                    "This file is not a valid voice message."));
            new VoiceWindow(file.Name, data.Data) { Owner = this }.ShowDialog();
        });
        body.Children.Add(listen);
    }
}

internal sealed partial class VoiceWindow : Window
{
    private readonly StackPanel panel = new() { Margin = new Thickness(24) };
    private readonly TextBlock time = new() { FontSize = 25, FontWeight = FontWeights.SemiBold };
    private readonly ProgressBar bar = new() { Height = 6, BorderThickness = new Thickness(0), Margin = new Thickness(0, 10, 0, 15) };
    private readonly Button record = new() { Content = L.Pick("Начать запись", "Start recording") };
    private readonly Button play = new() { Content = L.Pick("Прослушать", "Play") };
    private readonly Button transcribe = new();
    private readonly Button attach = new() { Content = L.Pick("В черновик", "Add to draft") };
    private readonly CheckBox automatic = new()
    {
        Content = L.Pick("Расшифровать после записи на этом ПК", "Transcribe on this PC after recording"),
        Margin = new Thickness(0, 16, 0, 0)
    };
    private readonly TextBlock privacy = new();
    private readonly TextBlock status = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock lengthWarning = new() { Visibility = Visibility.Collapsed };
    private readonly TextBox caption = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 75, MaxHeight = 140,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly Stopwatch clock = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private VoiceCapture? capture;
    private SoundPlayer? player;
    private CancellationTokenSource? recognition;
    private bool finished;
    private bool offerDownload;
    private bool recognized;
    internal byte[]? Wav { get; private set; }
    internal string Caption => caption.Text;

    private VoiceWindow(string subtitle, bool listenOnly)
    {
        Title = L.Pick("Голосовое сообщение", "Voice message");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = Math.Min(490, SystemParameters.WorkArea.Width);
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "Ink");
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = Title, Style = (Style)FindResource("Title") });
        panel.Children.Add(new TextBlock
        {
            Text = subtitle, Style = (Style)FindResource("Small"), Margin = new Thickness(0, 3, 0, 18)
        });
        time.SetResourceReference(ForegroundProperty, "Accent");
        panel.Children.Add(time);
        bar.SetResourceReference(ForegroundProperty, "Accent");
        bar.SetResourceReference(BackgroundProperty, "Tint");
        panel.Children.Add(bar);
        var actions = new WrapPanel();
        panel.Children.Add(actions);
        play.Click += (_, _) => TogglePlayback();
        if (!listenOnly)
        {
            record.Click += (_, _) => ToggleRecording();
            actions.Children.Add(record);
            play.SetResourceReference(StyleProperty, "Soft");
            play.Margin = new Thickness(0, 0, 8, 0);
            transcribe.SetResourceReference(StyleProperty, "Soft");
            transcribe.Click += async (_, _) =>
            {
                if (recognition == null) await Transcribe(offerDownload);
                else recognition.Cancel();
            };
        }
        actions.Children.Add(play);
        if (!listenOnly)
        {
            actions.Children.Add(transcribe);
            automatic.SetResourceReference(ForegroundProperty, "Ink");
            panel.Children.Add(automatic);
            privacy.SetResourceReference(StyleProperty, "Small");
            privacy.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(privacy);
        }
        panel.Children.Add(status);
        if (!listenOnly)
        {
            string label = L.Pick("Расшифровка или подпись", "Transcript or caption");
            panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 6) });
            AutomationProperties.SetName(caption, label);
            panel.Children.Add(new Border { Style = (Style)FindResource("Round"), Child = caption });
            panel.Children.Add(lengthWarning);
            panel.Children.Add(new TextBlock
            {
                Text = L.Pick("Проверьте текст. Запись и подпись отправятся вместе, когда вы нажмёте «Отправить» в чате.",
                    "Review the text. Audio and caption will be sent together when you select Send in the chat."),
                Style = (Style)FindResource("Small"), Margin = new Thickness(0, 8, 0, 0)
            });
        }
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        footer.Children.Add(new Button
        {
            IsCancel = true, Style = (Style)FindResource("Bare"), Margin = new Thickness(0, 0, 12, 0),
            Content = listenOnly ? L.Pick("Закрыть", "Close") : L.Pick("Отмена", "Cancel")
        });
        if (!listenOnly)
        {
            attach.Click += (_, _) => { if (Wav != null && recognition == null) DialogResult = true; };
            footer.Children.Add(attach);
        }
        panel.Children.Add(footer);
        timer.Tick += (_, _) =>
        {
            if (clock.Elapsed < Duration) UpdateProgress(clock.Elapsed);
            else if (capture != null) ToggleRecording();
            else StopPlayback();
        };
        Closed += (_, _) =>
        {
            finished = true;
            timer.Stop();
            capture?.Dispose();
            StopPlayback();
            recognition?.Cancel();
        };
    }

    // Called only after an explicit click on a message and validation of the downloaded WAV.
    internal VoiceWindow(string title, byte[] audio) : this(title, true)
    {
        Wav = audio;
        ContentRendered += (_, _) => TogglePlayback();
    }

    internal VoiceWindow(string target, string draft, int maxLength, bool auto) : this(target, false)
    {
        caption.MaxLength = maxLength;
        lengthWarning.Text = L.Pick($"Сократите текст до {maxLength} символов.", $"Shorten the caption to {maxLength} characters.");
        caption.Text = draft;
        caption.TextChanged += (_, _) => UpdateAttach();
        automatic.IsChecked = auto;
        RefreshControls();
        UpdateProgress(TimeSpan.Zero);
    }

    private TimeSpan Duration => Wav == null ? TimeSpan.FromSeconds(VoiceWave.MaxSeconds) : VoiceWave.Duration(Wav.Length);

    private void UpdateProgress(TimeSpan elapsed)
    {
        time.Text = elapsed.ToString(@"mm\:ss") + " / " + (Wav == null ? Duration.ToString(@"mm\:ss") : VoiceWave.DisplayDuration(Wav.Length));
        bar.Maximum = Duration.TotalMilliseconds;
        bar.Value = elapsed.TotalMilliseconds;
    }

    private void UpdateAttach()
    {
        attach.IsEnabled = Wav != null && recognition == null && caption.Text.Length <= caption.MaxLength;
        lengthWarning.Visibility = caption.Text.Length > caption.MaxLength ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshControls()
    {
        bool ready = Wav != null;
        record.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        play.Visibility = transcribe.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        offerDownload = !VoiceWhisper.IsCached;
        automatic.Visibility = ready || offerDownload ? Visibility.Collapsed : Visibility.Visible;
        automatic.IsEnabled = capture == null;
        caption.IsReadOnly = recognition != null;
        privacy.Text = offerDownload
            ? L.Pick("Для расшифровки можно скачать whisper.cpp с GitHub и модель с Hugging Face (около 66 МиБ). Запись останется на ПК до отправки.",
                "For transcription, you can download whisper.cpp from GitHub and a model from Hugging Face (about 66 MiB). Audio stays on this PC until you send it.")
            : L.Pick("Whisper распознаёт речь на этом ПК без интернета.", "Whisper transcribes speech offline on this PC.");
        transcribe.IsEnabled = !recognized;
        transcribe.Content = recognition != null ? L.Pick("Отменить расшифровку", "Cancel transcription")
            : recognized ? L.Pick("Расшифровано", "Transcribed")
            : offerDownload ? L.Pick("Скачать и расшифровать", "Download and transcribe")
            : L.Pick("Расшифровать", "Transcribe");
        UpdateAttach();
    }

    private async void ToggleRecording()
    {
        if (finished || Wav != null) return;
        try
        {
            if (capture == null)
            {
                capture = VoiceCapture.Start();
                clock.Restart();
                timer.Start();
                record.Content = L.Pick("Остановить запись", "Stop recording");
                status.Text = L.Pick("Идёт запись с микрофона по умолчанию.", "Recording from the default microphone.");
                automatic.IsEnabled = false;
                return;
            }
            timer.Stop();
            var recorder = capture;
            capture = null;
            Wav = recorder.Finish();
            status.Text = L.Pick("Запись готова.", "Recording ready.");
        }
        catch (Exception ex)
        {
            timer.Stop();
            capture?.Dispose();
            capture = null;
            record.Content = L.Pick("Начать запись", "Start recording");
            status.Text = ex is ChatError ? ex.Message : L.Pick("Микрофон недоступен.", "Microphone unavailable.");
        }
        UpdateProgress(TimeSpan.Zero);
        RefreshControls();
        if (Wav != null && automatic.IsChecked == true && !offerDownload)
            await Transcribe(false);
    }

    internal static string AppendTranscript(string draft, string transcript) =>
        (draft.Length == 0 ? "" : draft + Environment.NewLine) + transcript.Trim();

    private async Task Transcribe(bool allowDownload)
    {
        if (Wav == null || recognition != null || recognized || finished) return;
        using var request = new CancellationTokenSource();
        recognition = request;
        var progress = new Progress<string>(text =>
        {
            if (!finished && recognition == request && !request.IsCancellationRequested) status.Text = text;
        });
        try
        {
            status.Text = L.Pick("Подготовка расшифровки…", "Preparing transcription…");
            RefreshControls();
            var text = await VoiceWhisper.TranscribeAsync(Wav, progress, request.Token, allowDownload);
            request.Token.ThrowIfCancellationRequested();
            if (finished) return;
            if (string.IsNullOrWhiteSpace(text)) throw new ChatError(L.Pick("Не удалось разобрать речь.", "No speech detected."));
            recognized = true;
            caption.Text = AppendTranscript(caption.Text, text);
            status.Text = L.Pick("Расшифровка готова. Текст можно изменить.", "Transcript ready. You can edit the text.");
            caption.CaretIndex = caption.Text.Length;
            caption.ScrollToEnd();
        }
        catch (OperationCanceledException) { if (!finished) status.Text = L.Pick("Расшифровка отменена.", "Transcription canceled."); }
        catch (Exception ex)
        {
            if (!finished) status.Text = ex is ChatError ? ex.Message :
                L.Pick("Не удалось распознать речь. Запись можно отправить с собственной подписью.",
                    "Transcription failed. You can still add a caption and send the recording.");
        }
        finally
        {
            recognition = null;
            if (!finished) RefreshControls();
        }
    }

    private void TogglePlayback()
    {
        if (finished || Wav == null || capture != null) return;
        if (player != null) { StopPlayback(); return; }
        try
        {
            player = new SoundPlayer(new MemoryStream(Wav, writable: false));
            player.Play();
            clock.Restart();
            timer.Start();
            play.Content = L.Pick("Остановить", "Stop");
            UpdateProgress(TimeSpan.Zero);
        }
        catch
        {
            StopPlayback();
            status.Text = L.Pick("Не удалось воспроизвести запись. Проверьте устройство вывода.",
                "Could not play audio. Check the output device.");
        }
    }

    private void StopPlayback()
    {
        if (player == null) return;
        timer.Stop();
        player.Stop();
        player.Stream?.Dispose();
        player.Dispose();
        player = null;
        if (finished) return;
        play.Content = L.Pick("Прослушать", "Play");
        UpdateProgress(TimeSpan.Zero);
    }
}
