# Deploy the application workloads

The manifests deploy the gateway, React frontend, FHIR facade, projection worker, payer simulator, and three workflow services. Supply PostgreSQL with logical databases, Kafka, Keycloak, and an OpenTelemetry collector separately. Use a TLS endpoint for the gateway and Identity. Apply network policies that allow browser traffic only through the gateway and that restrict direct FHIR, simulator, Kafka, and PostgreSQL access to appropriate workloads. Adapt the Kafka client configuration to your broker authentication requirements before connecting an authenticated broker.

1. Apply `namespace.yaml`. Create `healthcare-runtime` from a configured copy of `runtime.env.example`. Set `OIDC_METADATA` only when using a separate trusted backchannel endpoint.
2. Create a Secret named `healthcare-databases` using your secret manager. Provide PostgreSQL connection strings under `access`, `clinical`, `revenue`, and `fhir`. Give each workflow user access only to its own database. Set TLS and certificate verification appropriate to the environment.
3. Configure Keycloak with the API audience, workflow role and team mappers from the local realm. Register the portal's HTTPS redirect URL and web origin and provision environment-specific users. Build the portal with `VITE_OIDC_URL` set to the public identity URL.
4. Publish the Workflow, FHIR, and Portal images to your registry. Use a Kustomize overlay to set immutable image digests, storage and ingress policy for the target cluster.
5. Apply the overlay and check deployment readiness. Keep a single replica for initial migration and test upgrades on a copy of the data first. Run the smoke test with dedicated synthetic accounts after exposing the gateway and Keycloak.

Compose is the self-contained demo. These cluster manifests expect external stateful services and an ingress or Gateway API installation. Stateful backup, restore and failover are cluster operator responsibilities.
