# Threat-to-test traceability matrix

**Date:** 2026-12-19. Threats from [THREAT_MODEL.md](THREAT_MODEL.md). Existing tests are named by
their xUnit method in `tests/M365Gateway.Tests/` (all 130 passed on 2026-12-19) or by E2E spec in
`apps/admin-console/e2e/`. "Missing" tests are acceptance criteria for the listed feature.

| Test | Threat | Type | Existing evidence | Status | Owner feature |
|---|---|---|---|---|---|
| TT-01 | THR-01 | Integration (signed fixtures, two tenants) | `Entra_admin_in_configured_tenant_can_onboard_first_connection_without_bootstrap_enabled_or_existing_graph_connection` additionally creates a second active connection for the other tenant and verifies its admin is rejected with `AdminTenantIds` configured while designated tenant stays accepted; default-unset multiple active admin sharing remains unverified/open | Partial | AGW-AUTH-001 |
| TT-02 | THR-11 | Integration: persisted key XML encrypted when protection configured; startup refuses missing required certificate | `Requiring_encrypted_key_ring_fails_startup_without_a_private_key_certificate`; `Certificate_protected_key_ring_encrypts_persisted_key_and_still_protects_payloads` (PFX, encryptedKey XML, protect/unprotect round-trip, Production security overview omits unprotected finding); `Expired_certificate_fails_startup`; `Wrong_certificate_password_fails_startup_without_echoing_secret`; `Data_directory_uses_owner_only_unix_permissions` (0700 on newly created data directory); `Existing_configured_data_directory_permissions_are_not_rewritten`; only enforced when RequireEncryptedKeyRing=true, not default Production | Partial | AGW-AUTH-002 |
| TT-03 | THR-05 | Unit/integration: approver identity equal to approval `UserObjectId` refused with audit | `Approval_cannot_be_self_approved_by_matching_initiating_user_identity`; `Persisted_pending_approval_rejects_self_approval_with_audit_and_allows_different_admin` (real SQLite: service and HTTP bootstrap-admin self-approval return denial, unchanged status, denial audit; different admin approves) | Exists | — |
| TT-04 | THR-05, THR-09 | Integration: per-endpoint minimum-role table; approver cannot PUT policy; auditor cannot approve | `Unauthenticated_and_read_only_scoped_calls_are_rejected_before_tool_execution` (agent vs admin only) | Missing | AGW-SEC-001, AGW-POL-004 |
| TT-05 | THR-02 | Unit | `Forged_token_signed_by_an_unknown_key_is_rejected`, `Tampered_token_payload_is_rejected`, `Unsigned_and_symmetric_algorithm_tokens_are_rejected`, `Invalid_audience_and_issuer_are_rejected`, `Expired_and_not_yet_valid_tokens_are_rejected_even_with_small_clock_skew`, `Wrong_client_wrong_scope_missing_subject_and_algorithm_none_are_rejected`; key-rollover, cooldown, concurrent and outage tests referenced in TT-31 | Exists | — |
| TT-06 | THR-03 | Integration: expired key → 401/audit; non-allowed CIDR → 401 and audit | `Configured_agent_key_max_age_expires_key_and_rotated_key_or_new_agent_remains_usable` (expired 401 with persisted `agent_key_expired` auth.failure audit; rotation resets age, new key authenticates and old key remains 401); `Agent_key_source_cidr_denies_non_matching_source_and_invalid_network_fails_startup` (denied source 401 with persisted `agent_source_not_allowed` audit, allowed loopback source authenticates, IPv4/IPv6 matching, startup validation); `Agent_key_max_age_zero_disables_expiry_and_out_of_range_values_fail_startup` | Exists | — |
| TT-07 | THR-04 | Integration: unassigned user completes fake Entra redemption; no session row; audit `delegated.session_denied` | `Invalid_tenant_incomplete_consent_denial_and_expired_state_never_issue_sessions` (other denial paths) | Missing | AGW-AUTH-007 |
| TT-08 | THR-06 | MCP protocol | `Write_requires_human_approval_and_is_consumed_exactly_once_with_identical_arguments`; `Canonical_approval_arguments_are_order_independent_but_value_and_array_order_sensitive` | Exists | — |
| TT-09 | THR-07 | MCP protocol | `Approved_write_executes_exactly_once_and_replay_requires_a_new_human_decision`; `Rejected_expired_and_policy_revised_approvals_are_not_reusable` | Exists | — |
| TT-10 | THR-08 | Unit + integration: checkpoint anchors detect whole-chain rewrite; external sink receives every event | `Audit_chain_is_tamper_evident_and_reports_the_first_broken_event` (partial tamper only) | Partial | AGW-OBS-002, AGW-OBS-003 |
| TT-11 | THR-10 | Integration: bootstrap key rejected once an Entra admin has signed in and retirement is enabled | `Production_security_overview_flags_enabled_bootstrap_administrator_as_high` (finding only) | Partial | AGW-SEC-002 |
| TT-12 | THR-12 | Integration | `Tools_list_does_not_advertise_tools_when_the_active_policy_tenant_bound_excludes_the_connection`; `Invalid_audience_signature_expiry_and_unregistered_tenant_tokens_are_rejected_at_mcp_ingress` | Exists | — |
| TT-13 | THR-13 | Policy parity: external recipient denied before approval creation in both engines | none | Missing | AGW-TOOL-003 |
| TT-14 | THR-14 | Corpus test: fixtures with injection strings in subjects/names are returned inside the untrusted-content structure and never in envelope fields reserved for gateway text | `Response_sanitizer_strips_credentials_content_and_redacts_token_shaped_strings` (secret fields); `Prompt_injection_corpus_stays_in_untrusted_data_and_never_becomes_envelope_control_fields` (five patterns at sanitizer/envelope boundary); `Provider_injection_reaches_mcp_only_in_data_and_never_gateway_envelope_fields` (official MCP client through pipeline with injecting fixture provider: injection only in data.displayName, status/meta/structuredContent gateway fields clean, error/approval absent, no tokens) | Exists | — |
| TT-15 | THR-15 | Unit + E2E | `Valid_obo_user_token_exchanges_server_side_and_returns_no_tokens`; `Authorize_uses_pkce_form_post_and_callback_shows_gateway_session_once_without_upstream_tokens`; E2E token-absence checks in `admin-console.spec.ts` | Exists | Add log-capture test asserting no `eyJ` strings in logs (TD-016) |
| TT-16 | THR-16 | Unit: non-allowlisted Graph host, non-HTTPS, malformed URLs, redirect responses | `Non_global_malformed_or_unapproved_base_urls_are_refused_before_network` (eight host/scheme/path/userinfo/query cases; redirects disabled statically, no HTTP redirect test) | Partial | TD-016 |
| TT-17 | THR-17 | Load: 1,000 invalid tokens/s from one IP are limited before DB access | `Authentication_failure_audit_writes_are_bounded_per_client_and_globally_with_suppression_counts` (audit writes only) | Partial | AGW-SEC-012 |
| TT-18 | THR-18 | Integration: 21st pending approval per agent refused | `Twenty_pending_approvals_per_agent_are_allowed_and_the_twenty_first_is_refused_while_reuse_still_works` (real SQLite/service cap and identical-binding reuse) plus `Twenty_first_distinct_pending_approval_returns_denied_queue_full_without_provider_execution` (official MCP client: 20 pre-existing pending, 21st returns denied approval_queue_full and pending remains 20) and service test shows another agent can still create a pending request; `Concurrent_pending_requests_across_dependency_scopes_cannot_exceed_twenty_per_agent` (30 parallel scoped creations: exactly 20 succeed, 10 refused, persisted pending 20); `Expired_pending_approvals_do_not_hold_capacity_forever_but_remain_pending_for_audit` (clock +16m releases capacity while rows retained) | Exists | — |
| TT-19 | THR-19 | Load: p95 tool latency with 50 concurrent agents and audit enabled | none | Missing | AGW-PERF-001, AGW-PERF-002 |
| TT-20 | THR-20 | Integration: per-agent in-flight limit; Retry-After honoured | `Per_agent_rate_limit_returns_retry_after_and_recovers_in_next_window` (per-minute fixed window only; fixed clock asserts exact 40s retryAfterSeconds and recovery after boundary) | Partial | AGW-PERF-004, AGW-GRAPH-002 |
| TT-21 | THR-21 | Integration | `Failed_obo_exchange_fails_closed_without_application_fallback_and_agent_key_cannot_downgrade_obo`; `Application_mode_requires_explicit_config_and_rejects_user_tokens` | Exists | — |
| TT-22 | THR-22 | Integration | `Disallowed_client_and_non_admin_role_are_rejected_even_in_configured_tenant`; pipeline rejects admin principal (code path, `ToolExecutionPipeline.cs` stage 1) | Partial | Add explicit MCP call with admin token |
| TT-23 | THR-23 | Unit | `Builtin_evaluator_matches_all_deny_by_default_policy_cases`; `Read_only_agent_cannot_escalate_to_write_tool` | Exists | — |
| TT-24 | THR-24 | Integration: upstream tool whose schema hash changed is hidden until re-reviewed | none (feature absent) | Missing | AGW-WIQ-003 |
| TT-25 | THR-25 | CI: secret scan, dependency review, SBOM diff, signature verification | CodeQL and dependency-review workflows exist (`.github/workflows/security.yml`) | Partial | AGW-SEC-005..007 |
| TT-26 | THR-26 | Integration: unlisted Host → 400; allowed loopback Host accepted; untrusted X-Forwarded-Host ignored; `/mcp` foreign/null Origin → 403 while configured/request origin/no Origin reach auth | `Unlisted_host_header_is_rejected_and_loopback_host_is_accepted` (also IPv6 `[::1]:5080` accepted); `Foreign_browser_origin_on_mcp_is_rejected_while_configured_or_request_origin_and_no_origin_reach_auth` (also multi-value, non-root and userinfo origins → 403; uppercase/default-port configured origin accepted); `Production_refuses_wildcard_or_empty_allowed_hosts_at_startup`; Docker/Helm host configuration statically checked | Exists | — |
| TT-27 | THR-27 | Integration | `Authorize_uses_pkce_form_post_and_callback_shows_gateway_session_once_without_upstream_tokens`; `Invalid_tenant_incomplete_consent_denial_and_expired_state_never_issue_sessions` | Exists | — |
| TT-28 | THR-28 | Integration (fake Graph returns 401 `insufficient_claims`) + live (disable test user) | `Revoked_expired_or_disabled_agent_sessions_are_rejected_without_downstream_calls` (gateway-side revoke) | Partial | AGW-AUTH-004 |
| TT-29 | THR-29 | Integration: auditor sees approval metadata but not decrypted arguments unless granted | none | Missing | AGW-SEC-001 |
| TT-30 | THR-30 | MCP protocol | `Cancelled_in_flight_approved_write_is_marked_indeterminate_even_after_client_disconnect`; `Approved_write_with_invalid_provider_output_is_indeterminate_and_is_not_retried_automatically` | Exists | Add reconciliation test with AGW-APR-009 |
| TT-31 | THR-31 | Loopback HTTP OIDC/JWKS + unit | `Real_configuration_manager_fetches_rotated_jwks_on_unknown_key_and_not_for_known_key_bad_signature`; `Concurrent_unknown_keys_allow_one_rollover_fetch_and_only_real_new_key_succeeds`; `Unknown_signing_key_triggers_one_metadata_refresh_but_known_key_bad_signature_does_not`; `Caller_cancellation_propagates_while_rollover_metadata_refresh_is_in_flight` | Partial: real Entra rollover not live-tested; residual one forced fetch per tenant per 30 s | — |

## Coverage summary

| Status | Count |
|---|---:|
| Exists | 14 |
| Partial | 11 |
| Missing | 6 |

All "Missing" tests for High threats (TT-01 to TT-04, TT-06, TT-13) are exit criteria for Phase 1 or
Phase 3 in [PHASES.md](../planning/PHASES.md).

## Test types still absent from the project

- **Fuzzing** of the MCP JSON-RPC surface and the policy JSON parser (SharpFuzz or a property-based
  generator).
- **Property-based tests** for `ApprovalCanonicalizer` (number formats, Unicode normalisation,
  duplicate keys).
- **Mutation testing** of the policy evaluator (Stryker.NET) to prove the 27 parity cases are
  discriminating.
- **Live negative tests** in a real tenant (CA block, MFA required, disabled user, guest): AGW-AUTH-018.
