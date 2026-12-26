using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Payments.Domain.ValueObjects;

/// <summary>
/// 15-digit NACHA Trace Number: 8-digit Originating DFI ID + 7-digit entry sequence number.
/// </summary>
public sealed record NachaTraceNumber
{
    public string Value { get; }

    private NachaTraceNumber()
    {
        Value = string.Empty;
    }

    private NachaTraceNumber(string value)
    {
        Value = value;
    }

    public static NachaTraceNumber Create(string odfi8Digits, int sequenceNumber)
    {
        if (string.IsNullOrWhiteSpace(odfi8Digits) || odfi8Digits.Trim().Length != 8 || !odfi8Digits.Trim().All(char.IsAsciiDigit))
        {
            throw new DomainException("INVALID_ODFI_ID", "Originating DFI ID must be exactly 8 numeric digits.");
        }

        if (sequenceNumber is <= 0 or > 9_999_999)
        {
            throw new DomainException("INVALID_TRACE_SEQUENCE", "NACHA trace sequence must be between 1 and 9,999,999.");
        }

        return new NachaTraceNumber($"{odfi8Digits.Trim()}{sequenceNumber:D7}");
    }

    public static NachaTraceNumber FromExisting(string raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.Length != 15 || !trimmed.All(char.IsAsciiDigit))
        {
            throw new DomainException("INVALID_TRACE_NUMBER", "NACHA trace number must be exactly 15 numeric digits.");
        }

        return new NachaTraceNumber(trimmed);
    }

    public string SequenceLast7 => Value[^7..];
    public override string ToString() => Value;
}

/// <summary>
/// NACHA Entry Hash: rightmost 10 digits of the integer sum of all 8-digit Receiving DFI routing prefixes
/// in Record Type 6 entries (truncating overflow past 10 digits per NACHA rules).
/// </summary>
public sealed record NachaEntryHash
{
    private const long TenDigitModulus = 10_000_000_000L;

    public string Value { get; }

    private NachaEntryHash()
    {
        Value = "0000000000";
    }

    private NachaEntryHash(string value)
    {
        Value = value;
    }

    public static NachaEntryHash Compute(IEnumerable<string> receivingDfi8DigitPrefixes)
    {
        ArgumentNullException.ThrowIfNull(receivingDfi8DigitPrefixes);
        long accumulator = 0;
        var count = 0;

        foreach (var raw in receivingDfi8DigitPrefixes)
        {
            var trimmed = raw?.Trim() ?? string.Empty;
            if (trimmed.Length != 8 || !trimmed.All(char.IsAsciiDigit))
            {
                throw new DomainException(
                    "INVALID_RDFI_PREFIX",
                    $"Receiving DFI prefix '{raw}' must be exactly 8 numeric digits.");
            }

            var numeric = long.Parse(trimmed);
            accumulator = checked(accumulator + numeric) % TenDigitModulus;
            count++;
        }

        if (count == 0)
        {
            throw new DomainException("EMPTY_NACHA_HASH", "At least one RDFI prefix is required to compute a NACHA entry hash.");
        }

        return new NachaEntryHash(accumulator.ToString("D10"));
    }

    public static NachaEntryHash FromExisting(string raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.Length != 10 || !trimmed.All(char.IsAsciiDigit))
        {
            throw new DomainException("INVALID_ENTRY_HASH", "NACHA entry hash must be exactly 10 numeric digits.");
        }

        return new NachaEntryHash(trimmed);
    }

    public override string ToString() => Value;
}

/// <summary>
/// Single-character NACHA File ID Modifier ('A'..'Z', then '0'..'9') incremented per UTC day per ODFI.
/// </summary>
public sealed record FileIdModifier
{
    private const string Sequence = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    public char Value { get; }

    private FileIdModifier()
    {
        Value = 'A';
    }

    private FileIdModifier(char value)
    {
        Value = value;
    }

    public static FileIdModifier Create(char value)
    {
        var upper = char.ToUpperInvariant(value);
        if (!Sequence.Contains(upper))
        {
            throw new DomainException("INVALID_FILE_ID_MODIFIER", "File ID modifier must be A-Z or 0-9.");
        }

        return new FileIdModifier(upper);
    }

    public static FileIdModifier ForDailyIndex(int zeroBasedIndex)
    {
        if (zeroBasedIndex < 0 || zeroBasedIndex >= Sequence.Length)
        {
            throw new DomainException(
                "DAILY_FILE_MODIFIER_EXHAUSTED",
                "Exceeded maximum 36 NACHA files per UTC day (A-Z, 0-9).",
                httpStatusCode: 409);
        }

        return new FileIdModifier(Sequence[zeroBasedIndex]);
    }

    public override string ToString() => Value.ToString();
}
