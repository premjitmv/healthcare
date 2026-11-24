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
string[] types = ["Patient","Practitioner","Encounter","Observation","Condition","MedicationRequest","Procedure","Organization","Coverage","CoverageEligibilityRequest","CoverageEligibilityResponse","Claim","ClaimResponse","ExplanationOfBenefit","PaymentReconciliation","Account","ChargeItem","Invoice"];
IResult Fhir(JsonNode body, int status = 200) => Results.Text(body.ToJsonString(), "application/fhir+json", statusCode: status);
IResult Error(int status,string code,string message) => Fhir(new JsonObject { ["resourceType"]="OperationOutcome", ["issue"]=new JsonArray(new JsonObject { ["severity"]="error", ["code"]=code, ["diagnostics"]=message }) },status);
app.MapGet("/fhir/metadata", () => Fhir(new JsonObject {
 ["resourceType"]="CapabilityStatement",["status"]="active",["date"]="2026-11-24",["kind"]="instance",["fhirVersion"]="4.0.1",["format"]=new JsonArray("json"),
 ["rest"]=new JsonArray(new JsonObject { ["mode"]="server", ["resource"]=new JsonArray(types.Select(t => (JsonNode)new JsonObject { ["type"]=t, ["interaction"]=new JsonArray(new JsonObject { ["code"]="create" },new JsonObject { ["code"]="read" },new JsonObject { ["code"]="search-type" },new JsonObject { ["code"]="update" }) }).ToArray()) })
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
app.MapGet("/fhir/{kind}/{id}", async (string kind,string id,HttpContext ctx,CancellationToken ct) => {
 if (!types.Contains(kind)) return Error(404,"not-supported","Unsupported resource");
 await using var cmd = db.CreateCommand("SELECT body::text FROM resources WHERE kind=$1 AND id=$2");
 cmd.Parameters.AddWithValue(kind); cmd.Parameters.AddWithValue(id);
 var result = await cmd.ExecuteScalarAsync(ct) as string;
 if (result is null) return Error(404,"not-found","Resource not found");
 var resource=JsonNode.Parse(result)!;
 ctx.Response.Headers.ETag=$"W/\"{resource["meta"]?["versionId"]}\"";
 return Fhir(resource);
});
app.MapGet("/fhir/{kind}", async (string kind, HttpContext ctx, CancellationToken ct) => {
 if (!types.Contains(kind)) return Error(404,"not-supported","Unsupported resource");
 var query = ctx.Request.Query;
 if (query.Keys.Any(k => k != "_id" && k != "_count" && k != "patient")) return Error(400,"not-supported","Supported search parameters: _id, patient, _count");
 var count = 20;
 if (query.ContainsKey("_count") && (!int.TryParse(query["_count"],out count) || count < 1 || count > 100)) return Error(400,"invalid","_count must be 1-100");
 var patient = query["patient"].ToString();
 if (patient.Length > 0 && !patient.StartsWith("Patient/")) patient = "Patient/" + patient;
 await using var cmd = db.CreateCommand("SELECT body::text FROM resources WHERE kind=$1 AND ($2='' OR id=$2) AND ($3='' OR body#>>'{subject,reference}'=$3 OR body#>>'{patient,reference}'=$3 OR body#>>'{beneficiary,reference}'=$3) ORDER BY id LIMIT $4");
 cmd.Parameters.AddWithValue(kind); cmd.Parameters.AddWithValue(query["_id"].ToString()); cmd.Parameters.AddWithValue(patient); cmd.Parameters.AddWithValue(count);
 var entries = new JsonArray();
 await using var reader = await cmd.ExecuteReaderAsync(ct);
 while (await reader.ReadAsync(ct)) {
 var resource = JsonNode.Parse(reader.GetString(0))!;
 entries.Add(new JsonObject { ["fullUrl"]=$"{ctx.Request.Scheme}://{ctx.Request.Host}/fhir/{kind}/{resource["id"]}",["resource"]=resource,["search"]=new JsonObject { ["mode"]="match" } });
 }
 return Fhir(new JsonObject { ["resourceType"]="Bundle",["type"]="searchset",["entry"]=entries });
});
app.MapPut("/fhir/{kind}/{id}", async (string kind,string id,HttpContext ctx,CancellationToken ct) => {
 if (!types.Contains(kind)) return Error(404,"not-supported","Unsupported resource");
 JsonObject body;
 try {
 body=(await JsonNode.ParseAsync(ctx.Request.Body,cancellationToken:ct))!.AsObject();
 if ((string?)body["resourceType"] != kind || (string?)body["id"] != id) return Error(400,"invalid","Resource type and ID must match URL");
 _=new FhirJsonParser().Parse<Hl7.Fhir.Model.Resource>(body.ToJsonString());
 } catch (Exception e) when (e is not OperationCanceledException) { return Error(400,"invalid","Invalid FHIR JSON"); }
 var tag=ctx.Request.Headers.IfMatch.ToString();
 if (!tag.StartsWith("W/\"") || !tag.EndsWith("\"") || !int.TryParse(tag[3..^1],out var version) || version < 1 || version == int.MaxValue) return Error(400,"required","Supply If-Match with current weak ETag");
 body["meta"]=new JsonObject { ["versionId"]=(version+1).ToString(),["lastUpdated"]=DateTimeOffset.UtcNow.ToString("O") };
 await using var cmd=db.CreateCommand("UPDATE resources SET body=$3::jsonb WHERE kind=$1 AND id=$2 AND body#>>'{meta,versionId}'=$4");
 cmd.Parameters.AddWithValue(kind);cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(body.ToJsonString());cmd.Parameters.AddWithValue(version.ToString());
 if (await cmd.ExecuteNonQueryAsync(ct)==0) return Error(412,"conflict","Resource missing or version mismatch");
 ctx.Response.Headers.ETag=$"W/\"{version+1}\"";
 return Fhir(body);
});
app.Run();
