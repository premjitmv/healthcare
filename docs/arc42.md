# Healthcare RCM reference application

## 1. Introduction and goals

Walk a synthetic US provider case from registration and eligibility to signed-off clinical documentation, claim submission, denial handling, remittance, posting, and reconciliation. Operators can inspect business state and trace actions by correlation ID.

## 2. Constraints

.NET 10, React, FHIR R4, PostgreSQL and Kafka. Synthetic codes, patient aliases and partner transactions only. Partner messages model intent using a tested deterministic simulator and a simplified transaction representation.

## 3. Context and scope

Registrar, clinician, billing operator and reviewer are Keycloak roles. The simulated clearinghouse acknowledges claim submissions and the payer returns eligibility, authorization, adjudication and settlement results. [Runtime diagram](enterprise-runtime.puml).

## 4. Solution strategy

Separate logical databases for access, clinical, revenue and FHIR. Deploy the workflow host with a service role and apply state transitions in the domain. Integrate contexts using versioned Kafka envelopes and maintain a read projection for the FHIR facade.

## 5. Building blocks

| Component | Responsibility |
| --- | --- |
| Patient access | Registration, appointment, coverage, eligibility and prior authorization |
| Clinical | Encounter and documented diagnosis, observation, procedure, medication and note |
| Revenue | Coding, charge capture, claim control, denial review, remittance, posting and reconciliation |
| Interoperability | Existing FHIR R4 facade and Kafka-driven FHIR projection |
| Simulator | Deterministic clearinghouse and payer exchange |
| Intelligence | Synthetic policy checks and human decision record |

## 6. Runtime view

The portal signs in through Keycloak and routes through YARP. Each service verifies the token. A database transaction writes state, audit and outbox. Kafka carries the case revision across service boundaries. A corrected claim increments the attempt at submission. [Claim sequence](claim-workflow.puml).

## 7. Deployment view

Compose includes the stateful dependencies and monitoring components. Kubernetes manifests cover the stateless application workloads and rely on provisioned stateful dependencies. [Kubernetes configuration](../deploy/kubernetes/README.md).

## 8. Cross-cutting concepts

A UUID correlates commands, audit rows and event envelopes. HTTP command keys and consumer inboxes handle distinct duplicate-delivery scenarios. Optimistic revision checks protect concurrent commands. Workflow audit tables are separate from telemetry. Keycloak roles and team scope gate workflow access.

## 9. Architecture decisions

- [Workflow handoff and delivery](adr-001-workflow-delivery.md)
- [Identity and human authority](adr-002-advisory-and-security.md)

## 10. Quality requirements

The automated acceptance checks cover denial/correction, ledger arithmetic, duplicate posting, case scope, role checks and FHIR projection. The latency, RPO, and RTO numbers in the target architecture are measurement goals.

## 11. Risks and technical debt

Single-broker Compose and synthetic balances model a demo. Cluster HA, requirements for real X12/FHIR profiles, security hardening for legacy data, full interop mappings, backpressure, retention policies, and recovery measurements require further deployment work.

## 12. Glossary

RCM is revenue cycle management. An inbox records a consumed event ID. An outbox stores an event atomically with the transaction that created it. Remittance communicates payer settlement and adjustments.
