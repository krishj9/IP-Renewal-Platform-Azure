using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using MockBank.Application.Ports;
using MockBank.Domain;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Prng;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;

namespace MockBank.Infrastructure.Security;

public sealed class BankPgpOptions
{
    public const string SectionName = "Pgp";

    /// <summary>Armored PGP secret key for the Bank (or loaded from BankPrivateKeyPath / Key Vault CSI).</summary>
    public string? BankPrivateKeyArmored { get; set; }
    public string? BankPrivateKeyPath { get; set; }
    public string? BankPrivateKeyPassphrase { get; set; }

    /// <summary>Armored PGP public key of the IP Platform (or loaded from PlatformPublicKeyPath / Key Vault CSI).</summary>
    public string? PlatformPublicKeyArmored { get; set; }
    public string? PlatformPublicKeyPath { get; set; }

    /// <summary>
    /// Non-production local/sandbox seed allowing Host.Api and MockBank.Host to derive matching
    /// RSA-2048 OpenPGP keypairs automatically without committing static private keys in Git.
    /// </summary>
    public string? SandboxDevSeed { get; set; }
}

public sealed class BankPgpService : IBankPgpService
{
    private readonly PgpPrivateKey _bankPrivateKey;
    private readonly PgpPublicKey _bankPublicKey;
    private readonly PgpPublicKey _platformPublicKey;
    private readonly string _bankKeyId;
    private readonly string _platformFingerprint;

    public BankPgpService(IOptions<BankPgpOptions> options)
    {
        var opts = options.Value;
        var bankPrivArmored = ReadInlineOrPath(opts.BankPrivateKeyArmored, opts.BankPrivateKeyPath);
        var platformPubArmored = ReadInlineOrPath(opts.PlatformPublicKeyArmored, opts.PlatformPublicKeyPath);

        if (!string.IsNullOrWhiteSpace(bankPrivArmored) && !string.IsNullOrWhiteSpace(platformPubArmored))
        {
            var (priv, pub) = LoadSecretKey(bankPrivArmored, opts.BankPrivateKeyPassphrase);
            _bankPrivateKey = priv;
            _bankPublicKey = pub;
            _platformPublicKey = LoadPublicKey(platformPubArmored);
        }
        else if (!string.IsNullOrWhiteSpace(opts.SandboxDevSeed))
        {
            var (platformPair, bankPair) = DeriveDeterministicSandboxKeyPairs(opts.SandboxDevSeed.Trim());
            _bankPrivateKey = bankPair.PrivateKey;
            _bankPublicKey = bankPair.PublicKey;
            _platformPublicKey = platformPair.PublicKey;
        }
        else
        {
            var now = DateTime.UtcNow;
            var bankPair = GenerateRsaKeyPair(now, new SecureRandom());
            var platformPair = GenerateRsaKeyPair(now, new SecureRandom());
            _bankPrivateKey = bankPair.PrivateKey;
            _bankPublicKey = bankPair.PublicKey;
            _platformPublicKey = platformPair.PublicKey;
        }

        _bankKeyId = $"mock-bank-pgp-{_bankPublicKey.KeyId:X16}";
        _platformFingerprint = Convert.ToHexStringLower(_platformPublicKey.GetFingerprint());
    }

    public Task<byte[]> DecryptAndVerifyPlatformFileAsync(
        ReadOnlyMemory<byte> ciphertextBytes,
        CancellationToken ct = default)
    {
        try
        {
            using var inputStream = new MemoryStream(ciphertextBytes.ToArray());
            using var decoderStream = PgpUtilities.GetDecoderStream(inputStream);
            var pgpFactory = new PgpObjectFactory(decoderStream);

            var firstObj = pgpFactory.NextPgpObject();
            var encryptedList = firstObj as PgpEncryptedDataList
                ?? pgpFactory.NextPgpObject() as PgpEncryptedDataList
                ?? throw new MockBankException("PGP_INVALID_PAYLOAD", "Ciphertext does not contain an OpenPGP encrypted packet.");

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
                throw new MockBankException("PGP_MISSING_KEY_PACKET", "No public-key encrypted packet found in payload.");
            }

            using var clearStream = pbe.GetDataStream(_bankPrivateKey);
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
                onePassSig.InitVerify(_platformPublicKey);
                message = plainFactory.NextPgpObject();
            }

            if (message is not PgpLiteralData literalData)
            {
                throw new MockBankException("PGP_MISSING_LITERAL_DATA", "PGP payload did not contain literal data.");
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
                throw new MockBankException("PGP_UNSIGNED_PAYLOAD", "Inbound platform file is missing OpenPGP signature.");
            }

            var sigList = plainFactory.NextPgpObject() as PgpSignatureList;
            if (sigList is null || sigList.Count == 0 || !onePassSig.Verify(sigList[0]))
            {
                throw new MockBankException("PGP_SIGNATURE_INVALID", "OpenPGP signature verification failed.");
            }

            if (!pbe.IsIntegrityProtected() || !pbe.Verify())
            {
                throw new MockBankException("PGP_INTEGRITY_FAILED", "OpenPGP MDC integrity verification failed.");
            }

            return Task.FromResult(output.ToArray());
        }
        catch (MockBankException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new MockBankException("PGP_DECRYPT_ERROR", $"OpenPGP decryption failed: {ex.Message}");
        }
    }

    public Task<EncryptedSftpPayload> EncryptAndSignForPlatformAsync(
        string plaintextFileName,
        ReadOnlyMemory<byte> plaintextBytes,
        CancellationToken ct = default)
    {
        var plaintextCopy = plaintextBytes.ToArray();
        try
        {
            using var encryptedOut = new MemoryStream();
            var encryptedDataGenerator = new PgpEncryptedDataGenerator(
                SymmetricKeyAlgorithmTag.Aes256,
                withIntegrityPacket: true,
                new SecureRandom());
            encryptedDataGenerator.AddMethod(_platformPublicKey);

            using (var encStream = encryptedDataGenerator.Open(encryptedOut, new byte[4096]))
            {
                var compressedDataGenerator = new PgpCompressedDataGenerator(CompressionAlgorithmTag.Zip);
                using (var compStream = compressedDataGenerator.Open(encStream))
                {
                    var signatureGenerator = new PgpSignatureGenerator(
                        _bankPublicKey.Algorithm,
                        HashAlgorithmTag.Sha256);
                    signatureGenerator.InitSign(PgpSignature.BinaryDocument, _bankPrivateKey);
                    signatureGenerator.GenerateOnePassVersion(isNested: false).Encode(compStream);

                    var literalGenerator = new PgpLiteralDataGenerator();
                    using (var literalOut = literalGenerator.Open(
                        compStream,
                        PgpLiteralData.Binary,
                        plaintextFileName,
                        plaintextCopy.Length,
                        DateTime.UtcNow))
                    {
                        literalOut.Write(plaintextCopy, 0, plaintextCopy.Length);
                        signatureGenerator.Update(plaintextCopy, 0, plaintextCopy.Length);
                    }

                    signatureGenerator.Generate().Encode(compStream);
                }
            }

            var cipher = encryptedOut.ToArray();
            var cipherSha = Convert.ToHexStringLower(SHA256.HashData(cipher));
            var encryptedName = plaintextFileName.EndsWith(".pgp", StringComparison.OrdinalIgnoreCase)
                ? plaintextFileName
                : $"{plaintextFileName}.pgp";

            return Task.FromResult(new EncryptedSftpPayload(
                encryptedName,
                cipher,
                cipherSha,
                _bankKeyId,
                _platformFingerprint));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextCopy);
        }
    }

    public static (string ArmoredPrivate, string ArmoredPublic) ExportArmoredRsaKeyPair(string identity, string? passphrase = null)
    {
        var pair = GenerateRsaKeyPair(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new SecureRandom());
        var secretKey = new PgpSecretKey(
            PgpSignature.DefaultCertification,
            pair,
            identity,
            SymmetricKeyAlgorithmTag.Null,
            (passphrase ?? string.Empty).ToCharArray(),
            useSha1: true,
            hashedPackets: null,
            unhashedPackets: null,
            new SecureRandom());

        using var privMs = new MemoryStream();
        using (var privArmor = new ArmoredOutputStream(privMs))
        {
            secretKey.Encode(privArmor);
        }

        using var pubMs = new MemoryStream();
        using (var pubArmor = new ArmoredOutputStream(pubMs))
        {
            secretKey.PublicKey.Encode(pubArmor);
        }

        return (Encoding.ASCII.GetString(privMs.ToArray()), Encoding.ASCII.GetString(pubMs.ToArray()));
    }

    private static (PgpKeyPair Platform, PgpKeyPair Bank) DeriveDeterministicSandboxKeyPairs(string seed)
    {
        var created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var platformPair = GenerateRsaKeyPair(created, CreateSeededRandom($"{seed}:platform"));
        var bankPair = GenerateRsaKeyPair(created, CreateSeededRandom($"{seed}:bank"));
        return (platformPair, bankPair);
    }

    private static SecureRandom CreateSeededRandom(string material)
    {
        var rng = new DigestRandomGenerator(new Sha256Digest());
        rng.AddSeedMaterial(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        return new SecureRandom(rng);
    }

    private static PgpKeyPair GenerateRsaKeyPair(DateTime createdUtc, SecureRandom random)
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

        throw new MockBankException("PGP_KEY_LOAD_FAILED", "No valid OpenPGP secret key found in armored payload.", 500);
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

        throw new MockBankException("PGP_PUBLIC_KEY_LOAD_FAILED", "No valid OpenPGP encryption public key found.", 500);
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
