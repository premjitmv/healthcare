using System.Text.Json;
using Healthcare.Workflow.Application;
using Healthcare.Workflow.Domain;

namespace Healthcare.Workflow.Infrastructure;

public sealed class SimulatorClient(HttpClient client, Runtime runtime) : IWorkflowIntegrations
{
    public Task<ClearinghouseResult> Acknowledge(Exchange request, CancellationToken ct) =>
        Send<ClearinghouseResult>("/clearinghouse/837", request, ct);

    public Task<PayerResult> Adjudicate(Exchange request, CancellationToken ct) =>
        Send<PayerResult>("/payer/adjudicate", request, ct);

    public Task<EligibilityResult> Verify(Exchange request, CancellationToken ct) =>
        Send<EligibilityResult>("/payer/270", request, ct);

    public Task<AuthorizationResult> Authorize(Exchange request, CancellationToken ct) =>
        Send<AuthorizationResult>("/payer/278", request, ct);

    private async Task<T> Send<T>(string path, Exchange exchange, CancellationToken ct)
    {
        try
        {
            using var response = await client.PostAsJsonAsync(runtime.Simulator + path, exchange, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
                ?? throw new JsonException("Simulator returned an empty response.");
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException)
        {
            throw new IntegrationUnavailable(error);
        }
    }
}
