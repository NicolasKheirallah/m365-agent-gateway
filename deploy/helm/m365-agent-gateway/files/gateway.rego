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

# policy_schema is the highest document schema this file enforces. The gateway refuses an allow for a
# document that needs a newer one, so an outdated OPA deployment cannot silently skip constraints.
allow(rule_id) := {
	"policy_schema": 3,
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

# Group targeting (AGW-POL-008). Mirrors GroupsMatch in BuiltInPolicyEvaluator.cs. When the caller's groups are unknown
# (userGroups is null), an allow rule with groups never matches and a deny or requireApproval rule with groups matches.
groups_known(inp) if is_array(object.get(inp.context, "userGroups", null))

groups_match(rule, inp) if {
	count(arr(rule, "groups")) == 0
	_ = inp
}

groups_match(rule, inp) if {
	count(arr(rule, "groups")) > 0
	object.get(rule, "effect", "") != "allow"
	not groups_known(inp)
}

groups_match(rule, inp) if {
	count(arr(rule, "groups")) > 0
	groups_known(inp)
	some g in arr(rule, "groups")
	some ug in inp.context.userGroups
	lower(g) == lower(ug)
}

rule_matches(rule, inp) if {
	list_empty_or_contains(arr(rule, "operations"), inp.tool.operation)
	list_empty_or_contains(arr(rule, "authModes"), inp.context.authenticationMode)
	list_empty_or_contains(arr(rule, "riskLevels"), inp.tool.risk)
	list_empty_or_contains(arr(rule, "dataSensitivities"), inp.tool.dataSensitivity)
	list_empty_or_contains(arr(rule, "tenants"), inp.context.tenantId)
	users_match(arr(rule, "users"), inp.context.userObjectId)
	groups_match(rule, inp)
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

# Argument constraints (AGW-TOOL-003). Mirrors src/M365Gateway.Infrastructure/Policy/ArgumentConstraintEvaluator.cs.
# Per argument the state is "satisfied", "violated" or "malformed". A rule that names an argument the
# tool does not declare is "not_applicable" and does not match.
address_pattern := "^[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\\.[A-Za-z0-9-]+)+$"

date_pattern := "^(19|20|21)[0-9]{2}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])T([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](\\.[0-9]{1,7})?(Z|[+-]((0[0-9]|1[0-3]):[0-5][0-9]|14:00))$"

declared_argument(k) := d if {
	found := [x | some x in arr(input.tool, "constraints"); x.argument == k]
	count(found) == 1
	d := found[0]
}

argument_value(k) := object.get(object.get(input.context, "constrainedArguments", {}), k, null)

valid_address(x) if {
	is_string(x)
	regex.match(address_pattern, x)
}

address_domain(x) := lower(split(x, "@")[1])

domain_allowed(d, c) if {
	some allowed in object.get(c, "domains", [])
	lower(allowed) == d
}

recipients_state(v, c) := "malformed" if {
	not is_array(v)
} else := "malformed" if {
	count(v) == 0
} else := "malformed" if {
	some x in v
	not valid_address(x)
} else := "violated" if {
	some x in v
	not domain_allowed(address_domain(x), c)
} else := "violated" if {
	object.get(c, "max", null) != null
	count(v) > c.max
} else := "satisfied"

identifier_state(v, c) := "malformed" if {
	not is_string(v)
} else := "malformed" if {
	v == ""
} else := "satisfied" if {
	some a in object.get(c, "allow", [])
	v == a
} else := "violated"

valid_date(v) if {
	is_string(v)
	regex.match(date_pattern, v)
	_ = time.parse_rfc3339_ns(v)
}

datespan_state(d, c) := "malformed" if {
	not valid_date(argument_value(d.argument))
} else := "malformed" if {
	not valid_date(argument_value(d.endArgument))
} else := "violated" if {
	not is_number(object.get(c, "maxDays", null))
} else := "violated" if {
	c.maxDays < 1
} else := "violated" if {
	time.parse_rfc3339_ns(argument_value(d.endArgument)) < time.parse_rfc3339_ns(argument_value(d.argument))
} else := "violated" if {
	span := time.parse_rfc3339_ns(argument_value(d.endArgument)) - time.parse_rfc3339_ns(argument_value(d.argument))
	span > c.maxDays * 86400000000000
} else := "satisfied"

argument_state(d, c) := recipients_state(argument_value(d.argument), c) if {
	d.type == "recipients"
} else := identifier_state(argument_value(d.argument), c) if {
	d.type == "identifier"
} else := datespan_state(d, c) if {
	d.type == "dateSpan"
} else := "malformed"

rule_constraint_state(rule) := "not_applicable" if {
	some k in object.keys(object.get(rule, "constraints", {}))
	not declared_argument(k)
} else := "malformed" if {
	some k, c in object.get(rule, "constraints", {})
	d := declared_argument(k)
	argument_state(d, c) == "malformed"
} else := "violated" if {
	some k, c in object.get(rule, "constraints", {})
	d := declared_argument(k)
	argument_state(d, c) == "violated"
} else := "satisfied"

# Allow rules whose base conditions match, with their constraint state, in rule order.
allow_candidates := [{"id": object.get(r, "id", null), "state": rule_constraint_state(r)} |
	some r in arr(input.policy, "rules")
	object.get(r, "effect", "") == "allow"
	rule_matches(r, input)
]

malformed_allow_count := count([x | some x in allow_candidates; x.state == "malformed"])

violated_allow_count := count([x | some x in allow_candidates; x.state == "violated"])

satisfied_allow := [x | some x in allow_candidates; x.state == "satisfied"]

require_approval(rule_id) := {
	"outcome": "require_approval",
	"reason_code": "approval_required_by_rule",
	"reason": sprintf("Approval is required by rule '%s'.", [rule_id]),
	"matched_rule_id": rule_id,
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
} else := deny("constraint_not_evaluable", "A constrained argument is missing or malformed, so the call was denied.", null) if {
	malformed_allow_count > 0
} else := deny("constraint_not_satisfied", "A constrained argument is outside the allow rule's constraint.", null) if {
	count(satisfied_allow) == 0
	violated_allow_count > 0
} else := deny("no_matching_allow_rule", "No allow rule matched this request.", null) if {
	count(satisfied_allow) == 0
} else := require_approval(rule_id) if {
	rule_id := first_matching(arr(input.policy, "rules"), "requireApproval", input)
	rule_id != null
} else := allow(satisfied_allow[0].id)
