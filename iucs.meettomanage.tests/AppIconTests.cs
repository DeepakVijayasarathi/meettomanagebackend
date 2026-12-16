using iucs.meettomanage.api.Services;
using iucs.meettomanage.application.Common.Exceptions;
using Xunit;

namespace iucs.meettomanage.tests;

public sealed class AppIconTests
{
    /// <summary>Just the PNG signature and IHDR size, which is all the check reads.</summary>
    private static byte[] Png(int width, int height)
    {
        var bytes = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        (bytes[18], bytes[19]) = ((byte)(width >> 8), (byte)width);
        (bytes[22], bytes[23]) = ((byte)(height >> 8), (byte)height);
        return bytes;
    }

    [Theory]
    [InlineData(512, 256)]
    [InlineData(192, 192)]
    public async Task OnlyA512SquarePairIsAccepted(int width, int height)
    {
        // Rejected before anything is stored, so no storage is needed.
        await Assert.ThrowsAsync<DomainValidationException>(() => AppIcon.SaveAsync(null!, null!,
            new MemoryStream(Png(512, 512)), new MemoryStream(Png(width, height)), "https://api.test/t/acme", default));
    }

    [Fact]
    public void TheManifestUsesTheAcademysIconsOnlyWhenBothExist()
    {
        var settings = new Dictionary<string, string?> { [AppIcon.IconKey] = "https://api.test/a.png" };
        Assert.Null(AppIcon.ManifestIcons(settings));
        settings[AppIcon.MaskableKey] = "https://api.test/m.png";
        Assert.Equal(2, AppIcon.ManifestIcons(settings)!.Length);
    }
}
