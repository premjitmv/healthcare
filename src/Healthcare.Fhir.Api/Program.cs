using System.Text.Json.Nodes;
using Hl7.Fhir.Serialization;
using Npgsql;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("Fhir") ?? throw new InvalidOperationException("Missing Fhir connection string")));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks();
var app = builder.Build();
app.UseSwagger();
app.UseSwaggerUI();
app.MapHealthChecks("/health");
var db = app.Services.GetRequiredService<NpgsqlDataSource>();
await using (var cmd = db.CreateCommand("CREATE TABLE IF NOT EXISTS resources (kind text NOT NULL, id text NOT NULL, body jsonb NOT NULL, PRIMARY KEY(kind,id))")) await cmd.ExecuteNonQueryAsync();
string[] types = ["Patient","Practitioner","Encounter","Observation"];
IResult Fhir(JsonNode body, int status = 200) => Results.Text(body.ToJsonString(), "application/fhir+json", statusCode: status);
IResult Error(int status,string code,string message) => Fhir(new JsonObject { ["resourceType"]="OperationOutcome", ["issue"]=new JsonArray(new JsonObject { ["severity"]="error", ["code"]=code, ["diagnostics"]=message }) },status);
app.MapGet("/fhir/metadata", () => Fhir(new JsonObject {
 ["resourceType"]="CapabilityStatement",["status"]="active",["date"]="2026-11-24",["kind"]="instance",["fhirVersion"]="4.0.1",["format"]=new JsonArray("json"),
 ["rest"]=new JsonArray(new JsonObject { ["mode"]="server", ["resource"]=new JsonArray(types.Select(t => (JsonNode)new JsonObject { ["type"]=t, ["interaction"]=new JsonArray(new JsonObject { ["code"]="create" },new JsonObject { ["code"]="read" }) }).ToArray()) })
}));
app.MapPost("/fhir/{kind}", async (string kind, HttpContext ctx, CancellationToken ct) => {
 if (!types.Contains(kind)) return Error(404,"not-supported","Unsupported resource");
 JsonObject body;
 try {
 body = (await JsonNode.ParseAsync(ctx.Request.Body,cancellationToken:ct))!.AsObject();
 if ((string?)body["resourceType"] != kind) return Error(400,"invalid","Resource type mismatch");
 _ = new FhirJsonParser().Parse<Hl7.Fhir.Model.Resource>(body.ToJsonString());
 } catch (Exception e) when (e is not OperationCanceledException) { return Error(400,"invalid","Invalid FHIR JSON"); }
 var id = Guid.NewGuid().ToString();
 body["id"]=id;
 body["meta"]=new JsonObject { ["versionId"]="1",["lastUpdated"]=DateTimeOffset.UtcNow.ToString("O") };
 await using var cmd = db.CreateCommand("INSERT INTO resources(kind,id,body) VALUES ($1,$2,$3::jsonb)");
 cmd.Parameters.AddWithValue(kind); cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(body.ToJsonString());
 await cmd.ExecuteNonQueryAsync(ct);
 ctx.Response.Headers.Location=$"/fhir/{kind}/{id}";
 ctx.Response.Headers.ETag="W/\"1\"";
 return Fhir(body,201);
});
app.MapGet("/fhir/{kind}/{id}", async (string kind,string id,CancellationToken ct) => {
 if (!types.Contains(kind)) return Error(404,"not-supported","Unsupported resource");
 await using var cmd = db.CreateCommand("SELECT body::text FROM resources WHERE kind=$1 AND id=$2");
 cmd.Parameters.AddWithValue(kind); cmd.Parameters.AddWithValue(id);
 var result = await cmd.ExecuteScalarAsync(ct) as string;
 return result is null ? Error(404,"not-found","Resource not found") : Fhir(JsonNode.Parse(result)!);
});
app.Run();
