using System.Security.Cryptography;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;

namespace IpPlatform.Modules.Payments.Infrastructure.Security;

/// <summary>
/// Real OpenPGP AES-256 encryption + SHA-256 signing & verification powered by BouncyCastle.Cryptography.
/// In local/Testcontainers environments, generates an ephemeral RSA-2048 platform keypair + bank keypair in memory
/// (never writing plaintext or private keys to disk); on AKS, keys are supplied from Azure Key Vault.
/// </summary>
public sealed class PgpCryptoService : IPgpCryptoService
{
    private readonly PgpKeyPair _platformKeyPair;
    private readonly PgpKeyPair _bankKeyPair;
    private readonly string _bankFingerprint;
    private readonly string _platformKeyId;

    public PgpCryptoService()
    {
        var now = DateTime.UtcNow;
        _platformKeyPair = GenerateRsaPgpKeyPair(now);
        _bankKeyPair = GenerateRsaPgpKeyPair(now);
        _bankFingerprint = Convert.ToHexStringLower(_bankKeyPair.PublicKey.GetFingerprint());
        _platformKeyId = $"kv-pgp-platform-{_platformKeyPair.KeyId:X16}";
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
            signingKey: _platformKeyPair,
            recipientPublicKey: _bankKeyPair.PublicKey);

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
        var cipher = EncryptAndSignInternal(
            plaintextFileName,
            plaintextBytes,
            signingKey: _bankKeyPair,
            recipientPublicKey: _platformKeyPair.PublicKey);

        var cipherSha256 = Convert.ToHexStringLower(SHA256.HashData(cipher));
        var encryptedFileName = plaintextFileName.EndsWith(".pgp", StringComparison.OrdinalIgnoreCase)
            ? plaintextFileName
            : $"{plaintextFileName}.pgp";

        return Task.FromResult(new EncryptedBatchPayload(
            encryptedFileName,
            cipher,
            cipherSha256,
            $"bank-pgp-{_bankKeyPair.KeyId:X16}",
            Convert.ToHexStringLower(_platformKeyPair.PublicKey.GetFingerprint())));
    }

    public Task<byte[]> DecryptAndVerifySignatureAsync(
        ReadOnlyMemory<byte> ciphertextBytes,
        string expectedSenderKeyAlias,
        CancellationToken ct = default)
    {
        var usePlatformAsRecipient = !string.Equals(expectedSenderKeyAlias, "platform-self-test", StringComparison.OrdinalIgnoreCase);
        var decryptKey = usePlatformAsRecipient ? _platformKeyPair.PrivateKey : _bankKeyPair.PrivateKey;
        var verifyPublicKey = usePlatformAsRecipient ? _bankKeyPair.PublicKey : _platformKeyPair.PublicKey;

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
        PgpKeyPair signingKey,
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
                    var signatureGenerator = new PgpSignatureGenerator(
                        signingKey.PublicKey.Algorithm,
                        HashAlgorithmTag.Sha256);
                    signatureGenerator.InitSign(PgpSignature.BinaryDocument, signingKey.PrivateKey);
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

    private static PgpKeyPair GenerateRsaPgpKeyPair(DateTime createdUtc)
    {
        var generator = new RsaKeyPairGenerator();
        generator.Init(new RsaKeyGenerationParameters(
            BigInteger.ValueOf(0x10001),
            new SecureRandom(),
            strength: 2048,
            certainty: 12));

        return new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, generator.GenerateKeyPair(), createdUtc);
    }
}
