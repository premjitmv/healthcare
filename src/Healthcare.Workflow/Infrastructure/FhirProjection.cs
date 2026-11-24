using System.Text.Json.Nodes;
using Healthcare.Workflow.Application;
using Npgsql;

namespace Healthcare.Workflow.Infrastructure;

public sealed class FhirProjection(NpgsqlDataSource dataSource)
{
    public async Task Apply(WorkflowEvent message, CancellationToken ct)
    {
        var journey = message.Journey;
        var id = message.AggregateId.ToString();
        var patientReference = Reference($"Patient/{id}");
        var resources = new List<JsonObject>();
        if (journey.PatientAlias is not null)
            resources.Add(new JsonObject
            {
                ["resourceType"] = "Patient", ["id"] = id, ["active"] = true,
                ["identifier"] = new JsonArray(new JsonObject { ["system"] = "urn:healthcare:synthetic-case", ["value"] = journey.PatientAlias })
            });
        if (journey.Appointment is { } appointment)
            resources.Add(new JsonObject
            {
                ["resourceType"] = "Appointment", ["id"] = id, ["status"] = "proposed",
                ["start"] = appointment.ToString("O"), ["end"] = appointment.AddMinutes(30).ToString("O"),
                ["participant"] = new JsonArray(new JsonObject { ["actor"] = patientReference.DeepClone(), ["status"] = "needs-action" })
            });
        if (journey.State is not ("New" or "Registered" or "Scheduled" or "Covered" or "Ineligible" or "Eligible" or "Authorized"))
            resources.Add(new JsonObject
            {
                ["resourceType"] = "Encounter", ["id"] = id, ["status"] = journey.State == "InEncounter" ? "in-progress" : "finished",
                ["class"] = new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v3-ActCode", ["code"] = "AMB" },
                ["subject"] = patientReference.DeepClone()
            });
        for (var index = 0; index < journey.Documentation.Length; index++)
        {
            var entry = journey.Documentation[index];
            var kind = entry.Type switch
            {
                "condition" => "Condition", "observation" => "Observation",
                "procedure" => "Procedure", "medication" => "MedicationRequest", _ => null
            };
            if (kind is null)
                continue;
            var resource = new JsonObject
            {
                ["resourceType"] = kind, ["id"] = $"{id}-{index}",
                ["subject"] = patientReference.DeepClone(), ["encounter"] = Reference($"Encounter/{id}")
            };
            var concept = new JsonObject { ["text"] = entry.Value };
            if (kind == "MedicationRequest")
            {
                resource["medicationCodeableConcept"] = concept;
                resource["intent"] = "order";
                resource["status"] = "active";
            }
            else
            {
                resource["code"] = concept;
                if (kind == "Observation")
                    resource["status"] = "final";
                if (kind == "Procedure")
                    resource["status"] = "completed";
            }
            resources.Add(resource);
        }
        if (message.Type == "CoverageRecorded")
            resources.Add(new JsonObject
            {
                ["resourceType"] = "Coverage", ["id"] = id,
                ["status"] = journey.Coverage == "SYN-INACTIVE" ? "cancelled" : "active",
                ["beneficiary"] = patientReference.DeepClone(),
                ["identifier"] = new JsonArray(new JsonObject { ["system"] = "urn:healthcare:synthetic-plan", ["value"] = journey.Coverage }),
                ["payor"] = new JsonArray(Display("Synthetic payer"))
            });
        if (message.Type == "ChargesCaptured")
            resources.Add(new JsonObject
            {
                ["resourceType"] = "ChargeItem", ["id"] = id, ["status"] = "billable",
                ["code"] = Concept(journey.Code!), ["subject"] = patientReference.DeepClone(),
                ["context"] = Reference($"Encounter/{id}"), ["priceOverride"] = Money(journey.Charge)
            });

        var claimId = $"{id}-{journey.Attempt}";
        if (message.Type == "ClaimSubmitted")
            resources.Add(new JsonObject
            {
                ["resourceType"] = "Claim", ["id"] = claimId, ["status"] = "active",
                ["type"] = ClaimType(), ["use"] = "claim", ["patient"] = patientReference.DeepClone(),
                ["created"] = message.OccurredAt.ToString("O"), ["provider"] = Display("Synthetic provider"),
                ["priority"] = Concept("Normal"), ["total"] = Money(journey.Charge),
                ["insurance"] = new JsonArray(new JsonObject { ["sequence"] = 1, ["focal"] = true, ["coverage"] = Reference($"Coverage/{id}") }),
                ["item"] = new JsonArray(new JsonObject { ["sequence"] = 1, ["productOrService"] = Concept(journey.Code!), ["net"] = Money(journey.Charge) })
            });
        if (message.Type is "ClaimAdjudicated" or "ClaimDenied")
            resources.Add(new JsonObject
            {
                ["resourceType"] = "ClaimResponse", ["id"] = claimId, ["status"] = "active",
                ["type"] = ClaimType(), ["use"] = "claim", ["patient"] = patientReference.DeepClone(),
                ["created"] = message.OccurredAt.ToString("O"), ["insurer"] = Display("Synthetic payer"),
                ["request"] = Reference($"Claim/{claimId}"), ["outcome"] = "complete",
                ["disposition"] = journey.Denial ?? "Synthetic payment approved"
            });

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        foreach (var resource in resources)
        {
            resource["meta"] = new JsonObject
            {
                ["versionId"] = message.Revision.ToString(), ["lastUpdated"] = message.OccurredAt.ToString("O"),
                ["source"] = "urn:healthcare:workflow"
            };
            await using var command = new NpgsqlCommand("""
                INSERT INTO resources(kind,id,body) VALUES ($1,$2,$3::jsonb)
                ON CONFLICT (kind,id) DO UPDATE SET body=EXCLUDED.body
                WHERE resources.body#>>'{meta,source}' = 'urn:healthcare:workflow'
                AND (resources.body#>>'{meta,versionId}')::bigint < $4
                """, connection, tx);
            command.Parameters.AddWithValue((string)resource["resourceType"]!);
            command.Parameters.AddWithValue((string)resource["id"]!);
            command.Parameters.AddWithValue(resource.ToJsonString());
            command.Parameters.AddWithValue(message.Revision);
            await command.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    private static JsonObject Concept(string value) => new() { ["text"] = value };
    private static JsonObject Display(string value) => new() { ["display"] = value };
    private static JsonObject Money(decimal value) => new() { ["value"] = value, ["currency"] = "USD" };
    private static JsonObject ClaimType() => new()
    {
        ["coding"] = new JsonArray(new JsonObject
        {
            ["system"] = "http://terminology.hl7.org/CodeSystem/claim-type", ["code"] = "professional"
        })
    };

    private static JsonObject Reference(string value) => new() { ["reference"] = value };
}
