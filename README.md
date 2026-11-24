# Healthcare FHIR reference service

.NET 10 / FHIR R4 / PostgreSQL. Synthetic data only. Not a certified FHIR server.

## Run

`docker compose up --build -d`

`python3 samples/clinical_to_claim.py`

Swagger: http://localhost:8080/swagger. Metadata: http://localhost:8080/fhir/metadata.

18 resource types support create/read/search/update. Search supports `_id`, `_count` (max 100) and limited `patient` reference filtering. PUT requires current weak ETag in If-Match and matching resource ID. Demo creates scripted eligibility and claim responses, not actual adjudication. No real payer or X12 integration. Full profile validation, reference integrity and pagination are outside the FHIR facade’s current scope. The enterprise gateway adds OIDC staff access to FHIR on port 8088.

## Healthcare and revenue cycle demo

Run `docker compose up --build -d` and open [Healthcare Workbench](http://localhost:8088). Sign in as `demo` with password `local-demo-only`. Start by registering a case ID and use the same ID in each workflow tab. Enter synthetic aliases beginning with `SYN-`. Use coverage `SYN-AUTH` to exercise prior authorization. Enter code `SYN-002` to trigger payer denial and use `SYN-001` on the corrected claim. After adjudication, record remittance, post payment, and reconcile. If a downstream case hasn't appeared yet, wait for the Kafka projection and retry.

```sh
dotnet test tests/Healthcare.Workflow.Tests -c Release
python3 tests/workflow_smoke.py
```

- `registrar`, `clinician` and `biller` use the same demo password and have single-role access.
- Existing FHIR clients can still use the local port 8080. The FHIR endpoint on gateway port 8088 requires a staff token.
- Prometheus and Grafana are exposed on loopback ports 9090 and 3000. Collector logs contain exported traces.
- Inspect the service audit tables by case ID to see request subjects and correlation IDs. Inspect `healthcare.workflow.v1.dlq` for invalid-envelope diagnostics. A broker or database outage resumes from unsent outbox rows or uncommitted Kafka offsets after service recovery.
- Stop with `docker compose down` to retain volumes. Back up the PostgreSQL databases and Kafka data before deploying a schema or infrastructure upgrade.

See [ARC42](docs/arc42.md), [target architecture](docs/target-architecture.md), and [Kubernetes deployment](deploy/kubernetes/README.md).

The default advisory agent retrieves a matching synthetic policy and produces a deterministic recommendation. To exercise the optional model, configure `ADVISORY_COMPLETIONS_URL` and `ADVISORY_MODEL` on the revenue service. Supply `ADVISORY_TOKEN` from a secret if the endpoint requires authentication. The model receives only a bundled policy and two derived Boolean flags. Results always require human review.
