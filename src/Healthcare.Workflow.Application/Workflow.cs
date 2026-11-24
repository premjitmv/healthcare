using Healthcare.Workflow.Domain;

namespace Healthcare.Workflow.Application;

public sealed record WorkflowEvent(Guid EventId, string Type, int Version, DateTimeOffset OccurredAt,
    Guid CorrelationId, Guid AggregateId, long Revision, string Origin, Journey Journey);

public static class Workflow
{
    public static string? Owner(string action) => action switch
    {
        "register" or "schedule" or "coverage" or "verify" or "authorize" => "access",
        "encounter" or "observation" or "condition" or "procedure" or "medication" or "note" or "complete" => "clinical",
        "code" or "charge" or "draft" or "validate" or "submit" or "acknowledge" or "adjudicate"
            or "correct" or "appeal" or "reconsider" or "remit" or "post" or "reconcile"
            or "advise" or "approve" or "decline" => "revenue",
        _ => null
    };
}
