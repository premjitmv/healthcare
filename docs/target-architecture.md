# Healthcare and RCM target architecture

Status: proposed target, not implemented. Existing FHIR API is the starting point.

## Context and boundaries
Synthetic US healthcare provider, patient, clinician, billing operator, clearinghouse and payer. No real PHI, payer connectivity or compliance certification.

## Bounded contexts
- Patient access: registration, appointments, coverage, eligibility and authorization.
- Clinical: encounters, observations, conditions, procedures, medication requests.
- Revenue integrity: coding, charge capture, claim validation.
- Revenue cycle: claim lifecycle, denials, remittance, payment posting, reconciliation, patient balances.
- Interoperability: FHIR R4 facade, X12 adapter, terminology mapping.
- Intelligence: advisory claim checks, denial classification, human approval.

## Runtime
React portal -> YARP gateway -> ASP.NET Core services (PatientAccess, Clinical, RevenueCycle, Interoperability). Keycloak OIDC; role and resource-level authorization. PostgreSQL database per bounded context (separate logical databases locally); existing generic FHIR store retained as interoperability projection, not shared business database. Kafka with transactional outbox, consumer inbox, retries and DLQ. Simulated clearinghouse/payer. OpenTelemetry collector, Prometheus, Grafana. Docker Compose locally; Kubernetes target. Secrets externalized, TLS in deployed environments, audit trails, no PHI in telemetry.

## Contracts
FHIR R4 Patient, Practitioner, Organization, Appointment, Encounter, Observation, Condition, Procedure, MedicationRequest, Coverage, CoverageEligibilityRequest/Response, Claim/ClaimResponse, ExplanationOfBenefit, Account, ChargeItem, Invoice, PaymentReconciliation. X12 270/271 eligibility, 278 authorization, 837 claim, 999/277CA acknowledgments, 835 remittance. FHIR and X12 are not losslessly interchangeable. Use versioned mapping and synthetic fixtures; no claim of X12 conformance.

## Workflow
Register -> eligibility -> authorization if required -> encounter -> coding -> charge -> validate -> submit -> acknowledgment -> adjudication -> remittance -> post -> reconcile. Denial branch -> review -> corrected claim or appeal. Claim states Draft, Validated, Submitted, Accepted, Rejected, Adjudicated, Denied, Paid, Reconciled. Partial payments and adjustments tracked separately. Eligibility does not guarantee payment.

## Events
PatientRegistered, CoverageVerified, EncounterCompleted, ChargesCaptured, ClaimValidated, ClaimSubmitted, ClaimAcknowledged, ClaimAdjudicated, RemittanceReceived, PaymentPosted, ClaimDenied, ClaimReconciled. Envelope: eventId, type, version, occurredAt, correlationId, aggregateId. Partition by aggregateId. At-least-once delivery; idempotent consumers and atomic outbox writes; no exactly-once external payment guarantee.

## AI
Advisory coding suggestions, missing documentation detection, claim validation and denial summarization. Retrieval over synthetic policy documents; structured outputs, provenance, confidence, human review; no autonomous clinical or payment decisions.

## Quality attributes and acceptance
Proposed demo targets: p95 read latency <300 ms at 50 requests/sec, RPO 5 min and RTO 30 min for deployed target (not measured). Contract, unit, integration, end-to-end, concurrency, duplicate event, payer outage, recovery and security tests. Demo acceptance: register patient, verify eligibility, complete encounter, create charge, submit claim, simulate denial and corrected claim, post remittance, reconcile ledger; trace via correlation ID.

## Implementation phases
1. Verify current FHIR build and smoke test.
2. Extract domain/application/infrastructure/API layers; introduce migrations and domain stores.
3. Implement deterministic workflow and payer simulator.
4. Add outbox, Kafka, inbox and failure handling.
5. Add portal, identity, audit and observability.
6. Add advisory AI and automated acceptance suite.
7. Document deployment and recovery.

## Implementation

See [ARC42 implementation view](arc42.md) and [synthetic interoperability contracts](interoperability.md) for the implemented runtime and its current limits.
