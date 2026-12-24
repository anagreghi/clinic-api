using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClinicApi.Tests;

/// <summary>
/// Hand-made WebAuthn authenticator for the tests: an ECDSA P-256 (ES256) key generated per test, "none" attestation,
/// and authenticatorData and clientDataJSON built byte by byte, as a phone or security key would.
/// </summary>
public sealed class SoftwareAuthenticator(string origin = ApiFactory.Origin) : IDisposable
{
    private const byte UserPresent = 0x01, UserVerified = 0x04, AttestedCredentialData = 0x40;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private byte[]? _userHandle;
    private uint _counter;

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(32);

    /// <summary>The origin the "browser" reports in clientDataJSON.</summary>
    public string Origin { get; set; } = origin;

    /// <summary>False simulates an authenticator that didn't verify who is using it (no biometrics or PIN).</summary>
    public bool VerifiesUser { get; set; } = true;

    /// <summary>Answers <c>navigator.credentials.create()</c>.</summary>
    public string Create(string optionsJson)
    {
        using var options = JsonDocument.Parse(optionsJson);
        var root = options.RootElement;
        _userHandle = Base64Url.Decode(root.GetProperty("user").GetProperty("id").GetString()!);
        var rpId = root.GetProperty("rp").GetProperty("id").GetString()!;
        var clientData = ClientData("webauthn.create", root.GetProperty("challenge").GetString()!);

        var parameters = _key.ExportParameters(false);
        var cose = new CborWriter(CborConformanceMode.Ctap2Canonical);
        cose.WriteStartMap(5);
        cose.WriteInt32(1); cose.WriteInt32(2);   // kty: EC2
        cose.WriteInt32(3); cose.WriteInt32(-7);  // alg: ES256
        cose.WriteInt32(-1); cose.WriteInt32(1);  // crv: P-256
        cose.WriteInt32(-2); cose.WriteByteString(parameters.Q.X!);
        cose.WriteInt32(-3); cose.WriteByteString(parameters.Q.Y!);
        cose.WriteEndMap();

        var credentialData = new List<byte>();
        credentialData.AddRange(new byte[16]); // AAGUID
        credentialData.AddRange(BigEndian((ushort)CredentialId.Length));
        credentialData.AddRange(CredentialId);
        credentialData.AddRange(cose.Encode());
        var authData = AuthData(rpId, AttestedCredentialData, credentialData.ToArray());

        var attestation = new CborWriter(CborConformanceMode.Ctap2Canonical);
        attestation.WriteStartMap(3);
        attestation.WriteTextString("fmt"); attestation.WriteTextString("none");
        attestation.WriteTextString("attStmt"); attestation.WriteStartMap(0); attestation.WriteEndMap();
        attestation.WriteTextString("authData"); attestation.WriteByteString(authData);
        attestation.WriteEndMap();

        return JsonSerializer.Serialize(new
        {
            id = Base64Url.Encode(CredentialId),
            rawId = Base64Url.Encode(CredentialId),
            type = "public-key",
            response = new
            {
                attestationObject = Base64Url.Encode(attestation.Encode()),
                clientDataJSON = Base64Url.Encode(clientData),
                transports = new[] { "internal" },
            },
            clientExtensionResults = new { },
        });
    }

    /// <summary>Answers <c>navigator.credentials.get()</c>, signing the challenge with the private key.</summary>
    public string Get(string optionsJson, string? rpId = null)
    {
        using var options = JsonDocument.Parse(optionsJson);
        var root = options.RootElement;
        rpId ??= root.GetProperty("rpId").GetString()!;
        var clientData = ClientData("webauthn.get", root.GetProperty("challenge").GetString()!);
        _counter++;
        var authData = AuthData(rpId, 0, []);
        var signature = _key.SignData([.. authData, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);

        return JsonSerializer.Serialize(new
        {
            id = Base64Url.Encode(CredentialId),
            rawId = Base64Url.Encode(CredentialId),
            type = "public-key",
            response = new
            {
                authenticatorData = Base64Url.Encode(authData),
                clientDataJSON = Base64Url.Encode(clientData),
                signature = Base64Url.Encode(signature),
                userHandle = _userHandle is null ? null : Base64Url.Encode(_userHandle),
            },
            clientExtensionResults = new { },
        });
    }

    private byte[] ClientData(string type, string challenge) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    {
        type,
        challenge,
        origin = Origin,
        crossOrigin = false,
    }));

    private byte[] AuthData(string rpId, byte extraFlags, byte[] rest)
    {
        var flags = (byte)(UserPresent | (VerifiesUser ? UserVerified : 0) | extraFlags);
        return [.. SHA256.HashData(Encoding.UTF8.GetBytes(rpId)), flags, .. BigEndian(_counter), .. rest];
    }

    private static byte[] BigEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] BigEndian(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        return bytes;
    }

    public void Dispose() => _key.Dispose();
}

internal static class Base64Url
{
    public static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string text)
    {
        var b64 = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '='));
    }
}
