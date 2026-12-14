using Iyu.DataQuery;
using Xunit;

namespace Iyu.Tests.DataQuery;

/// <summary>One query or JSON block out of a model's reply — models fence and explain in different shapes.</summary>
public sealed class CodeBlockTests
{
    [Fact]
    public void A_bare_reply_is_kept_as_it_is()
    {
        Assert.Equal("SELECT 1", CodeBlock.Extract("  SELECT 1 \n", "sql"));
        Assert.Equal("CANNOT_ANSWER", CodeBlock.Extract("CANNOT_ANSWER", "sql"));
    }

    [Fact]
    public void A_fenced_reply_gives_the_inside_of_the_fence()
    {
        Assert.Equal("SELECT 1", CodeBlock.Extract("```sql\nSELECT 1\n```", "sql"));
        Assert.Equal("SELECT 1", CodeBlock.Extract("```\nSELECT 1\n```", "sql"));
        Assert.Equal("{\"intent\": \"DATA\"}", CodeBlock.Extract("```json\n{\"intent\": \"DATA\"}\n```", "json"));
    }

    [Fact]
    public void Prose_around_a_fenced_block_is_dropped() =>
        Assert.Equal("SELECT 1", CodeBlock.Extract("Here is the query:\n```sql\nSELECT 1\n```\n\n**Notes** one line", "sql"));

    [Fact]
    public void A_closing_fence_with_no_opening_one_ends_the_query_and_what_follows_it_is_dropped()
    {
        // The shape seen from a model: the query with no opening fence, a closing fence, then an explanation table.
        const string output = "SELECT count(*)\nFROM q_invoice\nWHERE invoice_date >= DATE '2026-11-30';\n```\n\n**Notes**\n\n| block | view |\n|------|----|\n| cost | `q_invoice` |";
        Assert.Equal("SELECT count(*)\nFROM q_invoice\nWHERE invoice_date >= DATE '2026-11-30';", CodeBlock.Extract(output, "sql"));
    }

    [Fact]
    public void An_opening_fence_without_a_close_gives_the_rest() => Assert.Equal("SELECT 1", CodeBlock.Extract("```sql\nSELECT 1", "sql"));

    [Fact]
    public void A_block_in_another_language_is_skipped_for_the_one_asked() =>
        Assert.Equal("SELECT 2", CodeBlock.Extract("```text\nnotes\n```\n```sql\nSELECT 2\n```", "sql"));
}
