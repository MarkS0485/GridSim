using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace GridSim.Core.Compute;

/// <summary>A certificate and its private key, both PEM.</summary>
public sealed record PemPair(string CertificatePem, string KeyPem);

/// <summary>
/// The compute service's site PKI (technical ch. 50, phase 2). A site makes its own certificate authority with the
/// server's <c>--init-pki</c>; nothing is bought, fetched or sent anywhere. The CA signs one server certificate (for the
/// addresses the server listens on) and one client certificate per enrolled compute client. Keys are ECDSA P-256.
/// </summary>
public static class ComputePki
{
    private static readonly Oid ServerAuth = new("1.3.6.1.5.5.7.3.1");
    private static readonly Oid ClientAuth = new("1.3.6.1.5.5.7.3.2");

    /// <summary>A new self-signed certificate authority, valid for ten years.</summary>
    public static PemPair CreateAuthority(string name)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + Clean(name)), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 ca = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
        return new PemPair(ca.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    /// <summary>A server certificate signed by <paramref name="authority"/> for the given addresses (and the name
    /// <c>localhost</c>), valid for two years.</summary>
    public static PemPair IssueServer(PemPair authority, IReadOnlyList<IPAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(addresses);
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName("CN=GridSim compute server"), key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        foreach (IPAddress a in addresses) san.AddIpAddress(a);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([ServerAuth], false));
        using X509Certificate2 issued = Sign(authority, request, TimeSpan.FromDays(730));
        return new PemPair(issued.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    /// <summary>A client's key and certificate request (PKCS #10, PEM). The key never leaves the client.</summary>
    public static (string RequestPem, string KeyPem) CreateClientRequest(string clientName)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + Clean(clientName)), key, HashAlgorithmName.SHA256);
        return (request.CreateSigningRequestPem(), key.ExportPkcs8PrivateKeyPem());
    }

    /// <summary>Sign a client's request: a client-authentication certificate for <paramref name="clientName"/> (the
    /// request's own subject is not used), valid for one year. The request's self-signature must verify.</summary>
    /// <exception cref="CryptographicException">The request is malformed or its signature does not verify.</exception>
    public static string SignClient(PemPair authority, string requestPem, string clientName)
    {
        CertificateRequest incoming = CertificateRequest.LoadSigningRequestPem(requestPem, HashAlgorithmName.SHA256,
            CertificateRequestLoadOptions.Default, RSASignaturePadding.Pkcs1);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + Clean(clientName)), incoming.PublicKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([ClientAuth], false));
        using X509Certificate2 issued = Sign(authority, request, TimeSpan.FromDays(365));
        return issued.ExportCertificatePem();
    }

    private static X509Certificate2 Sign(PemPair authority, CertificateRequest request, TimeSpan life)
    {
        using X509Certificate2 ca = WithKey(authority);
        byte[] serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;   // a positive serial number
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset notAfter = now + life < ca.NotAfter ? now + life : new DateTimeOffset(ca.NotAfter.ToUniversalTime());
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        return request.Create(ca, now.AddMinutes(-5), notAfter, serial);
    }

    /// <summary>A certificate with its private key, usable for TLS on every platform (on Windows the key is re-imported
    /// from a PKCS #12 blob so that the TLS stack can use it).</summary>
    public static X509Certificate2 WithKey(PemPair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        using X509Certificate2 combined = X509Certificate2.CreateFromPem(pair.CertificatePem, pair.KeyPem);
        return X509CertificateLoader.LoadPkcs12(combined.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>The certificate in <paramref name="pem"/>, without a key.</summary>
    public static X509Certificate2 Load(string pem) => X509Certificate2.CreateFromPem(pem);

    /// <summary>True when <paramref name="certificate"/> chains to <paramref name="authority"/> alone (no system root is
    /// trusted), is within its validity period and is meant for <paramref name="clientAuth"/> client or server use.</summary>
    public static bool IsIssuedBy(X509Certificate2 certificate, X509Certificate2 authority, bool clientAuth)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(authority);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(authority);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(clientAuth ? ClientAuth : ServerAuth);
        if (!chain.Build(certificate)) return false;
        X509ChainElement root = chain.ChainElements[^1];
        return root.Certificate.RawData.AsSpan().SequenceEqual(authority.RawData);
    }

    /// <summary>The lower-case hex SHA-256 of the certificate's DER bytes: how the host register names a certificate.</summary>
    public static string Fingerprint(X509Certificate2 certificate) => Convert.ToHexStringLower(SHA256.HashData(certificate.RawData));

    private static string Clean(string name)
    {
        string n = new(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ' ').ToArray());
        return n.Length == 0 ? "gridsim" : n.Length > 64 ? n[..64] : n;
    }
}
