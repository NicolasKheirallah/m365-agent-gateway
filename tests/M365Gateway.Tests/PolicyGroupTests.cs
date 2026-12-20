using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>Entra group targeting in policy rules (AGW-POL-008): schema, validation and serialization.</summary>
[Trait("Category", "Policy")]
public sealed class PolicyGroupTests
{
    private const string Engineering = "11111111-1111-1111-1111-111111111111";

    private static PolicyRule EngineeringReads() => PolicyTestData.AllowReads("allow-engineering") with { Groups = [Engineering] };

    private static PolicyDocument Document(int schemaVersion, params PolicyRule[] rules) =>
        PolicyTestData.BasePolicy() with { SchemaVersion = schemaVersion, Rules = rules };

    [Fact]
    public void Rules_that_use_groups_require_schema_version_3()
    {
        Assert.Equal(3, PolicySchema.RequiredVersion(Document(3, EngineeringReads())));
        Assert.Equal(3, PolicySchema.RequiredVersion(Document(2, EngineeringReads())));
        Assert.Equal(2, PolicySchema.RequiredVersion(Document(2, PolicyTestData.ProfileReview())));
        Assert.Equal(1, PolicySchema.RequiredVersion(Document(1, PolicyTestData.AllowReads())));
    }

    [Fact]
    public void Group_rules_are_rejected_unless_the_document_declares_schema_version_3()
    {
        var result = PolicyValidator.Validate(Document(2, EngineeringReads()));

        Assert.Contains("Rules that use groups require schemaVersion 3.", result.Errors);
    }

    [Fact]
    public void Schema_version_3_document_with_group_rules_is_valid()
    {
        var result = PolicyValidator.Validate(Document(3, EngineeringReads()));

        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Schema_versions_above_3_are_rejected()
    {
        var result = PolicyValidator.Validate(Document(4, PolicyTestData.AllowReads()));

        Assert.Contains("schemaVersion must be 1, 2 or 3.", result.Errors);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData(" 11111111-1111-1111-1111-111111111111")]
    [InlineData("{11111111-1111-1111-1111-111111111111}")]
    [InlineData("eng-team")]
    public void Group_values_must_be_entra_object_ids(string value)
    {
        var result = PolicyValidator.Validate(Document(3, EngineeringReads() with { Groups = [value] }));

        Assert.Contains("Rule 'allow-engineering' groups must be Entra group object IDs (GUIDs).", result.Errors);
    }

    [Fact]
    public void Empty_and_duplicate_group_lists_are_rejected()
    {
        var empty = PolicyValidator.Validate(Document(3, EngineeringReads() with { Groups = [] }));
        var duplicate = PolicyValidator.Validate(Document(3, EngineeringReads() with { Groups = [Engineering, Engineering.ToUpperInvariant()] }));

        Assert.Contains("Rule 'allow-engineering' groups must not be empty; omit the field to match any user.", empty.Errors);
        Assert.Contains("Rule 'allow-engineering' groups contains duplicate entries.", duplicate.Errors);
    }

    [Fact]
    public void Deny_rule_limited_only_by_groups_is_not_reported_as_unconditional()
    {
        var result = PolicyValidator.Validate(Document(3,
            PolicyTestData.AllowReads(),
            new PolicyRule { Id = "deny-engineering", Effect = RuleEffect.Deny, Groups = [Engineering] }));

        Assert.DoesNotContain(result.Warnings, w => w.Contains("deny-engineering", StringComparison.Ordinal) && w.Contains("unconditional", StringComparison.Ordinal));
    }

    [Fact]
    public void Documents_without_group_rules_serialize_without_a_groups_property()
    {
        var json = PolicyJson.Serialize(Document(1, PolicyTestData.AllowReads()));

        Assert.DoesNotContain("groups", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Group_rules_round_trip_through_policy_json()
    {
        var json = PolicyJson.Serialize(Document(3, EngineeringReads()));

        Assert.Contains("\"groups\":[\"11111111-1111-1111-1111-111111111111\"]", json, StringComparison.Ordinal);
        Assert.Equal(new[] { Engineering }, PolicyJson.Deserialize(json).Rules.Single().Groups!);
    }
}
