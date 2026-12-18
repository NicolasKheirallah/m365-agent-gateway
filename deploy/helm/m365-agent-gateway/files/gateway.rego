# Deny-by-default policy decision contract for m365-agent-gateway.
# Mirrors the in-process reference evaluator in
# src/M365Gateway.Infrastructure/Policy/BuiltInPolicyEvaluator.cs.
# The gateway treats any transport error, timeout, malformed response, or
# non-"allow" outcome as a deny. This file cannot waive the gateway's
# structural invariants (active agent, bound tenant, supported mode,
# mandatory write approval).
package m365.gateway

import rego.v1

deny(code, reason, rule_id) := {
	"outcome": "deny",
	"reason_code": code,
	"reason": reason,
	"matched_rule_id": rule_id,
}

allow(rule_id) := {
	"outcome": "allow",
	"reason_code": "allowed",
	"reason": sprintf("Request allowed by rule '%s'.", [rule_id]),
	"matched_rule_id": rule_id,
}

norm_list(null) := []
norm_list(value) := value if {
	is_array(value)
}
norm_list(value) := [] if {
	value != null
	not is_array(value)
}

arr(obj, key) := norm_list(object.get(obj, key, []))

is_valid_pattern(p) if {
	is_string(p)
	p != ""
	not contains(p, "*")
}

is_valid_pattern("*")

is_valid_pattern(p) if {
	is_string(p)
	p != "*"
	endswith(p, "*")
	prefix := trim_suffix(p, "*")
	prefix != ""
	not contains(prefix, "*")
}

pattern_matches(p, value) if {
	p == "*"
	is_valid_pattern(p)
	_ = value
}

pattern_matches(p, value) if {
	endswith(p, "*")
	p != "*"
	prefix := trim_suffix(p, "*")
	prefix != ""
	startswith(value, prefix)
	is_valid_pattern(p)
}

pattern_matches(p, value) if {
	not contains(p, "*")
	p != ""
	p == value
	is_valid_pattern(p)
}

any_match(patterns, value) if {
	some p in patterns
	pattern_matches(p, value)
}

has_value(values, target) if {
	some value in values
	value == target
}

list_empty_or_contains(values, target) if {
	count(values) == 0
	_ = target
}

list_empty_or_contains(values, target) if {
	count(values) > 0
	has_value(values, target)
}

users_match(users, user_id) if {
	count(users) == 0
	_ = user_id
}

users_match(users, user_id) if {
	count(users) > 0
	some u in users
	lower(u) == lower(user_id)
}

resource_matches(prefixes, resource) if {
	count(prefixes) == 0
	_ = resource
}

resource_matches(prefixes, resource) if {
	count(prefixes) > 0
	is_string(resource)
	some p in prefixes
	p != ""
	startswith(resource, p)
}

time_window_matches(window, now_time) if {
	start := object.get(window, "start", "")
	end := object.get(window, "end", "")
	is_string(start)
	is_string(end)
	start < end
	start <= now_time
	now_time < end
}

time_windows_match(windows, now_time) if {
	count(windows) == 0
	_ = now_time
}

time_windows_match(windows, now_time) if {
	count(windows) > 0
	some window in windows
	time_window_matches(window, now_time)
}

rule_matches(rule, inp) if {
	list_empty_or_contains(arr(rule, "operations"), inp.tool.operation)
	list_empty_or_contains(arr(rule, "authModes"), inp.context.authenticationMode)
	list_empty_or_contains(arr(rule, "riskLevels"), inp.tool.risk)
	list_empty_or_contains(arr(rule, "dataSensitivities"), inp.tool.dataSensitivity)
	list_empty_or_contains(arr(rule, "tenants"), inp.context.tenantId)
	users_match(arr(rule, "users"), inp.context.userObjectId)
	resource_matches(arr(rule, "resourcePrefixes"), object.get(inp.context, "resourceValue", null))
	time_windows_match(arr(rule, "timeWindowsUtc"), object.get(inp.context, "nowTimeUtc", ""))
	rule_tools_match(rule, inp)
}

rule_tools_match(rule, inp) if {
	count(arr(rule, "tools")) == 0
	_ = inp
}

rule_tools_match(rule, inp) if {
	count(arr(rule, "tools")) > 0
	any_match(arr(rule, "tools"), inp.tool.name)
}

first_matching(rules, effect, inp) := result if {
	matches := [r | some r in rules; object.get(r, "effect", "") == effect; rule_matches(r, inp)]
	count(matches) > 0
	result := object.get(matches[0], "id", null)
} else := null

valid_rate_limit(limit) if {
	is_number(limit)
	limit > 0
}

# Guard and rule order matches BuiltInPolicyEvaluator.Evaluate.
decision := deny("tool_not_assigned_to_agent", "The tool is not enabled for this agent.", null) if {
	not any_match(arr(input.agent, "allowedTools"), input.tool.name)
} else := deny("tenant_not_allowed_by_agent", "The tenant is not enabled for this agent.", null) if {
	not has_value(arr(input.agent, "allowedTenants"), input.context.tenantId)
} else := deny("tenant_not_allowed_by_policy", "The tenant is not allowed by the assigned policy.", null) if {
	not has_value(arr(input.policy, "allowedTenants"), input.context.tenantId)
} else := deny("tool_denied_by_policy", "The tool is explicitly denied by the assigned policy.", null) if {
	any_match(arr(input.policy, "deniedTools"), input.tool.name)
} else := deny("tool_not_allowed_by_policy", "The tool is not in the policy allow list.", null) if {
	not any_match(arr(input.policy, "allowedTools"), input.tool.name)
} else := deny("auth_mode_not_allowed_by_policy", "The authentication mode is not allowed by the assigned policy.", null) if {
	not has_value(arr(input.policy, "allowedAuthModes"), input.context.authenticationMode)
} else := deny("rate_limit_not_configured", "The policy does not define a valid rate limit for this operation.", null) if {
	limits := object.get(input.policy, "rateLimits", {})
	not valid_rate_limit(object.get(limits, input.tool.rateLimitCategory, null))
} else := deny("denied_by_rule", sprintf("Denied by policy rule '%s'.", [rule_id]), rule_id) if {
	rule_id := first_matching(arr(input.policy, "rules"), "deny", input)
	rule_id != null
} else := allow(rule_id) if {
	rule_id := first_matching(arr(input.policy, "rules"), "allow", input)
	rule_id != null
} else := deny("no_matching_allow_rule", "No allow rule matched this request.", null)
