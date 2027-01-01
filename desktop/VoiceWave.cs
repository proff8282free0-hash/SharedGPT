using System.IO;
using System.Runtime.InteropServices;

namespace SharedChat;

// The recorder, local recognizer and player share exactly one PCM format.
internal static class VoiceWave
{
    internal const int SampleRate = 16_000;
    internal const int BytesPerSecond = SampleRate * 2;
    internal const int MaxSeconds = 5 * 60;
    internal const int MaxBytes = MaxSeconds * BytesPerSecond;
    internal const int HeaderSize = 44;

    internal static bool Fits(long size) => size is >= HeaderSize + BytesPerSecond / 4 and <= HeaderSize + MaxBytes
        && size % 2 == 0;

    internal static bool Eligible(Attachment file) =>
        Fits(file.Size) && Guid.TryParseExact(file.Id, "D", out _) &&
        file.Name is { Length: > 10 and <= 180 } name && name.StartsWith("Voice-", StringComparison.Ordinal) &&
        name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(['/', '\\', ':']) < 0 &&
        !name.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format);

    private static void Header(byte[] wav, int pcmBytes)
    {
        using var writer = new BinaryWriter(new MemoryStream(wav, 0, HeaderSize));
        writer.Write("RIFF"u8);
        writer.Write(36 + pcmBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16); // PCM fmt chunk
        writer.Write((ushort)1);
        writer.Write((ushort)1); // mono
        writer.Write(SampleRate);
        writer.Write(BytesPerSecond);
        writer.Write((ushort)2); // sample size
        writer.Write((ushort)16);
        writer.Write("data"u8);
        writer.Write(pcmBytes);
    }

    internal static byte[] Create(int pcmBytes)
    {
        if (!Fits((long)HeaderSize + pcmBytes))
            throw new ChatError(L.Pick("Запись слишком короткая или прервалась. Попробуйте ещё раз.",
                "Recording was too short or interrupted. Try again."));
        var wav = new byte[HeaderSize + pcmBytes];
        Header(wav, pcmBytes);
        return wav;
    }

    // Never pass a downloaded file to the audio subsystem based solely on a name or extension.
    internal static bool ValidHeader(ReadOnlySpan<byte> prefix, long size)
    {
        if (!Fits(size) || prefix.Length < HeaderSize) return false;
        var expected = new byte[HeaderSize];
        Header(expected, (int)size - HeaderSize);
        return prefix[..HeaderSize].SequenceEqual(expected);
    }

    internal static bool Valid(byte[] wav) => ValidHeader(wav, wav.LongLength);

    internal static TimeSpan Duration(int size) =>
        TimeSpan.FromSeconds((size - HeaderSize) / (double)BytesPerSecond);

    internal static string DisplayDuration(int size) =>
        TimeSpan.FromSeconds(Math.Ceiling(Duration(size).TotalSeconds)).ToString(@"mm\:ss");
}

internal sealed partial class ChatService
{
    // Five minutes of PCM crosses the 5 MiB limit of the single-response download.
    // GetPart authenticates every request and verifies the returned part length.
    internal async Task<byte[]> GetVoice(Attachment file, Action<TransferStep> progress, CancellationToken ct)
    {
        static ChatError Invalid() => new(L.Pick("Файл не соответствует формату голосовых сообщений.",
            "This file is not a valid voice message."));
        ct.ThrowIfCancellationRequested();
        if (!VoiceWave.Eligible(file)) throw Invalid();
        var wav = new byte[(int)file.Size];
        for (int offset = 0, part = 1; offset < file.Size; part++)
        {
            int length = PartLength(file.Size, offset);
            var chunk = await WithRetry(() => GetPart(file.Id, part, length, ct), new(offset), progress, ct);
            ct.ThrowIfCancellationRequested();
            if (offset == 0 && !VoiceWave.ValidHeader(chunk, file.Size)) throw Invalid();
            chunk.CopyTo(wav, offset);
            offset += length;
            progress(new(offset));
            ct.ThrowIfCancellationRequested();
        }
        return wav;
    }
}

// A single bounded input buffer. WinMM owns it from waveInAddBuffer through reset/unprepare.
// No callbacks into managed code, temporary files or device access before explicit Start.
internal sealed class VoiceCapture : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Format, Channels;
        public uint SampleRate, BytesPerSecond;
        public ushort Alignment, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public nint Data;
        public uint Length, Recorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next;
        public nuint Reserved;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInOpen(out nint handle, uint id, ref WaveFormat format, nint callback, nint instance, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInPrepareHeader(nint handle, nint header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInAddBuffer(nint handle, nint header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInStart(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInStop(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInReset(nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInUnprepareHeader(nint handle, nint header, uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInClose(nint handle);

    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<WaveHeader>();
    private nint device;
    private nint buffer;
    private bool prepared;

    private VoiceCapture() { }

    private static void Check(uint result)
    {
        if (result != 0)
            throw new ChatError(L.Pick("Не удалось записать звук. Проверьте микрофон по умолчанию и доступ к нему в параметрах Windows.",
                "Could not record audio. Check the default microphone and microphone access in Windows settings."));
    }

    internal static VoiceCapture Start()
    {
        var capture = new VoiceCapture();
        try
        {
            WaveFormat format = new()
            {
                Format = 1, Channels = 1, SampleRate = VoiceWave.SampleRate,
                BytesPerSecond = VoiceWave.BytesPerSecond, Alignment = 2, Bits = 16
            };
            Check(waveInOpen(out var handle, uint.MaxValue, ref format, 0, 0, 0)); // WAVE_MAPPER
            capture.device = handle;
            capture.buffer = Marshal.AllocHGlobal((int)HeaderSize + VoiceWave.MaxBytes);
            WaveHeader header = new() { Data = capture.buffer + (int)HeaderSize, Length = VoiceWave.MaxBytes };
            Marshal.StructureToPtr(header, capture.buffer, false);
            Check(waveInPrepareHeader(handle, capture.buffer, HeaderSize));
            capture.prepared = true;
            Check(waveInAddBuffer(handle, capture.buffer, HeaderSize));
            Check(waveInStart(handle));
            return capture;
        }
        catch
        {
            capture.Dispose();
            throw;
        }
    }

    internal byte[] Finish()
    {
        try
        {
            Check(waveInStop(device));
            Check(waveInReset(device));
            var header = Marshal.PtrToStructure<WaveHeader>(buffer);
            var wav = VoiceWave.Create(checked((int)header.Recorded));
            Marshal.Copy(buffer + (int)HeaderSize, wav, VoiceWave.HeaderSize, (int)header.Recorded);
            return wav;
        }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        if (device == 0) return;
        waveInReset(device);
        // A failing driver can still own the memory. Never free it under an active device.
        bool released = !prepared || waveInUnprepareHeader(device, buffer, HeaderSize) == 0;
        waveInClose(device);
        device = 0;
        if (released && buffer != 0) Marshal.FreeHGlobal(buffer);
        buffer = 0;
    }
}
