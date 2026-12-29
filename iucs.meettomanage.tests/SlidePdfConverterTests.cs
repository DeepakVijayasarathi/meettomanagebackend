using iucs.meettomanage.api.Services;
using Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace iucs.meettomanage.tests
{
    public class SlidePdfConverterTests
    {
        [Theory]
        [InlineData("abc.pptx", true)]
        [InlineData("abc.PPT", true)]
        [InlineData("abc.pdf", false)]
        [InlineData("abc.docx", true)]
        [InlineData("abc.XLSX", true)]
        [InlineData("abc.zip", false)]
        public void Converts_office_files_only(string key, bool expected) =>
            Assert.Equal(expected, SlidePdfConverter.CanConvert(key));

        [Fact]
        public async Task Without_LibreOffice_the_original_file_is_used()
        {
            var folder = Path.Combine(Path.GetTempPath(), "slide-pdf-test-" + Guid.NewGuid().ToString("N"));
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Slides:Soffice"] = "no-such-program-" + Guid.NewGuid().ToString("N"),
                ["Slides:CacheFolder"] = folder,
            }).Build();
            var converter = new SlidePdfConverter(configuration, NullLogger<SlidePdfConverter>.Instance);

            try
            {
                var pdf = await converter.ConvertAsync("abc.pptx", () => Task.FromResult<Stream?>(new MemoryStream([1])), default);

                Assert.Null(pdf);
                Assert.Empty(Directory.GetFileSystemEntries(folder));
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
        }
    }
}
