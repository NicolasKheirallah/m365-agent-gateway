# Azure reference deployment (AGW-OPS-007)

**Not executed.** This directory holds a reference for Azure Container Apps with a user-assigned managed
identity and Key Vault. The authoring environment had no `az` CLI, no Bicep compiler, and no Azure subscription, and
no Azure resource was created. `scripts/verify-deploy.mjs` checks the files statically only: required resources and
settings, the Production startup settings, no secret values, and a parameter file that parses. Compile, what-if and
deploy in your own subscription before relying on any of it.

| File | Purpose |
|---|---|
| [main.bicep](main.bicep) | Key Vault (RBAC, purge protection, deny-by-default network ACL), user-assigned identity with Key Vault Secrets User, Log Analytics, Container Apps environment, Azure Files shares for `/data` and the key ring, and a single-replica Container App |
| [main.parameters.example.json](main.parameters.example.json) | Placeholder parameter values (`REPLACE_*`). Copy it outside the repository, fill it in, and do not commit the filled copy |

## What the template sets

- **One replica.** `minReplicas` and `maxReplicas` are 1 and `activeRevisionsMode` is `Single`. SQLite and the
  in-process rate limiter are node-local.
- **Production settings.** `ASPNETCORE_ENVIRONMENT=Production`, `Gateway__DeploymentMode=SingleNode`,
  `Gateway__PublicBaseUrl=https://<publicHostname>`, an administrator tenant GUID, `AllowedHosts` set to the public name
  (plus `localhost` for probes, with a `Host: localhost` probe header), agent key expiry, and the key ring.
- **Ingress.** External, HTTP target port 8080, `allowInsecure: false`. Container Apps terminates TLS.
- **Managed identity.** One user-assigned identity. It holds **Key Vault Secrets User** on the vault only. The
  registry pull also needs `AcrPull` on the registry; the template does not assign it (see below).
- **Secrets.** The key-ring password is a Key Vault reference (`keyVaultUrl` plus the identity). No value is stored
  in the template or the parameter file. The storage account key is a `@secure()` parameter that you pass at
  deployment time from a secret store.
- **Policy engine.** `BuiltIn`. The reference runs no OPA sidecar. Using OPA would need the Rego policy mounted into
  the container, which this reference does not do.

## Known gaps and risks (read before use)

1. **SQLite on Azure Files.** SQLite expects local file locking and caching semantics. SMB shares do not give those
   guarantees, so the database on `/data` can corrupt or lock under load. The shares are provided so state survives
   revisions. Treat the Azure Files setup as an evaluation aid until PostgreSQL persistence (AGW-OPS-003) exists.
   Nothing here measured SQLite on SMB.
2. **Storage account key.** This template passes an account key to Container Apps environment storage for Azure Files. As
   understood from the Container Apps documentation, the platform keeps it as an environment secret; this was not checked here. Rotate it with the storage account and do not put it in a parameter file. Managed
   identity access to Azure Files is not used here, and it was not verified whether this platform path supports it.
3. **Key-ring file.** `keyring.pfx` must be uploaded to the `gateway-keyring` share out of band, and its password stored in
   Key Vault under `keyRingPasswordSecretName`. The share is read-only inside the container. Back up both the file and
   the database: the gateway refuses to start without a readable, unexpired certificate.
4. **Key Vault network ACL.** The vault denies by default and allows the `AzureServices` bypass. Whether Container Apps
   reads Key Vault secrets through that bypass was **not verified**. If it does not, the first revision fails to start.
   Add an explicit allow rule for your addresses or use a private endpoint, and record what you observed.
5. **Registry pull.** `AcrPull` on the registry for the identity is not assigned by this template. Assign it out of
   band (or add a role assignment for your registry) before the first revision.
6. **Image pinning.** Use a digest-pinned image reference. A mutable tag makes the deployed build unknown.
7. **No live Entra or Graph test.** The template does not configure Entra app registrations or consent. Follow
   DEPLOYMENT.md, "Microsoft Entra setup checklist", in your tenant.

## Runbook (for an operator, not executed here)

```bash
# 1. Validate and preview. NOT RUN in this repository.
az bicep build --file deploy/azure/main.bicep
az deployment group what-if --resource-group <rg> --template-file deploy/azure/main.bicep \
  --parameters @<filled-copy-of-main.parameters.example.json> \
  --parameters storageAccountKey="$STORAGE_KEY"   # from your secret store; never written to disk or git

# 2. Before the first revision: create the secret and the registry pull permission.
#    Key Vault: set secret gateway-keyring-password; registry: grant AcrPull to the identity.
# 3. Upload keyring.pfx to the gateway-keyring share (out of band).
# 4. Deploy, then read the outputs: identityClientId, defaultFqdn.
# 5. Create the Graph connection with clientId = identityClientId and set, in the gateway configuration:
#      Gateway__ConnectionCredentials__<connectionId>__Kind=ManagedIdentity
#      Gateway__ConnectionCredentials__<connectionId>__ManagedIdentityClientId=<identityClientId>
#    The gateway accepts a managed identity for Application connections only; OBO needs an MSAL client credential (DEPLOYMENT.md, "Graph credentials").
# 6. Check /health/ready from outside the environment via the public host, then the Mode B and admin checks in DEPLOYMENT.md.
```

`identityClientId` must equal the connection's client ID: the gateway rejects a managed-identity token whose app ID
does not match the connection (`ManagedIdentityTokenMatchesConnection`).
