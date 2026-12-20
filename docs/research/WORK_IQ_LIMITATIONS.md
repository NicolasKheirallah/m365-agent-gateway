# Work IQ Limitations, Prerequisites, and Open Questions

**Research date:** 2026-12-18 (all sources accessed this date)
**Companion file:** [API_CAPABILITIES.md](./API_CAPABILITIES.md) for endpoint and permission details.
**Scope:** Work IQ and the adjacent Microsoft 365 Copilot APIs only; no tenant credentials were used and no live calls were made.
**Method:** the configured web-search provider returned HTTP 402; research used Microsoft's public Learn search API and direct retrieval of primary documentation. This is a documentation review, not a security assessment or live validation.

## Status taxonomy

**Documented and supported** | **Preview** | **Tenant-dependent** | **Unverified** | **Unsupported**

## 1. Status snapshot (do not collapse these into one label)

| Surface or feature | Status on 2026-12-18 | Primary-source evidence |
|---|---|---|
| Work IQ API family / remote MCP / A2A / REST entry points | Documented and supported; CLI page states Work IQ reached General Availability on **June 16, 2026** | [W1][W2][W3][W9][W14] |
| Work IQ MCP `retrieve` tool | **Preview** (public preview) | [W3][W4][W5] |
| Work IQ MCP `ask`, entity tools, schema tools | Documented and supported; no preview banner on the tool-reference sections reviewed | [W4] |
| Work IQ untrusted-content sanitization | **Preview** | [W4] |
| Work IQ MCP policy governance | Documented and supported; tenant-level toggle only in the initial release; rollout/behavior **Tenant-dependent** | [W7] |
| Work IQ REST conversational API (`/rest/conversations/...`) | Documented and supported; `/rest/beta/...` variants are **Preview / not for production** | [W11][W12][W13] |
| Work IQ A2A v1.0 and v0.3 | Documented and supported; no preview banner; default is v0.3 when the header is omitted | [W10] |
| Microsoft 365 Copilot Chat API | **Preview** | [W18] |
| Microsoft 365 Copilot Retrieval API | Documented and supported for Copilot-licensed users; pay-as-you-go consumption is **Preview** | [W17] |
| Work IQ API numeric throughput/RPM/TPM quotas | **Unverified** — no published numeric quota table found in official Work IQ docs reviewed | [W1-W14] |
| Work IQ availability in GCC/DoD/21Vianet/non-commercial clouds | **Unverified** — no availability matrix found in Work IQ docs | [W1-W14] |

## 2. Licensing and tenant prerequisites

### 2.1 One-time tenant enablement

The official enablement guide lists these prerequisites: a **usage-based billing plan in Copilot Studio** with an Azure subscription and resource group assigned; a user assigned to the billing plan; and a **Global Administrator** for the one-time service-principal setup. [W9]

The setup creates the Work IQ service principal in the tenant so applications can request tokens for it. The documented admin-center/Graph Explorer path uses:

```http
POST https://graph.microsoft.com/v1.0/servicePrincipals
{ "appId": "fdcc1f02-fc51-4226-8753-f668596af7f7" }
```

The setup guide describes consenting to `Application.ReadWrite.All` in the admin's own Graph Explorer session and treats `201 Created` as success and a conflict as “already exists.” [W9] This is an administrator onboarding step, not a gateway runtime call; the gateway should never hold `Application.ReadWrite.All`.

The MCP docs add a failure mode: the Work IQ service principal is normally created on first Work IQ use, but if an admin configures Work IQ MCP policy before any MCP use, policy configuration can fail because the principal does not exist yet. An administrator must pre-provision it using the enablement steps. [W3][W9]

### 2.2 Billing model and Copilot licensing

- Work IQ API usage is **independent of Microsoft 365 Copilot licensing** and is sold through usage-based billing. Users without a Copilot license are billed based on usage; licensed users are subject to usage-based billing for custom and third-party agents. [W1]
- Work IQ API usage consumes **Copilot Credits** shared with other eligible services. It is listed as a service managed by usage-based billing in the Microsoft 365 admin center. [W1][W19]
- To use Work IQ API, the calling user must be covered by a spending policy that includes the Work IQ API service. Tenant setup alone is not enough. The retrieve prerequisites explicitly include setup of Copilot Credits billing and assignment to a spending policy that includes Work IQ API. [W5][W20]
- Billing coverage is **Tenant-dependent** and enforced at request time. A `403` can mean no admin consent, the user is not covered by a spending policy, a limit is exhausted, or tenant policy denied the request; do not retry these as transient errors. [W5][W6]
- The A2A quickstart reports that a newly added billing-plan user may need 15–30 minutes to propagate and that an empty 200 can occur while a newly assigned Copilot license's index is being built. These are operational troubleshooting notes, not SLAs. [W10]
- There is no public numeric Copilot Credit rate for each Work IQ operation in the docs reviewed. Budget using the tenant's Cost Management dashboard/spending-policy limits and a pilot; do not estimate from the legacy Retrieval API's request cap. [W19][W20]

### 2.3 Do not mix licensing models

The older Microsoft 365 Copilot APIs require a **Microsoft 365 Copilot license per user** accessing Copilot functionality and an E3/E5 (or equivalent) foundation. The Copilot Chat API says support for users without a Copilot add-on is currently unavailable. [W16][W18] The Copilot Retrieval API is included with a Copilot add-on, with pay-as-you-go (preview) only for tenant-level sources, not OneDrive. [W17] These are not the Work IQ entitlement; verify separately before enabling either path.

## 3. Authentication, consent, and authorization limits

### 3.1 Delegated-only identity model

- Work IQ uses Microsoft Entra ID **delegated** authentication. Requests run in the signed-in user's context; **application-only authentication is not supported**. [W2]
- OBO is supported. The A2A quickstart explicitly tells server-side agents to use a confidential-client registration with a secret or certificate and the On-Behalf-Of flow; the API surface and `WorkIQAgent.Ask` delegated permission are the same. The public-client flow in the quickstart is for the sample, not the production gateway pattern. [W2][W10]
- Protected-resource metadata for MCP clients is discovered from the `WWW-Authenticate` header at `https://workiq.svc.cloud.microsoft/.well-known/oauth-protected-resource/mcp`. A live unauthenticated probe on 2026-12-19 confirmed this path; the base path without `/mcp` returned HTTP `400`. [W3]
- Work IQ resource/audience: `api://workiq.svc.cloud.microsoft`; the token's `aud` must match it. [W8][W10]
- The permission reference currently lists three delegated scopes, all requiring admin consent: `WorkIQAgent.Ask`, `WorkIQ.Read`, and `WorkIQ.Act`. [W8] The MCP overview refers to “four broad OAuth permissions”; the fourth is not named. **Unverified**; do not invent or request an unknown scope. [W3][W8]
- The docs reviewed do not provide a tool-by-tool mapping for `WorkIQ.Read` versus `WorkIQ.Act`. `WorkIQAgent.Ask` is the only scope tied to concrete read/ask examples (MCP retrieve, REST Chat, A2A quickstart). Treat any broader scope request as a separate security review. [W5][W8][W10]

### 3.2 Consent and common failures

- Unauthorized (401): likely wrong token audience or missing `scp` claim containing `WorkIQAgent.Ask`. [W5]
- Forbidden (403): check admin consent, user access to the resource, spending-policy coverage/limits, and tenant MCP policy. If the error includes required scopes, admin consent was not granted. [W5][W10]
- A2A quickstart troubleshooting expects admin consent for `WorkIQAgent.Ask`; `AADSTS65001: consent required` means consent is missing. [W10]
- Tools not appearing in `tools/list`: tenant availability or Work IQ MCP blocked by policy. Tool availability and schemas can evolve. [W5]
- Do not trust a long-lived session or static tool list: re-read the tool list for each connection and enforce gateway-side allowlists. [W5]

### 3.3 Multi-tenant (parent/child) issuer requirement

In multitenant parent/child organizations, the access token's `iss` must match the tenant the signed-in user belongs to, **not** the tenant where the app is registered. Enabling Work IQ in both tenants is insufficient. The docs require a multitenant app registration (`AzureADMultipleOrgs`) and sign-in through the user's home-tenant authority; otherwise requests fail with `400 AuthenticationError: Error authenticating with resource`. [W2] This is a **Tenant-dependent** integration constraint that must be tested with guest/parent-child accounts.

## 4. Policy and data-protection limits

### 4.1 Work IQ MCP tenant policy

- The work IQ policy layer uses Rego/OPA for governance and is layered with Entra authentication, OAuth permissions, and the signed-in user's resource permissions. It cannot grant access beyond what the user already has. [W7]
- In the initial release, admins can turn Work IQ MCP policy on or off for the whole tenant. Per-user, per-app, per-agent, and scenario-specific policy templates are **not part of the initial control surface**. [W7]
- Mutation operations (create, update, delete, and actions such as sending mail) are **disallowed by default**. Admins can enable supported mutation scenarios through tenant policy. [W4][W7]
- A policy change in the Microsoft 365 admin center can take **up to 24 hours** to apply across the tenant. [W7]
- A policy-allowed request can still fail because the underlying resource rejects the signed-in user's access. Policy approval is not an access guarantee. [W7]
- Effective allowed/blocked path lists are tenant-policy dependent; docs list default allowed prefixes `/me/`, `/users/`, `/sites/` and default blocked segments `/authentication/`, `/servicePrincipals/`. [W4]

### 4.2 Sanitization and untrusted content (Preview)

- Untrusted-content sanitization is **Preview**. It applies to email, calendar-invitation, and Word-document grounding content before Copilot synthesizes an `ask`/A2A/REST answer; to email/calendar/Word source content for `retrieve`; and to eligible email/calendar fields returned by `fetch` **only when `query` is supplied** and the path/field conditions are met. [W4]
- `fetch` sanitization scope is limited to mailbox-message and calendar-event fields (`subject`, `bodyPreview`, `body`/`body.content`) when `$select` is absent or includes those fields. It does not sanitize other object types, attachments, or Word documents on fetch. [W4]
- Sanitization reduces risk but does not guarantee content is accurate or safe. The application remains responsible for output filtering and sensitive-information redaction. [W4]
- `retrieve` can return `contentProtection`, sensitivity-label metadata, `entityUrl`, URLs, and identifiers. A missing, failed, blocked, or unrecognized `contentProtection` value must **not** be treated as allow. URLs and identifiers are references, not authorization; re-check access when following them. [W5]
- Do not rely on the MCP `content` array for retrieve results; it can be empty while `structuredContent["application/vnd.ms-workiq.retrieval"].results` contains results. Do not parse grounding Markdown for application logic. [W5]

## 5. Region, cloud, and tenant-scope limitations

- No Work IQ official availability matrix for commercial vs. GCC/DoD/21Vianet or specific data-residency commitments was found in the reviewed documentation. The documented endpoints use the commercial `workiq.svc.cloud.microsoft` host. **Unverified**; do not promise sovereign-cloud support or data residency without written confirmation and live testing. [W1-W14]
- Work IQ is described as permission-aware and respecting Microsoft 365 permissions, sensitivity labels, and compliance controls. These are product documentation claims, not independent verification or a substitute for the gateway's authorization design. [W1][W2]
- The multi-tenant issuer rule is a real tenant architecture restriction (see §3.3). [W2]
- Work IQ MCP policy settings are tenant-scoped. Do not assume a tool, path, or mutation allowed in one tenant is allowed in another. [W7]
- Work IQ CLI platform support: Windows (x64/ARM64), Linux (x64/ARM64), macOS (x64/ARM64), and WSL with browser support. This does not say anything about server API region availability. [W14]

## 6. Throttling, quotas, and failure behavior

### 6.1 What is documented

| Constraint | Value / behavior | Source |
|---|---|---|
| Work IQ-wide numeric RPM/TPM/concurrency quota | **No published numeric quota found** in official Work IQ docs reviewed | [W1-W14] |
| `fetch` collection results | Per-tenant policy limits; default injected `$top=25`, maximum 100 | [W4] |
| `fetch` chat messages | Maximum 10 per request | [W4] |
| `fetch` pagination parameters | `$skip` and `$skiptoken` blocked | [W4] |
| `fetch_blob` raw file size | Default limit 4 MB; configurable per path; over-limit returns a tool error, not content | [W4] |
| `retrieve` result-count cap | Not stated; do not import legacy Retrieval API's 25-result cap into Work IQ | [W4][W5][W17] |
| Billing/spending limits | Managed in Copilot Cost Management; exhausted policy limits or missing coverage can yield 403; propagation is not instant | [W5][W19][W20] |
| Work IQ retries | Server performs no automatic retries; client decides | [W4] |
| MCP tool failure signal | HTTP 200 plus `isError: true` and error details; may wrap a downstream 429 | [W4] |
| Retry-After handling | Downstream `Retry-After` may not be forwarded for Copilot chat throttling; delay can be unknown | [W4] |
| Policy denial | Governance decision; do not retry automatically | [W5][W7] |
| Retrieve terminal errors | `isError: true` or `stoppedReason: "error"`; response may include `errorCode`, `recoveryAction`, `retryAfterSeconds` | [W5] |

The Work IQ overview says the platform logs and evaluates tool invocations, enabling auditability, usage analytics, rate limiting, and real-time compliance. That describes platform capability; it does **not** publish a rate-limit number or an SLA. [W1]

### 6.2 Gateway retry rule

For an MCP tool error, inspect `isError` and error content, not just HTTP status. Honor a retry delay only when supplied; otherwise use bounded exponential backoff with jitter. Do not retry 401/403 policy/consent failures, invalid schemas, or policy denials. Preserve correlation IDs and timestamps for support. [W4][W5][W7]

### 6.3 Boundaries of the legacy caps

The older Copilot Retrieval API has explicit limits: 1,500-character query, one `dataSource` per call, max 25 results, up to 200 requests/user/hour, and an invalid KQL `filterExpression` executes without scoping. These are **legacy Retrieval API limits**, not Work IQ MCP limits. [W17] The Work IQ migration guide explicitly warns that migration is not a mechanical endpoint substitution and that additional filter support is on the roadmap. [W6]

## 7. Documented inconsistencies and contract hazards

These are not guessed defects in the live service; they are contradictions or copy errors visible in current official docs. Treat them as reasons to discover and validate contracts at runtime.

| Hazard | What the sources say | Handling |
|---|---|---|
| Tool count | Work IQ overview: “10 generic tools”; MCP overview table and tool reference enumerate 12 tool names including `fetch_blob`, `retrieve`, `list_agents` | Resolve from live `tools/list`; do not code a fixed count [W1][W3][W4] |
| Permission count | MCP overview: “Four broad OAuth permissions”; permissions reference lists three delegated scopes | Ask Microsoft/tenant admin; request only `WorkIQAgent.Ask` for the first read-only slice [W3][W8] |
| `call_function` parameter | Parameter table says `functionUrl`; the example request uses `parentUrl` | Use `functionUrl` only after verifying the live schema; never send both blindly [W4] |
| `list_agents` call | Tool section is `list_agents`; the example's tool name is `list_agent` | Fetch tool name from `tools/list` [W4] |
| `fetch` paging | Text says `$skip` and `$skiptoken` are blocked; example response's `@odata.nextLink` contains `$skip` | Do not dereference a nextLink through the same tool until live-tested; paginate with explicit bounded queries [W4] |
| Tools over REST | Migration guide says Work IQ tools are “planned to become available over REST in November 2026”; no such endpoint appears in the REST docs reviewed on 2026-12-18 | Treat REST tools as **Unverified**; keep MCP for `retrieve` [W6][W11] |
| Response shape | Older retrieve clients may expect top-level `markdown`/`retrievalHits`; current docs say `results` replaces them | Read the current MCP `structuredContent` contract; feature-detect by tool schema/version [W4][W5][W6] |
| `/beta` stability | REST docs show both stable `/rest/...` and `/rest/beta/...`; beta is explicitly subject to change and unsupported for production | Pin to stable `/rest/...`; do not certify beta paths [W12][W13] |

## 8. Official SDKs and sample code

- **Work IQ CLI / local MCP:** the documented npm package is `@microsoft/workiq`; `workiq mcp` runs an MCP stdio server. The Work IQ docs also document VS Code and GitHub Copilot CLI integration. [W14][W22]
- **Remote MCP:** connect any MCP client using the endpoint and OAuth metadata; the MCP docs do not require or document a Microsoft Work IQ MCP SDK. [W3][W5]
- **A2A:** quickstart uses the A2A .NET SDK (`a2aproject/a2a-dotnet`) and also provides a raw-HTTP sample. The .NET SDK is an A2A-project SDK, not a Work IQ-specific SDK. [W10]
- **Sample repository:** `microsoft/work-iq-samples` is the official sample source cited by the quickstarts. [W10][W15]
- **Dedicated Work IQ .NET/REST SDK:** none was found in the reviewed official docs. Status: **Unverified / not found**, not a claim that none exists. Use raw HTTP or the MCP C# SDK client for MCP.
- **Older Copilot APIs:** separate official client libraries exist for C#, TypeScript, and Python under `microsoft/Agents-M365Copilot`; Microsoft docs mark them **Preview** and say not to use preview libraries in production. The published .NET v1.0 NuGet package is `Microsoft.Agents.M365Copilot` 1.13.0 (plus `.Core` and a separate `.Beta` preview package); the docs' CLI snippet misspells it as `Microsoft.Agent.M365Copilot`. These libraries call the older Microsoft Graph Copilot APIs and require the relevant Copilot licensing; they are **not Work IQ SDKs**. The NuGet sample uses an `Azure.Identity` device-code credential for a console Retrieval call; that flow is not a BFF pattern. [W16][W17][W23][W24]

## 9. Residual unknowns requiring live-tenant or vendor confirmation

1. Are the endpoint's actual MCP protocol revision, Streamable HTTP binding, OAuth metadata, and `resources/*` behavior as assumed by the chosen C# client? Test with a raw initialize/list/read probe before building on it.
2. What is the fourth “broad OAuth permission,” and which exact scope gates each MCP entity tool (`fetch`, `fetch_blob`, `do_action`, schema tools)?
3. What numeric rate limits, concurrency limits, payload limits, and per-user quotas apply to Work IQ MCP, A2A, and REST? None are published in the reviewed docs.
4. What are the exact Copilot Credit rates and cost controls per Work IQ operation in this tenant, and what propagation delays apply?
5. Does Work IQ support the tenant's cloud/region (GCC/DoD/21Vianet), data-residency obligations, and Conditional Access/CAE claim challenges?
6. Does OBO work from a confidential BFF app to Work IQ with the required audience/scope, including parent-child/guest users?
7. Which entity paths are actually allowed for Planner, Teams messages, SharePoint Embedded, shared mailboxes, and connector tools in this tenant's policy?
8. Is there a supported tools-over-REST endpoint after the “planned November 2026” date? Current docs are inconclusive.
9. Does `retrieve` return complete citations and source metadata for the pilot's document types, and how does its security metadata behave for labeled/encrypted content?
10. What is the live behavior of `fetch` pagination, `$nextLink`, and `$select` after the documented `$skip` block?

## 10. Sources (all accessed 2026-12-18)

- **W1** Work IQ overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/
- **W2** Work IQ API overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/api-overview
- **W3** Work IQ MCP overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/overview
- **W4** Work IQ MCP tool reference: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/tool-reference
- **W5** Use the retrieve tool in Work IQ MCP: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/retrieve
- **W6** Migrate agentic retrieval workflows: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/migrate-retrieval-api
- **W7** Policy governance for Work IQ MCP: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/policy-governance-mcp
- **W8** Work IQ API permissions reference: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/permissions
- **W9** Enable your tenant for Work IQ: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/enable-work-iq
- **W10** Work IQ A2A overview and quickstart: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/a2a/overview and https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/a2a/quickstart
- **W11** Work IQ REST API overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/overview
- **W12** Work IQ REST create conversation: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/copilotroot-post-conversations
- **W13** Work IQ REST chat and streaming: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/copilotconversation-chat and https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/copilotconversation-chatoverstream
- **W14** Microsoft Work IQ CLI: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/cli
- **W15** Official Work IQ samples: https://github.com/microsoft/work-iq-samples
- **W16** Microsoft 365 Copilot APIs overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/copilot-apis-overview
- **W17** Copilot Retrieval API overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/api/ai-services/retrieval/overview
- **W18** Copilot Chat API overview (preview): https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/api/ai-services/chat/overview
- **W19** Usage-based billing and cost management for Copilot Credits: https://learn.microsoft.com/en-us/copilot/plan/usage-based-billing-overview-copilot-credits (redirected from the Work IQ-linked path)
- **W20** Set up usage-based billing for Copilot Credits: https://learn.microsoft.com/en-us/copilot/implement/usage-based-billing-copilot-credits-setup (redirected from the Work IQ-linked path)
- **W21** Work IQ API terms of use: https://learn.microsoft.com/en-us/legal/work-iq-apis/terms-of-use?context=/microsoft-365/copilot/extensibility/context
- **W22** Connect GitHub Copilot CLI to the Work IQ MCP server: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/quickstart/github-copilot-cli
- **W23** Microsoft 365 Copilot APIs client libraries (Preview): https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/sdks/api-libraries
- **W24** NuGet `Microsoft.Agents.M365Copilot` 1.13.0: https://www.nuget.org/packages/Microsoft.Agents.M365Copilot

## Live supplemental discovery (2026-12-19)

An unauthenticated `POST https://workiq.svc.cloud.microsoft/mcp` returned HTTP `401` with
`WWW-Authenticate` metadata at `https://workiq.svc.cloud.microsoft/.well-known/oauth-protected-resource/mcp`.
The base metadata path without `/mcp` returned HTTP `400`. The live metadata document listed
resource `https://workiq.svc.cloud.microsoft/mcp`, authorization server
`https://login.microsoftonline.com/organizations/v2.0`, scope `WorkIQAgent.Ask`, and bearer
header transport. The research tenant's Work IQ service principal exists with `WorkIQAgent.Ask`,
`WorkIQ.Read` and `WorkIQ.Act` enabled.

A temporary public client with delegated `WorkIQAgent.Ask` obtained a token through the Avarante
Chrome profile using scope `api://workiq.svc.cloud.microsoft/WorkIQAgent.Ask`. The token carried
`scp=WorkIQAgent.Ask` and `aud` equal to the Work IQ app ID GUID. `initialize` with
`2026-07-28` returned JSON-RPC `-32022`; supported versions were `2024-11-05`, `2025-03-26`,
`2025-06-18` and `2025-11-25`. Initialization with `2025-11-25` succeeded as server `WorkIQ`
with `extensions`, `logging` and `tools` capabilities. `tools/list` returned 12 tools without a
pagination cursor: `ask`, `call_function`, `create_entity`, `delete_entity`, `do_action`,
`fetch`, `fetch_blob`, `get_schema`, `list_agents`, `retrieve`, `search_paths`, `update_entity`.
Observed annotations marked `ask` with `destructiveHint=true`, and `list_agents`, `retrieve` and
`fetch` with `readOnlyHint=true`. No `tools/call`, mutation or generated content request was
sent; usage/billing was not observed. The temporary app, grant and service principal were
deleted and tokens removed. Work IQ remains absent from the gateway tool catalog.

## 11. Implementation status in this repository (2026-12-20)

Learn pages consulted on 2026-12-20 (see section 10 for the earlier list): the Work IQ MCP overview, the MCP tool
reference, the permissions reference, enable-work-iq, the MCP retrieve page, the MCP policy-governance page and the
GitHub Copilot CLI quickstart, the usage-based billing page for Copilot Credits, and the Microsoft 365 Copilot Cost Management API overview. Each item below says what is in the code and what is missing.

| Item | Status | What is in the code | What is missing and why |
|---|---|---|---|
| AGW-WIQ-001 | Partial | `WorkIqMcpClient` and `WorkIqToolProvider` (`src/M365Gateway.Infrastructure/WorkIq/`): fixed endpoint `https://workiq.svc.cloud.microsoft/mcp`, scope `api://workiq.svc.cloud.microsoft/WorkIQAgent.Ask`, MCP 2025-11-25 handshake per call, no redirects, origin check, 1 MiB cap, untrusted result marking. Catalogue tools `m365_workiq_ask` (Write, approval required, refused in read-only mode) and `m365_workiq_retrieve` (Read, no approval), both delegated only (`WorkIqDelegated`), both off by default behind `Gateway:WorkIq:Enabled` and `Gateway:WorkIqRetrieve:Enabled`, and assigned to no seeded agent or policy. The pipeline `WorkIqDelegated` branch requires an Entra user token from the agent's client and a `workiq` connection. `IWorkIqOnBehalfOfTokenProvider` requests only the fixed scope, and only for an active `workiq` connection in `WorkIqDelegated` mode. Learn confirms the exchange: the API overview says OBO is supported and application-only is not; the A2A quickstart uses a confidential client with OBO for WorkIQAgent.Ask; the permissions reference gives the scope form above. | Not live-verified: no tenant, no live OBO exchange, no live `tools/call`. The admin API cannot create a `workiq` connection (`RegistryService.CreateConnectionAsync` accepts only `graph`), so the path needs a connection row written outside the API. Learn says parent/child (multitenant) tenants need an `AzureADMultipleOrgs` app registration, a tenant-dependent check. Tests are offline: pipeline tests replace the exchange with a recorder, and the service tests refuse before MSAL runs. |
| AGW-WIQ-002 | Not implemented | Nothing. `TenantCapabilityReport` still reports `work_iq_enablement` as `not_checked`. | Learn's Work IQ pages document no endpoint that reports Work IQ enablement. The MCP policy page describes tenant policy settings with default, effective and editable values, and says an experience may update them, but it names no endpoint or request shape, so the toggle cannot be read from Learn. The Microsoft 365 Copilot Cost Management API (`/copilot/costManagement`) reads a user's per-service balance and access decision. It needs `CopilotCostManagement-UserData.Read.All` with administrator consent, and Learn does not state the Work IQ service ID, so it is not used. Section 2.1 of this document keeps administrator permissions out of the gateway. Learn's enablement page is an administrator setup step (create the service principal with `POST https://graph.microsoft.com/v1.0/servicePrincipals`), not a status query. Learn lists 403 causes (admin consent, spending policy, limits, tenant policy) without a way to tell them apart. Learn also says tools missing from `tools/list` can reflect tenant availability or policy. That signal needs a live token and a tenant, so no check was written. |
| AGW-WIQ-003 | Partial | `WorkIqToolCatalog` (`src/M365Gateway.Infrastructure/WorkIq/`) lists the 12 tool names from Learn, each with a reviewed decision and reason. The client refuses any name that is not `Allowed` or `AllowedPreview`, before it takes a token. The client never calls `tools/list`, so discovered tools are never exposed. | No schema hash is pinned. The schema hash needs a `tools/list` capture from a live tenant, which has not been done. Learn says tool schemas can change and tells clients to use `tools/list` as the source of truth. |
| AGW-WIQ-004 | Partial | `retrieve` is in the client behind `Gateway:WorkIqRetrieve:Enabled` (off by default, and it needs `Gateway:WorkIq:Enabled` too). Results are returned only when `contentProtection` is exactly `allowed`. Learn does not define the other values, so a missing or unknown value is withheld. | The pipeline, connection and token path is wired under AGW-WIQ-001. Remaining gap: no live `retrieve` call. Learn's retrieve page is public preview, and its response is `structuredContent["application/vnd.ms-workiq.retrieval"].results`. Its `capabilities` argument (`items_by_url`, `connections`, and so on) is not implemented. |
| AGW-WIQ-005 | Not implemented | Nothing. The link target is confirmed on Learn at `https://learn.microsoft.com/en-us/copilot/plan/usage-based-billing-overview-copilot-credits`. It says administrators monitor Copilot Credit consumption, including the Work IQ API, under **Copilot > Cost management** in the Microsoft 365 admin center. | The gateway-observed counts need the Work IQ tool path to run, and that path does not exist yet. Learn gives no per-operation Copilot Credit rate, so the gateway must not show a price. This item depends on WIQ-001 being wired.

The capability row in `AdminEndpoints` (`Work IQ delegated tools`) now reads `preview`, because the catalogue tools exist and are off by default.
