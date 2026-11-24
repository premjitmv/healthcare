using Healthcare.Workflow.Domain;

namespace Healthcare.Workflow.Application;

public record Exchange(Guid Id, int Attempt, string? Code, decimal Amount, bool Appealed, string? Coverage);

public interface IWorkflowIntegrations
{
    Task<ClearinghouseResult> Acknowledge(Exchange request, CancellationToken ct);
    Task<PayerResult> Adjudicate(Exchange request, CancellationToken ct);
    Task<EligibilityResult> Verify(Exchange request, CancellationToken ct);
    Task<AuthorizationResult> Authorize(Exchange request, CancellationToken ct);
}

public interface IAdvisoryAgent
{
    Task<Advice> Propose(Journey journey, CancellationToken ct);
}

public sealed class WorkflowCoordinator(IWorkflowIntegrations integrations, IAdvisoryAgent advisor)
{
    public async Task<(Journey Next, string Event)> Execute(Guid id, Journey journey, string action, Input input, CancellationToken ct)
    {
        var exchange = new Exchange(id, journey.Attempt, journey.Code, journey.Charge,
            journey.Documentation.Any(entry => entry.Type == $"appeal-{journey.Attempt}"), journey.Coverage);
        return (journey.State, action) switch
        {
            ("Submitted", "acknowledge") => journey.Apply(action, input, clearinghouse: await integrations.Acknowledge(exchange, ct)),
            ("Accepted", "adjudicate") => journey.Apply(action, input, payer: await integrations.Adjudicate(exchange, ct)),
            ("Covered", "verify") => journey.Apply(action, input, eligibility: await integrations.Verify(exchange, ct)),
            ("Eligible", "authorize") when journey.AuthorizationRequired =>
                journey.Apply(action, input, authorization: await integrations.Authorize(exchange, ct)),
            (_, "advise") when journey.CanRequestAdvice => journey.Apply(action, input, advice: await advisor.Propose(journey, ct)),
            _ => journey.Apply(action, input)
        };
    }
}

public sealed class IntegrationUnavailable(Exception cause) : Exception("The simulator is unavailable.", cause);
