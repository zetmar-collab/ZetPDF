using System.Net;
using System.Net.Http;
using ZetPDF.Core.Contracts;
using ZetPDF.Ocr;

namespace ZetPDF.IntegrationTests;

public class OcrLanguageTests
{
    private sealed class Fake(byte[] content) : HttpMessageHandler
    {
        public Uri? Asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
        }
    }

    [Fact]
    public async Task Language_is_installed_only_when_the_checksum_matches()
    {
        var directory = Path.Combine(Path.GetTempPath(), "zetpdf-ocr-" + Guid.NewGuid().ToString("N"));
        var data = "dane"u8.ToArray();
        // suma jak z `git hash-object` dla czterech bajtów „dane”
        var catalog = new[] { new OcrLanguage("deu", data.Length, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData("blob 4\0dane"u8.ToArray())).ToLowerInvariant()) };
        try
        {
            foreach (var bad in new[] { "DANE"u8.ToArray(), "da"u8.ToArray(), "danee"u8.ToArray() })
            {
                var rejecting = new OcrLanguageStore(() => directory, new Fake(bad), catalog);
                await Assert.ThrowsAsync<InvalidDataException>(() => rejecting.InstallAsync("deu"));
                Assert.Equal(new[] { "pol", "eng" }, rejecting.Installed);
            }
            var handler = new Fake(data);
            var store = new OcrLanguageStore(() => directory, handler, catalog);
            await store.InstallAsync("deu");
            Assert.Equal(new[] { "pol", "eng", "deu" }, store.Installed);
            Assert.Equal("https", handler.Asked!.Scheme);
            store.Remove("deu");
            Assert.Equal(new[] { "pol", "eng" }, store.Installed);
            Assert.Throws<ArgumentException>(() => store.Remove("pol"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
