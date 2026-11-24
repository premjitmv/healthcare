# ADR 001 — Workflow handoff and delivery

**Status:** Accepted for the synthetic reference application.

Each workflow service uses its own logical PostgreSQL database. A command writes the state transition, audit entry, transaction receipt, and Kafka outbox row in one EF Core save. Kafka is keyed by the case UUID. The publisher marks an event sent after broker confirmation. Database commit or process failures can lead to republishing. Receivers write the inbox and projection together before committing offsets. A monotonic revision prevents a duplicate or stale snapshot from overwriting a newer one. Malformed envelopes go to a diagnostic dead-letter topic. Database outages are retried at the same offset.

The application uses snapshots to make deterministic handoffs simple to replay in a demo. This replicates synthetic case information into participating stores and couples services to a versioned envelope. A real deployment should send purpose-specific integration events with explicitly scoped clinical and billing data.

A command is the unit of HTTP idempotency. The request receipt is tied to the case, authenticated requester, action, and payload. Optimistic concurrency protects against competing state transitions. The simulator uses a deterministic case-and-attempt control number. Real partner integrations require partner-issued keys and independent reconciliation of duplicate or ambiguous outcomes.
