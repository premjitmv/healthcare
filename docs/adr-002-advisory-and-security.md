# ADR 002 — Identity and human authority

**Status:** Accepted for the synthetic reference application.

The React public client uses authorization-code flow with PKCE. Workflow APIs independently validate issuer, audience and roles. A workflow-team claim gates access to a particular case. A billing operator needs the reviewer role to record an advisory decision. Application decisions and reads record the subject, action, case, time, and correlation identifier. The FHIR gateway applies staff roles. The legacy loopback FHIR port remains available for existing demo clients.

Advice is grounded in the bundled synthetic policy set. The workflow persists review status separately from financial and clinical decisions. An accepted recommendation has no automatic effect on codes, payments, or claim state. Synthetic credentials are limited to the local demo. A deployed installation should use environment-specific identities, TLS and managed secrets.
