# Architecture

Single deployable ASP.NET Core service with FHIR R4 parsing and parameterized PostgreSQL JSONB storage. Initial vertical slice uses minimal APIs and Npgsql directly; controllers, EF Core, search, update, full validation and reference integrity are follow-up work. No authentication: synthetic data only. Health endpoint is liveness, not database readiness.
