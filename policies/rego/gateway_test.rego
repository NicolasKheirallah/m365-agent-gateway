package m365.gateway_test

import data.m365.gateway
import rego.v1

allow_rule := {
	"id": "allow-assigned-reads",
	"effect": "allow",
	"tools": ["*"],
	"operations": ["read"],
	"authModes": [],
	"riskLevels": ["low", "medium"],
	"dataSensitivities": ["public", "internal", "confidential"],
	"tenants": [],
	"users": [],
	"resourcePrefixes": [],
	"timeWindowsUtc": [],
}

base_input := {
	"agent": {"id": "agt_1", "allowedTools": ["m365_user_profile", "m365_list_sites"], "allowedTenants": ["tenant-a"]},
	"policy": {
		"name": "test-policy",
		"version": 3,
		"allowedTools": ["m365_user_profile", "m365_list_sites"],
		"deniedTools": [],
		"allowedTenants": ["tenant-a"],
		"allowedAuthModes": ["mockDelegated"],
		"rules": [allow_rule],
		"rateLimits": {"read": 60},
		"approvalTtlMinutes": 15,
	},
	"tool": {"name": "m365_user_profile", "operation": "read", "risk": "low", "dataSensitivity": "internal", "rateLimitCategory": "read"},
	"context": {"authenticationMode": "mockDelegated", "tenantId": "tenant-a", "userObjectId": "user-1", "resourceValue": null, "nowUtc": "2026-12-18T22:00:00.0000000Z", "nowTimeUtc": "22:00"},
}

test_allows_matching_rule if {
	result := gateway.decision with input as base_input
	result.outcome == "allow"
	result.reason_code == "allowed"
	result.matched_rule_id == "allow-assigned-reads"
}

test_denies_tool_not_assigned_to_agent if {
	inp := json.patch(base_input, [{"op": "replace", "path": "/agent/allowedTools", "value": []}])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "tool_not_assigned_to_agent"
}

test_denies_agent_tenant_mismatch if {
	inp := json.patch(base_input, [{"op": "replace", "path": "/context/tenantId", "value": "tenant-b"}])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "tenant_not_allowed_by_agent"
}

test_denies_policy_tenant_mismatch if {
	inp := json.patch(base_input, [
		{"op": "replace", "path": "/context/tenantId", "value": "tenant-b"},
		{"op": "replace", "path": "/agent/allowedTenants", "value": ["tenant-a", "tenant-b"]},
	])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "tenant_not_allowed_by_policy"
}

test_deny_list_overrides_allow_list if {
	inp := json.patch(base_input, [{"op": "replace", "path": "/policy/deniedTools", "value": ["m365_user_profile"]}])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "tool_denied_by_policy"
}

test_denies_tool_not_allowed_by_policy if {
	inp := json.patch(base_input, [{"op": "replace", "path": "/policy/allowedTools", "value": ["m365_list_sites"]}])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "tool_not_allowed_by_policy"
}

test_denies_auth_mode_not_allowed if {
	inp := json.patch(base_input, [{"op": "replace", "path": "/policy/allowedAuthModes", "value": ["onBehalfOf"]}])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "auth_mode_not_allowed_by_policy"
}

test_denies_missing_rate_limit if {
	inp := json.patch(base_input, [{"op": "replace", "path": "/policy/rateLimits", "value": {}}])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "rate_limit_not_configured"
}

test_deny_rule_takes_precedence_in_order if {
	deny_rule := {
		"id": "deny-calendar",
		"effect": "deny",
		"tools": ["m365_user_profile"],
		"operations": [],
		"authModes": [],
		"riskLevels": [],
		"dataSensitivities": [],
		"tenants": [],
		"users": [],
		"resourcePrefixes": [],
		"timeWindowsUtc": [],
	}
	inp := json.patch(base_input, [{"op": "add", "path": "/policy/rules/1", "value": deny_rule}])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "denied_by_rule"
	result.matched_rule_id == "deny-calendar"
}

test_denies_when_no_rule_matches if {
	inp := json.patch(base_input, [{"op": "replace", "path": "/policy/rules/0/riskLevels", "value": ["critical"]}])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "no_matching_allow_rule"
}

test_permission_wildcard_pattern_matches if {
	inp := json.patch(base_input, [{"op": "replace", "path": "/policy/rules/0/tools", "value": ["m365_user_*"]}])
	result := gateway.decision with input as inp
	result.outcome == "allow"
}

test_user_restriction_is_case_insensitive if {
	inp := json.patch(base_input, [
		{"op": "replace", "path": "/policy/rules/0/users", "value": ["USER-1"]},
	])
	result := gateway.decision with input as inp
	result.outcome == "allow"
}

test_user_restriction_denies_other_user if {
	inp := json.patch(base_input, [
		{"op": "replace", "path": "/policy/rules/0/users", "value": ["other-user"]},
	])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "no_matching_allow_rule"
}

test_time_window_enforced if {
	inp := json.patch(base_input, [
		{"op": "replace", "path": "/policy/rules/0/timeWindowsUtc", "value": [{"start": "08:00", "end": "17:00"}]},
	])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "no_matching_allow_rule"
}

test_resource_prefix_required_when_specified if {
	inp := json.patch(base_input, [
		{"op": "replace", "path": "/policy/rules/0/resourcePrefixes", "value": ["drv-a"]},
		{"op": "replace", "path": "/context/resourceValue", "value": "drv-b-1"},
	])
	result := gateway.decision with input as inp
	result.outcome == "deny"
	result.reason_code == "no_matching_allow_rule"
}

test_resource_prefix_matches if {
	inp := json.patch(base_input, [
		{"op": "replace", "path": "/policy/rules/0/resourcePrefixes", "value": ["drv-a"]},
		{"op": "replace", "path": "/context/resourceValue", "value": "drv-a-1"},
	])
	result := gateway.decision with input as inp
	result.outcome == "allow"
}

# requireApproval (AGW-POL-003): adds approval to a call an allow rule already permits.
review_rule := object.union(allow_rule, {"id": "review-reads", "effect": "requireApproval"})

deny_reads_rule := object.union(allow_rule, {"id": "deny-reads", "effect": "deny"})

with_rules(rules) := object.union(base_input, {"policy": object.union(base_input.policy, {"rules": rules})})

test_require_approval_adds_approval_to_allowed_read if {
	result := gateway.decision with input as with_rules([allow_rule, review_rule])
	result.outcome == "require_approval"
	result.reason_code == "approval_required_by_rule"
	result.matched_rule_id == "review-reads"
}

test_require_approval_cannot_grant_access_alone if {
	result := gateway.decision with input as with_rules([review_rule])
	result.outcome == "deny"
	result.reason_code == "no_matching_allow_rule"
}

test_deny_outranks_require_approval if {
	result := gateway.decision with input as with_rules([deny_reads_rule, allow_rule, review_rule])
	result.outcome == "deny"
	result.reason_code == "denied_by_rule"
	result.matched_rule_id == "deny-reads"
}

# Argument constraints (AGW-TOOL-003) on a send_email call.
send_rule(constraints) := object.union(allow_rule, {
	"id": "send-internal",
	"tools": ["m365_send_email"],
	"operations": ["write"],
	"riskLevels": ["medium"],
	"constraints": constraints,
})

send_input(rule, to) := {
	"agent": {"id": "agt_1", "allowedTools": ["m365_send_email"], "allowedTenants": ["tenant-a"]},
	"policy": {
		"name": "test-policy",
		"version": 3,
		"allowedTools": ["m365_send_email"],
		"deniedTools": [],
		"allowedTenants": ["tenant-a"],
		"allowedAuthModes": ["mockDelegated"],
		"rules": [rule],
		"rateLimits": {"write": 10},
		"approvalTtlMinutes": 15,
	},
	"tool": {
		"name": "m365_send_email",
		"operation": "write",
		"risk": "medium",
		"dataSensitivity": "internal",
		"rateLimitCategory": "write",
		"constraints": [{"argument": "to", "type": "recipients"}],
	},
	"context": {
		"authenticationMode": "mockDelegated",
		"tenantId": "tenant-a",
		"userObjectId": "user-1",
		"resourceValue": null,
		"nowUtc": "2026-12-18T22:00:00.0000000Z",
		"nowTimeUtc": "22:00",
		"constrainedArguments": {"to": to},
	},
}

internal_only := {"to": {"domains": ["contoso.example"]}}

test_recipient_constraint_allows_declared_domain if {
	result := gateway.decision with input as send_input(send_rule(internal_only), ["Alex@Contoso.example"])
	result.outcome == "allow"
	result.matched_rule_id == "send-internal"
}

test_recipient_constraint_denies_external_domain if {
	result := gateway.decision with input as send_input(send_rule(internal_only), ["attacker@evil.example"])
	result.outcome == "deny"
	result.reason_code == "constraint_not_satisfied"
}

test_recipient_constraint_denies_display_name_form if {
	result := gateway.decision with input as send_input(send_rule(internal_only), ["Alex <alex@contoso.example>"])
	result.outcome == "deny"
	result.reason_code == "constraint_not_evaluable"
}

test_constraint_on_undeclared_argument_does_not_match if {
	result := gateway.decision with input as send_input(send_rule({"cc": {"domains": ["contoso.example"]}}), ["alex@contoso.example"])
	result.outcome == "deny"
	result.reason_code == "no_matching_allow_rule"
}

test_missing_constrained_argument_is_denied if {
	result := gateway.decision with input as send_input(send_rule(internal_only), null)
	result.outcome == "deny"
	result.reason_code == "constraint_not_evaluable"
}
