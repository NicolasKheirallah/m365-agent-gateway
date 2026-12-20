using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>Version diff (AGW-POL-006): a line diff of the canonical stored document text.</summary>
[Trait("Category", "Policy")]
public sealed class PolicyVersionDiffTests
{
    [Fact]
    public void Identical_documents_have_no_added_or_removed_lines()
    {
        var json = PolicyJson.Serialize(PolicyTestData.BasePolicy());

        var diff = PolicyVersionDiff.Compare(json, json);

        Assert.True(diff.Identical);
        Assert.False(diff.Truncated);
        Assert.Equal(0, diff.Added);
        Assert.Equal(0, diff.Removed);
        Assert.All(diff.Lines, line => Assert.Equal("same", line.Kind));
    }

    [Fact]
    public void A_changed_value_reports_the_old_line_removed_and_the_new_line_added()
    {
        var before = PolicyJson.Serialize(PolicyTestData.BasePolicy() with { ApprovalTtlMinutes = 15 });
        var after = PolicyJson.Serialize(PolicyTestData.BasePolicy() with { ApprovalTtlMinutes = 30 });

        var diff = PolicyVersionDiff.Compare(before, after);

        Assert.False(diff.Identical);
        Assert.Equal(1, diff.Added);
        Assert.Equal(1, diff.Removed);
        Assert.Contains(diff.Lines, line => line.Kind == "removed" && line.Text.Contains("15"));
        Assert.Contains(diff.Lines, line => line.Kind == "added" && line.Text.Contains("30"));
    }

    [Fact]
    public void An_added_rule_reports_only_added_lines_and_keeps_the_unchanged_context()
    {
        var rules = PolicyTestData.BasePolicy().Rules.ToList();
        var before = PolicyJson.Serialize(PolicyTestData.BasePolicy() with { Rules = rules });
        rules.Add(PolicyTestData.ProfileReview());
        var after = PolicyJson.Serialize(PolicyTestData.BasePolicy() with { Rules = rules });

        var diff = PolicyVersionDiff.Compare(before, after);

        Assert.Equal(0, diff.Removed);
        Assert.True(diff.Added > 0);
        Assert.Contains(diff.Lines, line => line.Kind == "same" && line.Text.Contains("allow-reads"));
        Assert.Contains(diff.Lines, line => line.Kind == "added" && line.Text.Contains(PolicyTestData.ProfileReview().Id));
    }

    [Fact]
    public void Documents_too_large_for_a_line_diff_are_reported_as_truncated_without_lines()
    {
        var large = PolicyTestData.BasePolicy() with
        {
            AllowedTools = Enumerable.Range(0, 3000).Select(i => $"tool_{i:D5}").ToArray(),
        };
        var smaller = PolicyTestData.BasePolicy() with
        {
            AllowedTools = Enumerable.Range(0, 3000).Select(i => $"other_{i:D5}").ToArray(),
        };

        var diff = PolicyVersionDiff.Compare(PolicyJson.Serialize(large), PolicyJson.Serialize(smaller));

        Assert.True(diff.Truncated);
        Assert.Empty(diff.Lines);
        Assert.False(diff.Identical);
    }
}
