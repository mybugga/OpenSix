using System.Net;
using System.Security.Cryptography;
using System.Text;
using OpenSix.App.Services;

namespace OpenSix.Core.Tests;

public sealed class ReleaseInstallerTests : IDisposable
{
    static readonly Version Version = new(1, 2, 0, 0);
    readonly string folder = Directory.CreateTempSubdirectory("opensix-update-").FullName;
    readonly RSA key = RSA.Create(2048);
    readonly byte[] setup = RandomNumberGenerator.GetBytes(200_000);

    public void Dispose()
    {
        key.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    sealed class Server(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = answer(request.RequestUri!);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    ReleaseInstaller.Installer Sign(byte[] content, string version = "1.2.0.0")
    {
        string hash = Convert.ToHexString(SHA256.HashData(content));
        var message = Encoding.UTF8.GetBytes($"OpenSix setup\n{version}\n{content.Length}\n{hash}\n");
        var signature = key.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return new(new Uri("https://example.test/setup.exe"), content.Length, hash, Convert.ToBase64String(signature));
    }

    Task<string> Prepare(ReleaseInstaller.Installer installer, Func<Uri, HttpResponseMessage> answer) =>
        ReleaseInstaller.PrepareAsync(new HttpClient(new Server(answer)), installer, Version,
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), folder, CancellationToken.None);

    static HttpResponseMessage File(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    static HttpResponseMessage Redirect(string address)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(address);
        return response;
    }

    [Fact]
    public async Task ASignedSetupIsDownloadedThroughRedirects()
    {
        string path = await Prepare(Sign(setup), address =>
            address.Host == "example.test" ? Redirect("https://files.test/setup") : File(setup));
        Assert.EndsWith("-setup.exe", path);
        Assert.Equal(setup, System.IO.File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task AChangedDownloadIsRefusedAndRemoved()
    {
        var changed = setup.ToArray();
        changed[1000] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() => Prepare(Sign(setup), _ => File(changed)));
        await Assert.ThrowsAsync<InvalidDataException>(() => Prepare(Sign(setup), _ => File(setup[..^1])));
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task ASignatureOfAnotherVersionOrKeyIsRefusedBeforeDownloading()
    {
        int requests = 0;
        HttpResponseMessage Count(Uri _)
        {
            requests++;
            return File(setup);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => Prepare(Sign(setup, "1.1.0.0"), Count));
        await Assert.ThrowsAsync<InvalidDataException>(() => Prepare(Sign(setup) with { Size = setup.Length + 1 }, Count));
        var signed = Sign(setup);
        using var other = RSA.Create(2048);
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseInstaller.PrepareAsync(new HttpClient(new Server(Count)), signed,
            Version, Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()), folder, CancellationToken.None));
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task ARedirectToAnInsecureAddressIsRefused() =>
        await Assert.ThrowsAsync<InvalidDataException>(() => Prepare(Sign(setup), _ => Redirect("http://files.test/setup")));

    [Fact]
    public void OnlyOldSetupsAreCleanedUp()
    {
        string old = Path.Combine(folder, "OpenSix-1.1.0.0-a-setup.exe"), recent = Path.Combine(folder, "OpenSix-1.2.0.0-b-setup.exe");
        System.IO.File.WriteAllText(old, "");
        System.IO.File.WriteAllText(recent, "");
        System.IO.File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));
        ReleaseInstaller.DeleteOldSetups(folder);
        Assert.False(System.IO.File.Exists(old));
        Assert.True(System.IO.File.Exists(recent));
        ReleaseInstaller.DeleteOldSetups(Path.Combine(folder, "missing"));
    }
}
