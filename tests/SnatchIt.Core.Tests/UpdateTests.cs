using SnatchIt.Core.Util;
using Xunit;

public class UpdateTests
{
    private const string Asset = "SnatchIt-Setup-3.0.0.exe";
    private const string Hash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    [Fact]
    public void ReleaseAssetsStayPaired()
    {
        var release = UpdateInfo.Parse("""{"tag_name":"v3.0.0","assets":[{"name":"SHA256SUMS.txt","browser_download_url":"sums"},{"name":"SnatchIt-Setup-3.0.0.exe","browser_download_url":"exe"}]}""")!;
        Assert.Equal("sums", release.ChecksumsUrl);
        Assert.Equal(Asset, release.InstallerName);
        Assert.Null(UpdateInfo.Parse("""{"tag_name":"v3.0.0"}""")!.ChecksumsUrl);
    }

    [Fact]
    public async Task OnlyMatchingContentPasses()
    {
        var expected = UpdateInfo.ExpectedHash($"{Hash}  unrelated\r\n{Hash}  {Asset}\r\n", Asset);
        Assert.Equal(Hash, expected);
        Assert.True(await UpdateInfo.VerifyAsync(new MemoryStream("abc"u8.ToArray()), expected!));
        Assert.False(await UpdateInfo.VerifyAsync(new MemoryStream("abd"u8.ToArray()), expected!));
        Assert.Equal(Hash.ToUpperInvariant(), UpdateInfo.ExpectedHash($"{Hash.ToUpperInvariant()} *{Asset}", Asset));
    }

    [Fact]
    public void RejectMissingMalformedAndAmbiguousEntries()
    {
        var line = $"{Hash}  {Asset}";
        foreach (var text in new[] { "", line + ".bak", line[1..], "z" + line[1..], line + "\n" + line })
            Assert.Null(UpdateInfo.ExpectedHash(text, Asset));
    }
}
