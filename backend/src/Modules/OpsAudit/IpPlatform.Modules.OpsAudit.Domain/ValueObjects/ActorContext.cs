using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.OpsAudit.Domain.ValueObjects;

public sealed record ActorContext
{
    public string ActorId { get; }
    public string Role { get; }

    private ActorContext(string actorId, string role)
    {
        ActorId = actorId;
        Role = role;
    }

    public static ActorContext Create(string actorId, string role)
    {
        if (string.IsNullOrWhiteSpace(actorId))
        {
            throw new DomainException("INVALID_ACTOR_ID", "Actor ID is required for audit entries.");
        }

        if (string.IsNullOrWhiteSpace(role))
        {
            throw new DomainException("INVALID_ACTOR_ROLE", "Actor role is required for audit entries.");
        }

        return new ActorContext(actorId.Trim(), role.Trim().ToUpperInvariant());
    }
}
