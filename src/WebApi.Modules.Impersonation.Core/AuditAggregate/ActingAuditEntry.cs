namespace soft.square.net.WebApi.Modules.Impersonation.Core.AuditAggregate;

/// <summary>
/// One write made while acting, as the host reported it after the request ran (on any module's route): who really
/// acted, as whom, what was called and how it ended. Never changed after it is written.
/// </summary>
public sealed class ActingAuditEntry : AggregateRoot<Guid>, ITenantOwned
{
    public const int MethodMaxLength = 16;
    public const int PathMaxLength = 1000;
    public const int EndpointMaxLength = 300;
    public const int CorrelationIdMaxLength = 128;

    private ActingAuditEntry() { } // EF Core

    public string TenantId { get; set; } = "";
    public Guid SessionId { get; private set; }
    public string ActorId { get; private set; } = "";
    public string TargetUserId { get; private set; } = "";
    public string Method { get; private set; } = "";
    public string Path { get; private set; } = "";
    public string? Endpoint { get; private set; }
    public int StatusCode { get; private set; }
    public string CorrelationId { get; private set; } = "";
    public DateTimeOffset At { get; private set; }

    public static ActingAuditEntry Record(Guid sessionId, string actorId, string targetUserId, string method, string path,
        string? endpoint, int statusCode, string? correlationId, DateTimeOffset at) => new()
    {
        Id = Guid.CreateVersion7(at),
        SessionId = sessionId,
        ActorId = actorId,
        TargetUserId = targetUserId,
        Method = Cut(method, MethodMaxLength).ToUpperInvariant(),
        Path = Cut(path, PathMaxLength),
        Endpoint = string.IsNullOrWhiteSpace(endpoint) ? null : Cut(endpoint, EndpointMaxLength),
        StatusCode = statusCode,
        CorrelationId = Cut(correlationId ?? "", CorrelationIdMaxLength),
        At = at,
    };

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;
}
