using System.Buffers.Binary;
using System.Diagnostics;
using iucs.meettomanage.application.Common.Interfaces;

namespace iucs.meettomanage.api.Services
{
    /// <summary>
    /// A teacher's browser records a class as a "fragmented" MP4: written piece by piece, with no
    /// length or index at the start. A player has to fetch every piece's header before it can show
    /// anything, so a long class sits at 0:00 on a black screen for minutes. This repackages such a
    /// file into an ordinary MP4 with its index first. Picture and sound are copied, not re-encoded.
    /// The file keeps its name, so every link to the recording stays valid.
    /// </summary>
    public static class RecordingFaststart
    {
        private const int HeadBytes = 64 * 1024;

        /// <summary>True for a fragmented MP4: its "moov" box announces that fragments follow ("mvex").</summary>
        public static bool IsFragmented(ReadOnlySpan<byte> head)
        {
            var moov = FindBox(head, "moov"u8);
            return !moov.IsEmpty && !FindBox(moov, "mvex"u8).IsEmpty;
        }

        /// <summary>The contents of the first box of this type at this level (possibly cut off), or empty.</summary>
        private static ReadOnlySpan<byte> FindBox(ReadOnlySpan<byte> data, ReadOnlySpan<byte> type)
        {
            while (data.Length >= 8)
            {
                var size = BinaryPrimitives.ReadUInt32BigEndian(data);
                if (data.Slice(4, 4).SequenceEqual(type))
                {
                    return data[8..(int)Math.Min(Math.Max(size, 8), (uint)data.Length)];
                }

                if (size < 8 || size >= data.Length) break;
                data = data[(int)size..];
            }

            return default;
        }

        /// <summary>
        /// Repackages the stored recording if it needs it. False when it is fine as it is (or is gone).
        /// Throws, leaving the stored file untouched, when the result can't be trusted.
        /// </summary>
        public static async Task<bool> RepairAsync(
            IFileStorage storage, IDirectUploadStorage direct, string key, CancellationToken cancellationToken = default)
        {
            var head = new byte[HeadBytes];
            int read;
            await using (var peek = await storage.OpenReadAsync(key, cancellationToken))
            {
                if (peek is null) return false;
                read = await peek.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken);
            }

            if (!IsFragmented(head.AsSpan(0, read))) return false;

            var work = Directory.CreateTempSubdirectory("recording-").FullName;
            try
            {
                var input = Path.Combine(work, "in.mp4");
                var output = Path.Combine(work, "out.mp4");
                await using (var source = await storage.OpenReadAsync(key, cancellationToken))
                {
                    if (source is null) return false;
                    await using var file = File.Create(input);
                    await source.CopyToAsync(file, cancellationToken);
                }

                DropUnfinishedHeader(input);
                await RunAsync("ffmpeg", cancellationToken, "-v", "error", "-y", "-i", input, "-c", "copy", "-movflags", "+faststart", output);

                // Never replace a recording with less than it held.
                var before = await CountPacketsAsync(input, cancellationToken);
                var after = await CountPacketsAsync(output, cancellationToken);
                if (before == 0 || after < before)
                {
                    throw new InvalidOperationException($"Repackaging kept {after} of {before} audio and video packets.");
                }

                // Deleted (by a person or by retention) while we worked: don't bring it back.
                if (await storage.GetSizeAsync(key, cancellationToken) is null) return false;

                await using var result = File.OpenRead(output);
                await direct.ReplaceAsync(key, result, cancellationToken);
                return true;
            }
            finally
            {
                try { Directory.Delete(work, recursive: true); }
                catch (IOException) { /* the OS clears its temp folder */ }
            }
        }

        /// <summary>
        /// A recording that stopped mid-upload can end inside a fragment's header, which ffmpeg
        /// rejects outright. That stub holds no picture or sound, so it is cut off the working copy.
        /// (A cut inside the media data is left alone: what is there is still used.)
        /// </summary>
        private static void DropUnfinishedHeader(string path)
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
            Span<byte> header = stackalloc byte[16];
            for (long at = 0; at < file.Length;)
            {
                file.Position = at;
                var got = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
                long size = got >= 8 ? BinaryPrimitives.ReadUInt32BigEndian(header) : 0;
                if (size == 1 && got == 16) size = (long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
                if (got >= 8 && size >= 8 && at + size <= file.Length)
                {
                    at += size;
                    continue;
                }

                if (got < 8 || !header.Slice(4, 4).SequenceEqual("mdat"u8)) file.SetLength(at);
                return;
            }
        }

        private static async Task<long> CountPacketsAsync(string path, CancellationToken cancellationToken)
        {
            var counts = await RunAsync("ffprobe", cancellationToken,
                "-v", "error", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", path);
            return counts.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Sum(line => long.TryParse(line.TrimEnd(','), out var n) ? n : 0);
        }

        private static async Task<string> RunAsync(string program, CancellationToken cancellationToken, params string[] arguments)
        {
            var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {program}.");
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errors = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);
                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException($"{program} failed: {(await errors).Trim()}");
                }

                await errors;
                return await output;
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
    }
}
