using System.Text.RegularExpressions;
using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Payments.Domain.ValueObjects;

/// <summary>
/// PCI-DSS SAQ-A defense-in-depth guard: rejects any input containing a 13–19 digit raw card
/// number (contiguous or separated by spaces/hyphens) so raw CHD is never accepted or persisted.
/// </summary>
public static partial class PciSafetyGuard
{
    [GeneratedRegex(@"(?<!\d)(?:\d[ -]?){13,19}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex RawCardSequenceRegex();

    public static void EnsureNoRawCardSequence(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        foreach (Match match in RawCardSequenceRegex().Matches(value))
        {
            var digits = new string(match.Value.Where(char.IsDigit).ToArray());
            if (digits.Length is >= 13 and <= 19)
            {
                throw new DomainException(
                    "RAW_PAN_FORBIDDEN",
                    $"Field '{fieldName}' appears to contain a raw 13-19 digit account number. Use a tokenized vault reference instead.",
                    httpStatusCode: 400);
            }
        }
    }
}

/// <summary>
/// Validates a 9-digit U.S. ABA routing number via the standard mod-10 checksum during tokenization,
/// storing only the masked last 4 digits.
/// </summary>
public sealed record AbaRoutingSummary
{
    public string RoutingLast4 { get; }

    private AbaRoutingSummary()
    {
        RoutingLast4 = string.Empty;
    }

    private AbaRoutingSummary(string routingLast4)
    {
        RoutingLast4 = routingLast4;
    }

    public static AbaRoutingSummary FromFullRoutingNumber(string rawNineDigitRouting)
    {
        if (string.IsNullOrWhiteSpace(rawNineDigitRouting))
        {
            throw new DomainException(
                "INVALID_ABA_ROUTING",
                "9-digit ABA routing number is required for ACH bank verification.");
        }

        var trimmed = rawNineDigitRouting.Trim();
        if (trimmed.Length != 9 || !trimmed.All(char.IsAsciiDigit))
        {
            throw new DomainException(
                "INVALID_ABA_ROUTING",
                "ABA routing number must be exactly 9 numeric digits.");
        }

        var d = new int[9];
        for (var i = 0; i < 9; i++)
        {
            d[i] = trimmed[i] - '0';
        }

        var checksum =
            (3 * (d[0] + d[3] + d[6])) +
            (7 * (d[1] + d[4] + d[7])) +
            (d[2] + d[5] + d[8]);

        if (checksum % 10 != 0)
        {
            throw new DomainException(
                "INVALID_ABA_ROUTING_CHECKSUM",
                "ABA routing number failed mod-10 checksum validation.");
        }

        return new AbaRoutingSummary(trimmed[^4..]);
    }

    public static AbaRoutingSummary FromMaskedLast4(string last4)
    {
        if (string.IsNullOrWhiteSpace(last4) || last4.Trim().Length != 4 || !last4.Trim().All(char.IsAsciiDigit))
        {
            throw new DomainException("INVALID_ROUTING_LAST4", "Routing last4 must be exactly 4 numeric digits.");
        }

        return new AbaRoutingSummary(last4.Trim());
    }

    public string MaskedDisplay => $"*****{RoutingLast4}";
}

/// <summary>
/// Enforces B2B-only NACHA Standard Entry Class codes (CCD or CTX). Consumer codes (PPD, WEB) are forbidden.
/// </summary>
public sealed record AchSecCode
{
    public static readonly AchSecCode Ccd = new("CCD");
    public static readonly AchSecCode Ctx = new("CTX");

    public string Value { get; }

    private AchSecCode()
    {
        Value = "CCD";
    }

    private AchSecCode(string value)
    {
        Value = value;
    }

    public static AchSecCode Create(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Ccd;
        }

        var normalized = raw.Trim().ToUpperInvariant();
        return normalized switch
        {
            "CCD" => Ccd,
            "CTX" => Ctx,
            _ => throw new DomainException(
                "CONSUMER_SEC_CODE_FORBIDDEN",
                $"ACH SEC code '{normalized}' is not permitted for B2B corporate transfers. Allowed values: CCD, CTX.",
                httpStatusCode: 400)
        };
    }

    public override string ToString() => Value;
}

public sealed record AchReturnReason
{
    public string Code { get; }
    public string Description { get; }
    public bool IsNoc { get; }
    public bool InvalidatesInstrument { get; }
    public bool BlocksCorporateDebitFilter { get; }
    public bool AllowsControlledRetry { get; }

    private AchReturnReason(
        string code,
        string description,
        bool isNoc,
        bool invalidatesInstrument,
        bool blocksCorporateDebitFilter,
        bool allowsControlledRetry)
    {
        Code = code;
        Description = description;
        IsNoc = isNoc;
        InvalidatesInstrument = invalidatesInstrument;
        BlocksCorporateDebitFilter = blocksCorporateDebitFilter;
        AllowsControlledRetry = allowsControlledRetry;
    }

    public static AchReturnReason Parse(string rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            throw new DomainException("INVALID_ACH_RETURN_CODE", "ACH return or NOC code is required.");
        }

        return rawCode.Trim().ToUpperInvariant() switch
        {
            "R01" => new AchReturnReason("R01", "Insufficient Funds", false, false, false, true),
            "R02" => new AchReturnReason("R02", "Account Closed", false, true, false, false),
            "R03" => new AchReturnReason("R03", "No Account / Unable to Locate Account", false, true, false, false),
            "R04" => new AchReturnReason("R04", "Invalid Account Number Structure", false, true, false, false),
            "R10" => new AchReturnReason("R10", "Customer Advises Unauthorized / Improper", false, true, false, false),
            "R29" => new AchReturnReason("R29", "Corporate Customer Advises Not Authorized", false, false, true, false),
            "C01" => new AchReturnReason("C01", "NOC — Incorrect DFI Account Number", true, false, false, false),
            "C02" => new AchReturnReason("C02", "NOC — Incorrect Routing Number", true, false, false, false),
            "C03" => new AchReturnReason("C03", "NOC — Incorrect Routing & Account Number", true, false, false, false),
            var unknown => throw new DomainException(
                "UNSUPPORTED_ACH_RETURN_CODE",
                $"ACH return/NOC code '{unknown}' is not recognized.",
                httpStatusCode: 400)
        };
    }

    public override string ToString() => Code;
}
