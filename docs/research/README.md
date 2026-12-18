# Phase 0 research index

All nine briefs were researched on **2026-12-18** from primary Microsoft, IETF, official SDK,
package registry, and project documentation. They are dated snapshots, not tenant test results; no
tenant credentials were used. Web search was unavailable (HTTP 402), so discovery used the
Microsoft Learn search API, direct fetches, NuGet/npm metadata, and official repositories.

| Brief | Focus | Key status notes |
|---|---|---|
| [AUTHENTICATION_MODELS.md](AUTHENTICATION_MODELS.md) | Modes A/B/C, Work IQ, OBO constraints | Documented vs tenant-dependent; no live tenant test |
| [MICROSOFT_PERMISSIONS.md](MICROSOFT_PERMISSIONS.md) | Least-privilege Graph/Work IQ permissions | Documented; RSC/consent tenant-dependent; Work IQ scope mapping incomplete |
| [API_CAPABILITIES.md](API_CAPABILITIES.md) | Graph, Copilot APIs, Work IQ capabilities | Preview/GA distinctions; many tenant-dependent |
| [WORK_IQ_LIMITATIONS.md](WORK_IQ_LIMITATIONS.md) | Work IQ availability, auth, and gaps | Delegated/OBO only; not implemented in this slice |
| [MCP_SECURITY.md](MCP_SECURITY.md) | MCP `2026-07-28` stateless baseline, OAuth, SDK | Protocol baseline and SDK advisory context |
| [EXISTING_SOLUTIONS.md](EXISTING_SOLUTIONS.md) | Build-vs-adopt landscape | Landscape snapshot; adoption constraints |
| [LICENSING_AND_COST.md](LICENSING_AND_COST.md) | Dependency licenses and Microsoft cost model | Research note, not legal advice; led to excluding `JsonSchema.Net` |
| [THREAT_MODEL.md](THREAT_MODEL.md) | Prospective threat model | Design requirements to verify; implementation status is in the root threat model |
| [TECHNICAL_FEASIBILITY.md](TECHNICAL_FEASIBILITY.md) | Feasibility and build prerequisites | Feasible for read-only pilot; production claims not justified |

These briefs informed the architecture but are not proof that any live Microsoft integration works.
See [THREAT_MODEL.md](../../THREAT_MODEL.md) for controls actually implemented and
[QUALITY_SCORECARD.md](../../QUALITY_SCORECARD.md) for the honest evidence state.
