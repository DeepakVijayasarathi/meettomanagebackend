using System.Diagnostics;
using iucs.meettomanage.api.Services;
using iucs.meettomanage.application.Common.Interfaces;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class RecordingFaststartTests
    {
        private static byte[] Box(string type, params byte[][] children)
        {
            var body = children.SelectMany(c => c).ToArray();
            var size = body.Length + 8;
            return new byte[] { (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size }
                .Concat(System.Text.Encoding.ASCII.GetBytes(type)).Concat(body).ToArray();
        }

        [Fact]
        public void Only_a_fragmented_mp4_is_repackaged()
        {
            var fragmented = Box("ftyp", new byte[8]).Concat(Box("moov", Box("mvhd", new byte[20]), Box("mvex", new byte[8]))).ToArray();
            var ordinary = Box("ftyp", new byte[8]).Concat(Box("moov", Box("mvhd", new byte[20]))).ToArray();

            Assert.True(RecordingFaststart.IsFragmented(fragmented));
            Assert.False(RecordingFaststart.IsFragmented(ordinary));
            Assert.False(RecordingFaststart.IsFragmented("not a video at all"u8));
            Assert.False(RecordingFaststart.IsFragmented(Array.Empty<byte>()));
        }

        private sealed class MemoryStorage(byte[] file) : IFileStorage, IDirectUploadStorage
        {
            public byte[] File = file;
            public int Replaced;

            public Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default) =>
                Task.FromResult<Stream?>(new MemoryStream(File));
            public Task<long?> GetSizeAsync(string relativePath, CancellationToken cancellationToken = default) =>
                Task.FromResult<long?>(File.Length);
            public async Task ReplaceAsync(string key, Stream content, CancellationToken cancellationToken = default)
            {
                using var copy = new MemoryStream();
                await content.CopyToAsync(copy, cancellationToken);
                File = copy.ToArray();
                Replaced++;
            }

            public Task<StoredFile> StoreAsync(Stream content, string originalFileName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<DirectUploadSession> StartMultipartAsync(string originalFileName, string? contentType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public IReadOnlyList<PresignedPart> GetPartUrls(string key, string uploadId, IEnumerable<int> partNumbers) => throw new NotSupportedException();
            public Task<long> CompleteMultipartAsync(string key, string uploadId, IReadOnlyList<UploadedPart> parts, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<UploadedPart>> ListPartsAsync(string key, string uploadId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task AbortMultipartAsync(string key, string uploadId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public string GetReadUrl(string key, TimeSpan validFor, string? contentType) => throw new NotSupportedException();
        }

        /// <summary>A small fragmented recording like a browser's, or null where ffmpeg isn't installed (the SDK test image).</summary>
        private static byte[]? BrowserLikeRecording()
        {
            var path = Path.Combine(Path.GetTempPath(), $"rec-{Guid.NewGuid():N}.mp4");
            try
            {
                var start = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true };
                foreach (var a in new[] { "-v", "error", "-f", "lavfi", "-i", "testsrc=size=160x90:rate=15:duration=12", "-f", "lavfi", "-i", "sine=duration=12",
                    "-c:v", "libx264", "-g", "30", "-c:a", "aac", "-movflags", "frag_keyframe+empty_moov", path }) start.ArgumentList.Add(a);
                using var process = Process.Start(start)!;
                var errors = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, errors);
                return File.ReadAllBytes(path);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null;
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task A_browser_recording_is_repackaged_once_and_a_cut_off_one_too()
        {
            var recording = BrowserLikeRecording();
            if (recording is null) return;

            // Whole, cut off inside the media data, and cut off inside a fragment's header.
            var header = recording.AsSpan().LastIndexOf("trun"u8);
            var data = recording.AsSpan().LastIndexOf("mdat"u8);
            foreach (var file in new[] { recording, recording[..(data + 200)], recording[..(header + 40)] })
            {
                var storage = new MemoryStorage(file);
                Assert.True(await RecordingFaststart.RepairAsync(storage, storage, "a.mp4"));
                Assert.False(RecordingFaststart.IsFragmented(storage.File));
                // Already repaired: left alone.
                Assert.False(await RecordingFaststart.RepairAsync(storage, storage, "a.mp4"));
                Assert.Equal(1, storage.Replaced);
            }
        }

        [Fact]
        public async Task A_file_that_cannot_be_repackaged_is_left_as_it_was()
        {
            if (BrowserLikeRecording() is null) return;
            var broken = Box("ftyp", new byte[8]).Concat(Box("moov", Box("mvex", new byte[8]))).ToArray();
            var storage = new MemoryStorage(broken);

            await Assert.ThrowsAsync<InvalidOperationException>(() => RecordingFaststart.RepairAsync(storage, storage, "a.mp4"));

            Assert.Equal(0, storage.Replaced);
            Assert.Same(broken, storage.File);
        }
    }
}
