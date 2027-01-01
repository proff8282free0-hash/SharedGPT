#if SHARED_GPT_SMOKE
using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SharedChat;

// Purely synthetic PCM. No microphone, sound output, network, model or account access.
internal static class VoiceChecks
{
    internal static byte[] FiveMinutes()
    {
        var wav = VoiceWave.Create(9_600_000);
        // Distinct samples on each side of the part boundary, including the end of the WAV.
        for (int i = 44; i < wav.Length; i += 2)
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(i), (short)((i / 2 % 317) * 40 - 6320));
        return wav;
    }

    internal static void Run()
    {
        static void Check(bool success, string label)
        {
            if (!success) throw new InvalidOperationException("Voice smoke failed: " + label);
        }

        var wav = VoiceWave.Create(32_000);
        for (int i = 0; i < 16_000; i++)
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + 2 * i), (short)(8000 * Math.Sin(i * Math.PI * 440 / 8000)));
        Check(VoiceWave.Valid(wav) && VoiceWave.Duration(wav.Length) == TimeSpan.FromSeconds(1), "one second");
        Check(wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
            BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4)) == 32_036 &&
            wav.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8) &&
            BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(16)) == 16 &&
            BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20)) == 1 &&
            BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22)) == 1 &&
            BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)) == 16_000 &&
            BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28)) == 32_000 &&
            BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(32)) == 2 &&
            BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)) == 16 &&
            wav.AsSpan(36, 4).SequenceEqual("data"u8) &&
            BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)) == 32_000, "PCM header");
        for (int i = 0; i < 44; i++)
        {
            wav[i] ^= 1;
            Check(!VoiceWave.Valid(wav), "reject malformed header " + i);
            wav[i] ^= 1;
        }
        Check(!VoiceWave.Valid([]) && !VoiceWave.Valid(wav[..^2]) && !VoiceWave.Valid([.. wav, 0, 0]), "truncated or padded");
        foreach (int size in new[] { -1, 0, 7_998, 8_001, 9_600_001, 9_600_002, int.MaxValue })
        {
            bool rejected = false;
            try { VoiceWave.Create(size); }
            catch (ChatError) { rejected = true; }
            Check(rejected, "reject payload " + size);
        }
        Check(VoiceWave.Valid(VoiceWave.Create(8_000)), "shortest");
        foreach (int size in new[] { 3_840_000, 3_840_002, 5_242_834, 5_242_836, 5_242_838, 9_599_998 })
            Check(VoiceWave.Valid(VoiceWave.Create(size)), "valid payload " + size);
        var full = FiveMinutes();
        Check(VoiceWave.Valid(full) && full.Length == 9_600_044 && VoiceWave.MaxSeconds == 300 &&
            VoiceWave.Duration(full.Length) == TimeSpan.FromMinutes(5) &&
            VoiceWave.DisplayDuration(full.Length) == "05:00" &&
            VoiceWave.DisplayDuration(3_840_044) == "02:00", "five minutes and old duration");
        Check(VoiceWhisper.RecognitionTimeout(full.Length) == TimeSpan.FromMinutes(25) &&
            VoiceWhisper.RecognitionTimeout(3_840_044) == TimeSpan.FromMinutes(10), "recognition budget");
        Check(ChatService.PartLength(full.Length, 0) == 5_242_880 &&
            ChatService.PartLength(full.Length, 5_242_880) == 4_357_164 &&
            VoiceWave.ValidHeader(full.AsSpan(0, 5_242_880), full.Length) &&
            !VoiceWave.ValidHeader(full.AsSpan(0, 43), full.Length) &&
            !VoiceWave.ValidHeader(wav, full.Length) && !VoiceWave.Fits(long.MaxValue), "multipart limits");
        var info = new Attachment(Guid.NewGuid().ToString("D"), "Voice-test.wav", full.Length);
        Check(VoiceWave.Eligible(info) && !VoiceWave.Eligible(info with { Size = full.Length + 2 }) &&
            !VoiceWave.Eligible(info with { Id = "../missing" }) && !VoiceWave.Eligible(info with { Name = "Voice-test.wav.exe" }) &&
            !VoiceWave.Eligible(info with { Name = "Voice-\u202etest.wav" }) && !VoiceWave.Eligible(info with { Name = "Voice-\ntest.wav" }),
            "playback limits");
        var oversized = new byte[full.Length + 2];
        full.CopyTo(oversized, 0);
        BinaryPrimitives.WriteInt32LittleEndian(oversized.AsSpan(4), oversized.Length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(oversized.AsSpan(40), oversized.Length - 44);
        Check(!VoiceWave.Valid(oversized), "reject one excess sample despite correct RIFF sizes");
        try { LocalFile.Voice(oversized); throw new Exception("Oversized recording became a draft"); }
        catch (ChatError) { }
        Check(VoiceWindow.AppendTranscript("", "  Test  ") == "Test" &&
            VoiceWindow.AppendTranscript("Текст", "Речь") == "Текст" + Environment.NewLine + "Речь", "caption");
        var file = LocalFile.Voice(wav);
        Check(file.FullPath == null && file.Size == wav.Length && file.Preview == null &&
            file.Name.StartsWith("Voice-", StringComparison.Ordinal) &&
            file.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase), "in-memory attachment");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var input = file.Open();
            using var output = new MemoryStream();
            input.CopyTo(output);
            Check(output.ToArray().AsSpan().SequenceEqual(wav), "unchanged bytes on retry");
        }
        VoiceWindow.CheckPreview(full);
        Console.WriteLine("OK voice PCM 0.25–300 s, 5 MiB boundary, oversized WAV rejected, timer, mock transcription");
    }
}

internal sealed partial class VoiceWindow
{
    internal static void CheckPreview(byte[] wav)
    {
        // Never show a dialog, start capture/playback or call the real recognizer.
        var editor = new VoiceWindow("Room · Recipient", "Before", 15, false, text =>
        {
            if (text == "Before") throw new ChatError("pending retry");
        });
        try
        {
            if (editor.capture != null || editor.player != null || editor.attach.IsEnabled ||
                editor.recognition != null || editor.automatic.IsChecked != false || editor.Caption != "Before" ||
                editor.time.Text != "00:00 / 05:00" || editor.attach.Visibility != Visibility.Collapsed)
                throw new Exception("Voice editor must wait for a user gesture");
            CheckLayout(editor, editor.record);
            if (editor.UpdateProgress(TimeSpan.FromMilliseconds(299_999)) ||
                !editor.UpdateProgress(TimeSpan.FromMinutes(5)) ||
                !editor.UpdateProgress(TimeSpan.FromMinutes(6)) || editor.bar.Value != 300_000 ||
                editor.time.Text != "05:00 / 05:00") throw new Exception("Voice timer boundary");
            editor.Wav = wav;
            editor.RefreshControls();
            if (!editor.attach.IsEnabled || editor.play.Visibility != Visibility.Visible ||
                editor.record.Visibility == Visibility.Visible || editor.transcribe.Visibility != Visibility.Visible)
                throw new Exception("Voice preview controls");
            CheckLayout(editor, editor.play, editor.transcribe, editor.attach);
            editor.attach.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (editor.status.Text != "pending retry" || editor.Wav != wav || editor.finished)
                throw new Exception("Rejected caption closed the recording editor");
            editor.Transcribe(false, (_, _, _, _) =>
            {
                editor.recognition!.Cancel();
                return Task.FromResult("late transcript");
            }).GetAwaiter().GetResult();
            if (editor.recognized || editor.Caption != "Before" || !editor.attach.IsEnabled || editor.caption.IsReadOnly ||
                editor.recognition != null || editor.Wav != wav) throw new Exception("Canceled transcription changed the voice draft");
            editor.Transcribe(false, (data, _, token, download) =>
            {
                if (token.IsCancellationRequested || download || data.Length != 9_600_044 || !data.AsSpan().SequenceEqual(wav))
                    throw new Exception("Wrong local transcription input");
                return Task.FromResult("OK");
            }).GetAwaiter().GetResult();
            if (!editor.recognized || editor.Caption != "Before" + Environment.NewLine + "OK")
                throw new Exception("Synthetic transcript lost");
            editor.caption.Text = AppendTranscript(editor.Caption, "A long transcript");
            if (editor.attach.IsEnabled || editor.lengthWarning.Visibility != Visibility.Visible)
                throw new Exception("Overlong caption accepted");
            editor.caption.MaxLength = 100;
            foreach (string marker in new[] { " [SharedGPT:Codex]", "[sharedgpt:classic]", "  [SharedGPT:Help]" })
            {
                editor.caption.Text = marker + Environment.NewLine + "Test";
                if (editor.attach.IsEnabled || editor.lengthWarning.Text != TaskWarning ||
                    editor.lengthWarning.Visibility != Visibility.Visible || editor.Wav != wav)
                    throw new Exception("Invalid task caption accepted or recording lost");
            }
            editor.caption.Text = "Edited";
            if (!editor.attach.IsEnabled || editor.Caption != "Edited" || editor.lengthWarning.Visibility != Visibility.Collapsed)
                throw new Exception("Voice caption edit");
        }
        finally { editor.Close(); }
        var viewer = new VoiceWindow("Voice-test.wav", wav);
        try
        {
            if (viewer.time.Text != "00:00 / 05:00" || viewer.player != null ||
                viewer.UpdateProgress(TimeSpan.FromSeconds(120)) || viewer.time.Text != "02:00 / 05:00" ||
                !viewer.UpdateProgress(TimeSpan.FromSeconds(300))) throw new Exception("Long playback timer");
        }
        finally { viewer.Close(); }
    }

    private static void CheckLayout(VoiceWindow window, params Button[] buttons)
    {
        var root = (FrameworkElement)window.Content;
        var viewport = new Size(450, 390);
        root.Measure(viewport);
        root.Arrange(new Rect(viewport));
        root.UpdateLayout();
        foreach (var button in buttons)
        {
            var origin = button.TranslatePoint(default, root);
            if (button.Visibility != Visibility.Visible || !button.IsEnabled || button.ActualHeight < 38 ||
                button.ActualWidth < 90 || origin.Y < 0 || origin.Y + button.ActualHeight > root.ActualHeight + 1 ||
                origin.X < 0 || origin.X + button.ActualWidth > root.ActualWidth + 1)
                throw new Exception("Voice action unavailable: " + button.Content);
        }
    }
}

public partial class MainWindow
{
    // Called only by the isolated loopback smoke project, following the original short voice message.
    private async Task CheckLongVoice(ChatService recipient, ChatService observer, string recipientId)
    {
        var previous = messages.Last().File!;
        var shortWav = await recipient.GetVoice(previous, _ => { }, CancellationToken.None);
        if (!VoiceWave.Valid(shortWav) || shortWav.Length != 32_044) throw new Exception("Short voice playback");
        var wav = VoiceChecks.FiveMinutes();
        attachment = LocalFile.Voice(wav);
        Draft.Text = "Five minutes · 05:00";
        DisplayFile();
        await SendDraft();
        var sent = (await recipient.Read(current!.Id)).Messages.Last();
        if (sent.File is not Attachment file || file.Size != wav.Length || sent.RecipientId != recipientId ||
            sent.Text != "Five minutes · 05:00" || attachment != null || Draft.Text != "")
            throw new Exception("Five-minute private voice draft or recipient");
        var controls = new StackPanel();
        AddVoicePlayback(controls, file);
        if (controls.Children.OfType<Button>().Single().Content?.ToString()?.Contains("05:00") != true)
            throw new Exception("Missing five-minute player");
        using var cancel = new CancellationTokenSource();
        try
        {
            await recipient.GetVoice(file, step => { if (step.Done == ChatService.Limit) cancel.Cancel(); }, cancel.Token);
            throw new Exception("Voice download ignored cancellation");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        var received = new List<long>();
        var audio = await recipient.GetVoice(file, step => received.Add(step.Done), CancellationToken.None);
        if (!received.Contains(5_242_880) || received.Last() != 9_600_044 || !audio.AsSpan().SequenceEqual(wav))
            throw new Exception("Multipart voice data mismatch");
        try { await observer.GetVoice(file, _ => { }, CancellationToken.None); throw new Exception("Voice leaked"); }
        catch (ChatError) { }
        Console.WriteLine("OK private 05:00 voice, two parts, cancellation, retry, byte equality and third-party denial");
    }
}
#endif
