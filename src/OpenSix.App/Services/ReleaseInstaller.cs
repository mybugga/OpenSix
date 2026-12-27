using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace OpenSix.App.Services;

internal static class ReleaseInstaller
{
    const long MaximumPackageSize = 1024L * 1024 * 1024;
    const int MaximumRedirects = 5;

    internal sealed record Installer(Uri Address, long Size, string Sha256, string Signature);

    internal static async Task<string> PrepareAsync(HttpClient client, Installer package, Version version,
        string publicKey, string stagingFolder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsHttps(package.Address))
            throw new InvalidDataException("The installer URL must use HTTPS without credentials.");
        byte[] expectedHash = VerifySignature(package, version, publicKey);

        using var response = await GetDownloadAsync(client, package.Address, cancellationToken).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != package.Size)
            throw new InvalidDataException("The installer download size does not match the signed size.");

        string directory = Directory.CreateDirectory(stagingFolder).FullName;
        string path = Path.Combine(directory, $"OpenSix-{version.ToString(4)}-{Guid.NewGuid():N}-setup.exe");
        string partial = path + ".partial";
        bool partialCreated = false;
        try
        {
            await using (var download = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                partialCreated = true;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[64 * 1024];
                long received = 0;
                while (true)
                {
                    int remaining = (int)Math.Min(buffer.Length, package.Size - received + 1);
                    int read = await download.ReadAsync(buffer.AsMemory(0, remaining), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    received += read;
                    if (received > package.Size)
                        throw new InvalidDataException("The installer download exceeds the signed size.");
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                if (received != package.Size)
                    throw new InvalidDataException("The installer download ended before the signed size.");
                if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), expectedHash))
                    throw new InvalidDataException("The installer download does not match the signed SHA-256 hash.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, path);
            partialCreated = false;
            return path;
        }
        finally
        {
            if (partialCreated)
                File.Delete(partial);
        }
    }

    /// <summary>Deletes the setups earlier updates left behind. A recent one may still be running.</summary>
    internal static void DeleteOldSetups(string stagingFolder)
    {
        try
        {
            if (!Directory.Exists(stagingFolder))
                return;
            foreach (var file in new DirectoryInfo(stagingFolder).EnumerateFiles("OpenSix-*"))
                if (file.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))
                    file.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static byte[] VerifySignature(Installer package, Version version, string publicKey)
    {
        if (package.Size is < 1 or > MaximumPackageSize)
            throw new InvalidDataException("The signed installer size is outside the supported download limit.");
        if (package.Sha256.Length != 64 || version.Build < 0 || version.Revision < 0)
            throw new InvalidDataException("The installer requires a SHA-256 hash and a four-component version.");

        byte[] expectedHash;
        bool verified;
        try
        {
            expectedHash = Convert.FromHexString(package.Sha256);
            byte[] key = Convert.FromBase64String(publicKey);
            byte[] signature = Convert.FromBase64String(package.Signature);
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(key, out int consumed);
            if (consumed != key.Length || rsa.KeySize < 2048)
                throw new InvalidDataException("The installer signing key must be a DER RSA public key of at least 2048 bits.");

            string size = package.Size.ToString(CultureInfo.InvariantCulture);
            var message = Encoding.UTF8.GetBytes($"OpenSix setup\n{version.ToString(4)}\n{size}\n{Convert.ToHexString(expectedHash)}\n");
            verified = rsa.VerifyData(message, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            throw new InvalidDataException("The installer hash, signature or signing key is malformed.", e);
        }
        if (!verified)
            throw new InvalidDataException("The installer signature could not be verified.");
        return expectedHash;
    }

    // The caller disables automatic redirects so each hop can be checked before making the request.
    static async Task<HttpResponseMessage> GetDownloadAsync(HttpClient client, Uri address, CancellationToken cancellationToken)
    {
        for (int redirects = 0; ; redirects++)
        {
            var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            try
            {
                Uri effectiveAddress = response.RequestMessage?.RequestUri ?? address;
                if (!IsHttps(effectiveAddress))
                    throw new InvalidDataException("The installer download was redirected to an insecure URL.");

                if (!IsRedirect(response.StatusCode))
                {
                    response.EnsureSuccessStatusCode();
                    return response;
                }
                if (redirects == MaximumRedirects)
                    throw new InvalidDataException("The installer download followed too many redirects.");
                if (response.Headers.Location is not { } location || !Uri.TryCreate(effectiveAddress, location, out var next) || !IsHttps(next))
                    throw new InvalidDataException("The installer redirect must point to an HTTPS URL without credentials.");
                address = next;
            }
            catch
            {
                response.Dispose();
                throw;
            }
            response.Dispose();
        }
    }

    static bool IsHttps(Uri address) => address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && address.UserInfo.Length == 0;

    static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
        HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
