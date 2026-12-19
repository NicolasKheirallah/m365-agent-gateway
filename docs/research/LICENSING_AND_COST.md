# Licensing and Cost Research: m365-agent-gateway (Prospective)

**Status:** Research note, not legal advice · **Date:** 2026-12-18 · **Scope:** proposed dependencies and Microsoft service prerequisites for the gateway.
**Status labels:** `Documented` = stated in the cited primary source on access date · `Preview` = vendor marks feature/terms as preview or trial · `Tenant-dependent` = governed by the customer’s agreement, region, or negotiated price · `Unverified` = not established from cited sources · `Unsupported` = contradicted by cited documentation.
**Currency note:** All prices below are US public list prices observed on 2026-12-18 on `microsoft.com` pages; they exclude taxes, are subject to change, and differ under enterprise agreements, CSP, volume licensing, and non-US markets. No per-credit currency rate is asserted because none was found in the cited Microsoft pages; rates and actual charges must be read from the tenant’s billing.

## 1. Dependency license inventory (observed package metadata / repository licenses)

Versions marked “pinned” are those in the repository’s `Directory.Packages.props` observed on 2026-12-18; other versions are the latest returned by the npm registry or NuGet v3 flat-container API on 2026-12-18. No frontend lockfile or OPA/Redis deployment manifest was present to verify. Re-verify the resolved lockfile and SBOM in CI.

| Component | Version observed | License | Evidence | Redistribution / self-host notes |
|---|---|---|---|---|
| .NET runtime | current (.NET 10 SDK pinned via `global.json`) | MIT | `dotnet/runtime` `LICENSE.TXT` | Permissive; retain copyright/license. |
| ASP.NET Core (`Microsoft.AspNetCore.Mvc.Testing`) | 10.0.16 pinned (latest 11.0.1 observed) | MIT | NuGet nuspec `license` expression | Permissive; framework NuGet metadata. |
| ModelContextProtocol / ModelContextProtocol.AspNetCore / .Core | 2.5.0 pinned | Apache-2.0 | NuGet nuspec; repo `LICENSE` | Repo states a transition MIT → Apache-2.0: new code/spec under Apache-2.0, docs (excl. specs) CC-BY-4.0, older unconsented contributions remain MIT. Preserve notices; per-version SBOM. |
| MSAL.NET (`Microsoft.Identity.Client`) | 4.94.0 pinned (4.94.1-preview1 latest) | MIT | NuGet nuspec | Permissive; usage of Microsoft identity endpoints is separately governed by Microsoft terms. |
| Microsoft.Identity.Web | not pinned (4.19.0 stable latest; 4.20.0-native-preview.2 latest overall) | MIT | NuGet nuspec | Permissive if adopted; preview builds are not a redistribution baseline. |
| Microsoft.IdentityModel.JsonWebTokens / Protocols.OpenIdConnect | 8.25.0 pinned | MIT | NuGet nuspec | Permissive. |
| Microsoft Graph .NET SDK (`Microsoft.Graph`) | 6.13.0 pinned | MIT (package `LICENSE.txt`) | NuGet nuspec + package license file | Permissive SDK; **API use** is governed by Microsoft Product Terms/API terms, not the MIT license. |
| Azure.Identity | 1.21.0 pinned | MIT | NuGet nuspec | Permissive. |
| JsonSchema.Net | 9.7.3 pinned | MIT source; binary release carries `OSMFEULA.txt` (Open Source Maintenance Fee EULA) | NuGet nuspec + package `OSMFEULA.txt` | **Commercial/maintenance-fee flag.** EULA applies to the pre-compiled Binary Release: revenue-generating users with annual gross revenue ≥ US$10,000 must pay a monthly maintenance fee unless separately paying maintainer support/maintenance; failure may suspend binary access. EULA says it is not a license fee, source and self-compiled binaries remain MIT, and redistribution under MIT is allowed. Self-compile from source or choose another JSON Schema library to avoid the fee; otherwise budget it and have counsel review the EULA. |
| Open Policy Agent (OPA) | current | Apache-2.0 | GitHub license API (`open-policy-agent/opa`) | Permissive with patent grant; keep NOTICE if present; CNCF/OPA trademarks not granted. |
| OpenTelemetry .NET (OTLP exporter, extensions hosting, ASP.NET Core/HTTP instrumentation) | 1.22.0 pinned | Apache-2.0 | NuGet nuspec | Permissive; retain notices. |
| Entity Framework Core SQLite (`Microsoft.EntityFrameworkCore.Sqlite`) / Microsoft.Data.Sqlite | 10.0.16 pinned (EF Core 11.0.1 latest observed) | MIT | NuGet nuspec | Permissive. |
| SQLite | current | Public Domain | sqlite.org/copyright.html | Dedicated to public domain; no attribution required, but preserve notices as courtesy. |
| PostgreSQL | current | PostgreSQL License | postgresql.org/about/licence/ | BSD/MIT-like permissive; retain copyright/permission notice. |
| Redis | current (Redis 8+) | Tri-license: RSALv2 OR SSPLv1 OR AGPLv3 | `redis/redis` `LICENSE.txt` on `8.0`/`unstable` | **Copyleft/source-available flag.** Redis 8+ is not permissive; earlier releases were BSD-3. Do not vendor Redis 8 by default. |
| Valkey (Redis alternative) | current | BSD-3-Clause | GitHub license API (`valkey-io/valkey`) | Permissive drop-in direction if a Redis-compatible server must be bundled. |
| React | 19.3.1 | MIT | npm registry `latest` | Permissive. |
| Fluent UI React v9 (`@fluentui/react-components`) | 9.75.3 | MIT | npm registry `latest` | Permissive; Fluent/Microsoft brand assets are not licensed for unrestricted use. |
| Vite | 8.4.4 | MIT | npm registry `latest` | Permissive. |
| Vitest | 5.1.2 | MIT | npm registry `latest` | Permissive. |
| Playwright (`@playwright/test`) | 1.66.1 | Apache-2.0 | npm registry `latest` | Permissive; browser binaries downloaded at install have their own licenses. |
| xUnit / xUnit runner / xUnit v3 | xunit 2.9.3 pinned; xunit.runner.visualstudio 3.1.5 pinned; v3 4.0.4 not pinned | Apache-2.0 | NuGet nuspec | Test-only; permissive. |
| Microsoft.NET.Test.Sdk | 17.14.2 pinned (18.13.0 latest observed) | MIT | NuGet nuspec | Test-only; permissive. |

**Copyleft / restrictive-license screen:** the listed core .NET, Microsoft SDK, OPA, OpenTelemetry, React, Fluent UI, Vite/Vitest, Playwright, and xUnit packages are MIT or Apache-2.0 (no GPL/AGPL/SSPL/BSL found in the declared package metadata). Three flags require action: (1) **JsonSchema.Net 9.7.3** is MIT for source but its NuGet binary release ships under the OSMF EULA, which requires a monthly maintenance fee for revenue-generating users with annual gross revenue ≥ US$10,000 (see table); decide before distribution whether to self-compile from source, budget the fee, or replace the library. (2) **Redis 8+** is tri-licensed RSALv2/SSPLv1/AGPLv3. None of those licences is permissive; RSALv2 and SSPLv1 are not OSI-approved and carry service-provider restrictions, while AGPLv3 is OSI-approved strong copyleft. Prefer Valkey (BSD-3) or keep Redis as an external, user-supplied dependency explicitly excluded from the distributed bundle. (3) **MCP SDK/spec** uses a mixed MIT/Apache-2.0 transition and CC-BY-4.0 for documentation; copy no spec prose into product code without attribution. Transitive dependencies and container base images need an SBOM scan; this table is only the direct declared set.

## 2. Microsoft licensing and cost prerequisites

| Capability | What the primary source states | Status (as of 2026-12-18) |
|---|---|---|
| Microsoft 365 Copilot add-on | Available with Microsoft 365 E7 or as an add-on for eligible commercial, US Government, and education M365 plans; can also be purchased without a qualifying M365 subscription. Copilot experiences depend on which M365 apps/services the user is licensed for. | `Documented` [L1] |
| Microsoft 365 Copilot list price | US$30.00 user/month, paid yearly; annual subscription auto-renews; “Usage-based billing for select advanced AI features”; Microsoft 365 apps not included. | `Documented` US list price [L2]; tenant price `Tenant-dependent` |
| Microsoft 365 Business Premium with Copilot | US$32.00 user/month, paid yearly (bundled plan, not additive to the $30 add-on). | `Documented` US list price [L2]; alternatives `Tenant-dependent` |
| Copilot Chat | Included at no additional cost for Entra account users with an eligible M365 subscription; access to agents is metered. | `Documented` [L2] |
| Microsoft 365 E3 / E5 / E7 foundation | Copilot APIs require an M365 E3 or E5 subscription (or equivalent) as foundation plus M365 Copilot license per user; M365 E3/E5/E7 include Entra ID P1; E5/E7 include Entra ID P2; E7 includes Entra Suite. Exact E3/E5 list prices were not captured from the cited pages. | `Documented` [L1][L3][L4]; E3/E5 price `Tenant-dependent` |
| Entra ID Free / P1 / P2 | Free bundled with Microsoft cloud subscriptions; P1 includes Conditional Access; Risk-based Conditional Access is a P2 feature. Licensing page lists P1 in M365 E3/E5/E7 and P2 in E5/E7. | `Documented` [L3][L4] |
| Continuous access evaluation (CAE) | Critical-event evaluation “doesn’t rely on Conditional Access policies so it’s available in any tenant”; Conditional Access policy evaluation applies where CA policies exist. CAE does not support guest accounts. | `Documented` [L5]; tenant behavior `Tenant-dependent` |
| Entra Agent ID / Agent 365 | Agent ID (identities/blueprints) is “available for all Microsoft Entra customers.” Operating agents across M365 services requires Microsoft Agent 365 licensing per user; Agent 365 is included in M365 E7 and available as an add-on to M365 E5/A5/Business Premium (or Defender Suite + Purview Suite). | `Documented` [L4][L6]; pricing `Tenant-dependent` |
| Workload identity federation | Mentioned in Entra Agent ID for third-party agents; the federation documentation fetched does not state a P1/P2 license gate. Managed identities for Azure resources have no licensing requirement. Exact premium-tier requirement for workload identity federation was not established. | `Unverified` [L6][L7][L4] |
| Copilot Studio access | One of: standalone Copilot Studio prepaid Copilot Credits subscription; Copilot Studio pay-as-you-go via Azure subscription; Microsoft 365 Copilot license (to build for the Microsoft Copilot harness); trial (cannot publish). A free user license requires a prepaid Copilot Credit pack. | `Documented` [L8][L9] |
| Copilot Studio / Copilot Credits billing | Copilot Credits are the common currency; available via pay-as-you-go meters, prepaid packs, or the prepaid Copilot Credit Pre-purchase Plan (P3). For purchased capacity, Copilot Studio enforces capacity monthly, unused credits do not carry over, and exceeding purchased capacity must be adjusted per Microsoft terms; pay-as-you-go is billed to the linked Azure subscription meter. Specific per-credit rates were not on the fetched pages (“Copilot Credits billing rates” linked separately). | `Documented` structure [L8][L9][L10]; rates `Tenant-dependent`/`Unverified` |
| Work IQ API licensing | Uses a usage-based model paid through Copilot Credits under the Microsoft Online Services agreement/Product Terms. Tenant prerequisite: a usage-based billing plan set up in Copilot Studio with an Azure subscription and resource group; a Global Administrator must create the Work IQ service principal (`appId fdcc1f02-fc51-4226-8753-f668596af7f7`). Delegated Entra auth/OBO supported; application-only auth **not supported**. | `Documented` [L11][L12][L13]; rates `Tenant-dependent`; app-only `Unsupported` |
| Microsoft 365 Copilot APIs | Require an active Microsoft 365 Copilot license for each accessing user plus M365 E3/E5 (or equivalent). Overview marks Search/Chat/Change Notifications/Cost Management APIs as preview. Terms are preview, “AS-IS,” not included in any SLA, may change or not ship commercially; they permit use to develop/test/support an Application and allow Customers to use it, require accurate registration, prohibit scraping/building databases/copies of API data except as necessary for an intended usage scenario, prohibit redistribution/resale/sublicensing of APIs or data, and impose privacy/retention/deletion duties. | `Preview` [L14][L15]; terms `Documented` |
| Copilot APIs authentication & governance | Copilot APIs are Microsoft Graph endpoints; delegated permissions (some APIs delegated-only), tenant Conditional Access/MFA/device policies apply, and results are permission-trimmed to the signed-in user. | `Documented` [L16] |
| Microsoft Graph, Teams, SharePoint APIs | Graph guidance documents throttling (429 + `Retry-After`, limits depend on scenario/tenant/app, immediate retries count against limits) and directs bulk extraction to Graph Data Connect. No per-request currency price appears in the cited pages; access is assumed under the tenant’s M365 entitlement, but per-endpoint metering/pay-as-you-go was not established. | Throttling `Documented` [L17]; metering/price `Unverified`/`Tenant-dependent` |
| Copilot Cost Management API | Through Microsoft Graph admins can manage spending policies and monitor tenant/user credit consumption. It reports usage in AI credits and **does not include pricing, invoices, currency costs, or purchasing forecasts**. | `Preview` (listed as preview in overview [L14], billing doc date 2026-10-30) [L18] |

## 3. Cost model (variables, not invented prices)

**Monthly recurring cost (identity):**
`Monthly = Σ_plans (seats_plan × documented_or_negotiated_unit_price_plan) + Σ_services(usage_units_service × tenant_credit_rate_service) + Azure_infra_actuals + standalone_Entra_addons + support + taxes`

- **Fixed/list component:** seats × unit price. The only unit prices asserted here are the US list prices observed: M365 Copilot US$30.00/user/month (annual) and M365 Business Premium with Copilot US$32.00/user/month (annual) [L2]. Treat both as alternatives, not additive. Negotiated EA/CSP, non-US pricing, taxes, and E3/E5/E7 bundle prices are `Tenant-dependent` and must come from the customer’s agreement or invoice.
- **Consumption component:** Copilot Credits consumed by Work IQ API calls, Copilot Studio agents, and other eligible usage-based services × the tenant’s credit rate. Credit rates, included quantities, overage rules, and prepaid-pack pricing vary by agreement and were not published on the cited pages (`Tenant-dependent`/`Unverified`). Prepaid credits do not roll over [L8]; budget for overage.
- **Infrastructure component:** hosting for gateway and console, PostgreSQL/SQLite, Redis/Valkey, Key Vault/KMS, Log Analytics/App Insights/OTel backend, egress, backups, CI runners, and test-tenant usage. Prices depend on Azure region/agreement and actual consumption → observe from Azure Cost Management.

**Guardrails to design in (align with documented controls):** tenant and per-user monthly spending limits and alert thresholds in the Microsoft 365 admin center Cost Management; review the “Auto-apply new services” setting (on by default) instead of silently absorbing new metered services; per-agent/per-user quotas and circuit breakers in the gateway; alert before credit exhaustion; separate budgets for test vs production tenants.

**What must be observed from actual billing, not estimated:** Work IQ and Copilot Studio credit usage and any currency charges; Copilot APIs advanced-feature metering; Azure infrastructure; overages; taxes; negotiated discounts; currency conversion. `Estimate` labels must remain visible wherever a forecast or the Copilot Credit Estimator is used.

## 4. Dashboard semantics: actual vs estimated vs observed

| Metric shown | Data source | Classification | Rule |
|---|---|---|---|
| Assigned licenses / seats | M365 admin center or Graph reports | **Actual** (license state) | Do not derive from Copilot use. |
| Copilot Credits consumed per service/user/tenant | Microsoft 365 Copilot Cost Management API / admin center Cost Management | **Actual usage (AI credits)** | Not currency; API explicitly excludes pricing/invoices/currency costs [L18]. |
| Currency spend (credits converted to money) | Tenant invoice / Azure Cost Management / admin center billing | **Actual billed** where invoice/Azure actuals exist; otherwise **Estimate** | Attribution using a blended credit rate is an estimate unless the rate is contracted and applied by Microsoft billing. Label source and timestamp. |
| Forecast / budget projection | Copilot Credit Estimator or gateway forecast | **Estimated** | Never mix with actual bars; show model/assumptions. |
| Gateway API request counts, latency, error rates, 429 count, tool invocations | Gateway OpenTelemetry metrics/traces | **Observed operational** | Not billing units; OTel counts may over/under-count retries or provider-side usage. |
| Tokens / prompt sizes / tool-response bytes | Gateway instrumentation | **Observed operational** | Useful for efficiency, not a Microsoft cost. |
| Copilot API/Copilot Studio/Work IQ calls blocked or mock-simulated | Gateway audit with provenance (`mock`/`simulated`) | **Excluded from cost** | Mock mode must never be counted as live usage or spend; show separately. |
| Work IQ / Copilot Studio balance & remaining budget | Cost Management API (preview) / admin center | **Actual where reported**; `Unknown` if not retrievable | If data is stale/unavailable display “unknown,” not zero. |

## 5. Draft license recommendation for the project

**Recommendation: Apache License 2.0 for original m365-agent-gateway code** (not legal advice; confirm with counsel before release).

- **Why Apache-2.0:** permissive for commercial and self-hosted use; includes an express patent grant and patent-retaliation clause, which matters for an integration gateway touching OAuth, policy, and agent protocols; compatible with MIT, Apache-2.0, BSD, PostgreSQL, and public-domain dependencies; familiar to enterprise legal reviewers; makes contributor inbound=outbound licensing straightforward. MIT is a simpler alternative if patent language is unnecessary, but Apache-2.0 is the safer default for this dependency mix.
- **NOTICE and attribution:** ship `LICENSE` (Apache-2.0 text), a `NOTICE` file, and `THIRD-PARTY-NOTICES` generated from the SBOM. Retain copyright, license, and NOTICE text for MIT/Apache/BSD/PostgreSQL deps; include the MCP SDK’s mixed-license notice and CC-BY-4.0 attribution if any spec/documentation text is reproduced. Apache-2.0 requires preserving NOTICE contents and stating significant changes if modified files are redistributed; trademark rights are not granted.
- **Service terms are separate from code licenses:** Apache-2.0 on the gateway grants no rights to Microsoft 365, Graph, Work IQ, Copilot APIs, or Microsoft marks. Operators must hold valid Microsoft licenses/entitlements; the gateway must not resell/sublicense Microsoft APIs or data, scrape or build databases of Copilot API data beyond the intended application use, or obscure license requirements. If the gateway stores Copilot/Work IQ content, implement per-customer retention, export, and deletion controls consistent with those terms and the customer’s instructions.
- **Redis decision:** do not redistribute Redis 8+ in default images under an assumed permissive license. Either use Valkey (BSD-3) for bundled local mode, keep Redis optional and operator-supplied, or obtain legal review for AGPLv3 compliance if Redis 8+ is chosen. Avoid SSPL/RSAL for a product intended to be offered as a hosted/managed service.
- **JsonSchema.Net decision:** the pinned 9.7.3 package’s binary release is subject to the OSMF EULA maintenance fee for revenue-generating users at ≥ US$10,000 annual gross revenue. Choose explicitly: (a) consume the MIT source and build it from source in CI (avoids the binary-release EULA per its terms), (b) budget/pay the maintenance fee and track the maintainer’s terms, or (c) replace it with a permissively licensed JSON Schema validator. Record the decision in the license review file.
- **CI licensing gate:** generate an SPDX/CycloneDX SBOM per release; fail builds on unreviewed GPL/AGPL/SSPL/RSAL/BSL/commercial licenses; pin licenses in a review policy; scan container base images and browser binaries as well as NuGet/npm.

## 6. Contributor licensing and DCO guidance

- Adopt **Developer Certificate of Origin 1.1 (DCO)** sign-off (`Signed-off-by: Name <email>`) on every commit via `git commit -s`; no separate CLA is needed for inbound=outbound Apache-2.0 contributions unless counsel requires one. Document this in `CONTRIBUTING.md` and enforce with a DCO bot/check.
- Add SPDX headers (`SPDX-License-Identifier: Apache-2.0`) and a short file-level copyright line; contributors certify they have the right to submit and that AI-assisted contributions were reviewed for provenance and license compatibility.
- Prohibit pasting code from unlicensed sources, incompatible copyleft projects, or vendor documentation; cite sources in PRs. Require a `SECURITY.md` disclosure process and a trademark/branding policy (no use of Microsoft, Fluent, OPA/CNCF, or MCP marks implying endorsement).
- Require a license review for new dependencies, third-party MCP servers/tools, datasets/fixtures, and sample prompts; keep a `THIRD-PARTY-NOTICES` update in the same PR as the dependency change.

## 6.1 Compatibility of dependency licenses with an Apache-2.0 project release

| Dependency license / term | Compatible with distributing the gateway under Apache-2.0? | Release obligation / caveat |
|---|---|---|
| MIT, BSD-2/3, ISC, PostgreSQL, public domain (SQLite) | Yes | Preserve copyright + license text in `THIRD-PARTY-NOTICES`; public domain has no notice requirement (courtesy notice recommended). |
| Apache-2.0 (OPA, OpenTelemetry, Playwright, xUnit, MCP SDK portion) | Yes | Include Apache-2.0 text, retain NOTICE contents if present, mark modified files, include patent grant/termination terms. |
| Mixed MIT/Apache-2.0 + CC-BY-4.0 docs (MCP SDK/spec) | Yes, with attribution | Preserve both MIT and Apache notices relevant to resolved files; attribute copied spec/docs prose under CC-BY-4.0. |
| JsonSchema.Net binary release (MIT source + OSMF EULA for binaries) | Yes for source/self-compiled binaries; binary release carries a fee obligation for qualifying users | Either compile from MIT source, pay the maintenance fee if revenue ≥ US$10,000, or choose another library; disclose the choice in third-party notices/README. |
| Redis 8+ (RSALv2 / SSPLv1 / AGPLv3) | Not under a permissive assumption; separate legal review required | AGPLv3 is strong copyleft triggered by distribution/network use if Redis code is derived/combined; SSPL/RSAL restrict offering as a managed service. Use Valkey (BSD-3) or operator-supplied Redis instead. |
| Microsoft service terms (Product Terms, Copilot API Terms `Preview`, Work IQ terms) | Not a code-license compatibility question | Terms govern use of Microsoft APIs/data, not the gateway source. Do not represent them as OSS-licensed; pass through license/privacy obligations to operators. |
| Microsoft, Fluent, OPA/CNCF, MCP names and logos | No trademark grant | Use descriptive nominative references only; include a trademark/notices statement and no-endorsement language. |

**Illustrative arithmetic (not a quote):** for 100 users, the documented Microsoft 365 Copilot list price yields `100 × $30.00 = $3,000.00/month` (`$36,000.00/year`) before tax/agreement; the bundled Business Premium with Copilot alternative yields `100 × $32.00 = $3,200.00/month` (`$38,400.00/year`). Do not add the two. Any Work IQ/Copilot Studio/advanced Copilot API usage adds `Σ credits × tenant credit rate`, and Azure infrastructure adds actual metered cost; both are deliberately left as variables because their rates were not established from the cited pages.

## 6.2 Operational compliance obligations tied to Microsoft API use (not code licenses)

- **License-gated access:** Copilot API terms limit availability to customers with an active Microsoft 365 Copilot license; an application may not be made available in a way that circumvents the need for users/customers to hold valid licenses (terms `Documented` [L15]; M365 Copilot + E3/E5 prerequisite [L14]).
- **No scraping or database-building:** Copilot API Terms prohibit scraping, building databases, or creating copies of API data except as necessary to enable an intended usage scenario for the Application; design retention and caching around this, and do not log/export full API payloads into analytics stores by default (`Preview` terms [L15]).
- **No resale/sublicensing or off-purpose use:** Terms prohibit redistributing/reselling or sublicensing access to the APIs or data, requesting/using data outside customer-granted permissions, and using API data for advertising/marketing (`Preview` [L15]). An Apache-2.0 gateway release must not be marketed as granting Microsoft API access.
- **Privacy, consent, retention, deletion:** Terms require a privacy statement as protective as Microsoft’s, necessary consents, keeping stored data current with corrections/deletions, and deletion when a user abandons the app/account (`Preview` [L15]). These are product requirements, not merely legal boilerplate; build export/delete per tenant/user.
- **Security-incident handling:** Terms require prompt contact with the Microsoft Security Response Center for a data breach involving the APIs/application and no public statements without prior permission (`Preview` [L15]); add this to the incident-response runbook.
- **Preview and change risk:** Copilot APIs are preview, provided “AS-IS,” not in any SLA, may change or never ship commercially, and throttling/quota limits may be adjusted without notice (`Preview` [L15]). Do not promise SLA-backed Copilot API behavior in commercial commitments.
- **Work IQ terms:** Work IQ API overview states use is subject to the Microsoft Work IQ APIs Terms of Use and Microsoft Product Terms, with usage billed in Copilot Credits [L11]. The terms page did not render for direct reading on the access date; obtain and review it with counsel before publishing a Work IQ integration.

## 6.3 Cost risk register and controls

| Risk | Why it occurs | Control / monitoring |
|---|---|---|
| Seat true-up / unlicensed users | Gateway enables a Copilot API or Work IQ flow for users without Copilot licenses; prerequisite check happens only at onboarding | License-assignment reconciliation from admin center/Graph; fail closed or clearly block tools for unlicensed users; periodic access review |
| Credit overage / runaway agent | Automated agents loop, retry, or invoke expensive Work IQ/Copilot Studio/advanced features; credits are consumed per use | Monthly tenant/user spending limits, alert thresholds, gateway per-agent budgets and concurrency caps, no blind write retries |
| Unused prepaid credits expire | Purchased Copilot Studio credit capacity does not roll over; underestimating demand strands spend, overestimating causes overage | Track consumption vs capacity monthly; forecast with Copilot Credit Estimator and label forecasts as estimates |
| New metered services auto-enrolled | Admin center “Auto-apply new services” is on by default | Review/turn off automatic enrollment in Cost Management; approve new services deliberately |
| Currency/credit rate changes | Credits are not currency; rates, bundle discounts, taxes, and regional pricing vary by agreement and can change | Never hard-code a credit price; read contracted rates from billing; show effective rate and source timestamp on currency views |
| Shared/test tenant usage leaking into production cost | Preview tests, synthetic data runs, or mock calls routed to a real tenant | Separate test tenant/subscription; mock provider cannot call network; exclude mock/`simulated` records from cost |
| Azure infrastructure sprawl | Log Analytics ingestion, egress, Redis/PostgreSQL sizing, long trace retention | Budgets/alerts, retention policies, sampling/redaction, right-size; reconcile with Azure Cost Management actuals |
| Work IQ/Copilot throttle-driven retries burning credits | 429/quota errors trigger retry storms and duplicate work | Honor `Retry-After` for safe calls only, circuit breakers, no auto-retry for writes, cap retry budgets |

## 6.4 Procurement and tenant-readiness checklist (documented prerequisites)

1. Confirm each user who will access Copilot APIs or Work IQ holds the required Microsoft 365 Copilot license and the tenant has the M365 E3/E5 (or equivalent) foundation [L1][L14].
2. For Work IQ: set up a usage-based billing plan in Copilot Studio with an Azure subscription and resource group; have a Global Administrator perform the one-time Work IQ service-principal creation (`appId fdcc1f02-fc51-4226-8753-f668596af7f7`) [L11][L12][L13].
3. For Copilot Studio agents outside a Microsoft 365 Copilot entitlement: choose standalone subscription, prepaid Copilot Credit pack, or pay-as-you-go via Azure subscription; trial licenses cannot publish [L8][L9].
4. Confirm Entra ID tier: Conditional Access requires P1 and risk-based CA requires P2, typically satisfied by M365 E3/E5 respectively; verify add-on needs if the tenant lacks those bundles [L3][L4]. Confirm whether Agent 365 licensing is needed for operating/observing agents in M365 (E7 included or E5/A5/Business Premium add-on) [L6].
5. Decide Redis posture (Valkey BSD-3 vs operator-supplied Redis) and complete legal review before redistributing any bundle containing Redis 8+ [L19].
6. Obtain the tenant’s actual Copilot Credits rate card/Copilot Credits Guide and recent invoice; configure Cost Management spending policies, alerts, and the Cost Management API/export for actual-usage reconciliation [L10][L18].

## 7. Residual unknowns and open questions

1. **Per-credit currency rates** for Work IQ and Copilot Studio (and included-credit quantities per plan) were not published on the cited pages; obtain the tenant’s Copilot Credits Guide/Price List/EA and observe the first billing cycle before quoting cost per request.
2. **Microsoft Graph metering:** whether any specific Graph endpoint used by the gateway carries separate pay-as-you-go charges beyond M365 entitlement — reconcile with tenant invoice/Azure Cost Management (`Unverified`).
3. **Work IQ availability and terms:** the Work IQ API terms page did not render for direct reading on access date; review the linked terms (`learn.microsoft.com/en-us/legal/work-iq-apis/terms-of-use`) and the Product Terms with counsel. Work IQ MCP tools and Copilot APIs are partly `Preview`; SLAs, rate limits, and terms can change.
4. **MCP SDK license transition:** confirm per resolved package version which files are MIT vs Apache-2.0 and whether any NOTICE obligations apply; include both notices to be safe.
5. **Agent 365 / workload identity federation tier requirements:** Agent ID is stated available to all Entra customers, but using agents across M365 and advanced security features depends on M365 E7/Agent 365 licensing; exact premium gating for workload identity federation was not documented in the fetched page (`Unverified`).
6. **Playwright browser binaries, container base images, and transitive packages** require their own notice/scan pass.
7. **Regional/tax/EA pricing** and Microsoft 365 E3/E5/E7 bundle prices are tenant-specific and intentionally omitted rather than estimated.
8. **JsonSchema.Net 9.7.3 OSMF EULA applicability:** legal interpretation of whether the project’s distribution/use triggers the maintenance fee, and whether self-compiling in release images is practical, needs counsel/owner confirmation; the fee amount is not stated in the packaged EULA text.

## 8. Sources (accessed 2026-12-18; external content treated as untrusted)

- [L1] Microsoft Learn — What you need to use Microsoft Copilot (licensing): https://learn.microsoft.com/en-us/copilot/microsoft-365/microsoft-365-copilot-licensing (`Documented`, page updated 2026-12-04).
- [L2] Microsoft — Copilot plans and pricing (enterprise and business pages): https://www.microsoft.com/en-us/copilot/pricing/enterprise and https://www.microsoft.com/en-us/copilot/pricing/business (`Documented` US list prices, accessed 2026-12-18).
- [L3] Microsoft Learn — Microsoft Entra licensing: https://learn.microsoft.com/en-us/entra/fundamentals/licensing (`Documented`, page date 2026-10-07).
- [L4] Microsoft Learn — Conditional Access overview (license requirements): https://learn.microsoft.com/en-us/entra/identity/conditional-access/overview and Microsoft Entra ID licensing [L3] (`Documented`, page date 2026-04-27).
- [L5] Microsoft Learn — Continuous access evaluation: https://learn.microsoft.com/en-us/entra/identity/conditional-access/concept-continuous-access-evaluation (`Documented`, page date 2026-04-08).
- [L6] Microsoft Learn — What is Microsoft Entra Agent ID?: https://learn.microsoft.com/en-us/entra/agent-id/what-is-microsoft-entra-agent-id (`Documented`, page date 2026-11-17).
- [L7] Microsoft Learn — Workload identity federation: https://learn.microsoft.com/en-us/entra/workload-id/workload-identity-federation (`Documented`, page date 2025-04-09; no license tier stated).
- [L8] Microsoft Learn — Licensing for agents powered by the standard harness (Copilot Studio / Copilot Credits): https://learn.microsoft.com/en-us/microsoft-copilot-studio/billing-licensing (`Documented`, page date 2026-12-04).
- [L9] Microsoft Learn — Assign licenses and manage access to Copilot Studio: https://learn.microsoft.com/en-us/microsoft-copilot-studio/requirements-licensing (`Documented`, page date 2026-05-04).
- [L10] Microsoft Learn — Understand usage-based billing and cost management for Copilot Credits: https://learn.microsoft.com/en-us/microsoft-365/copilot/usage-based-billing-overview-copilot-credits (`Documented`, page date 2026-12-10).
- [L11] Microsoft Learn — Work IQ API overview (licensing and auth): https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/api-overview (`Documented`, page date 2026-11-03).
- [L12] Microsoft Learn — Enable your tenant for Work IQ: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/enable-work-iq (`Documented`, page date 2026-06-25).
- [L13] Microsoft Learn — Set up usage-based billing for Copilot Credits: https://learn.microsoft.com/en-us/copilot/implement/usage-based-billing-copilot-credits-setup (`Documented`, page date 2026-10-30).
- [L14] Microsoft Learn — Microsoft 365 Copilot APIs overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/copilot-apis-overview (`Documented`/`Preview`, page date 2026-11-09).
- [L15] Microsoft Learn — Microsoft 365 Copilot APIs Terms of Use (preview): https://learn.microsoft.com/en-us/legal/m365-copilot-apis/terms-of-use (`Preview`, last updated December 2025).
- [L16] Microsoft Learn — Security and authentication for Microsoft 365 Copilot APIs: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/copilot-apis-security-authentication (`Documented`, page date 2026-06-18).
- [L17] Microsoft Learn — Microsoft Graph throttling guidance: https://learn.microsoft.com/en-us/graph/throttling (`Documented`, page date 2025-01-14).
- [L18] Microsoft Learn — Set up usage-based billing / Cost Management API description: https://learn.microsoft.com/en-us/microsoft-365/copilot/usage-based-billing-overview-copilot-credits and https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/copilot-apis-overview (`Preview`/`Documented`).
- [L19] License evidence: NuGet v3 flat-container nuspec metadata and package contents (`api.nuget.org`; including `jsonschema.net.9.7.3.nupkg` `OSMFEULA.txt`), npm registry (`registry.npmjs.org`), repository `Directory.Packages.props`/`global.json` observed 2026-12-18, GitHub repository license APIs/raw files (`open-policy-agent/opa`, `redis/redis`, `valkey-io/valkey`, `dotnet/runtime`, `modelcontextprotocol/csharp-sdk`), `sqlite.org/copyright.html`, `postgresql.org/about/licence/` (accessed 2026-12-18).
