using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Iyu.VaultAI;

/// <summary>
/// AI가 생성한 리포트 본문의 정제(Sanitize)·품질 검증(Validate)·구제(Salvage)를 담당.
/// RunGenerateAsync의 재시도 루프가 매 시도마다 Sanitize → Validate를 거치고,
/// 전 시도 실패 시 가장 양호한 응답을 Salvage로 강등 저장한다.
/// </summary>
internal static class ReportContentValidator
{
    // 리포트로 인정하는 최소 본문 길이 — LoadLatestOutputAsync의 컨텍스트 채택 기준과 동일
    private const int MinContentChars = 50;

    // reasoning 모드 AI의 <think>...</think> 블록
    private static readonly Regex ClosedThinkBlock =
        new(@"<think>[\s\S]*?</think>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // 닫는 태그 — 여는 <think> 없이 사고과정으로 시작해 </think>로만 닫는 응답 정제용
    private const string ThinkCloseTag = "</think>";

    // 정적 리포트에서 금지된 intent-json 블록 — 지시문 위반 시 제거로 교정
    private static readonly Regex IntentJsonBlock =
        new(@"```intent-json[ \t]*\r?\n[\s\S]*?```[ \t]*(\r?\n|$)", RegexOptions.Compiled);

    // 차트(block-json)와 다이어그램(declart) 블록 추출 — 언어와 본문 캡처. 닫는 펜스는 라인 시작 앵커 —
    // JSON 문자열 값 안의 ```에 조기 매칭되는 오판 방지
    private static readonly Regex DrawnBlock =
        new(@"```(block-json|declart)[ \t]*\r?\n([\s\S]*?)^[ \t]*```",
            RegexOptions.Compiled | RegexOptions.Multiline);

    // 코드 펜스 라인 — 개수가 홀수면 응답 절단 의심
    private static readonly Regex FenceLine =
        new(@"^[ ]{0,3}```", RegexOptions.Compiled | RegexOptions.Multiline);

    // 한국어 리포트에 누출된 한자(漢字)·일본어 가나(かな/カナ) — Korean-only 규칙 위반.
    // 불안정한 LLM이 "积压/排查/本周/休止/かつ" 등을 섞어 출력하는 사례가 관측됨.
    // 한글(가-힯)·라틴 약어(SPC/OCAP/Cpk)는 정상이므로 검출 대상에서 제외한다.
    // 범위: 히라가나/가타카나(぀-ヿ), CJK 확장A(㐀-䶿),
    //        CJK 통합 한자(一-鿿), CJK 호환 한자(豈-﫿).
    private static readonly Regex CjkLeak =
        new(@"[぀-ヿ㐀-䶿一-鿿豈-﫿]", RegexOptions.Compiled);

    internal sealed record ValidationResult(
        bool IsValid,
        IReadOnlyList<string> Issues,
        bool IsSalvageable,
        bool OnlyForeignScript = false)
    {
        internal static readonly ValidationResult Valid = new(true, [], false);
    }

    /// <summary>
    /// 검증 전 자동 교정: 닫힌 think 블록과 금지된 intent-json 블록 제거.
    /// 미닫힘 think(여는 &lt;think&gt;만)는 여기서 자르지 않는다 — 본문 절단 위험이 있으므로
    /// Validate가 절단 결함으로 검출해 재생성을 유도한다.
    /// </summary>
    internal static string Sanitize(string content)
    {
        content = ClosedThinkBlock.Replace(content, string.Empty);

        // vllm reasoning 파서가 여는 <think>를 소비해 content에는 사고과정 본문과
        // 닫는 </think>만 남는 경우(qwen 계열 reasoning 모델에서 관측) — 닫는 태그
        // 이전을 모두 reasoning leak으로 간주해 제거한다. 정상 리포트 본문에
        // </think>가 나타날 일은 없으므로, 마지막 닫는 태그 기준으로 절단한다.
        var lastClose = content.LastIndexOf(ThinkCloseTag, StringComparison.OrdinalIgnoreCase);
        if (lastClose >= 0)
            content = content[(lastClose + ThinkCloseTag.Length)..];

        content = IntentJsonBlock.Replace(content, string.Empty);
        return content.Trim();
    }

    /// <summary>
    /// 정제된 본문의 품질 검증.
    /// IsSalvageable=true 이슈만 있으면 Salvage로 강등 저장 가능,
    /// false 이슈(빈 본문·절단)는 재생성 외에 복구 불가.
    /// </summary>
    internal static ValidationResult Validate(string sanitized)
    {
        var issues = new List<string>();
        var salvageable = true;

        if (sanitized.Length < MinContentChars)
        {
            issues.Add($"본문이 너무 짧음 ({sanitized.Length}자 < 최소 {MinContentChars}자)");
            salvageable = false;
        }

        if (FenceLine.Matches(sanitized).Count % 2 != 0)
        {
            issues.Add("닫히지 않은 코드 펜스(```) 존재 — 응답 절단 의심");
            salvageable = false;
        }

        // 닫힌 think 블록은 Sanitize가 이미 제거 — 잔존 <think>는 미닫힘(절단) 응답
        if (sanitized.Contains("<think>", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add("닫히지 않은 <think> 태그 존재 — 응답 절단 의심");
            salvageable = false;
        }

        // 한자·일본어 가나 혼입 검출 — 재생성을 유도하되 본문 자체는 구제 가능(salvageable 유지).
        // 재생성으로도 해소되지 않으면 경고와 함께 강등 저장되어 가시성은 확보된다.
        var otherIssues = issues.Count;
        var cjk = CjkLeak.Matches(sanitized);
        if (cjk.Count > 0)
        {
            var sample = string.Concat(cjk.Select(m => m.Value).Distinct().Take(8));
            issues.Add($"한국어 리포트에 한자·일본어 문자 {cjk.Count}자 혼입(예: {sample}) — 한국어로만 작성");
        }

        var foreignScript = issues.Count - otherIssues;
        var blockIndex = 0;
        foreach (Match m in DrawnBlock.Matches(sanitized))
        {
            blockIndex++;
            var issue = ValidateBlock(m.Groups[1].Value, m.Groups[2].Value, blockIndex);
            if (issue is not null) issues.Add(issue);
        }

        return issues.Count == 0
            ? ValidationResult.Valid
            : new ValidationResult(false, issues, salvageable, OnlyForeignScript: foreignScript == issues.Count);
    }

    // ── 줄 단위 교정 ──────────────────────────────────────────────────────────
    // 혼입만 남은 리포트를 통째로 다시 쓰게 하면 같은 글자를 같은 자리에 되풀이하거나, 멀쩡하던 수치와
    // 문장까지 바뀐다. 고칠 자리는 이미 알고 있으므로 그 줄만 모델에 보내고, 나머지는 한 글자도 건드리지 않는다.

    // 이보다 많은 줄에 섞였으면 일부가 샌 것이 아니라 다른 언어로 쓴 리포트다 — 전체 재생성의 몫.
    private const int MaxRepairLines = 30;

    private static readonly Regex NumberedLine =
        new(@"^[ \t]*\[(\d+)\][ \t]?(.*?)[ \t]*\r?$", RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex CjkRun = new($"(?:{CjkLeak})+", RegexOptions.Compiled);

    private static readonly Regex Number = new(@"\d+(?:[.,:]\d+)*", RegexOptions.Compiled);

    // 제목 · 목록 · 인용 · 표의 표식 — 고친 줄이 문서 구조를 바꾸지 않았는지 본다.
    private static readonly Regex LineMarker = new(@"^(?:[#>|*+\-]+[ \t]*)*", RegexOptions.Compiled);

    /// <summary>혼입이 있는 줄만 고쳐 달라는 프롬프트. 고칠 줄이 없거나 너무 많으면 null.</summary>
    internal static string? BuildRepairPrompt(string sanitized)
    {
        var lines = sanitized.Split('\n');
        var leaked = Enumerable.Range(0, lines.Length).Where(i => CjkLeak.IsMatch(lines[i])).ToList();
        if (leaked.Count is 0 or > MaxRepairLines) return null;

        var sb = new StringBuilder();
        sb.AppendLine("아래는 한국어 리포트에서 한자나 일본어 문자가 섞인 줄이다. 줄마다 그 문자를 같은 뜻의 한국어로 바꿔 한글로만 다시 써라.");
        sb.AppendLine();
        sb.AppendLine("- 숫자 · 단위 · 고유명사 · 마크다운과 JSON 기호는 그대로 두고, 한자나 일본어가 아닌 부분은 바꾸지 않는다.");
        sb.AppendLine("- 줄을 합치거나 나누지 않는다. 받은 번호를 붙여 `[번호] 고친 줄` 꼴로 그 줄들만 출력한다. 설명은 쓰지 않는다.");
        sb.AppendLine();
        for (var n = 0; n < leaked.Count; n++)
            sb.Append('[').Append(n + 1).Append("] ").AppendLine(lines[leaked[n]].Trim());

        // 글자를 짚어 주지 않으면 모델이 한 줄의 둘째 자리(특히 かつ 같은 가나)를 자주 놓친다.
        sb.AppendLine();
        sb.AppendLine("바꿀 글자 — 하나도 남기지 않는다:");
        for (var n = 0; n < leaked.Count; n++)
            sb.Append("- ").Append(n + 1).Append("번 줄: ")
              .AppendLine(string.Join(", ", CjkRun.Matches(lines[leaked[n]]).Select(m => m.Value).Distinct()));
        return sb.ToString();
    }

    /// <summary>
    /// <see cref="BuildRepairPrompt"/>의 답을 본문에 반영한다. 혼입이 줄고 숫자 · 표식 · 표의 칸 수가 원래 줄과
    /// 같은 줄만 받는다 — 나머지 줄은 원문 그대로 남고, 남은 혼입은 다음 검증에서 다시 잡힌다.
    /// </summary>
    internal static string ApplyRepair(string sanitized, string answer)
    {
        var lines = sanitized.Split('\n');
        var leaked = Enumerable.Range(0, lines.Length).Where(i => CjkLeak.IsMatch(lines[i])).ToList();

        foreach (Match m in NumberedLine.Matches(Sanitize(answer)))
        {
            if (!int.TryParse(m.Groups[1].Value, out var n) || n < 1 || n > leaked.Count) continue;
            var original = lines[leaked[n - 1]];
            var trimmed = original.Trim();
            var repaired = m.Groups[2].Value.Trim();
            if (!IsFaithfulRepair(trimmed, repaired)) continue;

            var start = original.IndexOf(trimmed, StringComparison.Ordinal);
            lines[leaked[n - 1]] = original[..start] + repaired + original[(start + trimmed.Length)..];
        }

        return string.Join('\n', lines);
    }

    private static bool IsFaithfulRepair(string original, string repaired)
        => repaired.Length > 0
           && repaired.Length <= original.Length * 2 + 40
           && CjkLeak.Count(repaired) < CjkLeak.Count(original)
           && LineMarker.Match(repaired).Value == LineMarker.Match(original).Value
           && repaired.Count(c => c == '|') == original.Count(c => c == '|')
           && Number.Matches(repaired).Select(x => x.Value).SequenceEqual(Number.Matches(original).Select(x => x.Value));

    private static string? ValidateBlock(string lang, string body, int index)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(body); }
        catch (JsonException ex)
        {
            return $"{lang} 블록 #{index}: JSON 파싱 실패 ({ex.Message})";
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return $"{lang} 블록 #{index}: 객체가 아님";

            // 다이어그램: 본문이 곧 declart 선언 — kind 가 있어야 그려진다.
            if (lang == "declart")
                return root.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String
                    ? null
                    : $"declart 블록 #{index}: kind 누락";

            if (!root.TryGetProperty("tag", out var tagEl) || tagEl.ValueKind != JsonValueKind.String)
                return $"block-json 블록 #{index}: tag 누락";

            if (tagEl.GetString() != "u-chart-block")
                return $"block-json 블록 #{index}: tag가 \"u-chart-block\"이 아님";

            if (!root.TryGetProperty("properties", out var props)
                || props.ValueKind != JsonValueKind.Object)
                return $"block-json 블록 #{index}: properties 객체 누락";
        }

        return null;
    }

    /// <summary>
    /// 구제 가능한 본문에서 유효하지 않은 차트 · 다이어그램 블록을 일반 json 펜스로 강등.
    /// 렌더 실패 대신 원본 JSON과 경고 노트가 표시된다.
    /// </summary>
    internal static string Salvage(string sanitized)
    {
        var blockIndex = 0;
        return DrawnBlock.Replace(sanitized, m =>
        {
            blockIndex++;
            if (ValidateBlock(m.Groups[1].Value, m.Groups[2].Value, blockIndex) is null)
                return m.Value;

            var sb = new StringBuilder();
            sb.AppendLine("> ⚠️ 아래 차트 · 다이어그램 정의가 유효하지 않아 원본 데이터로 표시됩니다.");
            sb.AppendLine();
            sb.Append("```json");
            sb.AppendLine();
            sb.Append(m.Groups[2].Value);
            sb.Append("```");
            return sb.ToString();
        });
    }
}
