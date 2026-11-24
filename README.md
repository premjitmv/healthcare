# Healthcare FHIR reference service

Minimal .NET 10 / HL7 FHIR R4 learning service. Synthetic data only; not a certified FHIR server.

## Run

```sh
docker compose up --build
curl -H 'Content-Type: application/fhir+json' --data @samples/patient.json http://localhost:8080/fhir/Patient
curl http://localhost:8080/fhir/metadata
```

Swagger: http://localhost:8080/swagger. Health: http://localhost:8080/health.

Supports POST and GET by ID for Patient, Practitioner, Encounter and Observation. Uses Firely parsing and Npgsql JSONB storage. No full profile validation, authentication, search, updates or reference checks yet. See docs/architecture.md. Build and runtime verification pending.
