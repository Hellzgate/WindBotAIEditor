using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// P1-12 (2026-12-22): rules.json 논리 오류 정적 검증기 (컴파일 전 게이트).
    /// <para>검사 항목: 스키마/빈 규칙, SelectUnselect + whenMax&gt;1, 조건 없는 상위 규칙의 하위 규칙 가림,
    /// themeCode==0 테마 조건, SelectOption optionDesc 누락/중복/형식, 중복 행동/선택/금지 규칙, 알 수 없는 콜백/조건/금지 행동,
    /// EffectDesc 상위 카드ID 불일치, 금지 conditionMode 오용, 빈 루트/루트 단계,
    /// SelectPosition position 값(attack|defence|first) 검사, whenCard 미지원 콜백(SelectPlace/AnnounceCard) 차단 등.</para>
    /// <para>파일 쓰기 없음 · 카드 DB 불필요.</para>
    /// </summary>
    public static class RuleValidator
    {
        public sealed class ValidationIssue
        {
            public string Severity { get; set; } = "warn";   // error | warn | info
            public string Code { get; set; } = "";
            public string Section { get; set; } = "";        // profile | actions | choices | forbids | triggers | routes
            public int Index { get; set; } = -1;
            public string RuleId { get; set; } = "";
            public string Message { get; set; } = "";

            public override string ToString()
            {
                var sb = new StringBuilder();
                sb.Append('[').Append(Severity).Append("] ").Append(Code);
                if (!string.IsNullOrEmpty(Section)) sb.Append(' ').Append(Section);
                if (Index >= 0) sb.Append(" #").Append(Index);
                if (!string.IsNullOrEmpty(RuleId)) sb.Append(" (").Append(RuleId).Append(')');
                sb.Append(": ").Append(Message);
                return sb.ToString();
            }
        }

        public sealed class ValidationReport
        {
            public string File { get; set; } = "";
            public string Engine { get; set; } = "";
            public int SchemaVersion { get; set; }
            public List<ValidationIssue> Issues { get; set; } = new List<ValidationIssue>();

            public int ErrorCount => Issues.Count(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase));
            public int WarningCount => Issues.Count(i => string.Equals(i.Severity, "warn", StringComparison.OrdinalIgnoreCase));
            public int InfoCount => Issues.Count(i => string.Equals(i.Severity, "info", StringComparison.OrdinalIgnoreCase));
            public bool Ok => ErrorCount == 0;
            public bool OkStrict => ErrorCount == 0 && WarningCount == 0;

            public string Summary =>
                (Ok ? "OK" : "FAIL") + " errors=" + ErrorCount + " warnings=" + WarningCount + " infos=" + InfoCount +
                " issues=" + Issues.Count;
        }

        private static readonly string[] CardActions =
        {
            "Activate", "Summon", "SpSummon", "MonsterSet", "SpellSet", "Repos", "SummonOrSet"
        };

        // ---------------------------------------------------------------- 공개 API

        /// <summary>프로필(이미 역직렬화된 모델)을 정적 검증한다.</summary>
        public static ValidationReport Validate(AiProfile? profile, BuildTarget target = BuildTarget.Legacy)
        {
            var report = new ValidationReport();
            if (profile == null)
            {
                Add(report, "error", "VAL000", "profile", -1, "", "프로필이 null 입니다 (JSON 파싱 실패)");
                return report;
            }
            var maxSchema = new AiProfile().SchemaVersion;
            report.Engine = profile.Engine ?? "";
            report.SchemaVersion = profile.SchemaVersion;

            if (string.IsNullOrWhiteSpace(profile.Engine))
                Add(report, "error", "VAL001", "profile", -1, "", "engine 이름이 비어 있습니다");
            if (profile.SchemaVersion <= 0)
                Add(report, "error", "VAL002", "profile", -1, "", "schemaVersion 이 없거나 0 입니다");
            else if (profile.SchemaVersion > maxSchema)
                Add(report, "error", "VAL003", "profile", -1, "",
                    "schemaVersion " + profile.SchemaVersion + " 은 이 앱이 지원하는 최대 버전(" + maxSchema + ")보다 높습니다");

            var actions = profile.Actions ?? new List<ActionRule>();
            var choices = (profile.Choices ?? new List<ChoiceRule>()).ToList();
            var forbids = profile.Forbids ?? new List<ForbidRule>();
            var triggers = profile.Triggers ?? new List<FinishTrigger>();
            var opps = profile.OppTriggers ?? new List<OppTrigger>();
            var routes = profile.Routes ?? new System.Collections.ObjectModel.ObservableCollection<RouteSet>();
            var routesSecond = profile.RoutesSecond ?? new System.Collections.ObjectModel.ObservableCollection<RouteSet>();

            if (actions.Count == 0 && choices.Count == 0 && forbids.Count == 0 &&
                triggers.Count == 0 && opps.Count == 0 && routes.Count == 0 && routesSecond.Count == 0)
            {
                Add(report, "warn", "VAL004", "profile", -1, "",
                    "규칙이 비어 있습니다 (자유 플레이 기본값으로만 동작합니다)");
            }

            ValidateActions(report, actions);
            ValidateChoices(report, choices);
            ValidateForbids(report, forbids);
            ValidateTriggers(report, triggers, opps);
            ValidateRoutes(report, routes, "routes");
            ValidateRoutes(report, routesSecond, "routesSecond");
            // R10 Phase 2: iceygo desc 변환 사전 경고 (rules.json 은 raw64 무손실 유지 — 코드젠 방출 시에만 변환)
            ValidateDescCollisions(report, actions, choices, forbids);
            ValidateRawDescLiterals(report, profile, actions, target);
            // R19 (2027-01-02): SmartMonsterRepos 설정 경량 경고
            if (profile.SmartRepos)
            {
                if (profile.ReposKeepDefenseCards != null && profile.ReposLethalOnlyCards != null)
                {
                    var dupIds = profile.ReposKeepDefenseCards.Where(id => id > 0 && profile.ReposLethalOnlyCards.Contains(id)).Distinct().ToList();
                    if (dupIds.Count > 0)
                        Add(report, "warn", "VAL307", "profile", -1, "",
                            "smartRepos: reposKeepDefenseCards 와 reposLethalOnlyCards 에 같은 카드가 중복됩니다 [" +
                            string.Join(", ", dupIds.Select(x => x.ToString())) + "] — 절대수비(KeepDefense)가 우선 적용됩니다");
                }
                if (profile.ReposMinAttack <= 0)
                    Add(report, "warn", "VAL307", "profile", -1, "",
                        "smartRepos: reposMinAttack=" + profile.ReposMinAttack + " — 0 이하면 Tier 2/3 전환 하한이 무력화됩니다(기본 1500)");
            }
            return report;
        }

        /// <summary>JSON 문자열을 ProfileJsonGuard 로 확인한 뒤 검증한다. 형식 오류면 parseError 에 이유를 담고 null 을 반환.</summary>
        public static ValidationReport? ValidateJson(string json, out string parseError, string file = "", BuildTarget target = BuildTarget.Legacy)
        {
            if (!ProfileJsonGuard.IsEditorProfile(json, out parseError)) return null;
            AiProfile? p;
            try
            {
                p = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
            }
            catch (JsonException ex)
            {
                parseError = "JSON 파싱 실패: " + ex.Message;
                return null;
            }
            if (p == null) { parseError = "프로필이 null 입니다"; return null; }
            parseError = "";
            var rawSchema = p.SchemaVersion;
            try { RuleMigration.Normalize(p); } catch { /* 검증기는 마이그레이션 실패도 계속 본다 */ }
            p.SchemaVersion = rawSchema;   // 원본 스키마 버전을 그대로 검사(마이그레이션이 13 으로 올리기 전 값)
            var report = Validate(p, target);
            report.File = file;
            return report;
        }

        public static string ToText(ValidationReport report, bool includeSummary = true)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(report.File))
                sb.AppendLine("FILE " + report.File);
            sb.AppendLine("ENGINE " + report.Engine + " schema=" + report.SchemaVersion);
            foreach (var i in report.Issues) sb.AppendLine(i.ToString());
            if (includeSummary) sb.AppendLine("SUMMARY " + report.Summary);
            return sb.ToString();
        }

        public static string ToJson(ValidationReport report, bool indented = true)
        {
            var opts = new JsonSerializerOptions
            {
                WriteIndented = indented,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            return JsonSerializer.Serialize(report, opts);
        }

        // ---------------------------------------------------------------- 내부 헬퍼

        private static ValidationIssue Add(ValidationReport r, string severity, string code, string section, int index, string ruleId, string message)
        {
            var issue = new ValidationIssue { Severity = severity, Code = code, Section = section, Index = index, RuleId = ruleId ?? "", Message = message };
            r.Issues.Add(issue);
            return issue;
        }

        private static string RuleLabel(object rule, int index)
        {
            // DSL 확장 RuleId 가 생기면 리플렉션으로 읽어 표시한다(하위 호환 · 컴파일 의존 없음).
            var prop = rule.GetType().GetProperty("RuleId");
            if (prop != null)
            {
                var v = prop.GetValue(rule) as string;
                if (!string.IsNullOrWhiteSpace(v)) return v!;
            }
            return "";
        }

        private static bool IsKnownKind(string? kind) =>
            !string.IsNullOrWhiteSpace(kind) && ConditionKind.All.Any(k => string.Equals(k.Id, kind, StringComparison.Ordinal));

        private static bool IsKnownActionType(string? type) =>
            !string.IsNullOrWhiteSpace(type) && ExecutorTypeOption.All.Any(t => string.Equals(t.Id, type, StringComparison.Ordinal));

        private static bool IsKnownChoiceKind(string? on) =>
            !string.IsNullOrWhiteSpace(on) &&
            (string.Equals(on, "SelectUnselect", StringComparison.Ordinal) ||
             ChoiceKind.All.Any(k => string.Equals(k.Id, on, StringComparison.Ordinal)));

        private static bool IsKnownForbidAction(string? action) =>
            !string.IsNullOrWhiteSpace(action) && ForbidAction.All.Any(a => string.Equals(a.Id, action, StringComparison.Ordinal));

        private static bool IsKnownPick(string? pick)
        {
            if (string.IsNullOrWhiteSpace(pick)) return false;
            if (string.Equals(pick, "finish", StringComparison.Ordinal)) return true;
            return PickPolicy.All.Any(p => string.Equals(p.Id, pick, StringComparison.Ordinal));
        }

        private static void CheckConditions(ValidationReport r, IEnumerable<Condition>? conds, string section, int index, string ruleId, string where)
        {
            if (conds == null) return;
            var n = 0;
            foreach (var c in conds)
            {
                var at = where + " 조건[" + n + "]";
                n++;
                if (c == null) continue;
                if (string.IsNullOrWhiteSpace(c.Kind))
                {
                    Add(r, "error", "VAL100", section, index, ruleId, at + ": kind 가 비어 있습니다");
                    continue;
                }
                var def = ConditionKind.All.FirstOrDefault(k => string.Equals(k.Id, c.Kind, StringComparison.Ordinal));
                if (def == null)
                {
                    Add(r, "error", "VAL101", section, index, ruleId, at + ": 알 수 없는 조건 kind '" + c.Kind + "'");
                    continue;
                }
                if (def.NeedsTheme && c.ThemeCode == 0)
                    Add(r, "warn", "VAL102", section, index, ruleId,
                        at + ": " + c.Kind + " 의 themeCode 가 0 입니다(테마 무관 = 사실상 전체/필터 없음). 테마 setcode 를 지정하세요");
                if (def.NeedsRace && c.RaceId == 0)
                    Add(r, "warn", "VAL103", section, index, ruleId,
                        at + ": " + c.Kind + " 의 RaceId(종족)가 0 입니다 — 종족을 지정하지 않으면 조건이 넓게 통과합니다");
                if (def.NeedsCard && c.Card <= 0)
                    Add(r, "warn", "VAL104", section, index, ruleId,
                        at + ": " + c.Kind + " 는 카드 ID 가 필요한데 card 가 0 입니다");
                if (!string.IsNullOrEmpty(c.Join) &&
                    !string.Equals(c.Join, "and", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(c.Join, "or", StringComparison.OrdinalIgnoreCase))
                    Add(r, "warn", "VAL105", section, index, ruleId, at + ": join 값 '" + c.Join + "' 은 and/or 가 아닙니다");
                if (!string.IsNullOrEmpty(c.Op) && c.Op != ">=" && c.Op != "<=" && c.Op != "==" && c.Op != "!=" && c.Op != ">" && c.Op != "<")
                    Add(r, "warn", "VAL106", section, index, ruleId, at + ": op 값 '" + c.Op + "' 을 해석할 수 없습니다");
            }
        }

        // ---------------------------------------------------------------- actions

        private static void ValidateActions(ValidationReport r, List<ActionRule> actions)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null) continue;
                var rid = RuleLabel(a, i);
                if (string.IsNullOrWhiteSpace(a.Type))
                    Add(r, "warn", "VAL300", "actions", i, rid, "행동 type 이 비어 있습니다");
                else if (!IsKnownActionType(a.Type))
                    Add(r, "warn", "VAL301", "actions", i, rid, "알 수 없는 행동 type '" + a.Type + "'");

                if (a.Card <= 0 && CardActions.Contains(a.Type ?? "", StringComparer.Ordinal))
                    Add(r, "warn", "VAL302", "actions", i, rid,
                        a.Type + ": 카드 ID 0 (카드 무관·범용 규칙입니다 — 의도한 것이 아니라면 카드 ID 를 지정하세요)");

                if (a.EffectDesc >= 0 && a.Card > 0 && (a.EffectDesc >> 20) != a.Card)
                    Add(r, "warn", "VAL303", "actions", i, rid,
                        "effectDesc " + a.EffectDesc + " 의 상위 카드ID(" + (a.EffectDesc >> 20) + ")가 card(" + a.Card + ")와 다릅니다");
                if (a.EffectDesc >= 0) CheckDescConversion(r, "actions", i, rid, a.EffectDesc, "effectDesc");

                CheckConditions(r, a.Conditions, "actions", i, rid, "행동");

                var condSig = ConditionsSignature(a.Conditions);
                var key = (a.Type ?? "") + "|" + a.Card + "|" + a.EffectDesc + "|" + condSig;
                if (!seen.Add(key))
                    Add(r, "warn", "VAL304", "actions", i, rid,
                        "동일한 행동 규칙이 중복되었습니다 (" + a.Type + " card=" + a.Card + ")");

                // R19: Repos 액션은 summonPosition 을 해석하지 않는다(코어가 ReposableCards 로만 제시) — 경량 경고
                if (string.Equals(a.Type, "Repos", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(a.SummonPosition, "any", StringComparison.OrdinalIgnoreCase))
                    Add(r, "warn", "VAL305", "actions", i, rid,
                        "Repos 행동은 summonPosition('" + a.SummonPosition + "')을 해석하지 않습니다 — any 로 두세요");
            }

            // R19: 같은 카드의 posActions 상충(attack vs defense) — SelectPosition 선택이 등록/우선순위 순서로 덮어써진다
            for (var i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null || a.Card <= 0) continue;
                if (a.SummonPosition != "attack" && a.SummonPosition != "defense") continue;
                for (var j = i + 1; j < actions.Count; j++)
                {
                    var b = actions[j];
                    if (b == null || b.Card != a.Card) continue;
                    if (b.SummonPosition != "attack" && b.SummonPosition != "defense") continue;
                    if (string.Equals(a.SummonPosition, b.SummonPosition, StringComparison.OrdinalIgnoreCase)) continue;
                    Add(r, "warn", "VAL306", "actions", j, RuleLabel(b, j),
                        "같은 카드(" + a.Card + ")의 posActions 상충: #" + i + "=" + a.SummonPosition +
                        " vs #" + j + "=" + b.SummonPosition + " — SelectPosition 선택이 뒤 규칙으로 덮어써질 수 있습니다");
                }
            }
        }

        // ---------------------------------------------------------------- choices

        private static void ValidateChoices(ValidationReport r, List<ChoiceRule> choices)
        {
            for (var i = 0; i < choices.Count; i++)
            {
                var c = choices[i];
                if (c == null) continue;
                var rid = RuleLabel(c, i);
                if (string.IsNullOrWhiteSpace(c.On))
                    Add(r, "error", "VAL200", "choices", i, rid, "선택 콜백 On 이 비어 있습니다");
                else if (!IsKnownChoiceKind(c.On))
                    Add(r, "warn", "VAL201", "choices", i, rid, "알 수 없는 선택 콜백 On '" + c.On + "'");

                if (string.IsNullOrWhiteSpace(c.Pick))
                    Add(r, "warn", "VAL202", "choices", i, rid, "선택 정책 Pick 이 비어 있습니다");
                else if (!IsKnownPick(c.Pick))
                    Add(r, "warn", "VAL203", "choices", i, rid, "알 수 없는 선택 정책 Pick '" + c.Pick + "'");

                // P1-4: SelectUnselect 는 WindBot 이 항상 max=1 로 호출한다
                if (string.Equals(c.On, "SelectUnselect", StringComparison.Ordinal) && c.WhenMax > 1)
                    Add(r, "warn", "VAL204", "choices", i, rid,
                        "SelectUnselect 에 whenMax=" + c.WhenMax + " — MSG_SELECT_UNSELECT_CARD 는 WindBot 에서 항상 max=1 이라 죽은 규칙입니다. whenHint(526 공개/504 묘지/502 파괴 등)로 분기하세요");

                if (string.Equals(c.Pick, "codeMatch", StringComparison.Ordinal) && c.Card <= 0)
                    Add(r, "warn", "VAL205", "choices", i, rid, "pick=codeMatch 인데 card 가 0 입니다");

                if (c.PickMax < 0)
                    Add(r, "error", "VAL211", "choices", i, rid,
                        "pickMax 가 음수입니다 (" + c.PickMax + ") — 0(상한 없음) 또는 양수여야 합니다");
                if (c.PickMax > 0 && string.Equals(c.Pick, "chainCard", StringComparison.Ordinal))
                    Add(r, "warn", "VAL212", "choices", i, rid,
                        "pickMax=" + c.PickMax + " + pick=chainCard — 체인 카드 후보가 부족하면 상한과 무관하게 min 미만이 될 수 있습니다");

                if (string.Equals(c.On, "SelectPosition", StringComparison.Ordinal))
                {
                    // 2026-12-28: SelectPositionByRule 은 position 값을 "defence"(영국식)만 수비로 해석한다.
                    //   "defense"(미국식·① 행동 summonPosition 용)를 넣으면 조용히 공격으로 떨어지므로 error 로 차단.
                    var pos = (c.Position ?? "").Trim();
                    if (!string.Equals(pos, "attack", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(pos, "defence", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(pos, "first", StringComparison.OrdinalIgnoreCase))
                        Add(r, "error", "VAL213", "choices", i, rid,
                            "position '" + c.Position + "' 은(는) SelectPosition 에서 해석되지 않습니다 — attack|defence|first 만 허용(수비는 'defence' 영국식; 'defense' 는 공격으로 떨어집니다)");
                }
                // 2026-12-28: SelectPositionByRule 은 whenCard 게이트를 지원하지만, SelectZoneByRule/OnSelectAnnounceCard 는
                //   아직 whenCard 를 무시한다(코드젠 동작 변경 없이 validate error 로만 차단).
                if ((string.Equals(c.On, "SelectPlace", StringComparison.Ordinal) ||
                     string.Equals(c.On, "SelectAnnounceCard", StringComparison.Ordinal) ||
                     string.Equals(c.On, "AnnounceCard", StringComparison.Ordinal)) && c.WhenCard > 0)
                    Add(r, "error", "VAL214", "choices", i, rid,
                        c.On + " 규칙에 whenCard=" + c.WhenCard + " — 현재 코드젠은 이 콜백에서 whenCard 를 무시합니다. " +
                        "whenCard 를 빼거나 해당 콜백 대신 다른 방법(예: SelectCard)을 사용하세요");

                bool isSelectOption = string.Equals(c.On, "SelectOption", StringComparison.Ordinal);
                // R20 항목 9-3(b): SelectYesNo 도 optionDesc(desc) 게이트를 지원한다 (형식 검증만 공유, 누락 경고는 SelectOption 한정).
                bool isSelectYesNo = string.Equals(c.On, "SelectYesNo", StringComparison.Ordinal);
                if (isSelectOption || isSelectYesNo)
                {
                    if (isSelectOption && c.OptionDesc == 0 && c.WhenCard > 0)
                        Add(r, "warn", "VAL206", "choices", i, rid,
                            "SelectOption 규칙(whenCard=" + c.WhenCard + ")에 optionDesc 가 없습니다 — 옵션 목록이 다를 때 오선택 위험이 있습니다(optionDesc 는 (카드ID<<20)|n)");
                    else if (c.OptionDesc != 0)
                    {
                        // R22 패치 1 (P2, 2027-01-02): EDOPro `!system` 고정 상수(desc 상위 카드ID 없음)는
                        //   VAL207((카드ID<<20)|n 형식) · VAL208(상위 카드ID ≠ whenCard) 검사의 대상이 아니다.
                        //   근거: `strings.conf` `!system` — 1056 Fusion / 1057 Ritual / 1063 Synchro / 1073 Xyz / 1074 Pendulum
                        //   (차원 장벽 `c83326048.lua` 의 `Duel.SelectOption(tp,1057,1056,1063,1073,1074)`),
                        //   60/61 Heads·Tails(코인·주사위), 573/574 ToHand·ToGY, 치환 결과 1152/1153/1190/1191.
                        //   화이트리스트는 **정확히 일치하는 값만** 면제한다(hi==0 범위 일괄 면제 금지 — 오타 감지 보존).
                        if (!IsSystemOptionDesc(c.OptionDesc))
                        {
                            var hi = c.OptionDesc >> 20;
                            var lo = c.OptionDesc & 0xFFFFF;
                            if (hi <= 0 || lo >= 16)
                                Add(r, "warn", "VAL207", "choices", i, rid,
                                    "optionDesc " + c.OptionDesc + " 형식이 의심됩니다 — (카드ID<<20)|n, n=0..15 이어야 합니다");
                            if (c.WhenCard > 0 && hi != c.WhenCard)
                                Add(r, "warn", "VAL208", "choices", i, rid,
                                    "optionDesc 상위 카드ID(" + hi + ")가 whenCard(" + c.WhenCard + ")와 다릅니다");
                        }
                        // R10 Phase 2 (VAL215): iceygo OnSelectOption 은 NormalizeOptionDesc(ConvertDesc64(raw)) 로 치환된다
                        // R20: OnSelectYesNo 는 ConvertDesc64(raw) 그대로 비교(NormalizeOptionDesc 금지) → info 문구는 SelectOption 한정.
                        if (c.OptionDesc > 0)
                        {
                            if (isSelectOption)
                            {
                                var conv = IceygoDesc.ConvertDesc64(c.OptionDesc);
                                var norm = IceygoDesc.NormalizeOptionDesc(conv);
                                if (norm != conv)
                                    Add(r, "info", "VAL215", "choices", i, rid,
                                        "optionDesc " + c.OptionDesc + " → ConvertDesc64=" + conv + " → NormalizeOptionDesc=" + norm +
                                        " — iceygo(--target iceygo)는 이 치환된 값으로 옵션을 비교합니다(legacy 는 raw64 그대로)");
                            }
                            CheckDescConversion(r, "choices", i, rid, c.OptionDesc, "optionDesc");
                        }
                    }

                    if (isSelectOption)
                    {
                        // 동일 SelectOption 규칙 중복 (조건이 둘 다 비어 있을 때만 확실한 중복으로 본다)
                        for (var j = 0; j < i; j++)
                        {
                            var b = choices[j];
                            if (b == null || !string.Equals(b.On, "SelectOption", StringComparison.Ordinal)) continue;
                            if (ConditionsCount(b.Conditions) > 0 || ConditionsCount(c.Conditions) > 0) continue;
                            if (b.WhenCard == c.WhenCard && b.WhenHint == c.WhenHint && b.OptionDesc == c.OptionDesc &&
                                b.OptionIndex == c.OptionIndex && b.WhenMax == c.WhenMax && b.Pick == c.Pick && b.YesNo == c.YesNo)
                            {
                                Add(r, "warn", "VAL209", "choices", i, rid,
                                    "동일한 SelectOption 규칙이 #" + j + " 와 중복되었습니다 (whenCard=" + c.WhenCard + " optionDesc=" + c.OptionDesc +
                                    " optionIndex=" + c.OptionIndex + ")");
                                break;
                            }
                        }
                    }
                }

                CheckConditions(r, c.Conditions, "choices", i, rid, "선택");
            }

            // 조건 없는 상위 규칙이 하위 규칙을 가림 (Priority 낮을수록 먼저 · 안정 정렬)
            var ordered = choices
                .Select((c, idx) => new { c, idx })
                .Where(x => x.c != null)
                .OrderBy(x => x.c!.Priority)
                .ThenBy(x => x.idx)
                .ToList();
            for (var bIdx = 0; bIdx < ordered.Count; bIdx++)
            {
                var lower = ordered[bIdx].c!;
                if (ConditionsCount(lower.Conditions) == 0) continue;
                for (var aIdx = 0; aIdx < bIdx; aIdx++)
                {
                    var upper = ordered[aIdx].c!;
                    if (!string.Equals(upper.On, lower.On, StringComparison.Ordinal)) continue;
                    if (ConditionsCount(upper.Conditions) > 0) continue;
                    if (!FiltersCompatible(upper, lower)) continue;
                    Add(r, "warn", "VAL210", "choices", ordered[bIdx].idx, RuleLabel(lower, ordered[bIdx].idx),
                        "상위 규칙 #" + ordered[aIdx].idx + "(조건 없음, priority=" + upper.Priority + ")이 조건 있는 하위 규칙 #" +
                        ordered[bIdx].idx + "(priority=" + lower.Priority + ")보다 먼저 적용되어 하위 규칙을 가립니다");
                    break;
                }
            }
        }

        private static bool FiltersCompatible(ChoiceRule upper, ChoiceRule lower)
        {
            if (upper.WhenCard != 0 && upper.WhenCard != lower.WhenCard) return false;
            if (upper.WhenMax != 0 && upper.WhenMax != lower.WhenMax) return false;
            if (upper.WhenHint != 0 && upper.WhenHint != lower.WhenHint) return false;
            if (string.Equals(lower.On, "SelectOption", StringComparison.Ordinal))
            {
                if (upper.OptionDesc != 0 && upper.OptionDesc != lower.OptionDesc) return false;
                if (upper.OptionIndex != lower.OptionIndex) return false;
            }
            if (string.Equals(lower.On, "SelectYesNo", StringComparison.Ordinal) && upper.YesNo != lower.YesNo) return false;
            return true;
        }

        // ---------------------------------------------------------------- forbids

        private static void ValidateForbids(ValidationReport r, List<ForbidRule> forbids)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < forbids.Count; i++)
            {
                var f = forbids[i];
                if (f == null) continue;
                var rid = RuleLabel(f, i);
                if (f.Card <= 0 && !string.Equals(f.Action, "SummonSetTheme", StringComparison.Ordinal))
                    Add(r, "warn", "VAL400", "forbids", i, rid, f.Action + ": 금지 카드 ID 가 0 입니다 (카드 지정 필요)");
                if (string.IsNullOrWhiteSpace(f.Action))
                    Add(r, "warn", "VAL401", "forbids", i, rid, "금지 action 이 비어 있습니다");
                else if (!IsKnownForbidAction(f.Action))
                    Add(r, "warn", "VAL402", "forbids", i, rid, "알 수 없는 금지 action '" + f.Action + "'");

                var mode = f.ConditionMode ?? "";
                if (!string.Equals(mode, "allow", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(mode, "deny", StringComparison.OrdinalIgnoreCase))
                    Add(r, "warn", "VAL403", "forbids", i, rid, "conditionMode '" + mode + "' 은 allow/deny 가 아닙니다");
                else if (string.Equals(mode, "deny", StringComparison.OrdinalIgnoreCase) && ConditionsCount(f.Conditions) == 0)
                    Add(r, "warn", "VAL404", "forbids", i, rid,
                        "conditionMode=deny 인데 조건이 비어 있습니다 — 조건이 없으면 해석 모드가 무시되고 항상 금지됩니다");
                if (string.Equals(f.Action, "SummonSetTheme", StringComparison.Ordinal) && f.ThemeCode == 0)
                    Add(r, "warn", "VAL405", "forbids", i, rid,
                        "SummonSetTheme 금지의 themeCode 가 0 입니다 — 규칙이 무시됩니다(테마 setcode 필요)");
                if (f.EffectDesc >= 0) CheckDescConversion(r, "forbids", i, rid, f.EffectDesc, "effectDesc");

                CheckConditions(r, f.Conditions, "forbids", i, rid, "금지");

                var key = (f.Action ?? "") + "|" + f.Card + "|" + f.EffectDesc + "|" + f.TurnScope + "|" + mode + "|" + ConditionsSignature(f.Conditions);
                if (!seen.Add(key))
                    Add(r, "warn", "VAL406", "forbids", i, rid,
                        "동일한 금지 규칙이 중복되었습니다 (" + f.Action + " card=" + f.Card + ")");
            }
        }

        // ---------------------------------------------------------------- triggers / oppTriggers

        private static void ValidateTriggers(ValidationReport r, List<FinishTrigger> triggers, List<OppTrigger> opps)
        {
            for (var i = 0; i < triggers.Count; i++)
            {
                var t = triggers[i];
                if (t == null) continue;
                if (t.Card <= 0)
                    Add(r, "warn", "VAL420", "triggers", i, "", "트리거 card 가 0 입니다");
                if (!new[] { "myField", "hand", "graveyard", "enemyField" }.Contains(t.Zone ?? ""))
                    Add(r, "warn", "VAL421", "triggers", i, "", "알 수 없는 트리거 zone '" + t.Zone + "'");
                if (!new[] { "battle", "end", "none" }.Contains(t.WhenDone ?? ""))
                    Add(r, "warn", "VAL422", "triggers", i, "", "알 수 없는 트리거 whenDone '" + t.WhenDone + "'");
            }
            for (var i = 0; i < opps.Count; i++)
            {
                var o = opps[i];
                if (o == null) continue;
                if (o.Card <= 0)
                    Add(r, "warn", "VAL423", "oppTriggers", i, "", "상대 트리거 card 가 0 입니다");
            }
        }

        // ---------------------------------------------------------------- routes

        private static void ValidateRoutes(ValidationReport r, IEnumerable<RouteSet>? sets, string section)
        {
            if (sets == null) return;
            var list = sets.ToList();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var defaults = 0;
            for (var i = 0; i < list.Count; i++)
            {
                var s = list[i];
                if (s == null) continue;
                if (s.IsDefault) defaults++;
                CheckConditions(r, s.Conditions, section, i, "", "루트 '" + (s.Name ?? "") + "'");
                if (!string.IsNullOrWhiteSpace(s.Name) && !names.Add(s.Name.Trim()))
                    Add(r, "info", "VAL500", section, i, "", "루트 이름 '" + s.Name + "' 이 중복되었습니다");
                if (s.Steps == null || s.Steps.Count == 0)
                {
                    Add(r, "warn", "VAL501", section, i, "", "전개 루트 '" + (s.Name ?? "") + "' 에 단계가 없습니다");
                    continue;
                }
                for (var si = 0; si < s.Steps.Count; si++)
                {
                    var st = s.Steps[si];
                    if (st == null) continue;
                    if (st.Options == null || st.Options.Count == 0)
                    {
                        Add(r, "warn", "VAL502", section, i, "", "루트 '" + (s.Name ?? "") + "' 단계 #" + si + " 에 선택지(options)가 없습니다");
                        continue;
                    }
                    for (var oi = 0; oi < st.Options.Count; oi++)
                    {
                        var op = st.Options[oi];
                        if (op == null) continue;
                        var where = "루트 '" + (s.Name ?? "") + "' 단계 #" + si + " 옵션 #" + oi;
                        if (string.IsNullOrWhiteSpace(op.Action) || !IsKnownActionType(op.Action))
                            Add(r, "warn", "VAL503", section, i, "", where + ": 알 수 없는 action '" + op.Action + "'");
                        if (op.Card <= 0 && CardActions.Contains(op.Action ?? "", StringComparer.Ordinal))
                            Add(r, "warn", "VAL504", section, i, "", where + ": card 가 0 입니다");
                        CheckConditions(r, op.Conditions, section, i, "", where);
                    }
                }
            }
            if (defaults > 1)
                Add(r, "warn", "VAL505", section, -1, "", "기본 루트(★ default)가 " + defaults + "개입니다 — 트랙당 1개만 기본이어야 합니다");
        }

        // ---------------------------------------------------------------- R10 Phase 2: iceygo desc 사전 검사

        /// <summary>
        /// R22 패치 1 (P2): VAL207/VAL208 면제 대상 — EDOPro <c>strings.conf</c> <c>!system</c> 고정 상수 화이트리스트.
        /// <para>이 값들은 <c>(카드ID&lt;&lt;20)|n</c> 형식이 아니라 <c>code == 0</c> 인 시스템 문자열이라, 형식 검사( VAL207 )와
        /// whenCard 일치 검사( VAL208 )가 <b>구조적으로 오탐</b>이다. 근거 상수:</para>
        /// <para>60 Heads · 61 Tails · 62/63 Heads/Tails effect(코인·주사위 옵션) · 573 Add to hand · 574 Send to GY ·
        /// 1056 Fusion · 1057 Ritual · 1063 Synchro · 1073 Xyz · 1074 Pendulum(차원 장벽 <c>c83326048.lua</c>) ·
        /// 1152 SpSummon · 1153 Set · 1190 ToHand · 1191 ToGY(<c>IceygoDesc.NormalizeOptionDesc</c> 치환 결과).</para>
        /// <para>화이트리스트에 없는 값은 종전대로 VAL207/VAL208 을 낸다(오타·형식 오류 감지 보존).</para>
        /// </summary>
        private static readonly int[] SystemOptionDescWhitelist =
        {
            60, 61, 62, 63,
            573, 574,
            1056, 1057, 1063, 1073, 1074,
            1152, 1153, 1190, 1191
        };

        /// <summary>optionDesc 가 알려진 <c>!system</c> 고정 상수인가 — 값 **정확 일치**만 인정한다.</summary>
        private static bool IsSystemOptionDesc(long optionDesc)
        {
            for (var k = 0; k < SystemOptionDescWhitelist.Length; k++)
                if (optionDesc == SystemOptionDescWhitelist[k]) return true;
            return false;
        }

        /// <summary>VAL316: sid(하위 20비트) &gt;= 16 절삭 또는 int32 오버플로 — iceygo ConvertDesc64 에서 값이 달라진다.</summary>
        private static void CheckDescConversion(ValidationReport r, string section, int index, string ruleId, long raw, string field)
        {
            if (raw < 0) return;
            if (IceygoDesc.HasSidTruncation(raw))
            {
                var sid = raw & 0xFFFFF;
                var conv = IceygoDesc.HasInt32Overflow(raw) ? "(int32 오버플로)" : IceygoDesc.ConvertDesc64(raw).ToString();
                Add(r, "warn", "VAL316", section, index, ruleId,
                    field + " " + raw + " 의 sid=" + sid + " 가 16 이상 — iceygo ConvertDesc64 시 하위 4비트만 남아 절삭됩니다 (변환값=" + conv + ")");
            }
            else if (IceygoDesc.HasInt32Overflow(raw))
            {
                Add(r, "warn", "VAL316", section, index, ruleId,
                    field + " " + raw + " 는 iceygo ConvertDesc64(int32) 오버플로입니다 (code=" + (raw >> 20) + ")");
            }
        }

        /// <summary>VAL317: 같은 프로필 안에서 서로 다른 raw desc 가 동일한 int32 로 충돌(iceygo 타깃에서 규칙 충돌).</summary>
        private static void ValidateDescCollisions(ValidationReport r, List<ActionRule> actions, List<ChoiceRule> choices, List<ForbidRule> forbids)
        {
            var entries = new List<(string Section, int Index, string RuleId, long Raw, int Conv)>();
            for (var i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null || a.EffectDesc < 0 || IceygoDesc.HasInt32Overflow(a.EffectDesc)) continue;
                entries.Add(("actions", i, RuleLabel(a, i), a.EffectDesc, IceygoDesc.ConvertDesc64(a.EffectDesc)));
            }
            for (var i = 0; i < forbids.Count; i++)
            {
                var f = forbids[i];
                if (f == null || f.EffectDesc < 0 || IceygoDesc.HasInt32Overflow(f.EffectDesc)) continue;
                entries.Add(("forbids", i, RuleLabel(f, i), f.EffectDesc, IceygoDesc.ConvertDesc64(f.EffectDesc)));
            }
            for (var i = 0; i < choices.Count; i++)
            {
                var c = choices[i];
                if (c == null || c.OptionDesc <= 0 || IceygoDesc.HasInt32Overflow(c.OptionDesc)) continue;
                entries.Add(("choices", i, RuleLabel(c, i), c.OptionDesc, IceygoDesc.ConvertDesc64(c.OptionDesc)));
            }
            foreach (var g in entries.GroupBy(e => e.Conv).Where(g => g.Select(e => e.Raw).Distinct().Count() > 1))
            {
                var raws = string.Join(", ", g.Select(e => e.Raw).Distinct().OrderBy(x => x));
                var first = g.First();
                Add(r, "warn", "VAL317", first.Section, first.Index, first.RuleId,
                    "서로 다른 raw desc [" + raws + "] 가 iceygo ConvertDesc64 에서 동일한 int32 " + g.Key + " 로 충돌합니다");
            }
        }

        /// <summary>VAL318: --target iceygo 사전 점검 — rawBody/rawMembers 안 10자리 이상 리터럴(코드젠이 결정론적으로 변환/경고).</summary>
        private static void ValidateRawDescLiterals(ValidationReport r, AiProfile profile, List<ActionRule> actions, BuildTarget target)
        {
            if (target != BuildTarget.Iceygo) return;
            var rx = new Regex(@"(?<![\w.])\d{10,}L?(?![\w.])", RegexOptions.Compiled);
            for (var i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null || string.IsNullOrWhiteSpace(a.RawBody)) continue;
                var hits = rx.Matches(a.RawBody!);
                if (hits.Count > 0)
                    Add(r, "warn", "VAL318", "actions", i, RuleLabel(a, i),
                        "rawBody 안 10자리 이상 리터럴 " + hits.Count + "건 (" + hits[0].Value + ") — --target iceygo 코드젠이 보수적으로 변환하고 잔존 시 경고합니다");
            }
            if (!string.IsNullOrWhiteSpace(profile.RawMembers))
            {
                var hits = rx.Matches(profile.RawMembers!);
                if (hits.Count > 0)
                    Add(r, "warn", "VAL318", "profile", -1, "",
                        "rawMembers 안 10자리 이상 리터럴 " + hits.Count + "건 (" + hits[0].Value + ") — --target iceygo 코드젠이 보수적으로 변환하고 잔존 시 경고합니다");
            }
        }

        // ---------------------------------------------------------------- signatures

        private static int ConditionsCount(List<Condition>? c) => c == null ? 0 : c.Count(x => x != null);

        private static string ConditionsSignature(List<Condition>? conds)
        {
            if (conds == null || conds.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var c in conds)
            {
                if (c == null) continue;
                sb.Append(c.Kind).Append(':').Append(c.Op).Append(':').Append(c.Value).Append(':').Append(c.Count)
                  .Append(':').Append(c.Card).Append(':').Append(c.Side).Append(':').Append(c.Group).Append(':').Append(c.Join)
                  .Append(':').Append(c.Not ? '1' : '0').Append(':').Append(c.ThemeCode).Append(':').Append(c.RaceId)
                  .Append(':').Append(c.MonsterOnly ? '1' : '0').Append(';');
            }
            return sb.ToString();
        }
    }
}
