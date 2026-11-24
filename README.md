# Healthcare FHIR reference service

.NET 10 / FHIR R4 / PostgreSQL. Synthetic data only. Not a certified FHIR server.

## Run

`docker compose up --build -d`

`python3 samples/clinical_to_claim.py`

Swagger: http://localhost:8080/swagger. Metadata: http://localhost:8080/fhir/metadata.

18 resource types support create/read/search/update. Search supports `_id`, `_count` (max 100) and limited `patient` reference filtering. PUT requires current weak ETag in If-Match and matching resource ID. Demo creates scripted eligibility and claim responses, not actual adjudication. No real payer or X12 integration. Full validation, reference integrity, pagination, authentication, automated tests and build/runtime verification remain pending.
