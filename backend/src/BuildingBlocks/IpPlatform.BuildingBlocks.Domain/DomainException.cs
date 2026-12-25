namespace IpPlatform.BuildingBlocks.Domain;

public sealed class DomainException : Exception
{
    public DomainException(string code, string message, int httpStatusCode = 400)
        : base(message)
    {
        Code = code;
        HttpStatusCode = httpStatusCode;
    }

    public string Code { get; }
    public int HttpStatusCode { get; }
}
