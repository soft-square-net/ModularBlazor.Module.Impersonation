using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Contracts.WorkItems;
using soft.square.net.WebApi.Modules.Impersonation.Core.SessionAggregate;

namespace soft.square.net.WebApi.Modules.Impersonation.UseCases;

/// <summary>
/// What the module tells the rest of the platform: when a session ends, the member who was acted as gets a notice in
/// their My work (a work item of type <see cref="NoticeType"/>, assigned to them, open until they read it). The module
/// subscribes to nothing and offers no live topics.
/// </summary>
public static class ImpersonationEvents
{
    public const string ModuleId = "impersonation";

    /// <summary>The work-item type of a notice; its id is the session's id.</summary>
    public const string NoticeType = "notice";

    /// <summary>The client page of a notice.</summary>
    public const string NoticePage = "impersonation/notices/{id}";

    /// <summary>The manifest's work-item types: notices, with their page, closed state and names.</summary>
    public static IReadOnlyList<WorkItemTypeDefinition> WorkItemTypes { get; } =
    [
        new(NoticeType)
        {
            PagePattern = NoticePage,
            ClosedStates = [NoticeStates.Read],
            Titles = new Dictionary<string, string> { ["en"] = "Impersonation notice", ["ar"] = "إشعار انتحال الهوية" },
            StateTitles = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                [NoticeStates.Unread] = new Dictionary<string, string> { ["en"] = "Unread", ["ar"] = "غير مقروء" },
                [NoticeStates.Read] = new Dictionary<string, string> { ["en"] = "Read", ["ar"] = "مقروء" },
            },
        },
    ];

    /// <summary>The notice of a session, as other modules see it.</summary>
    public static WorkItemSnapshot Notice(ImpersonationSession session) => new(
        new WorkItemRef(ModuleId, NoticeType, session.Id.ToString()),
        $"{session.ActorName ?? session.ActorId} acted as you",
        session.NoticeState ?? NoticeStates.Unread,
        WorkItemAssignee.User(session.TargetUserId),
        DueAt: null,
        UnitId: null) { Sequence = session.Version };

    /// <summary>Puts the notice of a session that has just ended in the module's outbox (sent with the same save).</summary>
    public static void PublishNotice(this IIntegrationEvents events, ImpersonationSession session) =>
        events.PublishWorkItemAssigned(Notice(session), previousAssignee: null);

    /// <summary>Puts the "read" of a notice in the outbox, so My work closes it.</summary>
    public static void PublishNoticeRead(this IIntegrationEvents events, ImpersonationSession session) =>
        events.PublishWorkItemStateChanged(Notice(session), NoticeStates.Unread);
}
