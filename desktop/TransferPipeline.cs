using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;

namespace SharedChat;

internal sealed partial class ChatService
{
    // The server can advertise a smaller window, including the legacy single writer.
    // Upload memory stays bounded by six reusable 5 MiB buffers per transfer.
    private const int UploadLimit = 6;
    private const int DownloadLimit = 3;

    // Fixed Content-Length keeps the existing binary endpoint. Stream in small
    // writes to report useful bytes while the first part is still in flight.
    private sealed class PartContent(byte[] bytes, int length, Action<int> sent) : HttpContent
    {
        protected override bool TryComputeLength(out long size) { size = length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            for (int offset = 0; offset < length;)
            {
                var chunk = bytes.AsMemory(offset, Math.Min(65536, length - offset));
                await stream.WriteAsync(chunk, ct).ConfigureAwait(false);
                offset += chunk.Length;
                sent(offset);
            }
        }
    }

    // One lane owns one buffer until its request and all retries have stopped.
    // The transport can report concurrently, so only update counters there.
    // UI callbacks are serialized on the caller's context, including retries.
    private sealed class PartWindow(long size, Action<TransferStep> progress)
    {
        private readonly object gate = new();
        private readonly int[] high = new int[checked((int)((size - 1) / Limit + 1))];
        private readonly bool[] ready = new bool[checked((int)((size - 1) / Limit + 1))];
        private readonly int[] retries = new int[Math.Max(UploadLimit, DownloadLimit)];
        private long transferred, confirmed, last;
        private int consecutive, next;

        private void Observe(int index, int bytes)
        {
            lock (gate)
            {
                if (bytes <= high[index]) return;
                transferred += bytes - high[index];
                high[index] = bytes;
            }
        }

        private void Report()
        {
            last = transferred;
            progress(new(confirmed, retries.Max(), Transferred: transferred));
        }

        private void Finish(int index, CancellationToken ct)
        {
            lock (gate)
            {
                ready[index] = true;
                while (consecutive < ready.Length && ready[consecutive])
                {
                    ct.ThrowIfCancellationRequested();
                    confirmed = Math.Min(size, ++consecutive * (long)Limit);
                    Report();
                }
            }
        }

        internal async Task Run(int parallel, bool uploading,
            Func<int, int, byte[], Action<int>, Action<TransferStep>, CancellationToken, Task> transferPart,
            CancellationToken ct)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = stop.Token;
            ExceptionDispatchInfo? primary = null;
            int width = Math.Min(Math.Clamp(parallel, 1, uploading ? UploadLimit : DownloadLimit), high.Length);

            // Measure three real parts instead of inferring bandwidth from the adapter,
            // OS or VPN. Keep three writers on slow links. Only allocate more buffers
            // when the first three parts are acknowledged in under ten seconds, without retries.
            // If congestion or a transport error appears later, excess lanes finish their current
            // part and leave the queue to the original three lanes.
            const int initial = 3;
            var expand = uploading && width > initial
                ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                : null;
            int samples = 0, retryObserved = 0;
            long started = Stopwatch.GetTimestamp();
            async Task Lane(int lane)
            {
                try
                {
                    if (expand != null && lane >= initial && !await expand.Task.WaitAsync(token)) return;
                    var buffer = uploading ? new byte[Limit] : Array.Empty<byte>();
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        if (uploading && lane >= initial && Volatile.Read(ref retryObserved) != 0) return;
                        int index = Interlocked.Increment(ref next) - 1;
                        if (index >= high.Length) return;
                        int length = PartLength(size, (long)index * Limit);
                        await transferPart(index + 1, length, buffer, bytes => Observe(index, bytes), step =>
                        {
                            lock (gate)
                            {
                                if (token.IsCancellationRequested) return;
                                if (step.Attempt > 0) Interlocked.Exchange(ref retryObserved, 1);
                                retries[lane] = step.Attempt;
                                Report();
                            }
                        }, token);
                        Observe(index, length);
                        Finish(index, token);
                        if (expand != null && index < initial && Interlocked.Increment(ref samples) == initial)
                            expand.TrySetResult(Volatile.Read(ref retryObserved) == 0 &&
                                Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10));
                    }
                }
                catch (Exception ex)
                {
                    if (Interlocked.CompareExchange(ref primary, ExceptionDispatchInfo.Capture(ex), null) == null)
                        stop.Cancel();
                }
            }

            // Do not call complete, abort, move or delete a file while any lane is active.
            var all = Task.WhenAll(Enumerable.Range(0, width).Select(Lane));
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
                while (!all.IsCompleted)
                {
                    var tick = timer.WaitForNextTickAsync().AsTask();
                    if (await Task.WhenAny(all, tick) == all) break;
                    lock (gate)
                    {
                        if (transferred > last && !token.IsCancellationRequested) Report();
                    }
                }
            }
            finally
            {
                if (!all.IsCompleted) stop.Cancel();
                await all;
            }
            ct.ThrowIfCancellationRequested();
            primary?.Throw();
        }
    }

    private async Task UploadWindow(Stream input, long size, string uploadId, int parallel, bool assistant,
        Action<TransferStep> progress, CancellationToken ct)
    {
        using var reader = new SemaphoreSlim(1);
        await new PartWindow(size, progress).Run(parallel, true, async (part, length, buffer, seen, retry, token) =>
        {
            // Holds only the file read. A slow network request cannot block the next read.
            await reader.WaitAsync(token);
            try
            {
                input.Position = (part - 1L) * Limit;
                await input.ReadExactlyAsync(buffer.AsMemory(0, length), token);
            }
            finally { reader.Release(); }
            await WithRetry(async () =>
            {
                await UploadPart(uploadId, part, buffer, length, assistant, seen, token);
                return true;
            }, new(0), retry, token, "upload");
        }, ct);
    }

    private async Task DownloadWindow(Attachment file, FileStream output, Action<TransferStep> progress, CancellationToken ct)
    {
        var handle = output.SafeFileHandle;
        await new PartWindow(file.Size, progress).Run(DownloadLimit, false, async (part, length, _, seen, retry, token) =>
        {
            var bytes = await WithRetry(() => GetPart(file.Id, part, length, token, seen), new(0), retry, token, "download");
            await RandomAccess.WriteAsync(handle, bytes, (part - 1L) * Limit, token);
        }, ct);
    }
}
