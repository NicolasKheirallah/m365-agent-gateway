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
