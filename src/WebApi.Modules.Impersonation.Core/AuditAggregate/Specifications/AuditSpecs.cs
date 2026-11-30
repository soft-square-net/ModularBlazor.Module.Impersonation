namespace soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate.Specifications;

/// <summary>The writes of one session, oldest first.</summary>
public sealed class AuditOfSessionSpec : Specification<ActingAuditEntry>
{
    public AuditOfSessionSpec(Guid sessionId) => Query.Where(e => e.SessionId == sessionId).OrderBy(e => e.At);
}
