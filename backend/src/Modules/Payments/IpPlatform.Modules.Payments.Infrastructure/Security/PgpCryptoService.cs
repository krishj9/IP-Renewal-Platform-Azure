using System.Security.Cryptography;
using System.Text;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Prng;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;

namespace IpPlatform.Modules.Payments.Infrastructure.Security;

public sealed class PlatformPgpOptions
{
    public const string SectionName = "Pgp";

    /// <summary>Armored PGP secret key for the Platform (or loaded from PlatformPrivateKeyPath / Key Vault CSI).</summary>
    public string? PlatformPrivateKeyArmored { get; set; }
    public string? PlatformPrivateKeyPath { get; set; }
    public string? PlatformPrivateKeyPassphrase { get; set; }

    /// <summary>Armored PGP public key of the Counterparty Bank (or loaded from BankPublicKeyPath / Key Vault CSI).</summary>
    public string? BankPublicKeyArmored { get; set; }
    public string? BankPublicKeyPath { get; set; }

    /// <summary>
    /// Non-production local/sandbox seed allowing Host.Api and MockBank.Host to derive matching
    /// RSA-2048 OpenPGP keypairs automatically without committing static private keys in Git.
    /// </summary>
    public string? SandboxDevSeed { get; set; }
}

/// <summary>
/// Real OpenPGP AES-256 encryption + SHA-256 signing &amp; verification powered by BouncyCastle.Cryptography.
/// Supports configured armored keys (Azure Key Vault CSI / integration tests), deterministic non-prod sandbox
/// derivation (shared with services/mock-bank-gateway), or ephemeral in-memory keys for single-process tests.
/// </summary>
public sealed class PgpCryptoService : IPgpCryptoService
{
    private readonly PgpPrivateKey _platformPrivateKey;
    private readonly PgpPublicKey _platformPublicKey;
    private readonly PgpPrivateKey? _bankPrivateKeyForLocalSim;
    private readonly PgpPublicKey _bankPublicKey;
    private readonly string _bankFingerprint;
    private readonly string _platformKeyId;

    public PgpCryptoService() : this(Options.Create(new PlatformPgpOptions()))
    {
    }

    public PgpCryptoService(IOptions<PlatformPgpOptions> options)
    {
        var opts = options.Value;
        var platformPrivArmored = ReadInlineOrPath(opts.PlatformPrivateKeyArmored, opts.PlatformPrivateKeyPath);
        var bankPubArmored = ReadInlineOrPath(opts.BankPublicKeyArmored, opts.BankPublicKeyPath);

        if (!string.IsNullOrWhiteSpace(platformPrivArmored) && !string.IsNullOrWhiteSpace(bankPubArmored))
        {
            var (priv, pub) = LoadSecretKey(platformPrivArmored, opts.PlatformPrivateKeyPassphrase);
            _platformPrivateKey = priv;
            _platformPublicKey = pub;
            _bankPublicKey = LoadPublicKey(bankPubArmored);
            _bankPrivateKeyForLocalSim = null;
        }
        else if (!string.IsNullOrWhiteSpace(opts.SandboxDevSeed))
        {
            var (platformPair, bankPair) = DeriveDeterministicSandboxKeyPairs(opts.SandboxDevSeed.Trim());
            _platformPrivateKey = platformPair.PrivateKey;
            _platformPublicKey = platformPair.PublicKey;
            _bankPrivateKeyForLocalSim = bankPair.PrivateKey;
            _bankPublicKey = bankPair.PublicKey;
        }
        else
        {
            var now = DateTime.UtcNow;
            var platformPair = GenerateRsaPgpKeyPair(now, new SecureRandom());
            var bankPair = GenerateRsaPgpKeyPair(now, new SecureRandom());
            _platformPrivateKey = platformPair.PrivateKey;
            _platformPublicKey = platformPair.PublicKey;
            _bankPrivateKeyForLocalSim = bankPair.PrivateKey;
            _bankPublicKey = bankPair.PublicKey;
        }

        _bankFingerprint = Convert.ToHexStringLower(_bankPublicKey.GetFingerprint());
        _platformKeyId = $"kv-pgp-platform-{_platformPublicKey.KeyId:X16}";
    }

    public Task<EncryptedBatchPayload> EncryptAndSignAsync(
        string plaintextFileName,
        ReadOnlyMemory<byte> plaintextBytes,
        string recipientKeyAlias,
        CancellationToken ct = default)
    {
        var cipher = EncryptAndSignInternal(
            plaintextFileName,
            plaintextBytes,
            signingPrivateKey: _platformPrivateKey,
            signingAlgorithm: _platformPublicKey.Algorithm,
            recipientPublicKey: _bankPublicKey);

        var cipherSha256 = Convert.ToHexStringLower(SHA256.HashData(cipher));
        var encryptedFileName = plaintextFileName.EndsWith(".pgp", StringComparison.OrdinalIgnoreCase)
            ? plaintextFileName
            : $"{plaintextFileName}.pgp";

        return Task.FromResult(new EncryptedBatchPayload(
            encryptedFileName,
            cipher,
            cipherSha256,
            _platformKeyId,
            _bankFingerprint));
    }

    public Task<EncryptedBatchPayload> EncryptAsBankForInboundAsync(
        string plaintextFileName,
        ReadOnlyMemory<byte> plaintextBytes,
        CancellationToken ct = default)
    {
        if (_bankPrivateKeyForLocalSim is null)
        {
            throw new DomainException(
                "BANK_SIM_KEY_UNAVAILABLE",
                "In-process bank simulation is disabled when using external Bank PGP keys. Use services/mock-bank-gateway instead.",
                httpStatusCode: 400);
        }

        var cipher = EncryptAndSignInternal(
            plaintextFileName,
            plaintextBytes,
            signingPrivateKey: _bankPrivateKeyForLocalSim,
            signingAlgorithm: _bankPublicKey.Algorithm,
            recipientPublicKey: _platformPublicKey);

        var cipherSha256 = Convert.ToHexStringLower(SHA256.HashData(cipher));
        var encryptedFileName = plaintextFileName.EndsWith(".pgp", StringComparison.OrdinalIgnoreCase)
            ? plaintextFileName
            : $"{plaintextFileName}.pgp";

        return Task.FromResult(new EncryptedBatchPayload(
            encryptedFileName,
            cipher,
            cipherSha256,
            $"bank-pgp-{_bankPublicKey.KeyId:X16}",
            Convert.ToHexStringLower(_platformPublicKey.GetFingerprint())));
    }

    public Task<byte[]> DecryptAndVerifySignatureAsync(
        ReadOnlyMemory<byte> ciphertextBytes,
        string expectedSenderKeyAlias,
        CancellationToken ct = default)
    {
        var usePlatformAsRecipient = !string.Equals(expectedSenderKeyAlias, "platform-self-test", StringComparison.OrdinalIgnoreCase);
        var decryptKey = usePlatformAsRecipient
            ? _platformPrivateKey
            : _bankPrivateKeyForLocalSim
                ?? throw new DomainException("BANK_SIM_KEY_UNAVAILABLE", "Self-test decrypt unavailable with external Bank PGP keys.", 400);
        var verifyPublicKey = usePlatformAsRecipient ? _bankPublicKey : _platformPublicKey;

        try
        {
            using var inputStream = new MemoryStream(ciphertextBytes.ToArray());
            using var decoderStream = PgpUtilities.GetDecoderStream(inputStream);
            var pgpFactory = new PgpObjectFactory(decoderStream);

            var firstObj = pgpFactory.NextPgpObject();
            var encryptedList = firstObj as PgpEncryptedDataList
                ?? pgpFactory.NextPgpObject() as PgpEncryptedDataList
                ?? throw new DomainException("PGP_INVALID_PAYLOAD", "Ciphertext does not contain a valid OpenPGP encrypted packet.", 400);

            PgpPublicKeyEncryptedData? pbe = null;
            foreach (PgpEncryptedData data in encryptedList.GetEncryptedDataObjects())
            {
                if (data is PgpPublicKeyEncryptedData candidate)
                {
                    pbe = candidate;
                    break;
                }
            }

            if (pbe is null)
            {
                throw new DomainException("PGP_MISSING_KEY_PACKET", "No public-key encrypted packet found in PGP payload.", 400);
            }

            using var clearStream = pbe.GetDataStream(decryptKey);
            var plainFactory = new PgpObjectFactory(clearStream);
            var message = plainFactory.NextPgpObject();

            if (message is PgpCompressedData compressed)
            {
                plainFactory = new PgpObjectFactory(compressed.GetDataStream());
                message = plainFactory.NextPgpObject();
            }

            PgpOnePassSignature? onePassSig = null;
            if (message is PgpOnePassSignatureList opsList && opsList.Count > 0)
            {
                onePassSig = opsList[0];
                onePassSig.InitVerify(verifyPublicKey);
                message = plainFactory.NextPgpObject();
            }

            if (message is not PgpLiteralData literalData)
            {
                throw new DomainException("PGP_MISSING_LITERAL_DATA", "PGP payload did not contain literal data.", 400);
            }

            using var literalStream = literalData.GetInputStream();
            using var output = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = literalStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                onePassSig?.Update(buffer, 0, read);
                output.Write(buffer, 0, read);
            }

            if (onePassSig is null)
            {
                throw new DomainException("PGP_UNSIGNED_PAYLOAD", "Inbound bank file is missing required OpenPGP signature.", 400);
            }

            var sigList = plainFactory.NextPgpObject() as PgpSignatureList;
            if (sigList is null || sigList.Count == 0 || !onePassSig.Verify(sigList[0]))
            {
                throw new DomainException("PGP_SIGNATURE_VERIFICATION_FAILED", "OpenPGP signature verification failed.", 400);
            }

            if (!pbe.IsIntegrityProtected() || !pbe.Verify())
            {
                throw new DomainException("PGP_INTEGRITY_CHECK_FAILED", "OpenPGP MDC integrity check failed (tampered ciphertext).", 400);
            }

            return Task.FromResult(output.ToArray());
        }
        catch (DomainException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new DomainException(
                "PGP_DECRYPT_OR_VERIFY_FAILED",
                $"Failed to decrypt or verify OpenPGP payload: {ex.Message}",
                httpStatusCode: 400);
        }
    }

    private static byte[] EncryptAndSignInternal(
        string fileName,
        ReadOnlyMemory<byte> plaintextBytes,
        PgpPrivateKey signingPrivateKey,
        PublicKeyAlgorithmTag signingAlgorithm,
        PgpPublicKey recipientPublicKey)
    {
        var plaintextCopy = plaintextBytes.ToArray();
        try
        {
            using var encryptedOut = new MemoryStream();
            var encryptedDataGenerator = new PgpEncryptedDataGenerator(
                SymmetricKeyAlgorithmTag.Aes256,
                withIntegrityPacket: true,
                new SecureRandom());
            encryptedDataGenerator.AddMethod(recipientPublicKey);

            using (var encStream = encryptedDataGenerator.Open(encryptedOut, new byte[4096]))
            {
                var compressedDataGenerator = new PgpCompressedDataGenerator(CompressionAlgorithmTag.Zip);
                using (var compStream = compressedDataGenerator.Open(encStream))
                {
                    var signatureGenerator = new PgpSignatureGenerator(signingAlgorithm, HashAlgorithmTag.Sha256);
                    signatureGenerator.InitSign(PgpSignature.BinaryDocument, signingPrivateKey);
                    signatureGenerator.GenerateOnePassVersion(isNested: false).Encode(compStream);

                    var literalGenerator = new PgpLiteralDataGenerator();
                    using (var literalOut = literalGenerator.Open(
                        compStream,
                        PgpLiteralData.Binary,
                        fileName,
                        plaintextCopy.Length,
                        DateTime.UtcNow))
                    {
                        literalOut.Write(plaintextCopy, 0, plaintextCopy.Length);
                        signatureGenerator.Update(plaintextCopy, 0, plaintextCopy.Length);
                    }

                    signatureGenerator.Generate().Encode(compStream);
                }
            }

            return encryptedOut.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextCopy);
        }
    }

    private static (PgpKeyPair Platform, PgpKeyPair Bank) DeriveDeterministicSandboxKeyPairs(string seed)
    {
        var created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var platformPair = GenerateRsaPgpKeyPair(created, CreateSeededRandom($"{seed}:platform"));
        var bankPair = GenerateRsaPgpKeyPair(created, CreateSeededRandom($"{seed}:bank"));
        return (platformPair, bankPair);
    }

    private static SecureRandom CreateSeededRandom(string material)
    {
        var rng = new DigestRandomGenerator(new Sha256Digest());
        rng.AddSeedMaterial(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        return new SecureRandom(rng);
    }

    private static PgpKeyPair GenerateRsaPgpKeyPair(DateTime createdUtc, SecureRandom random)
    {
        var generator = new RsaKeyPairGenerator();
        generator.Init(new RsaKeyGenerationParameters(
            BigInteger.ValueOf(0x10001),
            random,
            strength: 2048,
            certainty: 12));

        return new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, generator.GenerateKeyPair(), createdUtc);
    }

    private static (PgpPrivateKey Private, PgpPublicKey Public) LoadSecretKey(string armored, string? passphrase)
    {
        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(armored));
        using var decoder = PgpUtilities.GetDecoderStream(ms);
        var bundle = new PgpSecretKeyRingBundle(decoder);
        foreach (PgpSecretKeyRing ring in bundle.GetKeyRings())
        {
            foreach (PgpSecretKey key in ring.GetSecretKeys())
            {
                if (key.IsSigningKey)
                {
                    var priv = key.ExtractPrivateKey((passphrase ?? string.Empty).ToCharArray());
                    return (priv, key.PublicKey);
                }
            }
        }

        throw new DomainException("PGP_KEY_LOAD_FAILED", "No valid OpenPGP secret key found.", 500);
    }

    private static PgpPublicKey LoadPublicKey(string armored)
    {
        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(armored));
        using var decoder = PgpUtilities.GetDecoderStream(ms);
        var bundle = new PgpPublicKeyRingBundle(decoder);
        foreach (PgpPublicKeyRing ring in bundle.GetKeyRings())
        {
            foreach (PgpPublicKey key in ring.GetPublicKeys())
            {
                if (key.IsEncryptionKey)
                {
                    return key;
                }
            }
        }

        throw new DomainException("PGP_PUBLIC_KEY_LOAD_FAILED", "No valid OpenPGP encryption public key found.", 500);
    }

    private static string? ReadInlineOrPath(string? inline, string? path)
    {
        if (!string.IsNullOrWhiteSpace(inline))
        {
            return inline;
        }

        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            return File.ReadAllText(path);
        }

        return null;
    }
}
