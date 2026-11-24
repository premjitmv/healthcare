using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Healthcare.Workflow.Domain;
using Healthcare.Workflow.Application;

namespace Healthcare.Workflow.Infrastructure;

public sealed class AdvisoryAgent(IHttpClientFactory clients, IConfiguration config, ILogger<AdvisoryAgent> log) : IAdvisoryAgent
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Policy[] policies = JsonSerializer.Deserialize<Policy[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Policies", "synthetic-policy.json")), Json)
        ?? throw new InvalidOperationException("Synthetic policy set is unavailable.");

    public async Task<Advice> Propose(Journey journey, CancellationToken ct)
    {
        var hasProcedure = journey.Documentation.Any(entry => entry.Type == "procedure");
        var denied = journey.State == "Denied";
        var policy = policies.Single(source => source.Id == (denied ? "SYN-POL-03" : hasProcedure ? "SYN-POL-01" : "SYN-POL-02"));
        var fallback = new Advice(policy.Kind, policy.Text, policy.Id, "Medium", "Pending");
        var endpoint = config["ADVISORY_COMPLETIONS_URL"];
        var model = config["ADVISORY_MODEL"];
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(model))
            return fallback;

        try
        {
            // Only the selected synthetic policy and derived flags enter the model request.
            using var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
            if (config["ADVISORY_TOKEN"] is { Length: > 0 } token)
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            message.Content = JsonContent.Create(new
            {
                model,
                messages = new[]
                {
                    new { role = "system", content = "Return a JSON object with finding and confidence. Use only the supplied synthetic policy. Confidence must be Low, Medium, or High. Give advice to a human reviewer in one or two sentences. Never instruct clinical care or post a payment." },
                    new { role = "user", content = JsonSerializer.Serialize(new { policy, denied, hasProcedure }, Json) }
                },
                response_format = new { type = "json_object" },
                max_tokens = 200
            });
            using var response = await clients.CreateClient("advisory").SendAsync(message, ct);
            response.EnsureSuccessStatusCode();
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var content = body.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            var result = JsonSerializer.Deserialize<Output>(content ?? "{}", Json);
            return result is { Finding.Length: > 0 and <= 500, Confidence: "Low" or "Medium" or "High" }
                ? fallback with { Finding = result.Finding, Confidence = result.Confidence }
                : fallback;
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            log.LogWarning("Advisory model unavailable after {Failure}", error.GetType().Name);
            return fallback;
        }
    }

    private sealed record Policy(string Id, string Kind, string Text);
    private sealed record Output(string Finding, string Confidence);
}
