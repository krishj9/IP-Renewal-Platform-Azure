namespace MockBank.Domain;

public sealed class MockBankException(string code, string message, int httpStatusCode = 400)
    : Exception(message)
{
    public string Code { get; } = code;
    public int HttpStatusCode { get; } = httpStatusCode;
}
