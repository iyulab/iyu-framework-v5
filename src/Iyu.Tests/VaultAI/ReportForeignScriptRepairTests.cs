using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Iyu.VaultAI;
using Xunit;

namespace Iyu.Tests.VaultAI;

/// <summary>
/// A report whose only fault is a few Chinese or Japanese characters has those lines rewritten, and nothing else of it
/// changes — writing the whole report again repeats the fault in the same place, or moves figures that were right.
/// </summary>
public sealed class ReportForeignScriptRepairTests : IDisposable
{
    private const string Report = """
        # 영업 파이프라인 리포트

        이번 주 수주는 12건, 1,240만 원으로 相对稳定 상태입니다.

        | 단계 | 건수 |
        |---|---|
        | 협상 继续 | 7 |

        - 다음 주에는 견적 3건을 마감합니다.
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "iyu-repair-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { /* temp */ }
    }

    [Fact]
    public async Task Only_the_lines_at_fault_are_asked_for_and_only_they_change()
    {
        var client = new Scripted(Report,
            "[1] 이번 주 수주는 12건, 1,240만 원으로 비교적 안정된 상태입니다.\n[2] | 협상 계속 | 7 |");

        var (saved, warnings) = await GenerateAsync(client);

        Assert.Equal(2, client.Prompts.Count);
        Assert.Contains("相对稳定", client.Prompts[1]);
        Assert.DoesNotContain("견적 3건", client.Prompts[1]);
        Assert.Empty(warnings);
        Assert.Contains("1,240만 원으로 비교적 안정된 상태입니다.", saved);
        Assert.Contains("| 협상 계속 | 7 |", saved);
        Assert.Contains("- 다음 주에는 견적 3건을 마감합니다.", saved);
    }

    [Fact]
    public async Task A_line_the_first_answer_missed_is_asked_for_once_more_on_its_own()
    {
        var client = new Scripted(Report, "[2] | 협상 계속 | 7 |", "[1] 이번 주 수주는 12건, 1,240만 원으로 안정된 상태입니다.");

        var (saved, warnings) = await GenerateAsync(client);

        Assert.Equal(3, client.Prompts.Count);
        Assert.DoesNotContain("협상", client.Prompts[2]);
        Assert.Empty(warnings);
        Assert.Contains("| 협상 계속 | 7 |", saved);
        Assert.Contains("안정된 상태입니다.", saved);
    }

    [Theory]
    [InlineData("[1] 이번 주 수주는 13건, 1,240만 원으로 안정된 상태입니다.")]   // a figure moved
    [InlineData("[1] 이번 주 수주는 12건, 1,240만 원으로 稳定相对 상태입니다.")]  // no fewer of them
    [InlineData("[1] - 이번 주 수주는 12건, 1,240만 원으로 안정된 상태입니다.")]  // became a list item
    [InlineData("[1]")]
    [InlineData("[9] 이번 주 수주는 12건, 1,240만 원으로 안정된 상태입니다.")]
    [InlineData("네, 고쳤습니다.")]
    public void A_line_that_comes_back_changed_in_any_other_way_is_not_taken(string answer)
        => Assert.Equal(Report, ReportContentValidator.ApplyRepair(Report, answer));

    [Fact]
    public void A_table_row_keeps_its_cells()
        => Assert.Equal(Report, ReportContentValidator.ApplyRepair(Report, "[2] | 협상 계속 7 |"));

    [Fact]
    public void A_line_with_fewer_of_them_is_taken_and_the_rest_is_named_in_the_next_request()
    {
        var once = ReportContentValidator.ApplyRepair("- 교체 後 이상 없음 かつ 1.2mm/s", "[1] - 교체 후 이상 없음 かつ 1.2mm/s");

        Assert.Equal("- 교체 후 이상 없음 かつ 1.2mm/s", once);
        Assert.Contains("1번 줄: かつ", ReportContentValidator.BuildRepairPrompt(once));
    }

    [Fact]
    public void Indentation_and_line_ends_stay_and_the_models_thinking_is_dropped()
    {
        var repaired = ReportContentValidator.ApplyRepair("가\r\n  - 稳定 2\r\n나", "<think>[1] - 틀린 2</think>\n[1] - 안정 2\n");

        Assert.Equal("가\r\n  - 안정 2\r\n나", repaired);
    }

    [Fact]
    public void A_report_written_in_another_language_is_not_repaired_line_by_line()
        => Assert.Null(ReportContentValidator.BuildRepairPrompt(string.Join('\n', Enumerable.Repeat("本周稳定", 31))));

    [Fact]
    public void Another_fault_beside_it_is_left_to_a_new_attempt()
    {
        Assert.True(ReportContentValidator.Validate(Report).OnlyForeignScript);
        Assert.False(ReportContentValidator.Validate(Report + "\n```block-json\n{\n```\n").OnlyForeignScript);
        Assert.False(ReportContentValidator.Validate("稳定").OnlyForeignScript);
    }

    private async Task<(string Saved, IReadOnlyList<string> Warnings)> GenerateAsync(IVaultAIClient client)
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "prompt.md"), "이번 주 영업을 요약하라.");
        var result = await VaultAIReportsApi.RunGenerateAsync(_root, client, Guid.NewGuid(), new VaultAISettings());
        return (await File.ReadAllTextAsync(Path.Combine(_root, "output", result.FileName)), result.Warnings);
    }

    private sealed class Scripted(params string[] answers) : IVaultAIClient
    {
        public List<string> Prompts { get; } = [];

        public Task<string> GetMessageAsync(Guid agentId, string prompt, CancellationToken ct = default)
        {
            Prompts.Add(prompt);
            return Task.FromResult(answers[Prompts.Count - 1]);
        }

        public Task<JsonNode> GetStructuredMessageAsync(Guid agentId, string prompt, JsonNode outputSchema,
            IReadOnlyList<VaultAIImage>? images = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
