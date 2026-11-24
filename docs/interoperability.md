# Synthetic interoperability contracts

The original FHIR facade serves create, read, update and limited search for the resource types listed in its capability statement. The workflow projects selected FHIR R4 resources into that store using the Kafka envelope version and case revision. Workflow writes leave existing manually created resources in place. A manual update to a projection resource transfers ownership of that resource to the FHIR client.

| Workflow data | FHIR R4 projection |
| --- | --- |
| Registration and appointment | Patient, Appointment |
| Coverage | Coverage |
| Structured encounter and clinical entries | Encounter, Condition, Observation, Procedure, MedicationRequest |
| Charge capture | ChargeItem |
| Each claim attempt and payer disposition | Claim, ClaimResponse |

The clearinghouse and payer HTTP endpoints exchange typed JSON. Transaction numbers and pipe-separated response fixtures express which business interactions are being modeled.

| Interaction | Synthetic representation |
| --- | --- |
| Eligibility | 270 request and 271 response fixture |
| Prior authorization | 278 request and response fixture |
| Submission acknowledgment | 837 input and 999/277CA acknowledgment fixture |
| Adjudication and remittance | Payer decision and 835 settlement fixture |

Claims use synthetic service codes. Implementation-guide validation, X12 parsing and serialization, EOB and payment reconciliation projections, and a production terminology service are outside this version.
