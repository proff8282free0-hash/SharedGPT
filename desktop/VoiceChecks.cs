#if SHARED_GPT_SMOKE
using System.Buffers.Binary;
using System.IO;
using System.Windows;

namespace SharedChat;

// Purely synthetic PCM. No microphone, sound output, network, model or account access.
internal static class VoiceChecks
{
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
        foreach (int size in new[] { -1, 0, 7_998, 8_001, 3_840_002, int.MaxValue })
        {
            bool rejected = false;
            try { VoiceWave.Create(size); }
            catch (ChatError) { rejected = true; }
            Check(rejected, "reject payload " + size);
        }
        Check(VoiceWave.Valid(VoiceWave.Create(8_000)), "shortest");
        var full = VoiceWave.Create(3_840_000);
        Check(VoiceWave.Valid(full) && full.Length <= ChatService.Limit &&
            VoiceWave.Duration(full.Length) == TimeSpan.FromMinutes(2), "longest");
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
        VoiceWindow.CheckPreview(wav);
    }
}

internal sealed partial class VoiceWindow
{
    internal static void CheckPreview(byte[] wav)
    {
        // Never show a dialog, start capture/playback or call the recognizer in the smoke run.
        var editor = new VoiceWindow("Room · Recipient", "Before", 15, false);
        try
        {
            if (editor.capture != null || editor.player != null || editor.attach.IsEnabled ||
                editor.recognition != null || editor.automatic.IsChecked != false || editor.Caption != "Before")
                throw new Exception("Voice editor must wait for a user gesture");
            editor.Wav = wav;
            editor.RefreshControls();
            if (!editor.attach.IsEnabled || editor.play.Visibility != Visibility.Visible ||
                editor.record.Visibility == Visibility.Visible || editor.transcribe.Visibility != Visibility.Visible)
                throw new Exception("Voice preview controls");
            editor.caption.Text = AppendTranscript(editor.Caption, "A long transcript");
            if (editor.attach.IsEnabled || editor.lengthWarning.Visibility != Visibility.Visible)
                throw new Exception("Overlong caption accepted");
            editor.caption.Text = "Edited";
            if (!editor.attach.IsEnabled || editor.Caption != "Edited" || editor.lengthWarning.Visibility != Visibility.Collapsed)
                throw new Exception("Voice caption edit");
        }
        finally { editor.Close(); }
    }
}
#endif
