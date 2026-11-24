# Healthcare FHIR reference service

.NET 10 / FHIR R4 / PostgreSQL. Synthetic data only. Not a certified FHIR server.

## Run locally

Start Docker with Compose v2, then clone the repo and start the stack.

```sh
git clone https://github.com/premjitmv/healthcare.git
cd healthcare
git switch main
git pull --ff-only origin main
docker compose up --build -d
docker compose ps
```

For an existing checkout, start in the repository folder and run from `git switch main` onward.

Open [Healthcare Workbench](http://localhost:8088) and sign in as `demo` with password `local-demo-only`. Allow a minute or two for Keycloak on the first startup. If sign-in fails, run `docker compose logs --tail=80 identity gateway`.

## Walk through a denial and corrected claim

Select **New case ID** when starting a new demo. Keep the same Case ID in every tab. Use synthetic data only. If a case has yet to appear in another tab, wait briefly for the Kafka projection and retry.

| Tab | Actions in order | Expected state |
| --- | --- | --- |
| Patient access | Register patient with `SYN-DEMO`, schedule an appointment, record coverage with `SYN-AUTH`, verify eligibility, and request authorization. | `Authorized` |
| Clinical encounter | Open the encounter, record a synthetic diagnosis and procedure, and complete the encounter. | `EncounterCompleted` |
| Revenue cycle | Assign code `SYN-002`, capture a charge of `100`, draft and validate the claim, submit it, get clearinghouse acknowledgment, and get the payer decision. | `Denied` |
| Revenue cycle | Request advisory review, approve advice, and correct the claim using `SYN-001`. Approval records the decision. Correction returns the claim to draft. | `Draft` |
| Revenue cycle | Validate and submit the corrected claim, get clearinghouse acknowledgment and the payer decision, receive remittance, post payment, and reconcile the ledger. | `Reconciled` |

Expand **Case details** and verify attempt 2 shows $100 billed, $70 payer payment, $15 adjustment, and $15 patient balance. Try **Post payment** again to verify the workflow rejects a second posting.

## Run automated checks

With the stack running, use Python 3 to run the acceptance suite. The fault test stops and restarts the local payer simulator.

```sh
python3 tests/workflow_smoke.py
python3 tests/workflow_smoke.py --compose-faults
```

Run domain tests with the .NET 10 SDK.

```sh
dotnet test tests/Healthcare.Workflow.Tests -c Release
```

## Explore FHIR in Swagger

Open [Swagger UI](http://localhost:8080/swagger) or the [FHIR capability statement](http://localhost:8080/fhir/metadata). In Swagger, expand a GET operation, select **Try it out**, and select **Execute**.

- `GET /fhir/metadata` lists the supported resource types and operations.
- `GET /fhir/{kind}` searches a resource type. Set `kind` to a case-sensitive FHIR resource name such as `Patient`, `Encounter`, or `Claim`. For example, [search Patient resources](http://localhost:8080/fhir/Patient?_count=5).
- `GET /fhir/{kind}/{id}` reads one resource of that type. Paste the resource ID returned by a search or create operation.
- Search supports `_id`, `_count` (up to 100), and limited `patient` reference filtering. PUT requires the current weak ETag in `If-Match` and a resource ID matching the URL.

Run `python3 samples/clinical_to_claim.py` to populate the FHIR API with a separate synthetic example using scripted eligibility and claim responses. The FHIR facade supports create, read, search, and update for 18 resource types. Full profile validation, referential integrity, and pagination remain outside the current scope.

## Find traces by correlation ID

Expand **Case details** after a successful workflow action and copy the response's `correlationId`. It defaults to the Case ID. API callers can supply a UUID using `X-Correlation-Id`. Set the shell variable below to the value you copied.

```sh
CORRELATION_ID='paste-the-correlation-id-here'
docker compose logs --no-color --since=30m collector |
  grep -F -C 30 "$CORRELATION_ID"
```

Look for the span attribute `workflow.correlation_id` and the nearby trace ID. Allow a few seconds for the collector to export a batch. Widen `--since` if the action was earlier. The `--no-color` flag removes ANSI terminal colors from the output so it is easier to read, copy, and search.

[Prometheus](http://localhost:9090) and [Grafana](http://localhost:3000) are configured for metrics. The local trace lookup uses the collector's debug output. Searchable traces in OpenSearch would require configuring a trace ingestion pipeline and OpenSearch Dashboards.

## Demo accounts and operations

- `registrar`, `clinician` and `biller` use the same demo password and have single-role access.
- Existing FHIR clients can still use the local port 8080. The FHIR endpoint on gateway port 8088 requires a staff token.
- Inspect the service audit tables by case ID to see request subjects and correlation IDs. Inspect `healthcare.workflow.v1.dlq` for invalid-envelope diagnostics. A broker or database outage resumes from unsent outbox rows or uncommitted Kafka offsets after service recovery.
- Stop with `docker compose down` to retain volumes. Back up the PostgreSQL databases and Kafka data before deploying a schema or infrastructure upgrade.

See [ARC42](docs/arc42.md), [target architecture](docs/target-architecture.md), and [Kubernetes deployment](deploy/kubernetes/README.md).

The default advisory agent retrieves a matching synthetic policy and produces a deterministic recommendation. To exercise the optional model, configure `ADVISORY_COMPLETIONS_URL` and `ADVISORY_MODEL` on the revenue service. Supply `ADVISORY_TOKEN` from a secret if the endpoint requires authentication. The model receives only a bundled policy and two derived Boolean flags. Results always require human review.
