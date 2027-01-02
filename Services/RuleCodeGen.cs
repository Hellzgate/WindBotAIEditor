using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// AiProfile(유희왕식 규칙) → C# Executor 소스 생성.
    /// 생성 코드는 .NET Framework 4.0 csc(C# 5)와 호환되어야 한다.
    /// </summary>
    public static partial class RuleCodeGen
    {
        /// <summary>
        /// 엔진 이름 → 클래스 이름. 2026-11-02: 덱 이름에 공백/기호가 있어도 되도록 **식별자로 정리**한다
        /// (`PluginBuilder.ClassName` 과 동일 규칙을 써야 생성 코드·검증·빌드가 일치한다).
        /// </summary>
        public static string ClassName(string engine)
        {
            var raw = (engine ?? "").Trim();
            if (raw.EndsWith("Executor", StringComparison.OrdinalIgnoreCase)) raw = raw.Substring(0, raw.Length - 8);
            var sb = new System.Text.StringBuilder();
            foreach (var ch in raw)
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_')
                    sb.Append(ch);
            }
            var name = sb.ToString();
            if (name.Length == 0) name = "Deck";
            if (name[0] >= '0' && name[0] <= '9') name = "_" + name;
            return name + "Executor";
        }

        private static int PolicyId(string pick) => pick switch
        {
            "enemyHighestAttack" => 1,
            "enemyLowestAttack" => 2,
            "enemyHighestDefense" => 3,
            "lowestLevel" => 4,
            "codeMatch" => 5,
            "finish" => 6,
            _ => 0
        };

        /// <summary>턴 조건식 (Duel.Player 는 로컬 기준: 0=내 턴, 1=상대 턴)</summary>
        private static string TurnExpr(ForbidRule f) => f.TurnScope switch
        {
            "my" => "Duel.Player == 0",
            "opponent" => "Duel.Player != 0",
            _ => "true"
        };

        private static bool HasTurnLimit(ForbidRule f) => f.TurnScope == "my" || f.TurnScope == "opponent";

        /// <summary>조건 해석이 "조건 충족 시에만 금지"인가</summary>
        private static bool IsDeny(ForbidRule f) =>
            string.Equals(f.ConditionMode, "deny", StringComparison.OrdinalIgnoreCase);

        /// <summary>예외 조건이 있으면 " && !(예외)" (deny 모드면 " && (조건)") 문자열 반환</summary>
        private static string Exc(ForbidRule f)
        {
            var exc = ExceptionExpr(f);
            if (exc == null) return "";
            return IsDeny(f) ? " && (" + exc + ")" : " && !(" + exc + ")";
        }

        /// <summary>금지 AddExecutor 용 Func 식: 금지 조건이 아니면 허용(true)</summary>
        private static string FuncExpr(ForbidRule f)
        {
            var exc = ExceptionExpr(f);
            var turn = TurnExpr(f);
            if (exc == null) return "() => !(" + turn + ")";
            return IsDeny(f)
                ? "() => (!(" + turn + ") || !(" + exc + "))"
                : "() => (!(" + turn + ") || (" + exc + "))";
        }

        /// <summary>예외 조건식 (없으면 null)</summary>
        private static string? ExceptionExpr(ForbidRule f) =>
            (f.Conditions != null && f.Conditions.Count > 0) ? ConditionExpression(f.Conditions) : null;

        /// <summary>
        /// 선택 규칙(B-6)의 조건 게이트 식. 조건이 없으면 null (= 기존과 완전히 동일하게 무조건 적용).
        /// 기존 적용 조건(On/WhenCard/WhenMax)과 AND 로 합성된다.
        /// </summary>
        private static string? ChoiceGate(ChoiceRule c) =>
            (c.Conditions != null && c.Conditions.Count > 0) ? ConditionExpression(c.Conditions) : null;

        public static string Generate(AiProfile p)
        {
            // R10 Phase 2: 기존 호출부(UI/uicheck 등)는 기본 legacy 타깃 그대로 — 100% 무회귀.
            return Generate(p, BuildTarget.Legacy);
        }

        /// <summary>R10 Phase 2: 타깃별 코드 생성. legacy 는 기존과 바이트 동일, iceygo 는 int32 desc·시그니처 분기.</summary>
        public static string Generate(AiProfile p, BuildTarget target)
        {
            // P2-1: 정적 가변 상태(_aliasesOn/_aliasMemo/Warnings)를 호출별 인스턴스 컨텍스트로 분리.
            //   public static API 와 Warnings 속성은 호환 유지한다 (마지막 Generate 결과를 복사).
            var ctx = new GeneratorContext(p != null && p.SameNameAliases, target);
            var prev = _generatorContext;
            _generatorContext = ctx;
            try
            {
                var src = GenerateCore(p, ctx);
                lock (Warnings)
                {
                    Warnings.Clear();
                    Warnings.AddRange(ctx.Warnings);
                }
                return src;
            }
            finally
            {
                _generatorContext = prev;
            }
        }

        private static string GenerateCore(AiProfile p, GeneratorContext ctx)
        {
            var cls = ClassName(p.Engine);
            var sb = new StringBuilder();

            // ---- B-12: 같은 이름 카드(대체 일러/재록) 별칭 ----
            if (ctx.AliasesOn && !CardDatabase.Instance.IsOpen)
                ctx.Warnings.Add("카드 DB 가 열려 있지 않아 같은 이름 카드를 해석하지 못했습니다 (카드 자기 자신만 판정)");
            var aliasGroups = AliasGroupsOf(p);

            var actions = (p.Actions ?? new List<ActionRule>()).Where(a => a != null).OrderBy(a => a.Priority).ToList();
            var choices = (p.Choices ?? new List<ChoiceRule>()).Where(c => c != null).OrderBy(c => c.Priority).ToList();

            // P1-9: 안정 RuleId — 명시값이 있으면 그대로, 없으면 규칙 내용 해시로 결정적 ID 생성
            var actionIds = new Dictionary<ActionRule, string>();
            foreach (var a in actions) actionIds[a] = RuleIdOf("a", a.RuleId, ActionSignature(a));
            var choiceIds = new Dictionary<ChoiceRule, string>();
            foreach (var c in choices) choiceIds[c] = RuleIdOf("c", c.RuleId, ChoiceSignature(c));
            var forbidIds = new Dictionary<ForbidRule, string>();
            foreach (var f in (p.Forbids ?? new List<ForbidRule>()))
                if (f != null) forbidIds[f] = RuleIdOf("f", f.RuleId, ForbidSignature(f));

            // P1-9: JSONL 모드이면 debugEffectLog 없이도 핵심 로그를 생성한다
            bool debugLog = p.DebugEffectLog || p.DebugLogJsonl;

            // 단일 결과 콜백(SelectYesNo/Option/Announce/Place/Position)은 우선순위 순서로 조건을 검사한다 (B-6)
            var yesNoRules = choices.Where(c => c.On == "SelectYesNo").ToList();
            var optionRules = choices.Where(c => c.On == "SelectOption").ToList();
            var announceRules = choices.Where(c => c.On == "AnnounceCard").ToList();
            var placeRules = choices.Where(c => c.On == "SelectPlace").ToList();
            var positionRules = choices.Where(c => c.On == "SelectPosition").ToList();
            // B-14: 선택 정책 "테마 카드 우선" 규칙 (우선순위 순서 = PickByTheme_<n> 번호)
            var themePickRules = choices.Where(c => c.Pick == "themeMatch").ToList();
            // B-17: 선택 정책 "발동 중인 카드(체인)" 규칙 (우선순위 순서 = PickChainCard_<n> 번호)
            var chainPickRules = choices.Where(c => c.Pick == "chainCard").ToList();
            // B-76 (2026-11-02): 선택 정책 "루트 다음 단계 카드" 규칙 (우선순위 순서 = PickRouteNext_<n> 번호)
            var routePickRules = choices.Where(c => c.Pick == "routeNext").ToList();
            //   같은 이름 카드(별칭) 판정 헬퍼가 생성되는지 여부 — Pick/헬퍼가 이를 맞춰 쓴다
            bool useAliasForPick = choices.Any(ch => ch != null && ch.Pick == "codeMatch" && ch.Card > 0);
            // B-22 / P1-7: 제외 카드(excludeCards)가 있는 목록형 콜백 규칙 — 정책과 무관하게 후보를 먼저 거른다
            //   (SelectCard 뿐 아니라 SelectSum / *Material / PendulumSummon / CardSorting / SelectUnselect 포함)
            //   (우선순위 순서 = ExcludeCodes_<n> 번호, 중복 정의 방지 위해 참조 중복 제거)
            var excludePickRules = new List<ChoiceRule>();
            foreach (var c in choices)
            {
                if (!IsListCallback(c.On)) continue;
                if (c.ExcludeCards == null || !c.ExcludeCards.Any(id => id > 0)) continue;
                if (!excludePickRules.Contains(c)) excludePickRules.Add(c);
            }

            var forbids = (p.Forbids ?? new List<ForbidRule>()).Where(f => f != null).OrderBy(f => f.Priority)
                // B-26: 테마 일반소환·세트 금지는 카드 ID 없이 테마로만 지정한다
                .Where(f => f.Card > 0 || f.Action == "ChainLimit" || (f.Action == "SummonSetTheme" && f.ThemeCode > 0)).ToList();
            var triggers = (p.Triggers ?? new List<FinishTrigger>()).OrderBy(t => t.Priority).ToList();
            var opps = (p.OppTriggers ?? new List<OppTrigger>()).OrderBy(o => o.Priority).ToList();

            // ---- 전개 루트: 선공(Routes) / 후공(RoutesSecond) — 트랙마다 N벌 (B-5) ----
            var firstSets = RouteSetsOf(p.Routes, p.Route);
            var secondSets = RouteSetsOf(p.RoutesSecond, p.RouteSecond);
            bool hasFirstRoute = firstSets.Any(s => RouteSteps(s).Count > 0);
            bool hasSecondRoute = secondSets.Any(s => RouteSteps(s).Count > 0);
            // 후공 트랙이 비어 있으면 선공 트랙을 그대로 쓴다 (B-4 동작 유지)
            bool secondUsesFirst = hasFirstRoute && !hasSecondRoute;
            bool emitsSecondRoutePre = hasSecondRoute || secondUsesFirst;
            bool hasAnyRoute = hasFirstRoute || hasSecondRoute;
            // B-73: 루트 순서 강제 — ① 행동에 RoutePending 게이트를 붙인다 (루트 없음/옵션 OFF → 0줄)
            bool routeGate = hasAnyRoute && p.RouteAuthoritative;
            // 후공 트랙이 실제로 만들 루트 목록 (비었으면 선공 목록을 복제)
            var secondEmitSets = secondUsesFirst ? firstSets : secondSets;

            var forbidActivate = forbids.Where(f => f.Action == "Activate" || f.Action == "ActivateOnField"
                                                 || f.Action == "ActivateHand" || f.Action == "ActivateGrave").ToList();
            var forbidSummon = forbids.Where(f => f.Action == "Summon").ToList();
            var forbidNoUse = forbids.Where(f => f.Action == "SummonSet").ToList();
            // B-26: 테마 단위 일반소환·세트 금지 (특수소환은 건드리지 않는다)
            var forbidThemeSummon = forbids.Where(f => f.Action == "SummonSetTheme" && f.ThemeCode > 0).ToList();
            var forbidAttack = forbids.Where(f => f.Action == "Attack").ToList();
            var forbidTarget = forbids.Where(f => f.Action == "Target").ToList();
            var forbidRelease = forbids.Where(f => f.Action == "Release").ToList();
            var forbidNoTargetField = forbids.Where(f => f.Action == "NoTargetMyField").ToList();
            var forbidNoTargetCard = forbids.Where(f => f.Action == "NoTargetMyCard").ToList();
            var forbidNoTargetEnemy = forbids.Where(f => f.Action == "NoTargetEnemyCard").ToList();
            // B-13: 내 카드에 체인해서 발동하는 것만 금지 (상대 카드에 체인은 허용)
            var forbidChainToMine = forbids.Where(f => f.Action == "ActivateChainToMine").ToList();
            var effectBlocks = forbids.Where(f => f.Action == "BlockEffect").ToList();
            var chainLimits = forbids.Where(f => f.Action == "ChainLimit").ToList();

            bool stopOthers = triggers.Any(t => t.StopOthers);
            int avoidColumnCard = p.AvoidColumnCard;   // 마함 열 회피(무한포영 등)
            // 2026-11-02: '효과를 받지 않는 카드' 목록이 있고 옵션이 켜져 있으면 대상 선택에서 제외(릴리스 제외)
            bool needEffectImmune = p.SkipEffectImmuneTargets && p.EffectImmuneCards != null && p.EffectImmuneCards.Count > 0;
            // 2026-11-02: 무효화 카드(뵐러/포영)가 '효과 면역 카드'의 효과에 체인하는 것을 발동 단계에서 막는다
            bool needNegateVsImmune = p.SkipEffectImmuneNegate && needEffectImmune
                                      && p.NegateCardIds != null && p.NegateCardIds.Count > 0;
            // 2026-11-02: 파괴 카드(유령토끼 등)가 '파괴 내성 카드'의 효과에 체인하는 것을 발동 단계에서 막는다
            bool needDestroyVsImmune = p.SkipDestructImmuneDestroy
                                       && p.DestructibleImmuneCards != null && p.DestructibleImmuneCards.Count > 0
                                       && p.DestroyCardIds != null && p.DestroyCardIds.Count > 0;
            bool hasEffectBlockHelper = effectBlocks.Count > 0 || needNegateVsImmune || needDestroyVsImmune;   // IsForbiddenEffect 가 실제로 생성되는 조건과 동일
            // 2026-11-01: "이번 턴 효과를 사용한 몬스터" 추적이 필요한가 (조건 enemyUnusedEffectCount / ② 필터 skipEffectUsed)
            bool needEffectUsed = UsesEffectUsed(p, choices, firstSets, secondSets);
            // R15c (2027-01-01): 런타임 헛발동 자동 학습 안전벨트 — opt-in (NoopBlockCards 가 비면 훅 비활성, 헬퍼는 항상 방출)
            bool needNoopBelt = p.NoopBlockCards != null && p.NoopBlockCards.Count > 0;
            // R19 (2027-01-02): 스마트 수비→공격 전환 — opt-in (SmartRepos == false 면 0줄, 기존 프로필 무회귀)
            bool needSmartRepos = p.SmartRepos;
            bool protectExtra = p.FreePlayProtectExtra;   // B-16: 릴리스/제물에서 엑스트라 덱 몬스터 제외
            // B-18: 자유 플레이 Summon 실행기가 실제로 배출될 때만 "제물 여력" 가드/헬퍼를 넣는다.
            //   ① 행동으로 명시한 Summon 은 건드리지 않는다(자유 플레이 전용).
            bool needTributeGuard = protectExtra && p.FreePlay && !actions.Any(a =>
                string.Equals(a.Type, "Summon", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.Type, "SummonOrSet", StringComparison.OrdinalIgnoreCase));
            // B-46: 제물 여력 가드 예외 카드 (무제물 일반소환 카드) — 별칭 확장 포함
            List<int> tributeGuardExcept = new List<int>();
            if (needTributeGuard && p.FreePlayTributeGuardExcept != null)
                foreach (var cid in p.FreePlayTributeGuardExcept)
                    foreach (var aid in AliasIds(cid))
                        if (!tributeGuardExcept.Contains(aid)) tributeGuardExcept.Add(aid);

            // ActivatingCard() 는 NoTarget 금지 또는 whenCard 선택규칙에서 필요하다
            // codeMatch(특정 카드 우선) 규칙이 있으면 HasCode 헬퍼가 필요하다 (없으면 다음 규칙으로 넘어감)
            bool needHasCode = choices.Any(ch => ch.Pick == "codeMatch" && ch.Card > 0);

            bool needActivatingCard = forbidNoTargetField.Count > 0 || forbidNoTargetCard.Count > 0
                                      || forbidNoTargetEnemy.Count > 0
                                      || choices.Any(c => c.WhenCard > 0)
                                      // 2026-10-30: chainHasCard 조건은 InChain 헬퍼를 필요로 한다
                                      || actions.Any(a => (a.Conditions ?? new List<Condition>()).Any(cc => cc.Kind == "chainHasCard"))
                                      || forbids.Any(f => (f.Conditions ?? new List<Condition>()).Any(cc => cc.Kind == "chainHasCard"))
                                      || choices.Any(ch => (ch.Conditions ?? new List<Condition>()).Any(cc => cc.Kind == "chainHasCard"));

            // 2026-11-02: "이번 턴 내가 발동한 카드" 조건은 _usedActivated / IsActivatedThisTurn 헬퍼를 필요로 한다
            bool needActivatedThisTurn =
                actions.Any(a => (a.Conditions ?? new List<Condition>()).Any(cc => cc.Kind == "myCardActivatedThisTurn"))
                || forbids.Any(f => (f.Conditions ?? new List<Condition>()).Any(cc => cc.Kind == "myCardActivatedThisTurn"))
                || choices.Any(ch => (ch.Conditions ?? new List<Condition>()).Any(cc => cc.Kind == "myCardActivatedThisTurn"));

            // P1-5 / P1-6 / P2-1: 조건 목록을 조기에 한 번만 모아 헬퍼 필요 여부 판정에 쓴다
            var allConds = new List<Condition>();
            foreach (var a in actions) allConds.AddRange(a.Conditions ?? new List<Condition>());
            foreach (var f in forbids) allConds.AddRange(f.Conditions ?? new List<Condition>());
            foreach (var c in choices) allConds.AddRange(c.Conditions ?? new List<Condition>());
            foreach (var set in firstSets.Concat(secondSets))
            {
                if (set == null) continue;
                allConds.AddRange(set.Conditions ?? new List<Condition>());
                foreach (var st in RouteSteps(set))
                    foreach (var o in OptionsOf(st))
                        allConds.AddRange(o.Conditions ?? new List<Condition>());
            }
            // P1-6: 내 효과 OPT 추적 — OncePerTurnKey 가 있는 행동 또는 myEffectActivatedThisTurn 조건
            bool needOptTracking = allConds.Any(c => c.Kind == "myEffectActivatedThisTurn")
                || actions.Any(a => !string.IsNullOrWhiteSpace(a.OncePerTurnKey));
            // P1-5: 덱 잔량 조건 헬퍼
            bool needDeckHas = allConds.Any(c => c.Kind == "hasInDeck" || c.Kind == "deckCardCount");

            sb.AppendLine("// WindBot AI Editor — rule-generated executor (schema v" + AiProfile.CurrentSchemaVersion + ")");
            sb.AppendLine("// engine : " + cls);
            if (!string.IsNullOrWhiteSpace(p.Description))
                sb.AppendLine("// note   : " + OneLine(p.Description));
            sb.AppendLine("// turn  : Duel.Player == 0 은 '내 턴', != 0 은 '상대 턴'");
            if (aliasGroups.Count > 0)
            {
                sb.AppendLine("// alias  : 같은 이름 카드(대체 일러/재록)를 함께 판정 — 설정 sameNameAliases=ON");
                foreach (var g in aliasGroups)
                    sb.AppendLine("//          " + g.Key + " = " + string.Join(", ", g.Value.Select(x => x.ToString()).ToArray()));
            }
            sb.AppendLine("using System;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using WindBot.Game;");
            sb.AppendLine("using WindBot.Game.AI;");
            if (p.CompatBase) sb.AppendLine("using WindBot.Compat;   // B-70: 신버전 호환 베이스");
            sb.AppendLine("using YGOSharp.OCGWrapper.Enums;");
            // 2026-11-02: 포팅 스캐폴드 — 원본 실행기의 추가 using
            if (p.RawUsings != null)
            {
                foreach (var u in p.RawUsings)
                {
                    var line = (u ?? "").Trim();
                    if (line.Length == 0) continue;
                    if (!line.StartsWith("using ", StringComparison.Ordinal)) line = "using " + line;
                    if (!line.EndsWith(";", StringComparison.Ordinal)) line += ";";
                    sb.AppendLine(line);
                }
            }
            if (!string.IsNullOrWhiteSpace(p.DialogFile))
            {
                sb.AppendLine("using System.IO;");
                sb.AppendLine("using System.Reflection;");
                sb.AppendLine("using System.Runtime.Serialization;");
                sb.AppendLine("using System.Runtime.Serialization.Json;");
            }
            sb.AppendLine();
            sb.AppendLine("namespace WindBot.Game.AI.Decks");
            sb.AppendLine("{");
            sb.AppendLine($"    [Deck(\"{p.Engine}\", \"AI_{p.Engine}\", \"Normal\")]");
            sb.AppendLine("    public class " + cls + " : " + (p.CompatBase ? "CompatDefaultExecutor" : "DefaultExecutor"));
            sb.AppendLine("    {");
            // 2026-11-02: 포팅 스캐폴드 — 원본 실행기의 나머지 멤버(CardId/필드/헬퍼)를 그대로 넣는다
            if (!string.IsNullOrWhiteSpace(p.RawMembers))
            {
                sb.AppendLine("        // ---- 포팅 원본 멤버 (" + (string.IsNullOrWhiteSpace(p.ScaffoldSource) ? "scaffold" : System.IO.Path.GetFileName(p.ScaffoldSource)) + ") ----");
                // R11 Commit 1: iceygo + 목록형 선택 콜백 존재 시에만 raw OnBattle → _AttackParity 패리티 변환
                bool rawAttackParity = ctx.IsIceygo && choices.Any(c =>
                    c.On != "SelectYesNo" && c.On != "SelectOption" && c.On != "AnnounceCard"
                    && c.On != "SelectPlace" && c.On != "SelectPosition"
                    && CallbackSig.ContainsKey(c.On));
                var rawMembers = AdaptRawCodeForIceygo(p.RawMembers, ctx, rawAttackParity);
                foreach (var ln in rawMembers.Replace("\r\n", "\n").Split('\n'))
                    sb.AppendLine("        " + ln.TrimEnd());
                sb.AppendLine();
            }
            // R19 (2027-01-02): (A) SmartMonsterRepos — smartRepos == true 일 때만 방출
            if (needSmartRepos)
                EmitSmartReposHelpers(sb, p);
            sb.AppendLine("        public " + cls + "(GameAI ai, Duel duel) : base(ai, duel)");
            sb.AppendLine("        {");
            if (!string.IsNullOrWhiteSpace(p.DialogFile))
                sb.AppendLine("            ApplyDialogs(AI);   // 이 엔진 전용 대사 적용");

            // ---- 2026-11-03: 항상 최우선 액션 (루트 게이트 무시) — 루트 단계 실행기보다 먼저 등록 ----
            {
                var earlyActs = actions.Where(x => x.AlwaysFirst).ToList();
                foreach (var ea in earlyActs)
                {
                    var eaId = actionIds.TryGetValue(ea, out var eaIdv) ? eaIdv : "";
                    if (!string.IsNullOrWhiteSpace(ea.Note))
                        sb.AppendLine("            // " + OneLine(ea.Note) + "   [P" + ea.Priority + "·우선] [id=" + OneLine(eaId) + "]");
                    else
                        sb.AppendLine("            // [id=" + OneLine(eaId) + "] [P" + ea.Priority + "·우선]");
                    var eids = ea.Card > 0 ? AliasIds(ea.Card) : new int[0];
                    if (ea.Card <= 0)
                    {
                        sb.AppendLine("            " + ActionCall(ea, 0, stopOthers, effectBlocks.Count > 0, false) + ";");
                    }
                    else
                    {
                        foreach (var ecid in eids)
                            sb.AppendLine("            " + ActionCall(ea, ecid, stopOthers, effectBlocks.Count > 0, false) + ";");
                    }
                }
            }

            // ---- 전개 루트 (가장 먼저) ----
            if (hasFirstRoute)
                EmitRouteRegistrations(sb, firstSets, false);
            if (hasSecondRoute || secondUsesFirst)
                EmitRouteRegistrations(sb, secondEmitSets, true);

            // ---- 완성 트리거 ----
            foreach (var g in triggers.GroupBy(t => new { t.Group, t.WhenDone }).OrderBy(x => x.Min(t => t.Priority)))
            {
                var members = g.OrderBy(t => t.Priority).ToList();
                var notes = string.Join(" + ", members.Where(m => !string.IsNullOrWhiteSpace(m.Note)).Select(m => OneLine(m.Note)));
                if (notes.Length > 0)
                    sb.AppendLine("            // [트리거 그룹" + g.Key.Group + "] " + notes);
                var gcond = GroupExpression(members);
                if (g.Key.WhenDone == "battle")
                    sb.AppendLine("            AddExecutor(ExecutorType.GoToBattlePhase, () => " + gcond + ");");
                else if (g.Key.WhenDone == "end")
                    sb.AppendLine("            AddExecutor(ExecutorType.GoToEndPhase, () => " + gcond + ");");
            }

            // ---- 상대 발동 트리거 ----
            foreach (var o in opps)
            {
                if (!string.IsNullOrWhiteSpace(o.Note))
                    sb.AppendLine("            // [상대트리거 P" + o.Priority + "] " + OneLine(o.Note));
                if (o.ResponseCard > 0 && o.Card > 0)
                    foreach (var rid in AliasIds(o.ResponseCard))
                        sb.AppendLine("            AddExecutor(ExecutorType.Activate, " + rid + ", () => _oppUsed_" + o.Card + ");");
            }

            // ---- 행동 규칙 ----
            foreach (var a in actions)
            {
                if (a.AlwaysFirst) continue;   // 2026-11-03: 루트보다 먼저 등록하는 액션(별도 배출)
                var aId = actionIds.TryGetValue(a, out var aIdv) ? aIdv : "";
                if (!string.IsNullOrWhiteSpace(a.Note))
                    sb.AppendLine("            // " + OneLine(a.Note) + "   [P" + a.Priority + "] [id=" + OneLine(aId) + "]");
                else
                    sb.AppendLine("            // [id=" + OneLine(aId) + "] [P" + a.Priority + "]");
                var cardIds = a.Card > 0 ? AliasIds(a.Card) : new int[0];
                if (cardIds.Count > 1)   // B-12: 별칭마다 1개씩 등록
                    sb.AppendLine("            //   같은 이름 카드 " + cardIds.Count + "개: " + string.Join(", ", cardIds.Select(x => x.ToString()).ToArray()));
                if (a.Card <= 0)
                {
                    sb.AppendLine("            " + ActionCall(a, 0, stopOthers, effectBlocks.Count > 0, false) + ";");
                }
                else
                {
                    foreach (var cid in cardIds)
                        sb.AppendLine("            " + ActionCall(a, cid, stopOthers, effectBlocks.Count > 0, routeGate && !a.AlwaysFirst) + ";");
                }
            }

            // ---- 자유 플레이 ----
            if (p.FreePlay)
                EmitFreePlay(sb, actions, triggers, stopOthers, debugLog, effectBlocks.Count > 0,
                    forbidSummon.Count > 0, forbidNoUse.Count > 0,
                    p.FreePlaySetSpell, p.FreePlaySetSpellKind, p.FreePlaySetSpellExclude, needTributeGuard,
                    forbidThemeSummon.Count > 0, tributeGuardExcept, needSmartRepos);

            // ---- 소환 금지 (턴 조건 반영) ----
            foreach (var f in forbidSummon)
                foreach (var cid in AliasIds(f.Card))
                    sb.AppendLine($"            AddExecutor(ExecutorType.Summon, {cid}, {FuncExpr(f)});");
            foreach (var f in forbidNoUse)
            {
                var guard = FuncExpr(f);
                foreach (var cid in AliasIds(f.Card))
                {
                    sb.AppendLine($"            AddExecutor(ExecutorType.Summon, {cid}, {guard});");
                    sb.AppendLine($"            AddExecutor(ExecutorType.SummonOrSet, {cid}, {guard});");
                    sb.AppendLine($"            AddExecutor(ExecutorType.MonsterSet, {cid}, {guard});");
                    sb.AppendLine($"            AddExecutor(ExecutorType.SpSummon, {cid}, {guard});");
                }
            }

            sb.AppendLine("        }");

            // ---- 가위바위보 / 선후공 ----
            int rps = 0;
            if (int.TryParse(p.RpsHand, out rps) && rps >= 1 && rps <= 3)
            {
                sb.AppendLine();
                sb.AppendLine("        // 가위바위보: 1/2/3 고정");
                sb.AppendLine("        public override int OnRockPaperScissors()");
                sb.AppendLine("        {");
                sb.AppendLine("            return " + rps + ";");
                sb.AppendLine("        }");
            }
            if (p.TurnChoice == "first" || p.TurnChoice == "second")
            {
                sb.AppendLine();
                sb.AppendLine("        // 가위바위보 승리 시 진영 선택 (true = 선공)");
                sb.AppendLine("        public override bool OnSelectHand()");
                sb.AppendLine("        {");
                sb.AppendLine("            return " + (p.TurnChoice == "first" ? "true" : "false") + ";");
                sb.AppendLine("        }");
            }

            // ---- 이 엔진 전용 대사 ----
            // ---- B-27: 결정 로그 헬퍼 — debugEffectLog OFF 여도 **항상 생성**한다.
            //   (일부 금지 코드가 무조건 LogForbid/LogLine 을 호출하므로, 메서드가 없으면 컴파일 실패)
            {
                sb.AppendLine();
                sb.AppendLine("        // B-27: 결정 로그 — 콘솔 + %LOCALAPPDATA%\\WindBotAIEditor\\duel-log.txt (30MB 넘으면 .old 로 백업)");
                sb.AppendLine("        // B-42: 안드로이드 Mono BCL 은 ILLink 로 트리밍되어 일부 API 가 **없다**. 아래 조합만 사용한다.");
                sb.AppendLine("        //   없음: File.AppendAllText / File.WriteAllText / File.ReadAllText / Path.GetTempPath / FileSystemInfo.Delete");
                sb.AppendLine("        //   있음: File.AppendText · StreamWriter.WriteLine · FileInfo.Length · File.Delete · Path.Combine · Directory.*");
                sb.AppendLine("        private static readonly object _logLock = new object();");
                sb.AppendLine("        // 2026-11-01: 로그 경로/상태 — 경로는 1회만 확정하고, 실패가 누적되면 파일 로그를 끈다(예외 폭주 방지)");
                sb.AppendLine("        private static string _logPath;");
                sb.AppendLine("        // 2026-12-03: 줄마다 파일을 열고 닫으면 NAS/Mono 에서 초당 수백 줄에 수 초가 걸린다 → writer 캐시");
                sb.AppendLine("        private static System.IO.StreamWriter _logWriter;");
                sb.AppendLine("        private static bool _logOff;");
                sb.AppendLine("        private static int _logFail;");
                sb.AppendLine("        // P1-9: JSONL 로그 모드 (프로필 debugLogJsonl) — 기계 판독용 한 줄 JSON");
                sb.AppendLine("        private static readonly bool _logJsonl = " + (p.DebugLogJsonl ? "true" : "false") + ";");
                sb.AppendLine("        private static string JsonEsc(string s)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (s == null) return \"\";");
                sb.AppendLine("            return s.Replace(\"\\\\\", \"\\\\\\\\\").Replace(\"\\\"\", \"\\\\\\\"\").Replace(\"\\r\", \"\\\\r\").Replace(\"\\n\", \"\\\\n\").Replace(\"\\t\", \"\\\\t\");");
                sb.AppendLine("        }");
                sb.AppendLine("        // 2026-10-30: 판정 시점 상태 — 조건(턴/페이즈/체인) 검증용");
                sb.AppendLine("        private string StateStr()");
                sb.AppendLine("        {");
                sb.AppendLine("            int ph = (int)Duel.Phase;");
                sb.AppendLine("            int cn = (Duel.CurrentChain == null) ? 0 : Duel.CurrentChain.Count;");
                {
                    var stateRet = "\" turn=\" + Duel.Turn.ToString() + \" phase=\" + ph.ToString() + \" my=\" + Duel.Player.ToString() + \" chainN=\" + cn.ToString()";
                    if (hasFirstRoute)
                        stateRet += " + \" routeFirst=\" + _routeSetFirst.ToString() + \" step=\" + _routeStep.ToString()";
                    if (emitsSecondRoutePre)
                        stateRet += " + \" routeSecond=\" + _routeSetSecond.ToString() + \" step2=\" + _routeStepSecond.ToString()";
                    sb.AppendLine("            return " + stateRet + ";");
                }
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private static void LogLine(string msg)");
                sb.AppendLine("        {");
                sb.AppendLine("            try { Console.WriteLine(msg); } catch { }");
                sb.AppendLine("            try { LogToFile(msg); } catch { }   // B-42: 파일 로그는 어떤 예외도 밖으로 내보내지 않는다");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // B-42: 트리밍된 BCL 에서 누락 메서드가 있으면 JIT 시점에 죽으므로, 검증된 API 만 쓰는 별도 메서드로 분리");
                sb.AppendLine("        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                sb.AppendLine("        private static void LogToFile(string msg)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (_logOff) return;");
                sb.AppendLine("            string path;");
                sb.AppendLine("            try { path = ResolveLogPath(); } catch { _logOff = true; return; }   // 경로 확정 중 API 누락도 여기서 차단");
                sb.AppendLine("            if (path == null) { _logOff = true; return; }");
                sb.AppendLine("            string dir = System.IO.Path.GetDirectoryName(path);");
                sb.AppendLine("            lock (_logLock)");
                sb.AppendLine("            {");
                sb.AppendLine("                try");
                sb.AppendLine("                {");
                sb.AppendLine("                bool win = Environment.OSVersion.Platform == PlatformID.Win32NT;");
                sb.AppendLine("                // 30MB 회전 — 열린 writer 를 닫고 보관/삭제한 뒤 다시 연다");
                sb.AppendLine("                if (_logWriter != null && _logWriter.BaseStream.Length > 31457280)");
                sb.AppendLine("                {");
                sb.AppendLine("                    try { _logWriter.Dispose(); } catch { }");
                sb.AppendLine("                    _logWriter = null;");
                sb.AppendLine("                    if (win) ArchiveLog(dir, path, DateTime.Now.ToString(\"yyyyMMdd-HHmmss\"));");
                sb.AppendLine("                    else { try { System.IO.File.Delete(path); } catch { } }");
                sb.AppendLine("                }");
                sb.AppendLine("                if (_logWriter == null)");
                sb.AppendLine("                {");
                sb.AppendLine("                    if (win) MaintainLogDaily(dir, path);");
                sb.AppendLine("                    _logWriter = new System.IO.StreamWriter(path, true);");
                sb.AppendLine("                    _logWriter.AutoFlush = true;");
                sb.AppendLine("                }");
                sb.AppendLine("                _logWriter.WriteLine(DateTime.Now.ToString(\"HH:mm:ss\") + \" \" + msg);");
                sb.AppendLine("                _logFail = 0;");
                sb.AppendLine("                }");
                sb.AppendLine("                catch { _logFail++; if (_logFail >= 3) { _logOff = true; try { if (_logWriter != null) { _logWriter.Dispose(); _logWriter = null; } } catch { } } }   // 3회 실패 → 이번 판은 파일 로그 끔");
                sb.AppendLine("            }");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // 2026-11-01: 로그 경로 확정(1회) — Windows 는 %LOCALAPPDATA%\\WindBotAIEditor\\duel-log.txt,");
                sb.AppendLine("        //   Android 는 ① <WindBot 폴더>\\duel-log.txt(폰 파일관리자에서 보임) ② 앱 전용 폴더 ③ 둘 다 실패하면 파일 로그 끔");
                sb.AppendLine("        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                sb.AppendLine("        private static string ResolveLogPath()");
                sb.AppendLine("        {");
                sb.AppendLine("            if (_logPath != null) return _logPath;");
                sb.AppendLine("            bool win = Environment.OSVersion.Platform == PlatformID.Win32NT;");
                sb.AppendLine("            string asmDir = null;");
                sb.AppendLine("            try { asmDir = System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location); } catch { }");
                sb.AppendLine("            string local = null;");
                sb.AppendLine("            try { local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } catch { }");
                sb.AppendLine("            string[] cands = new string[3];");
                sb.AppendLine("            int n = 0;");
                sb.AppendLine("            if (asmDir != null && asmDir.Length > 0)   // 2026-11-01: Windows 도 WindBot 폴더를 먼저 시도");
                sb.AppendLine("            {");
                sb.AppendLine("                string root = System.IO.Path.GetDirectoryName(asmDir);   // …/Executors → WindBot 폴더");
                sb.AppendLine("                if (root != null && root.Length > 0) cands[n++] = System.IO.Path.Combine(root, \"duel-log.txt\");");
                sb.AppendLine("            }");
                sb.AppendLine("            if (local != null && local.Length > 0)");
                sb.AppendLine("                cands[n++] = System.IO.Path.Combine(System.IO.Path.Combine(local, \"WindBotAIEditor\"), \"duel-log.txt\");");
                sb.AppendLine("            for (int i = 0; i < n; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                string p = cands[i];");
                sb.AppendLine("                if (p == null || p.Length == 0) continue;");
                sb.AppendLine("                try");
                sb.AppendLine("                {");
                sb.AppendLine("                    string d = System.IO.Path.GetDirectoryName(p);");
                sb.AppendLine("                    if (d != null && d.Length > 0 && !System.IO.Directory.Exists(d)) System.IO.Directory.CreateDirectory(d);");
                sb.AppendLine("                    using (System.IO.StreamWriter t = System.IO.File.AppendText(p)) { }   // 쓰기 가능 확인");
                sb.AppendLine("                    _logPath = p;");
                sb.AppendLine("                    try { Console.WriteLine(\"[AI-EDITOR] log path = \" + p); } catch { }");
                sb.AppendLine("                    return p;");
                sb.AppendLine("                }");
                sb.AppendLine("                catch { }");
                sb.AppendLine("            }");
                sb.AppendLine("            return null;");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // 2026-11-01: 로그 보관 — duel-log-<yyyyMMdd>[-HHmmss].txt 로 남긴다 (7일 보관)");
                sb.AppendLine("        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                sb.AppendLine("        private static void ArchiveLog(string dir, string path, string stamp)");
                sb.AppendLine("        {");
                sb.AppendLine("            try { System.IO.File.Copy(path, System.IO.Path.Combine(dir, \"duel-log-\" + stamp + \".txt\"), true); } catch { }");
                sb.AppendLine("            try { System.IO.File.Delete(path); } catch { }");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // 날짜가 바뀌었으면 '어제' 파일을 날짜 이름으로 보관하고, 7일 지난 보관본을 지운다");
                sb.AppendLine("        //   하루 1회만 실제 작업을 한다(_logMaintDay 캐시) — 로그 줄마다 디렉터리를 훑지 않는다");
                sb.AppendLine("        private static int _logMaintDay = -1;");
                sb.AppendLine("        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                sb.AppendLine("        private static void MaintainLogDaily(string dir, string path)");
                sb.AppendLine("        {");
                sb.AppendLine("            int today = DateTime.Now.Year * 400 + DateTime.Now.DayOfYear;");
                sb.AppendLine("            if (today == _logMaintDay) return;");
                sb.AppendLine("            _logMaintDay = today;");
                sb.AppendLine("            try");
                sb.AppendLine("            {");
                sb.AppendLine("                System.IO.FileInfo fi = new System.IO.FileInfo(path);");
                sb.AppendLine("                if (fi.Exists && fi.LastWriteTime.Date < DateTime.Now.Date)");
                sb.AppendLine("                    ArchiveLog(dir, path, fi.LastWriteTime.ToString(\"yyyyMMdd\"));");
                sb.AppendLine("            }");
                sb.AppendLine("            catch { }");
                sb.AppendLine("            PruneLogs(dir);");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // duel-log-<yyyyMMdd>*.txt 중 7일 지난 것 삭제 (파일명 비교 — DateTime 파싱 없음)");
                sb.AppendLine("        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                sb.AppendLine("        private static void PruneLogs(string dir)");
                sb.AppendLine("        {");
                sb.AppendLine("            try");
                sb.AppendLine("            {");
                sb.AppendLine("                string cutoff = DateTime.Now.AddDays(-7).ToString(\"yyyyMMdd\");");
                sb.AppendLine("                string[] files = System.IO.Directory.GetFiles(dir, \"duel-log-*.txt\");");
                sb.AppendLine("                for (int i = 0; i < files.Length; i++)");
                sb.AppendLine("                {");
                sb.AppendLine("                    string nm = System.IO.Path.GetFileName(files[i]);");
                sb.AppendLine("                    if (nm == null || nm.Length < 17) continue;");
                sb.AppendLine("                    if (string.CompareOrdinal(nm.Substring(9, 8), cutoff) < 0)");
                sb.AppendLine("                    {");
                sb.AppendLine("                        try { System.IO.File.Delete(files[i]); } catch { }");
                sb.AppendLine("                    }");
                sb.AppendLine("                }");
                sb.AppendLine("            }");
                sb.AppendLine("            catch { }");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // 2026-10-30: 양쪽 필드(몬스터존)의 무효 카드 수 — IsDisabled() 가 실엔진 status(0x1) 를 읽는지 진단");
                sb.AppendLine("        private int FieldDisabledCount()");
                sb.AppendLine("        {");
                sb.AppendLine("            int n = 0;");
                sb.AppendLine("            if (Bot != null && Bot.MonsterZone != null)");
                sb.AppendLine("                for (int i = 0; i < Bot.MonsterZone.Length; i++)");
                sb.AppendLine("                    if (Bot.MonsterZone[i] != null && Bot.MonsterZone[i].IsDisabled()) n++;");
                sb.AppendLine("            if (Enemy != null && Enemy.MonsterZone != null)");
                sb.AppendLine("                for (int i = 0; i < Enemy.MonsterZone.Length; i++)");
                sb.AppendLine("                    if (Enemy.MonsterZone[i] != null && Enemy.MonsterZone[i].IsDisabled()) n++;");
                sb.AppendLine("            return n;");
                sb.AppendLine("        }");
                sb.AppendLine();
                // 2026-11-02 (C-1): 어느 규칙이 매칭됐는지 1줄 — 진단 시간 단축
                // P1-9: 안정 ruleId 포함 + _logJsonl 이면 JSONL 한 줄
                sb.AppendLine("        // 2026-11-02: 규칙 매칭 로그 (rule = 그 콜백의 규칙 순번, 0 = 폴백) — P1-9: 안정 ruleId + JSONL");
                sb.AppendLine("        private static void LogHit(string ruleId, int rule, string pick, int whenCard)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (_logJsonl)");
                sb.AppendLine("            {");
                sb.AppendLine("                LogLine(\"{\\\"ts\\\":\\\"\" + DateTime.Now.ToString(\"yyyy-MM-ddTHH:mm:ss\") + \"\\\",\\\"type\\\":\\\"hit\\\",\\\"ruleId\\\":\\\"\" + JsonEsc(ruleId) + \"\\\",\\\"rule\\\":\" + rule.ToString() + \",\\\"pick\\\":\\\"\" + JsonEsc(pick) + \"\\\",\\\"whenCard\\\":\" + whenCard.ToString() + \"}\");");
                sb.AppendLine("                return;");
                sb.AppendLine("            }");
                sb.AppendLine("            LogLine(\"[AI-EDITOR] hit rule=\" + rule.ToString() + \" ruleId=\" + ruleId + \" pick=\" + pick + (whenCard > 0 ? \" whenCard=\" + whenCard.ToString() : \"\"));");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // B-27: SelectCard 결과 로그 (누가/몇 장/힌트/무엇을 골랐는지)");
                sb.AppendLine("        private void LogSelectCard(IList<ClientCard> cards, int min, int max, long hint, IList<ClientCard> picked)");
                sb.AppendLine("        {");
                sb.AppendLine("            string ids = \"\";");
                sb.AppendLine("            if (picked != null)");
                sb.AppendLine("            {");
                sb.AppendLine("                for (int i = 0; i < picked.Count; i++)");
                sb.AppendLine("                {");
                sb.AppendLine("                    if (i > 0) ids += \",\";");
                sb.AppendLine("                    ids += (picked[i] == null ? \"null\" : picked[i].Id.ToString());");
                sb.AppendLine("                }");
                sb.AppendLine("            }");
                // 2026-11-02 (C-2): 후보 목록을 로그에 남긴다 — "n=2 중 뭐가 있었나"를 바로 확인
                sb.AppendLine("            string cids = \"\";");
                sb.AppendLine("            if (cards != null)");
                sb.AppendLine("                for (int ci2 = 0; ci2 < cards.Count && ci2 < 10; ci2++)");
                sb.AppendLine("                {");
                sb.AppendLine("                    if (ci2 > 0) cids += \",\";");
                sb.AppendLine("                    cids += (cards[ci2] == null ? \"null\" : cards[ci2].Id.ToString());");
                sb.AppendLine("                }");
                sb.AppendLine("            int disN = 0;   // 2026-10-30: 후보 중 효과 무효 카드 수");
                sb.AppendLine("            if (cards != null)");
                sb.AppendLine("                for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("                    if (cards[i] != null && cards[i].IsDisabled()) disN++;");
                sb.AppendLine("            int fdis = FieldDisabledCount();   // 양쪽 필드(몬스터존)의 무효 카드 수 — API 진단용");
            sb.AppendLine("            string chainStr = \"\";   // B-34: 현재 체인 링크 카드들 (앞=link1)");
            sb.AppendLine("            if (Duel.CurrentChain != null)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < Duel.CurrentChain.Count; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard lc = Duel.CurrentChain[i];");
            sb.AppendLine("                    if (lc == null) continue;");
            sb.AppendLine("                    if (chainStr.Length > 0) chainStr += \",\";");
            sb.AppendLine("                    chainStr += lc.Id.ToString();");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            if (_logJsonl)   // P1-9: 후보별 disabled/resistant/faceup 상태 포함 JSONL");
            sb.AppendLine("            {");
            sb.AppendLine("                string cand = \"\";");
            sb.AppendLine("                if (cards != null)");
            sb.AppendLine("                {");
            sb.AppendLine("                    for (int ci3 = 0; ci3 < cards.Count; ci3++)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        ClientCard c3 = cards[ci3];");
            sb.AppendLine("                        if (c3 == null) continue;");
            sb.AppendLine("                        bool cdis = c3.IsDisabled();");
            sb.AppendLine("                        bool cres = (c3.Data != null && (c3.Data.Type & 0x1) != 0) ? (c3.IsMonsterInvincible() || c3.IsShouldNotBeTarget() || c3.IsShouldNotBeMonsterTarget()) : (c3.Data != null && (c3.Data.Type & 0x6) != 0 && c3.IsShouldNotBeSpellTrapTarget());");
            sb.AppendLine("                        bool cface = c3.IsFaceup();");
            sb.AppendLine("                        if (cand.Length > 0) cand += \",\";");
            sb.AppendLine("                        cand += \"{\\\"id\\\":\" + c3.Id.ToString() + \",\\\"disabled\\\":\" + (cdis ? \"true\" : \"false\") + \",\\\"resistant\\\":\" + (cres ? \"true\" : \"false\") + \",\\\"faceup\\\":\" + (cface ? \"true\" : \"false\") + \"}\";");
            sb.AppendLine("                    }");
            sb.AppendLine("                }");
            sb.AppendLine("                LogLine(\"{\\\"ts\\\":\\\"\" + DateTime.Now.ToString(\"yyyy-MM-ddTHH:mm:ss\") + \"\\\",\\\"type\\\":\\\"select\\\",\\\"card\\\":\\\"\" + (Card != null ? Card.Id.ToString() : \"-\") + \"\\\",\\\"min\\\":\" + min.ToString() + \",\\\"max\\\":\" + max.ToString() + \",\\\"hint\\\":\" + hint.ToString() + \",\\\"n\\\":\" + (cards != null ? cards.Count : 0) + \",\\\"cards\\\":[\" + cids + \"],\\\"candidates\\\":[\" + cand + \"],\\\"dis\\\":\" + disN.ToString() + \",\\\"fdis\\\":\" + fdis.ToString() + \",\\\"chain\\\":[\" + chainStr + \"],\\\"picked\\\":[\" + ids + \"],\\\"state\\\":\\\"\" + JsonEsc(StateStr()) + \"\\\"}\");");
            sb.AppendLine("                return;");
            sb.AppendLine("            }");
            sb.AppendLine("            LogLine(\"[AI-EDITOR] select card=\" + (Card != null ? Card.Id.ToString() : \"-\")");
            sb.AppendLine("                + \" min=\" + min.ToString() + \" max=\" + max.ToString() + \" hint=\" + hint.ToString() + \" n=\" + (cards != null ? cards.Count : 0) + \" cards=[\" + cids + \"] dis=\" + disN.ToString() + \" fdis=\" + fdis.ToString()");
            sb.AppendLine("                + \" chain=[\" + chainStr + \"]\"   // B-34: 체인 목록");
            sb.AppendLine("                + \" -> \" + ids + StateStr());   // 2026-10-30: 상태(턴/페이즈/체인)");
                sb.AppendLine("        }");

                // 2026-11-01: 파괴 시도 결과 추적 — '파괴가 안 통한 카드'를 파괴 내성 후보로 남긴다
                sb.AppendLine();
                sb.AppendLine("        // 2026-11-01: 파괴 시도 추적 — 고른 카드가 체인 종료 후에도 필드에 있으면 '파괴 실패'로 기록");
                sb.AppendLine("        //   앱이 duel-log 를 읽어 [파괴 내성 카드] 후보로 보여준다(자동 등록은 하지 않는다).");
                sb.AppendLine("        private int _dTryId;");
                sb.AppendLine("        private int _dTrySeq = -1;");
                sb.AppendLine("        private string _dTryName = \"\";");
                sb.AppendLine();
                sb.AppendLine("        private void RememberDestroy(ClientCard c)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (c == null) { _dTryId = 0; return; }");
                sb.AppendLine("            _dTryId = c.Id;");
                sb.AppendLine("            _dTrySeq = c.Sequence;");
                sb.AppendLine("            try { _dTryName = c.Name == null ? \"\" : c.Name; } catch { _dTryName = \"\"; }");
                sb.AppendLine("            LogLine(\"[AI-EDITOR] destruct-try card=\" + _dTryId.ToString() + \" seq=\" + _dTrySeq.ToString() + \" name=\" + _dTryName + StateStr());");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private static bool CardOnFieldNow(ClientField f, int id, int seq)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (f == null) return false;");
                sb.AppendLine("            if (f.MonsterZone != null)");
                sb.AppendLine("                for (int i = 0; i < f.MonsterZone.Length; i++)");
                sb.AppendLine("                    if (f.MonsterZone[i] != null && f.MonsterZone[i].Id == id && f.MonsterZone[i].Sequence == seq) return true;");
                sb.AppendLine("            if (f.SpellZone != null)");
                sb.AppendLine("                for (int i = 0; i < f.SpellZone.Length; i++)");
                sb.AppendLine("                    if (f.SpellZone[i] != null && f.SpellZone[i].Id == id && f.SpellZone[i].Sequence == seq) return true;");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private void CheckDestroyResult()");
                sb.AppendLine("        {");
                sb.AppendLine("            if (_dTryId <= 0) return;");
                sb.AppendLine("            bool still = CardOnFieldNow(Enemy, _dTryId, _dTrySeq) || CardOnFieldNow(Bot, _dTryId, _dTrySeq);");
                sb.AppendLine("            if (still) LogLine(\"[AI-EDITOR] destruct-fail card=\" + _dTryId.ToString() + \" seq=\" + _dTrySeq.ToString() + \" name=\" + _dTryName + \"  → 파괴 내성 후보\");");
                sb.AppendLine("            _dTryId = 0;");
                sb.AppendLine("            _dTrySeq = -1;");
                sb.AppendLine("            _dTryName = \"\";");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // 체인 종료 시점에 '그 카드가 아직 필드에 있나'를 확인한다");
                sb.AppendLine("        public override void OnChainEnd()");
                sb.AppendLine("        {");
                sb.AppendLine("            CheckDestroyResult();");
                sb.AppendLine("            CheckNoopBelt();   // R15c: 헛발동 자동 학습 안전벨트 판정(대상 카드 없으면 즉시 반환)");
                sb.AppendLine("            base.OnChainEnd();");
                sb.AppendLine("        }");
                // ---- R15c 엔진 영구 업그레이드 ③ ④: 자동 내성 테이블 + 런타임 안전벨트 헬퍼 ----
                EmitEngineAutoImmunity(sb);
                EmitNoopBeltHelpers(sb, p);
                sb.AppendLine();
            }

            if (!string.IsNullOrWhiteSpace(p.DialogFile))
                EmitDialogs(sb, p.DialogFile, cls);

            // ---- 존 지정 (소환 존 / 마함 열 회피) ----
            var zoneActions = actions.Where(a => a.Card > 0 && (a.SummonZone == "main" || a.SummonZone == "extra")).ToList();
            bool hasTokenPlace = !string.IsNullOrWhiteSpace(p.TokenPlaceOrder) || p.TokenAvoidLinkedZones;
            // R17: rawMembers 에 TryCustomSelectPlace(...) 선언/호출이 있을 때만 OnSelectPlace 최상단 커스텀 훅을 방출한다
            //      (TryCustomSelectCard 와 동일 패턴 — 미사용 프로필은 생성 코드 변화 0)
            bool hasCustomSelectPlace = !string.IsNullOrEmpty(p.RawMembers)
                && Regex.IsMatch(p.RawMembers, @"\bTryCustomSelectPlace\s*\(");
            if (!p.CompatBase && (zoneActions.Count > 0 || avoidColumnCard > 0 || placeRules.Count > 0 || p.LinkPlaceAware || hasTokenPlace || hasCustomSelectPlace))   // N-5 / B-70 / R11 토큰 배치: CompatBase 면 원본이 담당
            {
                sb.AppendLine();
                if (avoidColumnCard > 0)
                {
                    sb.AppendLine("        private int _avoidColumn = -1;   // 이번 턴 무효 열 — **내 쪽 인덱스** (세트에서 발동된 " + avoidColumnCard + ")");
                    sb.AppendLine("        private int _avoidTurn = -1;");
                    sb.AppendLine();
                    // B-47: 코어는 상대 마함존을 좌우 반전(4-seq)으로 취급한다 → 같은 '세로열'을 내 인덱스로 환산
                    sb.AppendLine("        // B-47: 상대 필드는 좌우가 뒤집혀 보인다 → 같은 세로열 = 4 - seq (상대 카드일 때)");
                    sb.AppendLine("        private static int AvoidColumnOf(ClientCard c)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (c == null) return -1;");
                    sb.AppendLine("            int col = c.Sequence;");
                    sb.AppendLine("            if (col < 0 || col > 4) return -1;");
                    sb.AppendLine("            if (c.Controller != 0) col = 4 - col;");
                    sb.AppendLine("            return col;");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                }
                sb.AppendLine("        // ---- 존 지정 (소환 존 / 마함 열 회피) ----");
                sb.AppendLine("        public override int OnSelectPlace(" + (ctx.IsIceygo ? "int" : "long") + " cardId, int player, CardLocation location, int available)");
                sb.AppendLine("        {");
                if (!p.CompatBase && placeRules.Count > 0)
                {
                    sb.AppendLine("            int ruleZone = SelectZoneByRule(cardId, player, location, available);");
                    sb.AppendLine("            if (ruleZone >= 0) return ruleZone;   // ② 선택 규칙(조건 포함)이 먼저");
                }
                // R17: rawMembers TryCustomSelectPlace 훅 (placeRules 직후 · avoidColumnCard 직전).
                //   legacy OnSelectPlace 는 cardId 가 long 이므로 rawMembers 시그니처(int cardId)에 맞춰 (int) 캐스팅.
                //   반환 0 또는 available 에 없는 비트면 무시하고 기존 로직으로 폴백한다.
                if (hasCustomSelectPlace)
                {
                    sb.AppendLine("            // R17: rawMembers TryCustomSelectPlace 훅 — 0/미허용 비트면 기존 로직 폴백");
                    sb.AppendLine("            int _customPlace = TryCustomSelectPlace((int)cardId, player, location, available);");
                    sb.AppendLine("            if (_customPlace != 0 && (_customPlace & available) != 0) return _customPlace;");
                }
                // R11: 토큰 3129528(수면의 희생양) 외곽 배치 + 링크 존 회피 (TokenPlaceOrder / TokenAvoidLinkedZones 설정 시에만 방출)
                if (hasTokenPlace)
                {
                    var tokenOrder = ParseTokenPlaceOrder(p.TokenPlaceOrder);
                    sb.AppendLine("            if (player == 0 && location == CardLocation.MonsterZone && " + IdEqOr("cardId", 3129528) + ")");
                    sb.AppendLine("            {");
                    sb.AppendLine("                int tokenPool = available;");
                    if (p.TokenAvoidLinkedZones)
                    {
                        sb.AppendLine("                int tokenLinked = 0;");
                        sb.AppendLine("                if (Bot.MonsterZone != null)");
                        sb.AppendLine("                    for (int i = 0; i < Bot.MonsterZone.Length; i++)");
                        sb.AppendLine("                    {");
                        sb.AppendLine("                        ClientCard tm = Bot.MonsterZone[i];");
                        sb.AppendLine("                        if (tm != null && !tm.IsFacedown() && (tm.Type & 0x4000000) != 0) tokenLinked |= tm.GetLinkedZones();");
                        sb.AppendLine("                    }");
                        sb.AppendLine("                if (Enemy.MonsterZone != null)");
                        sb.AppendLine("                    for (int i = 0; i < Enemy.MonsterZone.Length; i++)");
                        sb.AppendLine("                    {");
                        sb.AppendLine("                        ClientCard tm = Enemy.MonsterZone[i];");
                        sb.AppendLine("                        if (tm != null && !tm.IsFacedown() && (tm.Type & 0x4000000) != 0) tokenLinked |= MirrorEnemyLinkedZones(tm.GetLinkedZones());");
                        sb.AppendLine("                    }");
                        sb.AppendLine("                if ((available & ~tokenLinked) != 0) tokenPool = available & ~tokenLinked;   // R11: 링크 존 회피, 전부 막히면 원본 폴백");
                    }
                    sb.AppendLine("                int[] tokenOrder = new int[] { " + string.Join(", ", tokenOrder.Select(z => "Zones.z" + z).ToArray()) + " };");
                    sb.AppendLine("                for (int i = 0; i < tokenOrder.Length; i++)");
                    sb.AppendLine("                    if ((tokenPool & tokenOrder[i]) != 0) return tokenOrder[i];");
                    sb.AppendLine("            }");
                }
                if (zoneActions.Count > 0)
                {
                    var defZone = zoneActions[0].SummonZone;
                    sb.AppendLine("            if (player == 0 && location == CardLocation.MonsterZone)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                int want = 0;");
                    foreach (var a in zoneActions)
                        sb.AppendLine("                if (" + IdEqOr("cardId", a.Card) + ") want = " +
                                      (a.SummonZone == "extra" ? "Zones.ExtraMonsterZones" : "Zones.MainMonsterZones") + ";");
                    sb.AppendLine("                if (want == 0) want = " +
                                  (defZone == "extra" ? "Zones.ExtraMonsterZones" : "Zones.MainMonsterZones") + ";  // 기본값");
                    sb.AppendLine("                int z = PreferZone(available & want);");
                    sb.AppendLine("                if (z != 0) return z;");
                    sb.AppendLine("            }");
                }
                if (avoidColumnCard > 0)
                {
                    sb.AppendLine("            if (player == 0 && location == CardLocation.SpellZone)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                // " + avoidColumnCard + " 가 있는 열을 피한다. 그 카드를 놓을 때는 내 다른 마함이 있는 열도 피한다.");
                    sb.AppendLine("                int bad = 0;");
                    sb.AppendLine("                bool placing = " + IdEqOr("cardId", avoidColumnCard) + ";");
                    sb.AppendLine("                if (Bot.SpellZone != null)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    for (int i = 0; i < Bot.SpellZone.Length && i < 5; i++)");
                    sb.AppendLine("                    {");
                    sb.AppendLine("                        ClientCard c = Bot.SpellZone[i];");
                    sb.AppendLine("                        if (c == null) continue;");
                    sb.AppendLine("                        if (" + IsCodeOr("c", avoidColumnCard) + " || placing) bad |= (1 << i);");
                    sb.AppendLine("                    }");
                    sb.AppendLine("                }");
                    sb.AppendLine("                if (_avoidTurn == Duel.Turn && _avoidColumn >= 0 && _avoidColumn < 5) bad |= (1 << _avoidColumn);");
                    sb.AppendLine("                if (bad != 0)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    int avail = available & Zones.SpellZones;");
                    sb.AppendLine("                    for (int i = 0; i < 5; i++)");
                    sb.AppendLine("                    {");
                    sb.AppendLine("                        int bit = 1 << i;");
                    sb.AppendLine("                        if ((avail & bit) != 0 && (bad & bit) == 0) return bit;");
                    sb.AppendLine("                    }");
                    sb.AppendLine("                }");
                    sb.AppendLine("            }");
                }
                // N-5: 링크 마커 기반 존 점수 (상대 링크 존 회피 → 내 링크 존 선호)
                if (p.LinkPlaceAware)
                {
                    sb.AppendLine("            if (player == 0 && location == CardLocation.MonsterZone)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                // N-5: 상대 링크가 걸린 존은 -2, 내 링크 존은 +1 (GetLinkedZones 는 WindBot 이 계산)");
                    sb.AppendLine("                int enemyLinked = 0;");
                    sb.AppendLine("                if (Enemy.MonsterZone != null)");
                    sb.AppendLine("                    for (int i = 0; i < Enemy.MonsterZone.Length; i++)");
                    sb.AppendLine("                    {");
                    sb.AppendLine("                        ClientCard e = Enemy.MonsterZone[i];");
                    sb.AppendLine("                        if (e != null && (e.Type & 0x4000000) != 0) enemyLinked |= MirrorEnemyLinkedZones(e.GetLinkedZones());");
                    sb.AppendLine("                    }");
                    sb.AppendLine("                int ourLinked = 0;");
                    sb.AppendLine("                if (Bot.MonsterZone != null)");
                    sb.AppendLine("                    for (int i = 0; i < Bot.MonsterZone.Length; i++)");
                    sb.AppendLine("                    {");
                    sb.AppendLine("                        ClientCard m = Bot.MonsterZone[i];");
                    sb.AppendLine("                        if (m != null && (m.Type & 0x4000000) != 0) ourLinked |= m.GetLinkedZones();");
                    sb.AppendLine("                    }");
                    sb.AppendLine("                int bestBit = 0;");
                    sb.AppendLine("                int bestScore = -99;");
                    sb.AppendLine("                for (int i = 0; i < 7; i++)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    int bit = 1 << i;");
                    sb.AppendLine("                    if ((available & bit) == 0) continue;");
                    sb.AppendLine("                    int score = 0;");
                    sb.AppendLine("                    if ((enemyLinked & bit) != 0) score -= 2;");
                    sb.AppendLine("                    if ((ourLinked & bit) != 0) score += 1;");
                    sb.AppendLine("                    if (score > bestScore) { bestScore = score; bestBit = bit; }");
                    sb.AppendLine("                }");
                    sb.AppendLine("                if (bestBit != 0) return bestBit;");
                    sb.AppendLine("            }");
                }
                sb.AppendLine("            return base.OnSelectPlace(cardId, player, location, available);");
                sb.AppendLine("        }");
                // R11: 적 링크 마스크 미러 — ClientCard.GetLinkedZones() 는 저비트 0..6 이 그 카드 컨트롤러 시점
                // (적 카드면 내 시점과 좌우 반대: z0↔z4, z1↔z3, z2↔z2, z5↔z6), 고비트 16..22 는 이미 상대(내) 시점.
                if (p.LinkPlaceAware || (hasTokenPlace && p.TokenAvoidLinkedZones))
                {
                    sb.AppendLine();
                    sb.AppendLine("        // R11: 적 링크 마스크를 내 시점으로 변환 (저비트 미러 + 고비트는 이미 내 시점)");
                    sb.AppendLine("        private static int MirrorEnemyLinkedZones(int mask)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            int low = mask & 0x7F;");
                    sb.AppendLine("            int mirrored = ((low & 1) << 4) | ((low & 2) << 2) | (low & 4) | ((low & 8) >> 2) | ((low & 16) >> 4) | ((low & 32) << 1) | ((low & 64) >> 1);");
                    sb.AppendLine("            return mirrored | ((mask >> 16) & 0x7F);");
                    sb.AppendLine("        }");
                }
                if (zoneActions.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("        private static int PreferZone(int available)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if ((available & Zones.z2) != 0) return Zones.z2;");
                    sb.AppendLine("            if ((available & Zones.z1) != 0) return Zones.z1;");
                    sb.AppendLine("            if ((available & Zones.z3) != 0) return Zones.z3;");
                    sb.AppendLine("            if ((available & Zones.z0) != 0) return Zones.z0;");
                    sb.AppendLine("            if ((available & Zones.z4) != 0) return Zones.z4;");
                    sb.AppendLine("            if ((available & Zones.z6) != 0) return Zones.z6;");
                    sb.AppendLine("            if ((available & Zones.z5) != 0) return Zones.z5;");
                    sb.AppendLine("            return 0;");
                    sb.AppendLine("        }");
                }
            }
            // ---- 소환 시 표시형식 (공격/수비) ----
            var posActions = actions.Where(a => a.Card > 0 && (a.SummonPosition == "attack" || a.SummonPosition == "defense")).ToList();
            // B-40: 토큰은 수비 표시로 — 규칙 유무와 무관하게 이 오버라이드는 항상 생성한다
            // B-70: CompatBase 면 원본 실행기가 OnSelectPosition 을 직접 갖고 있으므로 생성하지 않는다
            if (!p.CompatBase)
            {
                sb.AppendLine();
                sb.AppendLine("        // B-40: 필드의 토큰 판정 (Data.Type 0x4000)");
                sb.AppendLine("        private bool IsTokenOnField(int cardId)");
                sb.AppendLine("        {");
                sb.AppendLine("            foreach (var c in Bot.MonsterZone)");
                sb.AppendLine("                if (c != null && c.Id == cardId && (c.Type & 0x4000) != 0) return true;");
                sb.AppendLine("            foreach (var c in Enemy.MonsterZone)");
                sb.AppendLine("                if (c != null && c.Id == cardId && (c.Type & 0x4000) != 0) return true;");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // ---- 소환 시 표시형식 (공격/수비) ----");
                sb.AppendLine("        public override CardPosition OnSelectPosition(int cardId, IList<CardPosition> positions)");
                sb.AppendLine("        {");
                sb.AppendLine("            // B-40: 토큰은 항상 수비 (공격으로 세울 이유가 없다)");
                sb.AppendLine("            if (IsTokenOnField(cardId) && positions != null)");
                sb.AppendLine("            {");
                sb.AppendLine("                if (positions.Contains(CardPosition.FaceUpDefence)) return CardPosition.FaceUpDefence;");
                sb.AppendLine("                if (positions.Contains(CardPosition.FaceDownDefence)) return CardPosition.FaceDownDefence;");
                sb.AppendLine("            }");
                if (positionRules.Count > 0)
                {
                    sb.AppendLine("            int rulePos = SelectPositionByRule(cardId, positions);");
                    sb.AppendLine("            if (rulePos >= 0) return (CardPosition)rulePos;   // ② 선택 규칙(조건 포함)이 먼저");
                }
                sb.AppendLine("            int want = 0;   // 1=공격 2=수비");
                foreach (var a in posActions)
                {
                    if (a.SummonPosition == "any") continue;   // B-31: 자동 = 전역 기본값
                    sb.AppendLine("            if (" + IdEqOr("cardId", a.Card) + ") want = " + (a.SummonPosition == "attack" ? "1" : "2") + ";");
                }
                // B-31: 기본 표시형식 — 프로필 설정(기본 attack)
                var globalPos = string.IsNullOrWhiteSpace(p.DefaultSummonPosition) ? "attack" : p.DefaultSummonPosition;
                var fallbackPos = (globalPos == "defense") ? "2" : "1";
                sb.AppendLine("            if (want == 0) want = " + fallbackPos + ";  // 기본값(B-31)");
                sb.AppendLine("            if (want == 1 && positions != null && positions.Contains(CardPosition.FaceUpAttack)) return CardPosition.FaceUpAttack;");
                sb.AppendLine("            if (want == 2 && positions != null)");
                sb.AppendLine("            {");
                sb.AppendLine("                if (positions.Contains(CardPosition.FaceUpDefence)) return CardPosition.FaceUpDefence;");
                sb.AppendLine("                if (positions.Contains(CardPosition.FaceDownDefence)) return CardPosition.FaceDownDefence;");
                sb.AppendLine("            }");
                sb.AppendLine("            // B-31: 요청한 표시형식이 불가하면 가능한 것 중 하나(세트는 뒷면 수비)");
                sb.AppendLine("            if (positions != null)");
                sb.AppendLine("            {");
                sb.AppendLine("                if (positions.Contains(CardPosition.FaceUpDefence)) return CardPosition.FaceUpDefence;");
                sb.AppendLine("                if (positions.Contains(CardPosition.FaceDownDefence)) return CardPosition.FaceDownDefence;");
                sb.AppendLine("                if (positions.Contains(CardPosition.FaceUpAttack)) return CardPosition.FaceUpAttack;");
                sb.AppendLine("                if (positions.Contains(CardPosition.FaceDownAttack)) return CardPosition.FaceDownAttack;");
                sb.AppendLine("            }");
                sb.AppendLine("            return base.OnSelectPosition(cardId, positions);");
                sb.AppendLine("        }");
            }
            // ---- 상태 필드 / OnChaining / OnNewTurn ----
            bool emitsSecondRoute = hasSecondRoute || secondUsesFirst;
            if (opps.Count > 0 || hasAnyRoute || avoidColumnCard > 0 || needEffectUsed || needActivatedThisTurn || needOptTracking || needNoopBelt || needSmartRepos)
            {
                sb.AppendLine();
                foreach (var o in opps)
                    sb.AppendLine("        private bool _oppUsed_" + o.Card + ";");
                if (hasFirstRoute)
                {
                    sb.AppendLine("        private int _routeSetFirst = -1;   // 선공: -1 미선택 / 0..N-1 선택된 루트 / -2 없음(전개 안 함)");
                    sb.AppendLine("        private int _routeStep = 0;        // 선택된 루트 안의 단계 커서 (-1 = 이번 턴 전개 종료)");
                }
                if (emitsSecondRoute)
                {
                    sb.AppendLine("        private int _routeSetSecond = -1;  // 후공: -1 미선택 / 0..N-1 / -2 없음(전개 안 함)");
                    sb.AppendLine("        private int _routeStepSecond = 0;  // 후공 단계 커서 (-1 = 이번 턴 전개 종료)");
            }
            // 2026-11-02 (⑤ 루트 목표): 재선택 제외 인덱스 / 턴당 1회 재선택
            if (hasFirstRoute) sb.AppendLine("        private int _routeSkipFirst = -1;");
            if (emitsSecondRoute) sb.AppendLine("        private int _routeSkipSecond = -1;");
            sb.AppendLine("        private bool _routeReselectTried;    // 턴당 1회만 재선택");
            {
                }
                if (needEffectUsed)
                {
                    sb.AppendLine("        // 2026-11-01: 이번 턴 효과를 발동한 **상대 몬스터** (카드ID|존) — 이미 효과를 쓴 몬스터에 뵐러/포영을 쓰지 않게 한다");
                    sb.AppendLine("        private readonly List<long> _usedEffectKeys = new List<long>();");
                }
                if (hasAnyRoute || needActivatedThisTurn)
                {
                    sb.AppendLine("        // 2026-11-02 (E): 이번 턴 **내가 발동한** 카드 ID — 묘지 발동(도굴꾼 등)은 '이번 턴 미발동'일 때만 후보로 본다");
                    sb.AppendLine("        private readonly List<int> _usedActivated = new List<int>();");
                    sb.AppendLine();
                    sb.AppendLine("        private void MarkMyActivated(ClientCard c)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (c == null) return;");
                    sb.AppendLine("            if (!_usedActivated.Contains(c.Id)) _usedActivated.Add(c.Id);");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                    sb.AppendLine("        private bool IsActivatedThisTurn(int code)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            for (int i = 0; i < _usedActivated.Count; i++) if (_usedActivated[i] == code) return true;");
                    sb.AppendLine("            return false;");
                    sb.AppendLine("        }");
                }
                if (needOptTracking)
                {
                    // P1-6: 내 효과 1턴 1회(OPT) 추적.
                    //   ExecutorBase 41.0.2 에는 OnChainSolved/OnChainNegated 가상 메서드가 없어
                    //   OnChaining(발동 기록) + OnNewTurn(초기화)으로 추적하고, 같은 이름의 훅 메서드도 열어 둔다.
                    sb.AppendLine("        // P1-6: 내 효과 OPT 추적 — OncePerTurnKey / myEffectActivatedThisTurn");
                    sb.AppendLine("        private readonly List<string> _optUsedKeys = new List<string>();");
                    sb.AppendLine("        private readonly List<int> _optUsedCards = new List<int>();");
                    sb.AppendLine("        private void MarkOptUsed(string key)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (key == null || key.Length == 0) return;");
                    sb.AppendLine("            if (!_optUsedKeys.Contains(key)) _optUsedKeys.Add(key);");
                    sb.AppendLine("        }");
                    sb.AppendLine("        private bool IsOptUsed(string key)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (key == null || key.Length == 0) return false;");
                    sb.AppendLine("            return _optUsedKeys.Contains(key);");
                    sb.AppendLine("        }");
                    sb.AppendLine("        private void MarkOptCard(int code)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (code <= 0) return;");
                    sb.AppendLine("            if (!_optUsedCards.Contains(code)) _optUsedCards.Add(code);");
                    sb.AppendLine("        }");
                    sb.AppendLine("        private bool IsOptCardUsed(int code)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            return _optUsedCards.Contains(code);");
                    sb.AppendLine("        }");
                    sb.AppendLine("        // OnChainSolved/OnChainNegated 기반 확정·롤백 훅 (구베이스에서는 OnChaining 기록 + OnNewTurn 초기화로 동작)");
                    sb.AppendLine("        public void OnChainSolved(int chainIndex) { OnChainSolvedOpt(chainIndex); }");
                    sb.AppendLine("        public void OnChainNegated(int chainIndex) { OnChainNegatedOpt(chainIndex); }");
                    sb.AppendLine("        private void OnChainSolvedOpt(int chainIndex) { }");
                    sb.AppendLine("        private void OnChainNegatedOpt(int chainIndex) { }");
                }
                sb.AppendLine();

            // ---- B-36: 이길 수 있는 상대가 없으면 공격하지 않는다 ----
            if (p.AttackOnlyWinnable)
            {
                sb.AppendLine();
                sb.AppendLine("        // B-36: 모든 상대를 비교해 이길 수 있는 대상이 없으면 배틀 페이즈를 종료한다");
                sb.AppendLine("        public override BattlePhaseAction OnBattle(IList<ClientCard> attackers, IList<ClientCard> defenders)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (attackers == null || attackers.Count == 0) return base.OnBattle(attackers, defenders);");
                sb.AppendLine("            if (defenders == null || defenders.Count == 0) return base.OnBattle(attackers, defenders);   // 직접 공격은 기본 로직");
                sb.AppendLine("            ClientCard target = null;");
                sb.AppendLine("            int bestValue = -1;");
                sb.AppendLine("            for (int j = 0; j < defenders.Count; j++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard d = defenders[j];");
                sb.AppendLine("                if (d == null) continue;");
                sb.AppendLine("                int defPower = d.IsDefense() ? d.Defense : d.Attack;");
                sb.AppendLine("                bool canBeat = false;");
                sb.AppendLine("                for (int i = 0; i < attackers.Count; i++)");
                sb.AppendLine("                {");
                sb.AppendLine("                    ClientCard a = attackers[i];");
                sb.AppendLine("                    if (a != null && a.Attack > defPower) { canBeat = true; break; }");
                sb.AppendLine("                }");
                sb.AppendLine("                if (!canBeat) continue;   // 이 조합은 못 이김");
                sb.AppendLine("                if (d.Attack > bestValue) { bestValue = d.Attack; target = d; }   // 가장 위협적인 상대");
                sb.AppendLine("            }");
                sb.AppendLine("            if (target != null)");
                sb.AppendLine("            {");
                sb.AppendLine("                int need = target.IsDefense() ? target.Defense : target.Attack;");
                sb.AppendLine("                ClientCard chosen = null;   // 그를 이길 수 있는 가장 약한 내 몬스터");
                sb.AppendLine("                for (int i = 0; i < attackers.Count; i++)");
                sb.AppendLine("                {");
                sb.AppendLine("                    ClientCard a = attackers[i];");
                sb.AppendLine("                    if (a == null || a.Attack <= need) continue;");
                sb.AppendLine("                    if (chosen == null || a.Attack < chosen.Attack) chosen = a;");
                sb.AppendLine("                }");
                sb.AppendLine("                if (chosen != null) return AI.Attack(chosen, target);");
                sb.AppendLine("            }");
                sb.AppendLine("            // 이길 수 있는 상대가 하나도 없다 → 공격하지 않는다");
                if (ctx.IsIceygo)
                    sb.AppendLine("            if (_CanMainPhaseTwo()) return new BattlePhaseAction(BattlePhaseAction.BattleAction.ToMainPhaseTwo);");
                else
                    sb.AppendLine("            if (Battle != null && Battle.CanMainPhaseTwo) return new BattlePhaseAction(BattlePhaseAction.BattleAction.ToMainPhaseTwo);");
                sb.AppendLine("            return new BattlePhaseAction(BattlePhaseAction.BattleAction.ToEndPhase);");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
                if (opps.Count > 0 || avoidColumnCard > 0 || needEffectUsed || hasAnyRoute || needActivatedThisTurn || needOptTracking || needNoopBelt)
                {
                    sb.AppendLine("        public override void OnChaining(int player, ClientCard card)");
                    sb.AppendLine("        {");
                    foreach (var o in opps)
                        sb.AppendLine("            if (player != 0 && card != null && " + IsCodeOr("card", o.Card) + ") _oppUsed_" + o.Card + " = true;");
                    if (avoidColumnCard > 0)
                    {
                        // OnChaining 은 양쪽 발동에서 호출된다(player 0=나 / 1=상대).
                        // 세트에서 발동한 회피 카드는 그 열의 다른 마함을 이 턴 무효로 만든다.
                        // 발동 시점의 position 은 코어가 이미 앞면(0x5)으로 보고하므로(리플레이 41,747건 실측:
                        // 뒷면 0건) 위치가 아니라 "SpellZone 에서 발동" 으로 판정한다.
                        sb.AppendLine("            // " + avoidColumnCard + " 가 마함존에서 발동하면(=세트에서 발동) 그 열의 다른 마함이 이 턴 무효 → 열을 기억");
                        sb.AppendLine("            if (card != null && " + IsCodeOr("card", avoidColumnCard) + " && card.Location == CardLocation.SpellZone)");
                        sb.AppendLine("            {");
                        sb.AppendLine("                int avoidCol = AvoidColumnOf(card);");
                        sb.AppendLine("                if (avoidCol >= 0) { _avoidColumn = avoidCol; _avoidTurn = Duel.Turn; }");
                        if (p.DebugEffectLog)
                            sb.AppendLine("                LogLine(\"[AI-EDITOR] avoid-column col=\" + _avoidColumn.ToString() + \" who=\" + player.ToString() + \" turn=\" + _avoidTurn.ToString());");   // B-47: 파일 로그
                        sb.AppendLine("            }");
                    }
                    if (needEffectUsed)
                    {
                        sb.AppendLine("            // 상대 **몬스터가 필드에서** 효과를 발동하면 기억한다(패/묘지 발동은 대상이 될 수 없으므로 제외)");
                        sb.AppendLine("            if (card != null && card.Controller != 0 && card.Location == CardLocation.MonsterZone) MarkEffectUsed(card);");
                    }
                    if (hasAnyRoute || needActivatedThisTurn)
                    {
                        sb.AppendLine("            // 2026-11-02 (E): 내가 발동한 카드도 기록 — 묘지로 간 뒤 '이미 쓴 카드'를 다시 단계로 잡지 않게");
                        sb.AppendLine("            if (card != null && player == 0) MarkMyActivated(card);");
                    }
                    if (needOptTracking)
                    {
                        sb.AppendLine("            // P1-6: 내 카드 발동 기록 — OPT 조건(myEffectActivatedThisTurn) 및 OncePerTurnKey 카드 매핑");
                        sb.AppendLine("            if (player == 0 && card != null)");
                        sb.AppendLine("            {");
                        sb.AppendLine("                MarkOptCard(card.Id);");
                        foreach (var a in actions)
                        {
                            if (string.IsNullOrWhiteSpace(a.OncePerTurnKey)) continue;
                            if (a.Card <= 0) continue;
                            sb.AppendLine("                if (" + IsCodeOr("card", a.Card) + ") MarkOptUsed(\"" + CsStr(a.OncePerTurnKey.Trim()) + "\");");
                        }
                        sb.AppendLine("            }");
                    }
                    if (needNoopBelt)
                    {
                        sb.AppendLine("            // R15c: 헛발동 자동 학습 안전벨트 — 대상 카드의 내 발동 직전 상대 몬스터존 상태를 기억");
                        sb.AppendLine("            if (player == 0 && Duel.Phase != DuelPhase.End && IsNoopBeltContext(card)) EngineRecordRemovalAttempt(card.Id);");
                    }
                    sb.AppendLine("            base.OnChaining(player, card);");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                }

                if (opps.Count > 0 || hasAnyRoute || needEffectUsed || needActivatedThisTurn || needOptTracking || needNoopBelt || needSmartRepos)
                {
                    sb.AppendLine("        public override void OnNewTurn()");
                    sb.AppendLine("        {");
                    if (needSmartRepos) sb.AppendLine("            SrEnsureTurnSnapshot();   // R19: 새 턴 스냅샷 — 이전 턴부터 존재한 몬스터만 수집 (본문 최상단)");
                    foreach (var o in opps)
                        sb.AppendLine("            _oppUsed_" + o.Card + " = false;");
                    if (hasFirstRoute)
                    {
                        sb.AppendLine("            _routeSetFirst = -1;   // 선공 루트 다시 고르기");
                        sb.AppendLine("            _routeStep = 0;        // 선공 루트 처음부터");
                    }
                    if (emitsSecondRoute)
                    {
                        sb.AppendLine("            _routeSetSecond = -1;  // 후공 루트 다시 고르기");
                        sb.AppendLine("            _routeStepSecond = 0;  // 후공 루트 처음부터");
                    }
                    if (needEffectUsed) sb.AppendLine("            _usedEffectKeys.Clear();   // 새 턴 — 효과 사용 기록 초기화");
                    if (needOptTracking) sb.AppendLine("            _optUsedKeys.Clear(); _optUsedCards.Clear();   // P1-6: 새 턴 — 내 효과 OPT 기록 초기화");
                    if (hasAnyRoute || needActivatedThisTurn)
                    {
                        sb.AppendLine("            _usedActivated.Clear();    // 새 턴 — 내 발동 기록 초기화");
            sb.AppendLine("            _routeReselectTried = false;   // 새 턴 — 재선택 1회 허용");
                        sb.AppendLine("            // 2026-11-02 (E): **턴 시작에** 루트를 확정한다 — 늦게 고르면 이미 쓴 카드(스탠바이 발동 등)의");
                        sb.AppendLine("            //   단계에 커서가 갇혀 루트가 무력화되던 문제(20-41-02 리플레이)를 막는다.");
                        if (hasFirstRoute) sb.AppendLine("            SelectRouteFirst();");
                        if (emitsSecondRoute) sb.AppendLine("            SelectRouteSecond();");
                    }
                    if (needNoopBelt) sb.AppendLine("            EngineResetNoopBelt();   // R15c: 새 턴 — 헛발동 학습 벨트 기록 초기화");
                    sb.AppendLine("            base.OnNewTurn();");
                    sb.AppendLine("        }");
                }
            }

            // ---- 전개 루트: 선공/후공 게이트 + 루트 선택 + 단계 메서드 ----
            if (hasAnyRoute || needActivatedThisTurn)
            {
                sb.AppendLine();
                sb.AppendLine("        // ---- 전개 루트 선공/후공 게이트 (amFirst / amSecond 와 같은 판정) ----");
                if (hasFirstRoute)
                {
                    sb.AppendLine("        private bool OnRouteFirst()");
                    sb.AppendLine("        {");
                    sb.AppendLine("            return Duel.IsFirst;");
                    sb.AppendLine("        }");
                }
                if (emitsSecondRoute)
                {
                    if (hasFirstRoute) sb.AppendLine();
                    sb.AppendLine("        private bool OnRouteSecond()");
                    sb.AppendLine("        {");
                    sb.AppendLine("            return !Duel.IsFirst;");
                    sb.AppendLine("        }");
                }
        }

            if (hasFirstRoute)
                EmitRouteSelect(sb, firstSets, false);
            if (emitsSecondRoute)
            {
                if (secondUsesFirst)
                {
                    sb.AppendLine();
                    sb.AppendLine("        // 후공 트랙이 비어 있다 → 선공 트랙의 루트 목록을 후공 게이트로 한 번 더 만든다");
                }
                EmitRouteSelect(sb, secondEmitSets, true);
            }
            if (hasFirstRoute)
                EmitRouteMethods(sb, firstSets, false, hasEffectBlockHelper);
            if (emitsSecondRoute)
                EmitRouteMethods(sb, secondEmitSets, true, hasEffectBlockHelper);

            // ---- B-73: 루트 순서 강제 (① 액션이 루트 단계를 앞지르지 못하게) ----
            if (routeGate || (p.RouteGuard && (hasFirstRoute || hasSecondRoute)))
                EmitRoutePending(sb, firstSets, hasFirstRoute, secondEmitSets, emitsSecondRoute, p.RouteGuard,
                    routePickRules, useAliasForPick, p.DebugEffectLog, actions);
            else if (routePickRules.Count > 0)
                EmitRouteNextHelpers(sb, routePickRules, false, false, useAliasForPick, p.DebugEffectLog);

            // ---- 발동 금지 ----
            bool needPreActivate = forbidActivate.Count > 0 || forbidNoTargetField.Count > 0 || forbidNoTargetCard.Count > 0 || forbidNoTargetEnemy.Count > 0 || chainLimits.Count > 0 || forbidChainToMine.Count > 0 || avoidColumnCard > 0 || needNoopBelt;
            if (needPreActivate)
            {
                sb.AppendLine();
                sb.AppendLine("        public override bool OnPreActivate(ClientCard card)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (card == null) return base.OnPreActivate(card);");
                if (needNoopBelt)
                    sb.AppendLine("            if (Duel.Phase != DuelPhase.End && IsNoopBeltContext(card) && EngineIsRemovalBlockedThisTurn(card.Id)) return false;   // R15c: 헛발동 학습 veto (인자 card 만 사용 — legacy OnPreActivate Card 는 이전 값)");

                if (avoidColumnCard > 0)
                {
                    sb.AppendLine("            // " + avoidColumnCard + " 를 세트에서 발동하면 그 열의 다른 마함이 이 턴 무효가 된다 → 열을 기억");
                    sb.AppendLine("            if (" + IsCodeOr("card", avoidColumnCard) + " && card.Location == CardLocation.SpellZone && (card.Position & (int)CardPosition.FaceDown) != 0)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                int avoidCol = AvoidColumnOf(card);");
                    sb.AppendLine("                if (avoidCol >= 0) { _avoidColumn = avoidCol; _avoidTurn = Duel.Turn; }");
                    sb.AppendLine("            }");
                    sb.AppendLine("            // 이번 턴 무효 열에 있는 내 마함은 발동하지 않는다 (효과가 무효될 발동을 미리 막는다)");
                    sb.AppendLine("            if (_avoidTurn == Duel.Turn && _avoidColumn >= 0 && _avoidColumn < 5");
                    sb.AppendLine("                && card.Location == CardLocation.SpellZone && card.Sequence == _avoidColumn");
                    sb.AppendLine("                && !" + IsCodeOr("card", avoidColumnCard) + ")");
                    if (p.DebugEffectLog)
                    {
                        sb.AppendLine("            {");
                        sb.AppendLine("                LogLine(\"[AI-EDITOR] avoid-column block col=\" + _avoidColumn.ToString() + \" card=\" + card.Id.ToString());");   // B-47
                        sb.AppendLine("                return false;");
                        sb.AppendLine("            }");
                    }
                    else
                        sb.AppendLine("                return false;");
                }
                if (forbidActivate.Count > 0)
                    sb.AppendLine("            if (IsForbiddenActivate(card)) return false;");
                // B-13: 내 카드에 체인해서 발동하는 것만 금지 (체인 없음/상대 카드에 체인은 허용)
                foreach (var f in forbidChainToMine)
                {
                    var chainCond = IsCodeOr("card", f.Card) + " && ChainRespondsToMine() && (" + TurnExpr(f) + ")" + Exc(f);
                    if (p.DebugEffectLog)
                    {
                        sb.AppendLine("            if (" + chainCond + ")");
                        sb.AppendLine("            {");
                        sb.AppendLine("                LogForbid(\"ActivateChainToMine\", card);");
                        sb.AppendLine("                return false;");
                        sb.AppendLine("            }");
                    }
                    else
                        sb.AppendLine("            if (" + chainCond + ") return false;");
                }
                foreach (var f in forbidNoTargetField)
                    sb.AppendLine($"            if ({IsCodeOr("card", f.Card)} && ({TurnExpr(f)}){Exc(f)} && ChainTargetsAreMine(true)) {{ LogForbid(\"NoTargetMyField\", card); return false; }}");
                foreach (var f in forbidNoTargetCard)
                    sb.AppendLine($"            if ({IsCodeOr("card", f.Card)} && ({TurnExpr(f)}){Exc(f)} && ChainTargetsAreMine(false)) {{ LogForbid(\"NoTargetMyCard\", card); return false; }}");
                foreach (var f in forbidNoTargetEnemy)
                    sb.AppendLine($"            if ({IsCodeOr("card", f.Card)} && ({TurnExpr(f)}){Exc(f)} && ChainLinksBelongTo(false)) {{ LogForbid(\"NoTargetEnemyCard\", card); return false; }}");
                var specificCards = chainLimits.Where(x => x.Card > 0).Select(x => x.Card).Distinct().ToList();
                foreach (var f in chainLimits)
                {
                    var who = f.Card > 0 ? IsCodeOr("card", f.Card) : "true";
                    if (f.Card <= 0 && specificCards.Count > 0)
                    {
                        // 전체 규칙은 카드별 규칙이 있는 카드는 건너뛴다 (카드별 설정이 우선)
                        var ex = new StringBuilder();
                        foreach (var id in specificCards) ex.Append("!" + IsCodeOr("card", id) + " && ");
                        who = ex.ToString() + "true";
                    }
                    var lim = Math.Max(1, f.ChainLimit);
                    sb.AppendLine($"            if ({who} && ({TurnExpr(f)}){Exc(f)} && ChainCount(card) >= {lim}) {{ LogForbid(\"ChainLimit\", card); return false; }}");
                }
                sb.AppendLine("            return base.OnPreActivate(card);");
                sb.AppendLine("        }");
            }

            // ---- 소환/세트 제어 ----
            if (forbidSummon.Count > 0 || forbidNoUse.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("        public override bool OnSelectMonsterSummonOrSet(ClientCard card)");
                sb.AppendLine("        {");
                if (forbidSummon.Count > 0)
                    sb.AppendLine("            if (IsForbiddenSummon(card)) return true;  // 소환 대신 세트");
                if (forbidNoUse.Count > 0)
                    sb.AppendLine("            if (IsForbiddenNoUse(card)) return true;   // 소환/세트 회피");
                sb.AppendLine("            return base.OnSelectMonsterSummonOrSet(card);");
                sb.AppendLine("        }");
            }

            // ---- 공격 금지 ----
            if (forbidAttack.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("        public override BattlePhaseAction OnBattle(IList<ClientCard> attackers, IList<ClientCard> defenders)");
                sb.AppendLine("        {");
                sb.AppendLine("            List<ClientCard> allowed = new List<ClientCard>();");
                sb.AppendLine("            for (int i = 0; i < attackers.Count; i++)");
                sb.AppendLine("                if (!IsForbiddenAttack(attackers[i])) allowed.Add(attackers[i]);");
                sb.AppendLine("            if (allowed.Count == 0) return null;");
                sb.AppendLine("            return base.OnBattle(allowed, defenders);");
                sb.AppendLine("        }");
            }

            // ---- 선택 콜백 ----
            var listChoices = choices
                .Where(c => c.On != "SelectYesNo" && c.On != "SelectOption" && c.On != "AnnounceCard"
                            && c.On != "SelectPlace" && c.On != "SelectPosition")
                .Where(c => CallbackSig.ContainsKey(c.On))
                .OrderBy(c => c.Priority)
                .ToList();

            // P1-4: SelectUnselect 는 WindBot 이 OnSelectCard(min=0/1, max=1, hint)로 라우팅하므로
            //   SelectCard 콜백 규칙 목록에 합친다 (중복 OnSelectCard 오버라이드 방지).
            // R15c (2027-01-01): TryCustomSelectCard 단일 훅 정식 승격 — rawMembers 에 메서드 선언이 있을 때만 방출.
            //   선언 시그니처의 인자 수를 세어 4인자(cards,min,max,hint) / 5인자(+cancelable) 모두 지원한다.
            var mCustomSel = string.IsNullOrEmpty(p.RawMembers) ? Match.Empty
                : Regex.Match(p.RawMembers, @"\bIList<ClientCard>\s+TryCustomSelectCard\s*\(([^)]*)\)");
            bool hasCustomSelect = mCustomSel.Success;
            int customSelectArgs = 0;
            if (hasCustomSelect)
            {
                var rawArgs = mCustomSel.Groups[1].Value.Trim();
                customSelectArgs = rawArgs.Length == 0 ? 0 : rawArgs.Split(',').Length;
            }
            var callbacks = new HashSet<string>();
            foreach (var c in listChoices)
            {
                var ecb = EffectiveCallback(c.On);
                if (!callbacks.Contains(ecb)) callbacks.Add(ecb);
            }
            if (forbidTarget.Count > 0 || forbidNoTargetField.Count > 0 || forbidNoTargetCard.Count > 0 || forbidNoTargetEnemy.Count > 0)
                callbacks.Add("SelectCard");
            bool needReleaseFilter = forbidRelease.Count > 0;
            if (needReleaseFilter)
                foreach (var cb in new[] { "SelectSum", "RitualTribute", "FusionMaterial", "SynchroMaterial", "XyzMaterial", "LinkMaterial" })
                    callbacks.Add(cb);
            // B-16: 릴리스/제물 후보에서 엑스트라 덱 몬스터를 빼는 콜백 3종
            //   (OnSelectSum mode=true / OnSelectCard hint=Release / OnSelectRitualTribute)
            var protectCbs = new[] { "SelectSum", "SelectCard", "RitualTribute" };
            if (protectExtra)
                foreach (var cb in protectCbs) callbacks.Add(cb);
            if (hasCustomSelect && !callbacks.Contains("SelectCard")) callbacks.Add("SelectCard");   // R15c: 커스텀 SelectCard 훅용

            foreach (var cb in callbacks)
            {
                if (!CallbackSig.TryGetValue(cb, out var legacySig)) continue;
                var sig = ctx.IsIceygo && IceygoCallbackSig.TryGetValue(cb, out var iceSig) ? iceSig : legacySig;
                var rulesForCb = listChoices.Where(c => EffectiveCallback(c.On) == cb).ToList();

                bool isSelectCard = cb == "SelectCard";
                bool needProtectFilter = protectExtra && Array.IndexOf(protectCbs, cb) >= 0;
                // 2026-11-01: 파괴 선택(hint=Destroy)에서 '파괴되지 않는 카드' 제외 (전역 옵션)
                bool needDestructFilter = isSelectCard && p.SkipDestructImmuneOnDestroy;
                bool needEffectImmuneFilter = isSelectCard && needEffectImmune;
                bool needFilter = needDestructFilter || needEffectImmuneFilter || needProtectFilter
                                  || (isSelectCard && (forbidTarget.Count > 0 || forbidNoTargetField.Count > 0 || forbidNoTargetCard.Count > 0 || forbidNoTargetEnemy.Count > 0))
                                  || (!isSelectCard && needReleaseFilter);
                if (p.CompatBase) continue;   // B-70: 원본 rawMembers 가 ...New 로 제공
                if (rulesForCb.Count == 0 && !needFilter && !(cb == "SelectCard" && hasCustomSelect)) continue;

                if (isSelectCard) EmitEnsureMinCountHelpers(sb);   // R19: SelectCard min/max 무결성 2중 가드 헬퍼
                bool needRevealCounter = isSelectCard && rulesForCb.Any(c => c.RevealMinPicked > 0);   // R20 항목 9-3
                if (needRevealCounter)
                    sb.AppendLine("        private int _unselectPicked = 0;   // R20 항목 9-3: 공개 선택 누적 카운터 (RevealMinPicked)");
                sb.AppendLine();
                if (isSelectCard && rulesForCb.Any(c => c.On == "SelectUnselect"))
                    sb.AppendLine("        // P1-4: SelectUnselect(MSG_SELECT_UNSELECT_CARD)는 OnSelectCard(min=finishable?0:1, max=1, hint)로 라우팅된다 (OnSelectUnselectCard 가상 메서드 없음)");
                if (isSelectCard && debugLog)
                {
                    // B-27: 결과를 파일에도 남기기 위해 얇은 래퍼를 쓴다 (본문은 Core 로 이동)
                    sb.AppendLine("        public override " + sig.ReturnType + " " + sig.Name + "(" + sig.Params + ")");
                    sb.AppendLine("        {");
                    sb.AppendLine("            IList<ClientCard> __picked = SelectCardCore(" + sig.BaseArgs + ");");
                    sb.AppendLine("            LogSelectCard(cards, min, max, hint, __picked);");
                    sb.AppendLine("            if (hint == HintMsg.Destroy && __picked != null && __picked.Count > 0) RememberDestroy(__picked[0]);   // 2026-11-01: 파괴 결과 추적");
                    sb.AppendLine("            return __picked;");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                    sb.AppendLine("        private " + sig.ReturnType + " SelectCardCore(" + sig.Params + ")");
                    sb.AppendLine("        {");
                }
                else
                {
                    sb.AppendLine("        public override " + sig.ReturnType + " " + sig.Name + "(" + sig.Params + ")");
                    sb.AppendLine("        {");
                }
                if (needRevealCounter)
                    sb.AppendLine("            if (hint == " + HintLiteral(526) + " && " + sig.MinExpr + " > 0 && " + sig.MinExpr + " == 1 && !cancelable) _unselectPicked = 0;   // R20: 새 공개 선택 세션 시작");
                // R15c (2027-01-01): 단일 커스텀 선택 훅 — SelectCardCore/OnSelectCard 최상단(모든 필터·규칙보다 먼저)
                if (cb == "SelectCard" && hasCustomSelect)
                {
                    var customCallArgs = customSelectArgs == 4
                        ? "cards, (int)min, (int)max, (int)hint"
                        : "cards, (int)min, (int)max, (int)hint, cancelable";
                    sb.AppendLine("            // R15c: rawMembers TryCustomSelectCard(" + customSelectArgs.ToString() + "인자) 선언 감지 — 최상단 커스텀 선택 훅");
                    sb.AppendLine("            { IList<ClientCard> customPick = TryCustomSelectCard(" + customCallArgs + "); if (customPick != null) return customPick; }");
                }

                var srcList = "cards";
                if (needFilter)
                {
                    // 2026-11-03: **릴리스 코스트 취소** — 후보가 전부 엑스트라 덱 몬스터면 선택을 취소해 보스를 지킨다.
                    //   (발동 자체는 막지 않는다. WindBot 은 cancelable && 0장 → -1 로 응답해 코스트 미지불 → 발동 취소)
                    if (isSelectCard && needProtectFilter)
                        sb.AppendLine("            if (cancelable && hint == HintMsg.Release && cards != null && cards.Count > 0 && _releaseCancelTurn != Duel.Turn && AllExtraDeckMonsters(cards)) { _releaseCancelTurn = Duel.Turn; return new List<ClientCard>(); }   // 릴리스 코스트 취소(엑덱 보스 보호 · 턴당 1회)");
                    sb.AppendLine("            IList<ClientCard> allowedCards = cards;");
                    // B-16: 기존 선택 규칙/금지 필터 본문 **앞에** 한 줄만 끼워 넣는다 (중복 정의 방지)
                    if (needProtectFilter)
                    {
                        if (cb == "SelectSum")
                            sb.AppendLine("            if (" + (ctx.IsIceygo ? "exactEqual" : "mode") + ") allowedCards = FilterExtraRelease(allowedCards, min);   // B-16: 제물(릴리스) 후보에서 엑스트라 덱 몬스터 제외");
                        else if (cb == "SelectCard")
                            sb.AppendLine("            if (hint == HintMsg.Release) allowedCards = FilterExtraRelease(allowedCards, min);   // B-16: 릴리스 후보에서 엑스트라 덱 몬스터 제외");
                        else
                            sb.AppendLine("            allowedCards = FilterExtraRelease(allowedCards, min);   // B-16: 의식 릴리스 후보에서 엑스트라 덱 몬스터 제외");
                    }
                    if (needDestructFilter)
                        sb.AppendLine("            if (hint == HintMsg.Destroy) allowedCards = FilterDestructImmune(allowedCards, min);   // 2026-11-01: 파괴 선택에서 파괴 안 되는 카드 제외(전부 불가면 원본)");
                    if (needEffectImmuneFilter)
                        sb.AppendLine("            if (hint != HintMsg.Release) allowedCards = FilterEffectImmune(allowedCards, min);   // 2026-11-02: 효과 면역 카드 대상 제외(릴리스는 예외)");
                        if (isSelectCard && p.RouteGuard && (hasFirstRoute || hasSecondRoute))
                            sb.AppendLine("            if (hint == HintMsg.FusionMaterial || hint == HintMsg.SynchroMaterial || hint == HintMsg.XyzMaterial || hint == HintMsg.LinkMaterial || hint == HintMsg.DeattachFrom) allowedCards = FilterRouteProtected(allowedCards, min);   // 2026-11-02 (⑤): 루트 잔여 단계 카드를 **소재**에서 보호. ⚠ 릴리스/버리기는 제외(마큐라 릴리스처럼 루트가 요구하는 코스트가 있다)");
                    if (isSelectCard)
                    {
                        if (forbidTarget.Count > 0 || forbidNoTargetField.Count > 0 || forbidNoTargetCard.Count > 0 || forbidNoTargetEnemy.Count > 0)
                        {
                            sb.AppendLine("            {");
                            sb.AppendLine("                List<ClientCard> f1 = new List<ClientCard>();");
                            sb.AppendLine("                for (int i = 0; i < allowedCards.Count; i++)");
                            sb.AppendLine("                {");
                            sb.AppendLine("                    ClientCard cc = allowedCards[i];");
                            if (forbidTarget.Count > 0)
                                sb.AppendLine("                    if (IsForbiddenTarget(cc)) continue;");
                            if (forbidNoTargetField.Count > 0)
                                sb.AppendLine("                    if (IsForbiddenNoTargetMyField(Card, cc) || IsForbiddenNoTargetMyField(ActivatingCard(), cc)) continue;");
                            if (forbidNoTargetCard.Count > 0)
                                sb.AppendLine("                    if (IsForbiddenNoTargetMyCard(Card, cc) || IsForbiddenNoTargetMyCard(ActivatingCard(), cc)) continue;");
                            if (forbidNoTargetEnemy.Count > 0)
                                sb.AppendLine("                    if (IsForbiddenNoTargetEnemy(Card, cc) || IsForbiddenNoTargetEnemy(ActivatingCard(), cc)) continue;");
                            sb.AppendLine("                    f1.Add(cc);");
                            sb.AppendLine("                }");
                            sb.AppendLine("                if (f1.Count < min)");
                            sb.AppendLine("                {");
                            sb.AppendLine("                    LogLine(\"[AI-EDITOR] forbid fallback: 내 카드 제외 후 후보 부족, 원래 목록 사용\");");
                            sb.AppendLine("                    f1 = new List<ClientCard>(allowedCards);  // 최소 선택 수 보장");
                            sb.AppendLine("                }");
                            sb.AppendLine("                allowedCards = f1;");
                            sb.AppendLine("            }");
                        }
                    }
                    else
                    {
                        // 금지 릴리스 필터가 있을 때만 (B-16 보호 필터만 있는 경우엔 이미 위에서 처리됨)
                        if (needReleaseFilter)
                        {
                            sb.AppendLine("            {");
                            sb.AppendLine("                List<ClientCard> f2 = new List<ClientCard>();");
                            sb.AppendLine("                for (int i = 0; i < allowedCards.Count; i++)");
                            sb.AppendLine("                    if (!IsForbiddenRelease(allowedCards[i])) f2.Add(allowedCards[i]);");
                            if (!string.IsNullOrEmpty(sig.MinExpr))
                                sb.AppendLine("                if (f2.Count < " + sig.MinExpr + ") f2 = new List<ClientCard>(allowedCards);  // 최소 선택 수 보장");
                            sb.AppendLine("                allowedCards = f2;");
                            sb.AppendLine("            }");
                        }
                    }
                    srcList = "allowedCards";
                }

                // whenMax: 이 콜백이 max 인자를 가질 때만 "max == N" 조건을 붙인다
                Func<ChoiceRule, string> maxCond = (ChoiceRule r) =>
                    (r.WhenMax > 0 && sig.MaxExpr == "max") ? $"(max == {r.WhenMax})" : "";

                // B-25: whenHint — 같은 콜백이 여러 번 뜰 때 힌트로 구분 (0 = 무관)
                //   MSG_SELECT_UNSELECT_CARD(공개/다중 선택)는 항상 max = 1 로 오므로 힌트가 유일한 구분자다.
                Func<ChoiceRule, string> hintCond = (ChoiceRule r) =>
                    (r.WhenHint > 0 && sig.HintExpr.Length > 0) ? $"(hint == {HintLiteral(r.WhenHint)})" : "";

                // B-6: 규칙을 우선순위 순서대로 검사한다.
                //   when카드가 있는 규칙 → 그 카드가 주체일 때만, 조건(conditions)도 모두 만족해야 적용.
                //   when카드가 없는 규칙 → 조건만 검사. 조건이 없으면 무조건 적용(예전과 동일).
                int emitted = 0;
                bool decidedElsewhere = false;   // 무조건 적용되는 규칙을 이미 냈다 → 뒤 규칙은 죽은 코드
                foreach (var c in rulesForCb)
                {
                    string rid = RuleIdLiteral(choiceIds, c);
                    // P1-9: 명시 RuleId 가 있으면 규칙 위치 주석으로도 남긴다 (디버그 로그 없이도 생성 소스에서 추적 가능)
                    if (!string.IsNullOrWhiteSpace(c.RuleId))
                        sb.AppendLine("            // ruleId=" + OneLine(c.RuleId) + " on=" + OneLine(c.On) + " pick=" + OneLine(c.Pick));

                    // P1-4: pick="finish" — min == 0(종료 가능한 공개/다중 선택)일 때 빈 목록을 반환해 조기 완료.
                    //   RevealLimit > 0 이면 남은 후보 수가 그 값 이하일 때만 완료한다. (SelectUnselect → OnSelectCard 경유)
                    if (c.Pick == "finish")
                    {
                        var fparts = new List<string>();
                        if (!string.IsNullOrEmpty(sig.MinExpr)) fparts.Add(sig.MinExpr + " == 0");
                        else fparts.Add("false");
                        if (c.RevealLimit > 0) fparts.Add("cards != null && cards.Count <= " + c.RevealLimit);
                        if (c.RevealMinPicked > 0) fparts.Add("_unselectPicked >= " + c.RevealMinPicked);   // R20 항목 9-3: 최소 공개 장수 충족 후에만 완료
                        if (c.WhenCard > 0) fparts.Add(WhenCardExpr(c.WhenCard));
                        var fmc = maxCond(c);
                        if (fmc.Length > 0) fparts.Add(fmc);
                        var fhc = hintCond(c);
                        if (fhc.Length > 0) fparts.Add(fhc);
                        var fcc = ChoiceGate(c);
                        if (fcc != null) fparts.Add("(" + fcc + ")");
                        var fguard = fparts.Count == 1 ? fparts[0] : "(" + string.Join(" && ", fparts) + ")";
                        string fno = (rulesForCb.IndexOf(c) + 1).ToString();
                        if (debugLog && isSelectCard)
                            sb.AppendLine("            if (" + fguard + ") { LogHit(" + rid + ", " + fno + ", \"finish\", " + c.WhenCard + "); return new List<ClientCard>(); }");
                        else
                            sb.AppendLine("            if (" + fguard + ") return new List<ClientCard>();");
                        continue;
                    }

                    // B-22 / P1-7: 제외 카드가 있는 목록형 콜백 규칙은 **정책과 무관하게** 후보를 먼저 거른다.
                    //   pool 이 min 미만이면 그 규칙을 건너뛰고 다음 규칙/기본 폴백 (억지 선택 금지).
                    int xi = excludePickRules.IndexOf(c) + 1;
                    string ruleSrc = srcList;
                    if (xi > 0)
                    {
                        ruleSrc = "pool" + xi;
                        sb.AppendLine("            IList<ClientCard> pool" + xi + " = ExcludeCodes_" + xi + "(" + srcList + ");   // B-22: 제외 카드 먼저 제거");
                    }

                    // B-29: 내성 몬스터 제외 (WindBot 내장 목록) — 후보가 min 미만이면 이 규칙을 건너뛴다
                    // 2026-11-01: 3상태(auto/on/off) + 전역 기본값 — off 면 전역이 켜져 있어도 제외하지 않는다
                    // P1-7: SelectCard 외 목록형 콜백은 규칙별 명시(on/off)만 적용한다(구형 동작 보존)
                    bool resistFilter = c.EffectiveResistantMode == "on"
                                        || (isSelectCard && c.EffectiveResistantMode != "off" && p.SkipResistantGlobal);
                    if (resistFilter)
                    {
                        ruleSrc = "rs" + (emitted + 1);
                        if (ctx.IsIceygo)
                        {
                            // R10: iceygo 한정 — 비대상 소재/릴리스 힌트 구분 + min 미만 후보 증발 복원을 위해 hint/min 전달
                            string resistHintArg = string.IsNullOrEmpty(sig.HintExpr) ? "0" : sig.HintExpr;
                            string resistMinArg = string.IsNullOrEmpty(sig.MinExpr) ? "1" : sig.MinExpr;
                            sb.AppendLine("            IList<ClientCard> " + ruleSrc + " = FilterResistant(" + (xi > 0 ? "pool" + xi : srcList) + ", " + resistHintArg + ", " + resistMinArg + ");   // B-29: 내성 몹 제외 (R10 iceygo: 비대상 힌트 스킵 + 증발 복원)");
                        }
                        else
                        {
                            sb.AppendLine("            IList<ClientCard> " + ruleSrc + " = FilterResistant(" + (xi > 0 ? "pool" + xi : srcList) + ");   // B-29: 내성 몹 제외");
                        }
                    }

                    // 2026-10-30: 효과 무효 카드 제외 — 후보가 min 미만이면 이 규칙을 건너뛴다 (P1-7: 목록형 콜백 공통)
                    bool disabledFilter = c.SkipDisabled;
                    if (disabledFilter)
                    {
                        string dsSrc = resistFilter ? ruleSrc : (xi > 0 ? "pool" + xi : srcList);
                        ruleSrc = "ds" + (emitted + 1);
                        sb.AppendLine("            IList<ClientCard> " + ruleSrc + " = FilterNotDisabled(" + dsSrc + ");   // 무효 카드 제외");
                    }

                    // 2026-10-30: 뒷면 제외 / 앞면만 — 후보가 min 미만이면 이 규칙을 건너뛴다 (P1-7: 목록형 콜백 공통)
                    bool faceDownFilter = c.SkipFaceDown;
                    if (faceDownFilter)
                    {
                        string fdSrc = (disabledFilter || resistFilter) ? ruleSrc : (xi > 0 ? "pool" + xi : srcList);
                        ruleSrc = "fd" + (emitted + 1);
                        sb.AppendLine("            IList<ClientCard> " + ruleSrc + " = FilterNotFaceDown(" + fdSrc + ");   // 뒷면 카드 제외");
                    }
                    bool faceUpFilter = c.OnlyFaceUp;
                    if (faceUpFilter)
                    {
                        string fuSrc = (faceDownFilter || disabledFilter || resistFilter) ? ruleSrc : (xi > 0 ? "pool" + xi : srcList);
                        ruleSrc = "fu" + (emitted + 1);
                        sb.AppendLine("            IList<ClientCard> " + ruleSrc + " = FilterFaceUp(" + fuSrc + ");   // 앞면만");
                    }

                    // 2026-11-01: 이번 턴 이미 효과를 사용한 상대 몬스터 제외 (뵐러/포영 대상 낭비 방지) — P1-7 확장
                    bool effectUsedFilter = c.SkipEffectUsed;
                    if (effectUsedFilter)
                    {
                        string euSrc = (faceUpFilter || faceDownFilter || disabledFilter || resistFilter) ? ruleSrc : (xi > 0 ? "pool" + xi : srcList);
                        ruleSrc = "eu" + (emitted + 1);
                        sb.AppendLine("            IList<ClientCard> " + ruleSrc + " = FilterNotEffectUsed(" + euSrc + ");   // 이번 턴 효과 사용 몬스터 제외");
                    }

                    // B-77 (2026-11-02): 상대 카드만 — 내 카드를 소재/대상으로 쓰지 않게 (P1-7 확장)
                    bool enemyOnlyFilter = c.OnlyEnemy;
                    if (enemyOnlyFilter)
                    {
                        string oeSrc = (effectUsedFilter || faceUpFilter || faceDownFilter || disabledFilter || resistFilter) ? ruleSrc : (xi > 0 ? "pool" + xi : srcList);
                        ruleSrc = "oe" + (emitted + 1);
                        sb.AppendLine("            IList<ClientCard> " + ruleSrc + " = FilterEnemyOnly(" + oeSrc + ");   // 상대 카드만");
                    }

                    // min 인자가 없는 콜백(PendulumSummon/CardSorting)은 최소 1장 기준으로 후보 부족을 판정한다
                    string minCountExpr = string.IsNullOrEmpty(sig.MinExpr) ? "1" : sig.MinExpr;
                    var parts = new List<string>();
                    if (xi > 0) parts.Add("pool" + xi + ".Count >= " + minCountExpr);                          // 후보 부족 → 다음 규칙
                    if (resistFilter || disabledFilter || faceDownFilter || faceUpFilter || effectUsedFilter || enemyOnlyFilter) parts.Add(ruleSrc + ".Count >= " + minCountExpr);   // 필터 후 부족 → 다음 규칙
                    if (c.WhenCard > 0)
                        // 2026-11-02: routeNext 는 **그 카드 자신의 프롬프트**에서만 (InChain 으로 남의 프롬프트를 가로채지 않게)
                        parts.Add(c.Pick == "routeNext" ? WhenCardExprNoChain(c.WhenCard) : WhenCardExpr(c.WhenCard));
                    var mc = maxCond(c);
                    if (mc.Length > 0) parts.Add(mc);
                    var hc = hintCond(c);
                    if (hc.Length > 0) parts.Add(hc);
                    var cc = ChoiceGate(c);
                    if (cc != null) parts.Add("(" + cc + ")");                                    // 조건 불충족이면 다음 규칙으로
                    if (PolicyId(c.Pick) == 5 && c.Card > 0)
                        parts.Add(CallOr(x => "HasCode(" + ruleSrc + ", " + x + ")", c.Card));     // 후보에 없으면 다음 규칙으로

                    // v16c: SelectCard 규칙별 선택 장수 상한 — pickMax<=0 이면 기존 max 식 그대로(생성 코드 무변경)
                    string pickMaxExpr = sig.MaxExpr;
                    if (isSelectCard && c.PickMax > 0 && !string.IsNullOrEmpty(sig.MaxExpr))
                        pickMaxExpr = "Math.Max(min, Math.Min(" + sig.MaxExpr + ", " + c.PickMax + "))";

                    // B-14: 테마 카드 우선 — 고를 카드가 없으면 다음 규칙으로
                    var themeCall = "";
                    if (c.Pick == "themeMatch")
                    {
                        int ti = themePickRules.IndexOf(c) + 1;
                        themeCall = $"PickByTheme_{ti}({ruleSrc}, {pickMaxExpr})";
                        parts.Add($"PickByTheme_{ti}({ruleSrc}, 1).Count > 0");
                    }

                    // B-17: 발동 중인 카드(체인) 우선 — 체인에 상대 카드가 후보에 없으면 다음 규칙으로
                    var chainCall = "";
                    if (c.Pick == "chainCard")
                    {
                        int ci = chainPickRules.IndexOf(c) + 1;
                        chainCall = $"PickChainCard_{ci}({ruleSrc}, {pickMaxExpr})";
                        parts.Add($"PickChainCard_{ci}({ruleSrc}, 1).Count > 0");
                    }

                    // B-76 (2026-11-02): 루트 다음 단계 카드 우선 — 루트가 곧 필요로 하는 카드가 후보에 없으면 다음 규칙으로
                    var routeCall = "";
                    if (c.Pick == "routeNext")
                    {
                        int ri = routePickRules.IndexOf(c) + 1;
                        routeCall = $"PickRouteNext_{ri}({ruleSrc}, {pickMaxExpr})";
                        parts.Add($"PickRouteNext_{ri}({ruleSrc}, 1).Count > 0");
                    }

                    bool usePd = c.PreferDisabled && !c.SkipDisabled;
                    string rawCall = c.Pick == "themeMatch"
                        ? themeCall
                        : (c.Pick == "chainCard" ? chainCall
                        : (c.Pick == "routeNext" ? routeCall
                        : (usePd
                            ? $"PickPreferDisabled({ruleSrc}, {pickMaxExpr}, {PolicyId(c.Pick)}, {c.Card}, {(c.OnlyEnemy ? "true" : "false")})"
                            : $"Pick({ruleSrc}, {pickMaxExpr}, {PolicyId(c.Pick)}, {c.Card})")));
                    string exArg = "null";
                    if (isSelectCard && c.ExcludeCards != null)
                    {
                        var ruleExIds = new List<int>();
                        foreach (var exId in c.ExcludeCards)
                            if (exId > 0)
                                foreach (var aliasId in AliasIds(exId))
                                    if (!ruleExIds.Contains(aliasId)) ruleExIds.Add(aliasId);
                        if (ruleExIds.Count > 0) exArg = "new int[] { " + string.Join(", ", ruleExIds) + " }";
                    }
                    var ruleNo = rulesForCb.IndexOf(c) + 1;
                    var guard = parts.Count == 1 ? parts[0] : "(" + string.Join(" && ", parts) + ")";
                    // R19: WRONG=0 영구 가드 — SelectCard 모든 선택 규칙 분기는
                    //   ① matched.Count == 0 이면 이 규칙을 건너뛰고 다음 규칙으로(폴백) 넘어가고
                    //   ② matched.Count > 0 이면 EnsureMinCount(matched, cards, min, max, ruleExcludeIds) 로 min/max/중복/후보 포함을 보증해 반환한다.
                    //   pick="finish" 경로는 위에서 빈 List<ClientCard>() 를 그대로 반환하므로 이 가드를 타지 않는다(패딩 금지).
                    if (isSelectCard)
                    {
                        bool dbg = debugLog;
                        if (parts.Count == 0)
                        {
                            sb.AppendLine("            {");
                            sb.AppendLine("                IList<ClientCard> __matched = " + rawCall + ";");
                            if (needRevealCounter)
                            {
                                string cnt = " IList<ClientCard> __ret = EnsureMinCount(__matched, cards, min, max, " + exArg + "); if (__ret != null && __ret.Count > 0) _unselectPicked++; return __ret;";
                                if (dbg)
                                    sb.AppendLine($"                if (__matched != null && __matched.Count > 0) {{ LogHit({rid}, {ruleNo}, \"{CsStr(c.Pick)}\", {c.WhenCard});" + cnt + " }");
                                else
                                    sb.AppendLine($"                if (__matched != null && __matched.Count > 0) {{" + cnt + " }");
                            }
                            else if (dbg)
                                sb.AppendLine($"                if (__matched != null && __matched.Count > 0) {{ LogHit({rid}, {ruleNo}, \"{CsStr(c.Pick)}\", {c.WhenCard}); return EnsureMinCount(__matched, cards, min, max, {exArg}); }}");
                            else
                                sb.AppendLine($"                if (__matched != null && __matched.Count > 0) return EnsureMinCount(__matched, cards, min, max, {exArg});");
                            sb.AppendLine("            }");
                            emitted++;
                            continue;
                        }
                        sb.AppendLine($"            if ({guard})");
                        sb.AppendLine("            {");
                        sb.AppendLine("                IList<ClientCard> __matched = " + rawCall + ";");
                        if (needRevealCounter)
                        {
                            string cnt = " IList<ClientCard> __ret = EnsureMinCount(__matched, cards, min, max, " + exArg + "); if (__ret != null && __ret.Count > 0) _unselectPicked++; return __ret;";
                            if (dbg)
                                sb.AppendLine($"                if (__matched != null && __matched.Count > 0) {{ LogHit({rid}, {ruleNo}, \"{CsStr(c.Pick)}\", {c.WhenCard});" + cnt + " }");
                            else
                                sb.AppendLine($"                if (__matched != null && __matched.Count > 0) {{" + cnt + " }");
                        }
                        else if (dbg)
                            sb.AppendLine($"                if (__matched != null && __matched.Count > 0) {{ LogHit({rid}, {ruleNo}, \"{CsStr(c.Pick)}\", {c.WhenCard}); return EnsureMinCount(__matched, cards, min, max, {exArg}); }}");
                        else
                            sb.AppendLine($"                if (__matched != null && __matched.Count > 0) return EnsureMinCount(__matched, cards, min, max, {exArg});");
                        sb.AppendLine("            }");
                        emitted++;
                        continue;
                    }
                    if (parts.Count == 0)
                    {
                        sb.AppendLine($"            return {rawCall};");
                        decidedElsewhere = true;
                        break;
                    }
                    // 2026-11-02 (C-1): 어느 규칙이 이겼는지 로그 (SelectCard 한정, debugEffectLog/JSONL ON 일 때만)
                    sb.AppendLine($"            if ({guard}) return {rawCall};");
                    emitted++;
                }

                if (!decidedElsewhere)
                {
                    if (emitted > 0 || rulesForCb.Count > 0)
                    {
                        // B-35: 공격 대상 선택(hint=549)은 규칙이 없으면 "이길 수 있는 가장 약한 상대"를 고른다
                        if (isSelectCard)
                            sb.AppendLine("            if (hint == HintMsg.AttackTarget) return EnsureMinCount(PickAttackTarget(" + srcList + "), cards, min, max, null);   // B-35 + R19: 공격 대상 기본 정책 (min 보장)");
                        if (debugLog && isSelectCard)
                            sb.AppendLine("            LogHit(\"fallback\", 0, \"fallback\", 0);   // 2026-11-02 (C-1): 규칙 미매칭 → 기본 폴백");
                        if (isSelectCard && needRevealCounter)
                        {
                            sb.AppendLine($"            IList<ClientCard> __fallback = EnsureMinCount(Pick({srcList}, {sig.MaxExpr}, 0, 0), cards, min, max, null);   // 남은 규칙 없음 → 목록 순서 (R19: min 보장)");
                            sb.AppendLine("            if (__fallback != null && __fallback.Count > 0) _unselectPicked++;");
                            sb.AppendLine("            return __fallback;");
                        }
                        else if (isSelectCard)
                            sb.AppendLine($"            return EnsureMinCount(Pick({srcList}, {sig.MaxExpr}, 0, 0), cards, min, max, null);   // 남은 규칙 없음 → 목록 순서 (R19: min 보장)");
                        else
                            sb.AppendLine($"            return Pick({srcList}, {sig.MaxExpr}, 0, 0);   // 남은 규칙 없음 → 목록 순서");
                    }
                    else if (needFilter)
                        sb.AppendLine($"            return base.{sig.Name}({sig.BaseArgs.Replace("cards", srcList)});  // 필터만 적용, 선택은 기본 AI");
                    else
                        sb.AppendLine($"            return {srcList};");
                }
                sb.AppendLine("        }");
            }

            // ---- YesNo / Option / Announce / Place / Position ----
            // B-6: 조건이 있으면 조건을 먼저 검사한다. 불충족 → 다음 우선순위 규칙 → 모두 불충족이면 base 로 위임.
            if (!p.CompatBase && yesNoRules.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("        public override bool OnSelectYesNo(" + (ctx.IsIceygo ? "int" : "long") + " desc)");
                sb.AppendLine("        {");
                bool done = false;
                foreach (var r in yesNoRules)
                {
                    // B-84 (2026-11-02): 단일 결과 콜백도 **발동 카드(whenCard)로 게이트**한다.
                    //   이전에는 조건(conditions)만 봐서, 조건 없는 whenCard 규칙이 **모든 YesNo** 를 가로챘다.
                    var parts = new List<string>();
                    if (r.WhenCard > 0) parts.Add(WhenCardExpr(r.WhenCard));   // Card / ActivatingCard() / InChain
                    var gate = ChoiceGate(r);
                    if (gate != null) parts.Add(gate);
                    // R20 항목 9-3(b): OnSelectYesNo 의 optionDesc(desc) 게이트.
                    //   iceygo OnSelectYesNo 는 ConvertDesc64 결과를 그대로 넘긴다(NormalizeOptionDesc 금지) → DescLiteral 사용.
                    //   legacy 는 raw64(long desc) 그대로 비교한다.
                    if (r.OptionDesc > 0)
                    {
                        string descLit = DescLiteral(r.OptionDesc);
                        if (ctx.IsIceygo && (r.OptionDesc == 0 || r.OptionDesc == 221))
                            parts.Add("(desc == -1 || desc == " + descLit + ")");
                        else
                            parts.Add("desc == " + descLit);
                    }
                    var body = "return " + (r.YesNo ? "true" : "false") + ";";
                    if (parts.Count == 0) { sb.AppendLine("            " + body); done = true; break; }
                    sb.AppendLine("            if (" + string.Join(" && ", parts) + ") " + body);
                }
                if (!done) sb.AppendLine("            return base.OnSelectYesNo(desc);   // 조건 불충족 → 기본 동작");
                sb.AppendLine("        }");
            }

            // B-21: debugEffectLog ON 이면 옵션 콜백 선택 결과를 콘솔에 남긴다 (규칙이 없어 base 로 위임하는 경우도 1회)
            bool dbgOption = debugLog;
            if (!p.CompatBase && (optionRules.Count > 0 || dbgOption))
            {
                sb.AppendLine();
                sb.AppendLine("        public override int OnSelectOption(IList<" + (ctx.IsIceygo ? "int" : "long") + "> options)");
                sb.AppendLine("        {");
                if (dbgOption) sb.AppendLine("            int idx = -1;");
                bool done = false;
                foreach (var r in optionRules)
                {
                    // B-14: 같은 카드에서 여러 번 뜨는 SelectOption 을 옵션 desc(문자열 ID)로 구분한다
                    var parts = new List<string>();
                    if (r.WhenCard > 0)
                        parts.Add(WhenCardExpr(r.WhenCard));   // B-33: Card/ActivatingCard/체인 링크 모두 확인
                    var gate = ChoiceGate(r);
                    if (gate != null) parts.Add(gate);
                    if (r.OptionDesc > 0) parts.Add("options.Contains(" + OptionDescLiteral(r.OptionDesc) + ")");
                    var idx = Math.Max(0, r.OptionIndex);
                    // 2026-12-03 (rev2): optionDesc 는 **게이트**(이 옵션 목록이 맞는가)이고,
                    //   실제 선택은 optionIndex(0부터) 다.
                    //   desc 위치를 반환하면, 같은 desc 를 게이트로 쓰면서 index 로 1/2번 효과를
                    //   나누는 규칙(레이즈 문의 별들 1·2번)이 무너진다 → index 를 범위 안으로 클램프.
                    var retExpr = "Math.Min(" + idx + ", options.Count - 1)";
                    // B-21: 로그 모드에서는 return 대신 idx 에 담아 마지막에 1회만 기록한다
                    var pick = "options.Count == 0 ? 0 : " + retExpr;
                    if (parts.Count == 0)
                    {
                        if (dbgOption) sb.AppendLine("            if (idx < 0) idx = " + pick + ";");
                        else
                        {
                            sb.AppendLine("            if (options.Count == 0) return 0;");
                            sb.AppendLine("            return " + retExpr + ";");
                        }
                        done = true;
                        break;
                    }
                    sb.AppendLine("            if (" + (dbgOption ? "idx < 0 && (" + string.Join(" && ", parts) + ")" : string.Join(" && ", parts)) + ")");
                    sb.AppendLine("            {");
                    if (dbgOption) sb.AppendLine("                idx = " + pick + ";");
                    else
                    {
                        sb.AppendLine("                if (options.Count == 0) return 0;");
                        sb.AppendLine("                return " + retExpr + ";");
                    }
                    sb.AppendLine("            }");
                }
                if (dbgOption)
                {
                    // R22 패치 1 (2027-01-02): 규칙 미매치 시 **0 강제 보정 금지** → -1 그대로 반환.
                    //   엔진 GameAI.OnSelectOption 은 콜백이 -1 이면 AI.SelectOption(m_option) 예약값(preselected)을 쓰고,
                    //   그것도 없으면 0(default)으로 폴백한다. 여기서 0 을 반환하면 callback 으로 확정되어
                    //   DefaultDimensionalBarrier() 등이 미리 예약한 옵션(차원 장벽 Ritual/Fusion/Synchro/Xyz/Pendulum)이
                    //   Ritual(0)로 덮인다 → 미매치는 엔진에 위임한다.
                    if (!done) sb.AppendLine("            if (idx < 0) { int b = base.OnSelectOption(options); idx = (b >= 0 && options != null && b < options.Count) ? b : -1; }   // 조건 불충족 → -1(pass) 그대로 반환(엔진 preselected/default 존중)");
                    // 옵션 **전체 목록**을 남긴다 (무제물/제물 같은 소환 방법 선택 인덱스를 알아내기 위해)
                    sb.AppendLine("            string optStr = \"\";");
                    sb.AppendLine("            if (options != null)");
                    sb.AppendLine("                for (int oi = 0; oi < options.Count; oi++)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    if (oi > 0) optStr += \",\";");
                    sb.AppendLine("                    optStr += options[oi].ToString();");
                    sb.AppendLine("                }");
                    // R22 패치 1: 미매치 패스(-1)를 명시 규칙의 -> 0 과 로그에서 구분한다 (R22 P0-1 진단 재발 방지).
                    sb.AppendLine("            string optIdx = idx < 0 ? \"-1(pass)\" : idx.ToString();");
                    sb.AppendLine("            if (_logJsonl) LogLine(\"{\\\"ts\\\":\\\"\" + DateTime.Now.ToString(\"yyyy-MM-ddTHH:mm:ss\") + \"\\\",\\\"type\\\":\\\"option\\\",\\\"card\\\":\\\"\" + (Card != null ? Card.Id.ToString() : \"-\") + \"\\\",\\\"n\\\":\" + (options != null ? options.Count : 0) + \",\\\"opts\\\":[\" + optStr + \"],\\\"index\\\":\" + idx.ToString() + \"}\");   // P1-9: JSONL (index 는 숫자 유지)");
                    sb.AppendLine("            else LogLine(\"[AI-EDITOR] option card=\" + (Card != null ? Card.Id.ToString() : \"-\") + \" n=\" + (options != null ? options.Count : 0) + \" opts=[\" + optStr + \"] -> \" + optIdx + StateStr());   // B-27 + 상태 (음수는 -1(pass) = 엔진 preselected/default 위임)");
                    sb.AppendLine("            return idx;");
                }
                else if (!done) sb.AppendLine("            return base.OnSelectOption(options);   // 조건 불충족 → 기본 동작");
                sb.AppendLine("        }");
            }

            if (announceRules.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("        public override int OnAnnounceCard(IList<int> avail)");
                sb.AppendLine("        {");
                bool done = false;
                foreach (var r in announceRules)
                {
                    var gate = ChoiceGate(r);
                    if (gate == null)
                    {
                        if (r.Card > 0)
                        {
                            sb.AppendLine("            for (int i = 0; i < avail.Count; i++)");
                            sb.AppendLine($"                if (avail[i] == {r.Card}) return avail[i];");
                        }
                        sb.AppendLine("            return avail.Count > 0 ? avail[0] : 0;");
                        done = true;
                        break;
                    }
                    sb.AppendLine("            if (" + gate + ")");
                    sb.AppendLine("            {");
                    if (r.Card > 0)
                    {
                        sb.AppendLine("                for (int i = 0; i < avail.Count; i++)");
                        sb.AppendLine($"                    if (avail[i] == {r.Card}) return avail[i];");
                    }
                    sb.AppendLine("                return avail.Count > 0 ? avail[0] : 0;");
                    sb.AppendLine("            }");
                }
                if (!done) sb.AppendLine("            return base.OnAnnounceCard(avail);   // 조건 불충족 → 기본 동작");
                sb.AppendLine("        }");
            }

            // 존 선택: 소환 존/열 회피가 같은 메서드를 쓰므로, 그때는 헬퍼만 만들고 위에서 호출한다 (중복 정의 방지)
            if (!p.CompatBase && placeRules.Count > 0)
            {
                bool mergedPlace = zoneActions.Count > 0 || avoidColumnCard > 0 || hasTokenPlace || hasCustomSelectPlace;
                if (!mergedPlace)
                {
                    sb.AppendLine();
                    sb.AppendLine("        // ---- 선택 규칙: 존 선택 ----");
                    sb.AppendLine("        public override int OnSelectPlace(" + (ctx.IsIceygo ? "int" : "long") + " cardId, int player, CardLocation location, int available)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            int ruleZone = SelectZoneByRule(cardId, player, location, available);");
                    sb.AppendLine("            if (ruleZone >= 0) return ruleZone;   // ② 선택 규칙(조건 포함)이 먼저");
                    sb.AppendLine("            return base.OnSelectPlace(cardId, player, location, available);");
                    sb.AppendLine("        }");
                }
                sb.AppendLine();
                sb.AppendLine("        // ② 존 선택 규칙 — 조건을 순서대로 검사, 모두 불충족이면 -1 (기본 동작)");
                sb.AppendLine("        private int SelectZoneByRule(" + (ctx.IsIceygo ? "int" : "long") + " cardId, int player, CardLocation location, int available)");
                sb.AppendLine("        {");
                bool done = false;
                foreach (var r in placeRules)
                {
                    var gate = ChoiceGate(r);
                    if (gate != null)
                    {
                        sb.AppendLine("            if (" + gate + ")");
                        sb.AppendLine("            {");
                    }
                    if (r.PlaceIndex <= 0 || string.Equals(r.Position, "first", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine("            for (int i = 0; i < 7; i++)");
                        sb.AppendLine("                if ((available & (1 << i)) != 0) return i;");
                        sb.AppendLine("            return 0;");
                    }
                    else
                    {
                        sb.AppendLine($"            if ((available & (1 << {r.PlaceIndex})) != 0) return {r.PlaceIndex};");
                        sb.AppendLine("            for (int i = 0; i < 7; i++)");
                        sb.AppendLine("                if ((available & (1 << i)) != 0) return i;");
                        sb.AppendLine("            return 0;");
                    }
                    if (gate != null) sb.AppendLine("            }");
                    else { done = true; break; }
                }
                if (!done) sb.AppendLine("            return -1;   // 조건 불충족 → 기본 존 선택");
                sb.AppendLine("        }");
            }

            // 표시형식: 소환 표시형식(공격/수비)이 같은 메서드를 쓰므로, 그때는 헬퍼만 만들고 위에서 호출한다
            if (positionRules.Count > 0)
            {
                // B-40: OnSelectPosition 오버라이드는 위에서 항상 생성되므로(토큰 규칙), 여기서는 헬퍼만 만든다
                sb.AppendLine();
                sb.AppendLine("        // ② 표시형식 규칙 — 조건을 순서대로 검사, 모두 불충족이면 -1 (기본 동작)");
                sb.AppendLine("        private int SelectPositionByRule(int cardId, IList<CardPosition> positions)");
                sb.AppendLine("        {");
                bool done = false;
                foreach (var r in positionRules)
                {
                    // 2026-12-28: OnSelectPosition 은 카드 ID(cardId)만 주므로 whenCard 는 cardId 일치(별칭 포함)로 판정한다.
                    //   이전에는 ChoiceGate(조건)만 봐서 whenCard 를 무시하고 모든 몬스터에 규칙을 적용했다.
                    var parts = new List<string>();
                    if (r.WhenCard > 0) parts.Add(IdEqOr("cardId", r.WhenCard));
                    var gate = ChoiceGate(r);
                    if (gate != null) parts.Add(gate);
                    if (parts.Count > 0)
                    {
                        sb.AppendLine("            if (" + string.Join(" && ", parts) + ")");
                        sb.AppendLine("            {");
                    }
                    if (string.Equals(r.Position, "defence", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine("            for (int i = 0; i < positions.Count; i++)");
                        sb.AppendLine("                if (positions[i] == CardPosition.FaceUpDefence || positions[i] == CardPosition.FaceDownDefence) return (int)positions[i];");
                        sb.AppendLine("            return positions.Count > 0 ? (int)positions[0] : (int)CardPosition.FaceUpDefence;");
                    }
                    else
                    {
                        sb.AppendLine("            for (int i = 0; i < positions.Count; i++)");
                        sb.AppendLine("                if (positions[i] == CardPosition.FaceUpAttack || positions[i] == CardPosition.FaceDownAttack) return (int)positions[i];");
                        sb.AppendLine("            return positions.Count > 0 ? (int)positions[0] : (int)CardPosition.FaceUpAttack;");
                    }
                    if (parts.Count > 0) sb.AppendLine("            }");
                    else { done = true; break; }
                }
                if (!done) sb.AppendLine("            return -1;   // 조건 불충족 → 기본 표시형식");
                sb.AppendLine("        }");
            }

            // ---- 도우미 ----
            // (allConds 는 GenerateCore 초반에 이미 수집했다 — P1-5/P1-6/P2-1)
            bool needBest = allConds.Any(c => c.Kind == "enemyBestAttack" || c.Kind == "myBestAttack" || c.Kind == "bestAttackDiff");
            bool needBestDefense = allConds.Any(c => c.Kind == "enemyBestDefense" || c.Kind == "bestAttackVsDefenseDiff");   // 2026-11-01
            bool needOnField = allConds.Any(c => c.Kind == "hasOnField") || triggers.Count > 0;
            bool needAttacking = allConds.Any(c => c.Kind == "enemyAttackingCount");
            bool needFaceUp = allConds.Any(c => c.Kind == "enemyFaceUpCount" || c.Kind == "myFaceUpCount");
            bool needFaceUpMonster = allConds.Any(c => c.Kind == "enemyFaceUpMonsterCount" || c.Kind == "myFaceUpMonsterCount");   // B-77
            bool needExtraMonster = allConds.Any(c => c.Kind == "fieldHasExtraMonster");   // 2026-11-02 (A)
            bool needFaceDown = allConds.Any(c => c.Kind == "enemyFaceDownCount" || c.Kind == "myFaceDownCount");
            bool needFaceUpSpell = allConds.Any(c => c.Kind == "enemyFaceUpSpellCount");   // 2026-11-01
            bool needSetSpell = allConds.Any(c => c.Kind == "mySetCount");   // 2026-10-30
            // 2026-11-01: 파괴 가능 몬스터 수 (파괴 내성만 제외)
            bool needDestructible = allConds.Any(c => c.Kind == "enemyDestructibleCount" || c.Kind == "myDestructibleCount");
            bool needEffectDestructible = allConds.Any(c => c.Kind == "myEffectDestructibleCount");   // R20 항목 9-2
            bool needFacedownCard = allConds.Any(c => c.Kind == "fieldHasFacedownCard" || c.Kind == "hasInHandOrSet");   // 2026-11-01
            bool needHandOrSet = allConds.Any(c => c.Kind == "hasInHandOrSet");
            bool needCardCount = allConds.Any(c => c.Kind == "cardCount");   // 2026-11-02
            bool needXyzMats = allConds.Any(c => c.Kind == "xyzMaterialAtLeast");   // 2026-11-01
            bool needLevel = allConds.Any(c => c.Kind == "fieldHasLevel");
            bool needLevelCount = allConds.Any(c => c.Kind == "fieldLevelCount");   // B-20
            bool needEmz = allConds.Any(c => c.Kind == "fieldCardInEmz");           // B-20
            bool needMonsterZoneCard = allConds.Any(c => c.Kind == "fieldCardInMonsterZone");   // 2026-11-02
            bool needPendulum = allConds.Any(c => c.Kind == "fieldHasPendulum" || c.Kind == "pendulumScale");   // N-6
            bool needRank = allConds.Any(c => c.Kind == "fieldHasRank");
            bool needLink = allConds.Any(c => c.Kind == "fieldHasLink");
            bool needRace = allConds.Any(c => c.Kind == "fieldHasRace");
            bool needThemeRaceXyz = allConds.Any(c => c.Kind == "fieldHasThemeRaceXyz");   // B-21
            bool needTuner = allConds.Any(c => c.Kind == "fieldHasTunerLevel");
            bool needEvents = allConds.Any(c => EventId(c.Kind) >= 0);
            bool needTheme = allConds.Any(c => c.Kind == "fieldHasTheme" || c.Kind == "handHasTheme" || c.Kind == "gyHasTheme");
            bool needThemeMonster = allConds.Any(c => c.MonsterOnly &&
                (c.Kind == "fieldHasTheme" || c.Kind == "handHasTheme" || c.Kind == "gyHasTheme"));
            bool needSetcode = needTheme || themePickRules.Count > 0 || needThemeRaceXyz || forbidThemeSummon.Count > 0;   // B-26 포함
            // B-32: 테마 조건에 제외 카드가 붙었는가
            bool needExtraHas = allConds.Any(c => c.Kind == "extraHas");   // 2026-10-29
            bool needThemeExcept = allConds.Any(c => (c.Kind == "handHasTheme" || c.Kind == "gyHasTheme" || c.Kind == "fieldHasTheme")
                                                     && c.ExcludeCards != null && c.ExcludeCards.Count > 0);
            bool needOppAct = allConds.Any(c => c.Kind == "oppMonsterActivated" || c.Kind == "oppSpellActivated" || c.Kind == "oppTrapActivated");
            bool needMyAct = allConds.Any(c => c.Kind == "myCardActivated" || c.Kind == "myHandActivated");
            bool needPick = listChoices.Count > 0;

            // B-29 / P1-7: 내성 몹 제외 필터가 필요한가 (목록형 콜백 전체)
            //   SelectCard 는 전역 기본값(auto)을 따르고, 그 외 목록형 콜백은 규칙별 명시(on/off)만 적용한다.
            bool needResistFilter = choices.Any(c => IsListCallback(c.On) && (
                c.EffectiveResistantMode == "on"
                || (EffectiveCallback(c.On) == "SelectCard" && c.EffectiveResistantMode != "off" && p.SkipResistantGlobal)));
            // 2026-10-30: 효과 무효 카드 제외 필터가 필요한가 (P1-7: 목록형 콜백 전체)
            bool needDisabledFilter = choices.Any(c => IsListCallback(c.On) && c.SkipDisabled);
            // 2026-10-30: 뒷면 제외 / 앞면만 (skipFaceDown · onlyFaceUp) — P1-7 확장
            bool needFaceDownFilter = choices.Any(c => IsListCallback(c.On) && c.SkipFaceDown);
            bool needFaceUpFilter = choices.Any(c => IsListCallback(c.On) && c.OnlyFaceUp);
            bool needEnemyOnlyFilter = choices.Any(c => IsListCallback(c.On) && c.OnlyEnemy);   // B-77 (2026-11-02)
            // R11: preferDisabled — 목록형 콜백에서 무효(또는 onlyEnemy=정상) 우선 선택 헬퍼 방출 게이트
            bool needPreferDisabled = choices.Any(c => IsListCallback(c.On) && c.PreferDisabled && !c.SkipDisabled);
            // 2026-10-30: 대상 기준 무효 판정 (chainLastDisabled / chainHasDisabled) — 쓰는 것만 배출
            bool needChainLastDisabled = allConds.Any(c => c.Kind == "chainLastDisabled");
            bool needChainHasDisabled = allConds.Any(c => c.Kind == "chainHasDisabled");
            // 2026-11-01: 체인 마지막 = 상대 필드 몬스터 판정 (뵐러/포영 게이트)
            bool needChainLastMonster = allConds.Any(c => c.Kind == "chainLastEnemyFieldMonster");

            sb.AppendLine();
            if (needBest) sb.Append(StaticHelper("BestAttack", "int", "ClientField f",
                "            int best = 0;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && c.Attack > best) best = c.Attack;",
                "            }",
                "            return best;"));

            // 2026-11-01: 최고 수비력 — **수비 표시 몬스터만** 센다. 공격 표시의 DEF 를 쓰면 오탐(이길 수 있는데 못 뚫는다고 판단)
            if (needBestDefense) sb.Append(StaticHelper("BestDefense", "int", "ClientField f",
                "            int best = 0;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && c.IsDefense() && c.Defense > best) best = c.Defense;   // 수비 표시만",
                "            }",
                "            return best;"));

            if (needAttacking) sb.Append(StaticHelper("CountAttacking", "int", "ClientField f",
                "            int n = 0;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && c.IsAttack()) n++;",
                "            }",
                "            return n;"));

            if (needFaceUp) sb.Append(StaticHelper("CountFaceUp", "int", "ClientField f",
                "            int n = 0;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && ((int)c.Position & 0x5) != 0) n++;   // 앞면: 공격(0x1)/수비(0x4)",
                "            }",
                "            for (int i = 0; i < f.SpellZone.Length; i++)",
                "            {",
                "                ClientCard c = f.SpellZone[i];",
                "                if (c != null && ((int)c.Position & 0x5) != 0) n++;",
                "            }",
                "            return n;"));

            if (needExtraMonster) sb.Append(StaticHelper("FieldHasExtraMonster", "bool", "ClientField f",
                "            if (f == null) return false;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null) continue;",
                "                if ((c.Type & 0x40) != 0) return true;        // 융합",
                "                if ((c.Type & 0x2000) != 0) return true;      // 싱크로",
                "                if ((c.Type & 0x800000) != 0) return true;    // 엑시즈",
                "                if ((c.Type & 0x4000000) != 0) return true;   // 링크",
                "            }",
                "            return false;"));
            if (needFaceUpMonster) sb.Append(StaticHelper("CountFaceUpMonster", "int", "ClientField f",
                "            int n = 0;",
                "            if (f == null) return 0;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null) continue;",
                "                if (((int)c.Position & 0x5) == 0) continue;   // 뒷면 제외",
                "                if ((c.Type & 0x4000) != 0) continue;          // 토큰 제외(소재로 못 쓴다)",
                "                n++;",
                "            }",
                "            return n;"));
            if (needFaceDown) sb.Append(StaticHelper("CountFaceDown", "int", "ClientField f",
                "            int n = 0;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && ((int)c.Position & 0xA) != 0) n++;   // 뒷면: 세트(0x2/0x8)",
                "            }",
                "            for (int i = 0; i < f.SpellZone.Length; i++)",
                "            {",
                "                ClientCard c = f.SpellZone[i];",
                "                if (c != null && ((int)c.Position & 0xA) != 0) n++;",
                "            }",
                "            return n;"));

            // 2026-11-01: 앞면 마법/함정 수(지속·필드·장착) — 마함존만, 앞면(0x5)
            if (needFaceUpSpell) sb.Append(StaticHelper("CountFaceUpSpell", "int", "ClientField f",
                "            int n = 0;",
                "            if (f == null || f.SpellZone == null) return 0;",
                "            for (int i = 0; i < f.SpellZone.Length; i++)",
                "            {",
                "                ClientCard c = f.SpellZone[i];",
                "                if (c != null && ((int)c.Position & 0x5) != 0) n++;   // 앞면",
                "            }",
                "            return n;"));

            // 2026-10-30: 세트(뒷면) 마법/함정 수 — CountFaceDown 은 몬스터존까지 세므로 따로 둔다
            if (needSetSpell) sb.Append(StaticHelper("CountSetSpell", "int", "ClientField f",
                "            int n = 0;",
                "            if (f == null || f.SpellZone == null) return 0;",
                "            for (int i = 0; i < f.SpellZone.Length; i++)",
                "            {",
                "                ClientCard c = f.SpellZone[i];",
                "                if (c != null && ((int)c.Position & 0xA) != 0) n++;   // 뒷면(세트)",
                "            }",
                "            return n;"));

            // 2026-11-01: 파괴 가능한 몬스터 수 — '파괴 내성'(IsMonsterInvincible)만 제외한다.
            //   대상 내성(IsShouldNotBeTarget)과는 별개: 파괴는 대상 지정이 아니므로 내성 종류가 다르다.
            //   IsMonsterInvincible 은 Controller 로 목록이 갈리므로(내=A/Bot, 상대=Enemy) 필드와 카드가 일치해야 정확하다.
            // 2026-11-01: 카드 효과로 파괴 불가 — WindBot 내장 목록 + **사용자 목록**(DestructibleImmuneCards)
            if (needEffectImmune) EmitEffectImmuneHelper(sb, p);   // 2026-11-02: 효과 면역 카드 대상 제외
            if (needNegateVsImmune) EmitNegateVsImmuneHelper(sb, p);   // 2026-11-02: 무효화 카드 발동 차단
            if (needDestroyVsImmune) EmitDestroyVsImmuneHelper(sb, p);   // 2026-11-02: 파괴 카드 발동 차단

            if (needDestructible || needEffectDestructible || p.SkipDestructImmuneOnDestroy || needDestroyVsImmune)
            {
                var immuneIds = new List<int>();
                foreach (var iid in (p.DestructibleImmuneCards ?? new List<int>()))
                    foreach (var aid in AliasIds(iid))
                        if (!immuneIds.Contains(aid)) immuneIds.Add(aid);

                sb.AppendLine("        // 2026-11-01: 카드 효과로 파괴 불가 (WindBot 내장 + 사용자 목록)");
                sb.AppendLine("        private static bool IsDestructionImmune(ClientCard c)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (c == null) return false;");
                sb.AppendLine("            if (c.IsMonsterInvincible()) return true;");
                if (immuneIds.Count > 0)
                    sb.AppendLine("            return " + string.Join(" || ", immuneIds.Select(x => "c.IsCode(" + x + ")").ToArray()) + ";");
                else
                    sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();

                if (needDestructible) sb.Append(StaticHelper("CountDestructible", "int", "ClientField f",
                    "            int n = 0;",
                    "            if (f == null || f.MonsterZone == null) return 0;",
                    "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                    "            {",
                    "                ClientCard c = f.MonsterZone[i];",
                    "                if (c == null) continue;",
                    "                if (IsDestructionImmune(c)) continue;   // 내장 + 사용자 목록",
                    "                n++;",
                    "            }",
                    "            return n;"));

                // R20 항목 9-2: 내 필드 "효과로 파괴 가능한" 몬스터 수 — 파괴내성 + 사용자 목록 + CDB 자동 내성(내 필드 Controller 무관) + 조건부 예외
                if (needEffectDestructible)
                {
                    sb.AppendLine("        // R20: 내 필드에서 '상대 효과로 파괴 가능한' 몬스터인가 (IsDestructionImmune + CDB 자동 내성 + 조건부 예외)");
                    sb.AppendLine("        private bool IsMyMonsterEffectDestructible(ClientCard m)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (m == null) return false;");
                    sb.AppendLine("            if (m.IsCode(60465049))   // 사이코 엔드 퍼니셔: 내 LP <= 상대 LP & 앞면 & !무효 일 때만 상대 효과 면역(방향 보정)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                if (m.IsFaceup() && !m.IsDisabled() && Bot != null && Enemy != null && Bot.LifePoints <= Enemy.LifePoints) return false;");
                    sb.AppendLine("                return true;");
                    sb.AppendLine("            }");
                    sb.AppendLine("            if (IsDestructionImmune(m)) return false;");
                    sb.AppendLine("            if (m.IsCode(101403073) || m.IsCode(10000090) || m.IsCode(10000091)) return false;");
                    sb.AppendLine("            if (m.IsFaceup() && !m.IsDisabled())");
                    sb.AppendLine("            {");
                    sb.AppendLine("                if (Array.BinarySearch(AutoFullImmune, m.Id) >= 0) return false;");
                    sb.AppendLine("                if (Array.BinarySearch(AutoDestroyImmune, m.Id) >= 0) return false;");
                    sb.AppendLine("                if (Array.BinarySearch(AutoMonsterEffectImmune, m.Id) >= 0) return false;");
                    sb.AppendLine("                if (m.IsCode(22850702)) return false;   // 카오스 앙헬: 몬스터 효과 면역");
                    sb.AppendLine("            }");
                    sb.AppendLine("            return true;");
                    sb.AppendLine("        }");
                    sb.AppendLine("        private int CountMyEffectDestructible()");
                    sb.AppendLine("        {");
                    sb.AppendLine("            int cnt = 0;");
                    sb.AppendLine("            if (Bot == null || Bot.MonsterZone == null) return 0;");
                    sb.AppendLine("            for (int i = 0; i < Bot.MonsterZone.Length; i++)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                ClientCard m = Bot.MonsterZone[i];");
                    sb.AppendLine("                if (m != null && IsMyMonsterEffectDestructible(m)) cnt++;");
                    sb.AppendLine("            }");
                    sb.AppendLine("            return cnt;");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                }

                if (p.SkipDestructImmuneOnDestroy)
                {
                    sb.AppendLine("        // 2026-11-01: 파괴 선택(hint=Destroy)에서 '파괴되지 않는 카드' 제외 — 전부 불가면 원본 유지(엔진 최소 선택 보장)");
                    sb.AppendLine("        private static IList<ClientCard> FilterDestructImmune(IList<ClientCard> cards, int min)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (cards == null) return cards;");
                    sb.AppendLine("            List<ClientCard> keep = new List<ClientCard>();");
                    sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                ClientCard c = cards[i];");
                    sb.AppendLine("                if (c == null) continue;");
                    sb.AppendLine("                if (IsDestructionImmune(c)) continue;");
                    sb.AppendLine("                keep.Add(c);");
                    sb.AppendLine("            }");
                    sb.AppendLine("            if (keep.Count < min || keep.Count == 0) return cards;   // 파괴 불가뿐 → 원본(최소 선택 보장)");
                    if (p.DebugEffectLog)
                        sb.AppendLine("            if (keep.Count != cards.Count) LogLine(\"[AI-EDITOR] destruct-immune before=\" + cards.Count.ToString() + \" after=\" + keep.Count.ToString());");
                    sb.AppendLine("            return keep;");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                }
            }

            // 2026-11-01: 필드에 **뒷면(세트)** 으로 있는 특정 카드 — hasOnField 는 앞/뒤면을 구분하지 않는다.
            //   예: "패에 반짝임이 있거나 필드에 세트된 반짝임이 있으면" 같은 조건.
            if (needFacedownCard) sb.Append(StaticHelper("FieldHasFacedownCard", "bool", "ClientField f, int code",
                "            if (f == null) return false;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && c.IsCode(code) && c.IsFacedown()) return true;",
                "            }",
                "            for (int i = 0; i < f.SpellZone.Length; i++)",
                "            {",
                "                ClientCard c = f.SpellZone[i];",
                "                if (c != null && c.IsCode(code) && c.IsFacedown()) return true;",
                "            }",
                "            return false;"));

            if (needHandOrSet) sb.Append(StaticHelper("HasInHandOrSet", "bool", "ClientField f, int code",
                "            if (f == null) return false;",
                "            if (f.HasInHand(code)) return true;",
                "            return FieldHasFacedownCard(f, code);"));

            // 2026-11-01: 필드의 특정 엑시즈가 소재 N개 이상인지 (갤럭시 라인: 안티매터 = 소재 3+)
            if (needXyzMats) sb.Append(StaticHelper("XyzMaterialAtLeast", "bool", "ClientField f, int code, int n",
                "            if (f == null || f.MonsterZone == null) return false;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null || !c.IsCode(code)) continue;",
                ctx.IsIceygo ? "                if (c.OverlayCount >= n) return true;" : "                if (c.Overlays != null && c.Overlays.Count >= n) return true;",
                "            }",
                "            return false;"));

            if (needOnField) sb.Append(StaticHelper("OnField", "bool", "ClientField f, int code",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && c.IsCode(code)) return true;",
                "            }",
                "            for (int i = 0; i < f.SpellZone.Length; i++)",
                "            {",
                "                ClientCard c = f.SpellZone[i];",
                "                if (c != null && c.IsCode(code)) return true;",
                "            }",
                "            return false;"));

            if (needLevel) sb.Append(StaticHelper("FieldHasLevel", "bool", "ClientField f, int level",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null) continue;",
                "                if (level == 0 ? c.Level > 0 : c.Level == level) return true;",
                "            }",
                "            return false;"));

            if (needRank) sb.Append(StaticHelper("FieldHasRank", "bool", "ClientField f, int rank",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null) continue;",
                "                if (rank == 0 ? c.Rank > 0 : c.Rank == rank) return true;",
                "            }",
                "            return false;"));

            if (needLink) sb.Append(StaticHelper("FieldHasLink", "bool", "ClientField f, int link",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null) continue;",
                "                if (link == 0 ? c.LinkCount > 0 : c.LinkCount == link) return true;",
                "            }",
                "            return false;"));

            if (needRace) sb.Append(StaticHelper("FieldHasRace", "bool", "ClientField f, int race",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null) continue;",
                "                if (race == 0 || c.HasRace((CardRace)race)) return true;",
                "            }",
                "            return false;"));

            if (needTuner) sb.Append(StaticHelper("FieldHasTuner", "bool", "ClientField f, int level",
                "            if (f == null || f.MonsterZone == null) return false;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null || !c.HasType(CardType.Tuner)) continue;",
                "                if (level == 0 || c.Level == level) return true;",
                "            }",
                "            return false;"));
            // B-20: 엑스트라 몬스터 존(MonsterZone 마지막 2칸)에 특정 카드가 있는지
            if (needEmz) sb.Append(StaticHelper("FieldHasCardInEmz", "bool", "ClientField f, int code",
                "            if (f == null || f.MonsterZone == null) return false;",
                "            int start = f.MonsterZone.Length - 2;   // EMZ = 마지막 2칸 (EDOPro 는 7칸 = 메인 5 + 엑몹 2)",
                "            if (start < 0) start = 0;",
                "            for (int i = start; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && c.IsCode(code)) return true;",
                "            }",
                "            return false;"));
            // 2026-11-02: 몬스터존(메인 5 + 엑몹 2)에 특정 카드가 있는지 — 갓 슬라임처럼 함정→몬스터 카드 판정용
            if (needMonsterZoneCard) sb.Append(StaticHelper("FieldHasCardInMonsterZone", "bool", "ClientField f, int code",
                "            if (f == null || f.MonsterZone == null) return false;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c != null && c.IsCode(code)) return true;",
                "            }",
                "            return false;"));
            // B-20: 필드에서 특정 레벨 몬스터가 몇 장인지 (level 0 = 레벨 무관 = 모든 몬스터)
            if (needLevelCount) sb.Append(StaticHelper("CountLevels", "int", "ClientField f, int level, bool onlyMonster",
                "            if (f == null || f.MonsterZone == null) return 0;",
                "            int n = 0;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null) continue;",
                "                if ((c.Type & 0x800000) != 0) continue;    // 엑시즈는 레벨 없음(랭크)",
                "                if ((c.Type & 0x4000000) != 0) continue;   // 링크는 레벨 없음",
                "                if (onlyMonster && (c.Data == null || (c.Data.Type & 0x1) == 0)) continue;",
                "                if (level == 0 ? c.Level > 0 : c.Level == level) n++;",
                "            }",
                "            return n;"));
            // N-6: 펜듈럼 — P존(마함존 0·4) 카드 수와 스케일 범위 (ClientCard.LScale/RScale)
            // R14b W-3: iceygo SpellZone 은 8칸(0~4 S/T, 5 필드, 6~7 P존) → 전체 순회. legacy 는 i < 5 유지.
            string pendLoop = ctx.IsIceygo ? "            for (int i = 0; i < f.SpellZone.Length; i++)" : "            for (int i = 0; i < f.SpellZone.Length && i < 5; i++)";
            if (needPendulum) sb.Append(StaticHelper("PendulumCount", "int", "ClientField f",
                "            if (f == null || f.SpellZone == null) return 0;",
                "            int n = 0;",
                pendLoop,
                "            {",
                "                ClientCard c = f.SpellZone[i];",
                "                if (c != null && (c.Type & 0x1000000) != 0) n++;   // 펜듈럼",
                "            }",
                "            return n;"));
            if (needPendulum) sb.Append(StaticHelper("PendulumCovers", "bool", "ClientField f, int level",
                "            if (f == null || f.SpellZone == null) return false;",
                "            int low = 99, high = 0;",
                pendLoop,
                "            {",
                "                ClientCard c = f.SpellZone[i];",
                "                if (c == null || (c.Type & 0x1000000) == 0) continue;",
                "                if (c.LScale > 0 && c.LScale < low) low = c.LScale;",
                "                if (c.RScale > 0 && c.RScale > high) high = c.RScale;",
                "            }",
                "            return high > low && level > low && level < high;   // 스케일 사이(양 끝 제외)"));
            // B-21: 같은 카드가 테마 + 종족 + 엑시즈를 모두 만족하는지 (0 = 해당 검사 생략)
            if (needThemeRaceXyz) sb.Append(StaticHelper("FieldHasThemeRaceXyz", "bool", "ClientField f, int theme, ulong race",
                "            if (f == null || f.MonsterZone == null) return false;",
                "            for (int i = 0; i < f.MonsterZone.Length; i++)",
                "            {",
                "                ClientCard c = f.MonsterZone[i];",
                "                if (c == null || c.Data == null) continue;",
                "                if ((c.Type & 0x800000) == 0) continue;              // 엑시즈",
                // R17: iceygo ClientCard.Race 는 int(legacy 는 ulong) → C#5 양타깃 공용 안전 캐스팅 (CS0019 방지)
                "                if (race != 0 && (((ulong)(uint)c.Race) & race) == 0) continue;     // 종족 (0 = 무관)",
                "                if (theme != 0 && !HasSetcode(c, theme)) continue;   // 테마 (0 = 무관)",
                "                return true;",
                "            }",
                "            return false;"));
            if (needSetcode) EmitHasSetcodeHelper(sb, ctx.IsIceygo);
            if (needResistFilter) EmitResistFilterHelper(sb, debugLog, ctx.IsIceygo);
            if (needDisabledFilter) EmitDisabledFilterHelper(sb, debugLog);
            if (needFaceDownFilter || needFaceUpFilter || needEnemyOnlyFilter) EmitFaceFilterHelpers(sb, needFaceDownFilter, needFaceUpFilter, needEnemyOnlyFilter, debugLog);   // 2026-10-30 (B-77 상대만)
            if (needEffectUsed) EmitEffectUsedHelpers(sb, debugLog);   // 2026-11-01: 이번 턴 효과 사용 몬스터
            if (needChainLastDisabled || needChainHasDisabled) EmitChainDisabledHelpers(sb, needChainLastDisabled, needChainHasDisabled);   // 2026-10-30
            if (needChainLastMonster) EmitChainLastMonsterHelper(sb);   // 2026-11-01: 체인 마지막 = 상대 필드 몬스터
            if (needPick) EmitAttackTargetHelper(sb, ctx.IsIceygo);   // B-35: 공격 대상 기본 정책 (+ R11 iceygo 공격 대상 패리티)
            if (needTheme) EmitThemeHelpers(sb, needThemeMonster);
            if (needThemeExcept) EmitThemeExceptHelpers(sb);   // B-32
            if (needExtraHas) EmitExtraHasHelper(sb);
            if (needDeckHas) EmitDeckHasHelpers(sb, ctx.IsIceygo);   // P1-5: hasInDeck / deckCardCount (R14b C-1 iceygo 분기)
            if (needMyAct) EmitMyActivatedHelper(sb);
            if (needOppAct) EmitOppActivatedHelper(sb);
            if (needEvents) EmitEventCounters(sb);
            // R17: rawMembers 전용 래퍼 — Duel.LastChainTargets 는 iceygo 전용(legacy ExecutorBase 에 없음).
            //   rawMembers 가 CommonGetLastChainTargets(...) 를 쓰고, 직접 선언하지 않은 경우에만 1회 방출한다(중복 선언 0).
            bool needLastChainTargets = !string.IsNullOrEmpty(p.RawMembers)
                && Regex.IsMatch(p.RawMembers, @"\bCommonGetLastChainTargets\s*\(")
                && !Regex.IsMatch(p.RawMembers, @"\bIList\s*<\s*ClientCard\s*>\s+CommonGetLastChainTargets\s*\(");
            if (needLastChainTargets)
            {
                // iceygo Duel.LastChainTargets 는 인스턴스 속성 → static 헬퍼는 CS0120 이므로 인스턴스 메서드로 방출한다.
                sb.AppendLine("        // R17: rawMembers 전용 래퍼 — Duel.LastChainTargets 는 iceygo 전용(legacy ExecutorBase 에 없음)");
                sb.AppendLine("        private IList<ClientCard> CommonGetLastChainTargets()");
                sb.AppendLine("        {");
                sb.AppendLine(ctx.IsIceygo
                    ? "            return Duel.LastChainTargets;"
                    : "            return null;   // legacy: Duel.LastChainTargets 미지원");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (needPick)
            {
                var codeMatchGroups = choices.Where(ch => ch != null && ch.Pick == "codeMatch" && ch.Card > 0)
                    .Select(ch => ch.Card).Distinct()
                    .Select(AliasIds)
                    .Where(g => g.Count > 1)
                    .ToList();
                if (codeMatchGroups.Count > 0) EmitAliasCodeMatchHelper(sb, codeMatchGroups);

                sb.AppendLine("        // policy: 0=목록순 1=공격력↓ 2=공격력↑ 3=수비력↓ 4=레벨↑ 5=특정카드우선");
            // 2026-11-02: 특정 카드의 (패 + 필드 + 묘지 + 제외) 합계 — 덱 레시피 장수와 비교해 "덱에 남았는지" 판정용
            if (needCardCount)
            {
                bool useAlias = codeMatchGroups.Count > 0;
                string match = useAlias ? "IsCodeAlias(c, code)" : "c.IsCode(code)";
                sb.Append(StaticHelper("CountCard", "int", "ClientField f, int code",
                    "            if (f == null) return 0;",
                    "            int n = 0;",
                    "            if (f.Hand != null) for (int i = 0; i < f.Hand.Count; i++) { ClientCard c = f.Hand[i]; if (c != null && " + match + ") n++; }",
                    "            for (int i = 0; i < f.MonsterZone.Length; i++) { ClientCard c = f.MonsterZone[i]; if (c != null && " + match + ") n++; }",
                    "            for (int i = 0; i < f.SpellZone.Length; i++) { ClientCard c = f.SpellZone[i]; if (c != null && " + match + ") n++; }",
                    "            if (f.Graveyard != null) for (int i = 0; i < f.Graveyard.Count; i++) { ClientCard c = f.Graveyard[i]; if (c != null && " + match + ") n++; }",
                    "            if (f.Banished != null) for (int i = 0; i < f.Banished.Count; i++) { ClientCard c = f.Banished[i]; if (c != null && " + match + ") n++; }",
                    "            return n;"));
            }
                sb.AppendLine("        private static IList<ClientCard> Pick(IList<ClientCard> cards, int max, int policy, int code)");
                sb.AppendLine("        {");
                sb.AppendLine("            List<ClientCard> pool = new List<ClientCard>(cards);");
                sb.AppendLine("            if (policy == 1) pool.Sort(delegate(ClientCard a, ClientCard b) { return b.Attack.CompareTo(a.Attack); });");
                sb.AppendLine("            else if (policy == 2) pool.Sort(delegate(ClientCard a, ClientCard b) { return a.Attack.CompareTo(b.Attack); });");
                sb.AppendLine("            else if (policy == 3) pool.Sort(delegate(ClientCard a, ClientCard b) { return b.Defense.CompareTo(a.Defense); });");
                sb.AppendLine("            else if (policy == 4) pool.Sort(delegate(ClientCard a, ClientCard b) { return a.Level.CompareTo(b.Level); });");
                sb.AppendLine("            List<ClientCard> picked = new List<ClientCard>();");
                sb.AppendLine("            if (code > 0)");
                sb.AppendLine("            {");
                sb.AppendLine("                for (int i = 0; i < pool.Count && picked.Count < max; i++)");
                sb.AppendLine("                    if (" + (codeMatchGroups.Count > 0 ? "IsCodeAlias(pool[i], code)" : "pool[i].IsCode(code)") + ") picked.Add(pool[i]);");
                sb.AppendLine("            }");
                sb.AppendLine("            for (int i = 0; i < pool.Count && picked.Count < max; i++)");
                sb.AppendLine("                if (!picked.Contains(pool[i])) picked.Add(pool[i]);");
                sb.AppendLine("            return picked;");
                sb.AppendLine("        }");
                sb.AppendLine();
                if (needPreferDisabled)
                {
                    // R11: preferDisabled — 정책 키 우선, 동률(또는 policy 0/5)에서 무효(onlyEnemy=정상) 우선, 원본 인덱스로 결정적 안정 정렬
                    string pdMatch = codeMatchGroups.Count > 0 ? "IsCodeAlias(cards[idx[i]], code)" : "cards[idx[i]].IsCode(code)";
                    sb.AppendLine("        // R11 preferDisabled: 정책 키 우선 + 동률 무효(onlyEnemy=정상) 우선 + 원본 순서 안정 유지");
                    sb.AppendLine("        private static IList<ClientCard> PickPreferDisabled(IList<ClientCard> cards, int max, int policy, int code, bool preferNormal)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            List<ClientCard> res = new List<ClientCard>();");
                    sb.AppendLine("            if (cards == null || cards.Count == 0 || max <= 0) return res;");
                    sb.AppendLine("            List<int> idx = new List<int>();");
                    sb.AppendLine("            for (int i = 0; i < cards.Count; i++) idx.Add(i);");
                    sb.AppendLine("            if (policy >= 1 && policy <= 4)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                idx.Sort(delegate(int a, int b)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    ClientCard ca = cards[a];");
                    sb.AppendLine("                    ClientCard cb = cards[b];");
                    sb.AppendLine("                    int cmp;");
                    sb.AppendLine("                    if (policy == 1) cmp = cb.Attack.CompareTo(ca.Attack);");
                    sb.AppendLine("                    else if (policy == 2) cmp = ca.Attack.CompareTo(cb.Attack);");
                    sb.AppendLine("                    else if (policy == 3) cmp = cb.Defense.CompareTo(ca.Defense);");
                    sb.AppendLine("                    else cmp = ca.Level.CompareTo(cb.Level);");
                    sb.AppendLine("                    if (cmp != 0) return cmp;");
                    sb.AppendLine("                    bool wa = preferNormal ? !ca.IsDisabled() : ca.IsDisabled();");
                    sb.AppendLine("                    bool wb = preferNormal ? !cb.IsDisabled() : cb.IsDisabled();");
                    sb.AppendLine("                    if (wa != wb) return wa ? -1 : 1;");
                    sb.AppendLine("                    return a.CompareTo(b);");
                    sb.AppendLine("                });");
                    sb.AppendLine("            }");
                    sb.AppendLine("            else");
                    sb.AppendLine("            {");
                    sb.AppendLine("                // policy 0(목록순)·5(codeMatch): 2-pass 안정 파티션(우선 그룹 먼저)");
                    sb.AppendLine("                List<int> ordered = new List<int>();");
                    sb.AppendLine("                for (int pass = 0; pass < 2; pass++)");
                    sb.AppendLine("                    for (int i = 0; i < cards.Count; i++)");
                    sb.AppendLine("                    {");
                    sb.AppendLine("                        bool w = preferNormal ? !cards[i].IsDisabled() : cards[i].IsDisabled();");
                    sb.AppendLine("                        if (pass == 0 ? w : !w) ordered.Add(i);");
                    sb.AppendLine("                    }");
                    sb.AppendLine("                idx = ordered;");
                    sb.AppendLine("            }");
                    sb.AppendLine("            if (code > 0)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                for (int i = 0; i < idx.Count && res.Count < max; i++)");
                    sb.AppendLine("                    if (" + pdMatch + ") res.Add(cards[idx[i]]);");
                    sb.AppendLine("            }");
                    sb.AppendLine("            for (int i = 0; i < idx.Count && res.Count < max; i++)");
                    sb.AppendLine("                if (!res.Contains(cards[idx[i]])) res.Add(cards[idx[i]]);");
                    sb.AppendLine("            return res;");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                }
            }

            // B-14: 테마 카드 우선 정책 헬퍼
            if (themePickRules.Count > 0) EmitThemePickHelpers(sb, themePickRules);

            // B-17: 발동 중인 카드(체인) 우선 정책 헬퍼
            if (chainPickRules.Count > 0) EmitChainPickHelpers(sb, chainPickRules);

            // B-22: 제외 카드 후보 필터 헬퍼 (SelectCard 전용)
            if (excludePickRules.Count > 0) EmitExcludeCodeHelpers(sb, excludePickRules);

            if (triggers.Count > 0)
            {
                var groupExprs = triggers.GroupBy(t => t.Group).OrderBy(g => g.Key)
                    .Select(g => "(" + GroupExpression(g.OrderBy(t => t.Priority).ToList()) + ")").ToList();
                sb.AppendLine("        private bool BuildComplete()");
                sb.AppendLine("        {");
                sb.AppendLine("            return " + string.Join(" || ", groupExprs) + ";");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            // LogForbid 도 **항상** 생성 — 금지 코드가 debugEffectLog 와 무관하게 호출한다
            {
                sb.AppendLine("        private void LogForbid(string kind, ClientCard target)");
                sb.AppendLine("        {");
                sb.AppendLine("            LogLine(\"[AI-EDITOR] forbid \" + kind + \" card=\" + (target != null ? target.Id.ToString() : \"-\") + \" ctrl=\" + (target != null ? target.Controller.ToString() : \"-\") + \" loc=\" + (target != null ? ((int)target.Location).ToString() : \"-\") + \" fdis=\" + FieldDisabledCount().ToString() + StateStr());");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
            if (debugLog)
            {
                sb.AppendLine("        // 효과번호 확인용 로그 (WindBot 콘솔에 표시)");
                sb.AppendLine("        private bool CheckActivate()");
                sb.AppendLine("        {");
                sb.AppendLine("            if (_logJsonl) LogLine(\"{\\\"ts\\\":\\\"\" + DateTime.Now.ToString(\"yyyy-MM-ddTHH:mm:ss\") + \"\\\",\\\"type\\\":\\\"activate\\\",\\\"card\\\":\\\"\" + (Card != null ? Card.Id.ToString() : \"?\") + \"\\\",\\\"name\\\":\\\"\" + JsonEsc(Card != null ? Card.Name : \"\") + \"\\\",\\\"desc\\\":\" + ActivateDescription.ToString() + \",\\\"fdis\\\":\" + FieldDisabledCount().ToString() + \"}\");   // P1-9: JSONL");
                sb.AppendLine("            else LogLine(\"[AI-EDITOR] activate \" + (Card != null ? Card.Id.ToString() : \"?\") + \" (\" + (Card != null ? Card.Name : \"\") + \") desc=\" + ActivateDescription + \" fdis=\" + FieldDisabledCount().ToString() + StateStr());");
                sb.AppendLine("            return true;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            // 금지 판정 헬퍼들 (턴 조건 포함)
            if (forbidActivate.Count > 0) sb.Append(ForbidHelper("IsForbiddenActivate", forbidActivate, f => IsCodeOr("card", f.Card), true, forbidIds));
            if (forbidSummon.Count > 0) sb.Append(ForbidHelper("IsForbiddenSummon", forbidSummon, f => IsCodeOr("card", f.Card), true, forbidIds));
            if (forbidNoUse.Count > 0) sb.Append(ForbidHelper("IsForbiddenNoUse", forbidNoUse, f => IsCodeOr("card", f.Card), true, forbidIds));
            // B-26: 테마 일반소환·세트 금지 — 자유 플레이의 Summon/MonsterSet 에만 붙는다(특수소환 제외)
            if (forbidThemeSummon.Count > 0) sb.Append(ThemeSummonForbidHelper(forbidThemeSummon, forbidIds));
            if (forbidAttack.Count > 0) sb.Append(ForbidHelper("IsForbiddenAttack", forbidAttack, f => IsCodeOr("card", f.Card), true, forbidIds));
            if (forbidTarget.Count > 0) sb.Append(ForbidHelper("IsForbiddenTarget", forbidTarget, f => IsCodeOr("card", f.Card), true, forbidIds));
            if (forbidRelease.Count > 0) sb.Append(ForbidHelper("IsForbiddenRelease", forbidRelease, f => IsCodeOr("card", f.Card), true, forbidIds));

            // B-16: 엑스트라 덱 몬스터(융합·싱크로·엑시즈·링크) 판정 + 릴리스 후보 필터
            // B-70: CompatBase 면 원본 실행기에 같은 이름 멤버가 있어 중복 정의가 되므로 생성하지 않는다
            if (protectExtra && !p.CompatBase)
            {
                sb.AppendLine("        // B-16: 엑스트라 덱 몬스터인가 (융합 0x40 / 싱크로 0x2000 / 엑시즈 0x800000 / 링크 0x4000000)");
                sb.AppendLine("        private static bool IsExtraDeckMonster(ClientCard c)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (c == null || c.Data == null) return false;");
                sb.AppendLine("            int t = c.Data.Type;");
                sb.AppendLine("            return (t & 0x40) != 0");
                sb.AppendLine("                || (t & 0x2000) != 0");
                sb.AppendLine("                || (t & 0x800000) != 0");
                sb.AppendLine("                || (t & 0x4000000) != 0;");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        // B-16: 릴리스/제물 후보에서 엑스트라 덱 몬스터를 뺀다.");
                sb.AppendLine("        //   남은 후보가 min 미만(또는 0장)이면 원래 목록을 그대로 쓴다 — 엔진이 요구한 최소 선택 수를 깨지 않기 위해.");
                sb.AppendLine("        private IList<ClientCard> FilterExtraRelease(IList<ClientCard> cards, int min)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (cards == null) return cards;");
                sb.AppendLine("            List<ClientCard> keep = new List<ClientCard>();");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("                if (cards[i].Controller != 0 || !IsExtraDeckMonster(cards[i])) keep.Add(cards[i]);   // R20: 내(Controller==0) 엑덱만 제외 — 상대 엑덱 몬스터 릴리스 허용");
                sb.AppendLine("            if (keep.Count == 0 || keep.Count < min)");
                sb.AppendLine("            {");
                sb.AppendLine("                Console.WriteLine(\"[AI-EDITOR] protect-extra: 엑스트라 덱 몬스터 제외 후 후보 부족, 원래 목록 사용\");");
                sb.AppendLine("                return cards;");
                sb.AppendLine("            }");
                sb.AppendLine("            return keep;");
                sb.AppendLine("        }");
                sb.AppendLine();
                // 2026-11-03: 후보가 **전부 내** 엑스트라 덱 몬스터인지 (릴리스 코스트 취소 판정)
                //   2026-11-03 (22-09-23 무한루프): 상대의 엑시즈(No More Bets) 1장만 후보일 때도 취소해
                //   소환이 무한 재시도(235회)됐다 → **내 카드(Controller == 0)만** 취소 대상으로 본다.
                sb.AppendLine("        private int _releaseCancelTurn = -1;   // 릴리스 취소는 턴당 1회(무한 재시도 방지)");
                sb.AppendLine("        private bool AllExtraDeckMonsters(IList<ClientCard> cards)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (cards == null || cards.Count == 0) return false;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++) { if (cards[i].Controller != 0 || !IsExtraDeckMonster(cards[i])) return false; }");
                sb.AppendLine("            return true;");
                sb.AppendLine("        }");
                sb.AppendLine();
                // B-18: 제물 여력 검사 (IsExtraDeckMonster 재사용 — 중복 정의 금지)
                if (needTributeGuard)
                {
                    sb.AppendLine("        // B-18: 제물 여력 — 레벨 5~6 = 1장, 레벨 7+ = 2장이 필요한데");
                    sb.AppendLine("        //   내 필드의 '메인 덱 몬스터'가 그보다 적으면 자유 플레이 일반소환을 아예 시도하지 않는다");
                    sb.AppendLine("        //   (B-16 필터는 후보가 부족하면 원본으로 폴백하므로, 시도 자체를 막아야 엑시즈가 릴리스되지 않는다)");
                    sb.AppendLine("        private static bool NeedsTributeFodder(ClientField f, ClientCard c)");
                    sb.AppendLine("        {");
                    sb.AppendLine("            if (c == null || c.Data == null) return false;");
                    sb.AppendLine("            int need = c.Level >= 7 ? 2 : (c.Level >= 5 ? 1 : 0);");
                    sb.AppendLine("            if (need <= 0) return false;");
                    sb.AppendLine("            int have = 0;");
                    sb.AppendLine("            for (int i = 0; i < f.MonsterZone.Length; i++)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                ClientCard m = f.MonsterZone[i];");
                    sb.AppendLine("                if (m == null || IsExtraDeckMonster(m)) continue;");
                    sb.AppendLine("                have++;");
                    sb.AppendLine("            }");
                    sb.AppendLine("            return have < need;");
                    sb.AppendLine("        }");
                    sb.AppendLine();
                    // B-46: 가드 예외 카드 (무제물 일반소환 카드 — 제물이 없어도 소환 시도)
                    if (tributeGuardExcept.Count > 0)
                    {
                        sb.AppendLine("        // B-46: 제물 여력 가드 예외 — EFFECT_SUMMON_PROC 로 무제물 일반소환하는 카드");
                        sb.AppendLine("        private static bool IsTributeGuardExempt(ClientCard c)");
                        sb.AppendLine("        {");
                        sb.AppendLine("            if (c == null) return false;");
                        sb.AppendLine("            return " + string.Join(" || ", tributeGuardExcept.Select(x => "c.IsCode(" + x + ")")) + ";");
                        sb.AppendLine("        }");
                        sb.AppendLine();
                    }
                }
            }

            if (forbidChainToMine.Count > 0)
            {
                sb.AppendLine("        // B-13: 지금 발동하려는 것이 '내 카드에 체인'인가 (체인 마지막 링크의 컨트롤러가 0)");
                sb.AppendLine("        private bool ChainRespondsToMine()");
                sb.AppendLine("        {");
                sb.AppendLine("            if (Duel.CurrentChain == null || Duel.CurrentChain.Count == 0) return false;");
                sb.AppendLine("            ClientCard last = Duel.CurrentChain[Duel.CurrentChain.Count - 1];");
                sb.AppendLine("            return last != null && last.Controller == 0;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (needHasCode)
            {
                sb.AppendLine("        // 후보 목록에 특정 카드가 있는지 (없으면 다음 우선순위 규칙으로 넘어간다)");
                sb.AppendLine("        private static bool HasCode(IList<ClientCard> cards, int code)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (cards == null) return false;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("                if (cards[i] != null && cards[i].IsCode(code)) return true;");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (needActivatingCard)
            {
                sb.AppendLine("        // 지금 처리 중인 발동 카드 추정: Executor.Card 또는 현재 체인의 마지막 링크");
                sb.AppendLine("        private ClientCard ActivatingCard()");
                sb.AppendLine("        {");
                sb.AppendLine("            if (Duel.CurrentChain != null && Duel.CurrentChain.Count > 0)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard last = Duel.CurrentChain[Duel.CurrentChain.Count - 1];");
                sb.AppendLine("                if (last != null) return last;");
                sb.AppendLine("            }");
                sb.AppendLine("            return Card;");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine();
                sb.AppendLine("        // B-33: 현재 체인 안에 그 카드가 있는지 (해결 중 링크 판별 보조)");
                sb.AppendLine("        private bool InChain(int code)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (Duel.CurrentChain == null) return false;");
                sb.AppendLine("            for (int i = 0; i < Duel.CurrentChain.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = Duel.CurrentChain[i];");
                sb.AppendLine("                if (c != null && c.IsCode(code)) return true;");
                sb.AppendLine("            }");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
            }
            if (forbidNoTargetField.Count > 0 || forbidNoTargetCard.Count > 0 || forbidNoTargetEnemy.Count > 0)
            {
                sb.AppendLine("        // 현재 체인 링크가 모두 내 것 / 모두 상대 것인지");
                sb.AppendLine("        private bool ChainLinksBelongTo(bool mine)");
                sb.AppendLine("        {");
                sb.AppendLine("            IList<ClientCard> links = (Duel.CurrentChain != null && Duel.CurrentChain.Count > 0) ? Duel.CurrentChain : Duel.ChainTargets;");
                sb.AppendLine("            if (links == null || links.Count == 0) return false;");
                sb.AppendLine("            bool anyMatch = false;");
                sb.AppendLine("            bool anyOther = false;");
                sb.AppendLine("            for (int i = 0; i < links.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard t = links[i];");
                sb.AppendLine("                if (t == null) continue;");
                sb.AppendLine("                if ((t.Controller == 0) == mine) anyMatch = true; else anyOther = true;");
                sb.AppendLine("            }");
                sb.AppendLine("            return anyMatch && !anyOther;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (forbidNoTargetEnemy.Count > 0)
            {
                sb.AppendLine("        // 발동 카드(owner)가 금지 대상이면 상대 카드(target)를 후보에서 제외");
                sb.AppendLine("        private bool IsForbiddenNoTargetEnemy(ClientCard owner, ClientCard target)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (owner == null || target == null) return false;");
                sb.AppendLine("            if (target.Controller == 0) return false;");
                foreach (var f in forbidNoTargetEnemy)
                    sb.AppendLine($"            if ({IsCodeOr("owner", f.Card)} && ({TurnExpr(f)}){Exc(f)}) return true;");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (chainLimits.Count > 0)
            {
                int basisMode = p.ChainBasis == "name" ? 1 : (p.ChainBasis == "theme" ? 2 : 0);
                sb.AppendLine("        // ---- 체인 중복 제한 (같은 카드/이름/테마가 이미 체인에 있는지) ----");
                sb.AppendLine("        private static readonly int ChainBasisMode = " + basisMode + ";   // 0=카드ID 1=카드명 2=테마 (readonly: CS0162 방지)");
                sb.AppendLine();
                sb.AppendLine("        private int ChainCount(ClientCard card)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (card == null || Duel.CurrentChain == null) return 0;");
                sb.AppendLine("            int n = 0;");
                sb.AppendLine("            for (int i = 0; i < Duel.CurrentChain.Count; i++)");
                sb.AppendLine("                if (ChainSameKind(Duel.CurrentChain[i], card)) n++;");
                sb.AppendLine("            return n;");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private static bool ChainSameKind(ClientCard a, ClientCard b)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (a == null || b == null) return false;");
                sb.AppendLine("            if (ChainBasisMode == 0) return a.Id == b.Id && a.Id > 0;");
                sb.AppendLine("            if (ChainBasisMode == 1)");
                sb.AppendLine("                return a.Name != null && b.Name != null && a.Name.Length > 0 && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);");
                sb.AppendLine("            return SameTheme(a, b);");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private static bool SameTheme(ClientCard a, ClientCard b)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (a == null || b == null || a.Data == null || b.Data == null) return false;");
                sb.AppendLine("            long sa = a.Data.Setcode;");
                sb.AppendLine("            long sb = b.Data.Setcode;");
                sb.AppendLine("            for (int i = 0; i < 4; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                long code = (sa >> (i * 16)) & 0xFFFF;");
                sb.AppendLine("                if (code == 0) continue;");
                sb.AppendLine("                for (int j = 0; j < 4; j++)");
                sb.AppendLine("                    if (((sb >> (j * 16)) & 0xFFFF) == code) return true;");
                sb.AppendLine("            }");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
            if (forbidNoTargetField.Count > 0 || forbidNoTargetCard.Count > 0)
            {
                sb.AppendLine("        // 발동하려는 카드가 '내 카드'를 향하는지 판정 (체인 대상 → 없으면 마지막 체인 링크)");
                sb.AppendLine("        private bool ChainTargetsAreMine(bool fieldOnly)");
                sb.AppendLine("        {");
                sb.AppendLine("            bool anyMine = false;");
                sb.AppendLine("            bool anyOther = false;");
                sb.AppendLine("            if (Duel.ChainTargets != null)");
                sb.AppendLine("            {");
                sb.AppendLine("                for (int i = 0; i < Duel.ChainTargets.Count; i++)");
                sb.AppendLine("                {");
                sb.AppendLine("                    ClientCard t = Duel.ChainTargets[i];");
                sb.AppendLine("                    if (t == null) continue;");
                sb.AppendLine("                    bool isMine = t.Controller == 0 && (!fieldOnly || (t.Location & CardLocation.Onfield) != 0);");
                sb.AppendLine("                    if (isMine) anyMine = true; else anyOther = true;");
                sb.AppendLine("                }");
                sb.AppendLine("            }");
                sb.AppendLine("            if (anyMine && !anyOther) return true;");
                sb.AppendLine();
                sb.AppendLine("            // 대상 없는 효과(예: 발동에 반응)는 지금 응답 대상인 마지막 체인 링크로 판정");
                sb.AppendLine("            if (!anyMine && !anyOther && Duel.CurrentChain != null && Duel.CurrentChain.Count > 0)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard last = Duel.CurrentChain[Duel.CurrentChain.Count - 1];");
                sb.AppendLine("                if (last != null && last.Controller == 0 && (!fieldOnly || (last.Location & CardLocation.Onfield) != 0))");
                sb.AppendLine("                    return true;");
                sb.AppendLine("            }");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
            if (forbidNoTargetField.Count > 0)
            {
                sb.AppendLine("        // 발동 카드(owner)가 금지 대상이면, 내 필드 카드(target)를 후보에서 제외");
                sb.AppendLine("        private bool IsForbiddenNoTargetMyField(ClientCard owner, ClientCard target)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (owner == null || target == null) return false;");
                sb.AppendLine("            if (target.Controller != 0) return false;");
                sb.AppendLine("            if ((target.Location & CardLocation.Onfield) == 0) return false;");
                foreach (var f in forbidNoTargetField)
                    sb.AppendLine($"            if ({IsCodeOr("owner", f.Card)} && ({TurnExpr(f)}){Exc(f)}) return true;");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (forbidNoTargetCard.Count > 0)
            {
                sb.AppendLine("        // 발동 카드(owner)가 금지 대상이면, 내 모든 카드(target)를 후보에서 제외 (덱 제외)");
                sb.AppendLine("        private bool IsForbiddenNoTargetMyCard(ClientCard owner, ClientCard target)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (owner == null || target == null) return false;");
                sb.AppendLine("            if (target.Controller != 0) return false;");
                sb.AppendLine("            if ((target.Location & CardLocation.Deck) != 0) return false;");
                foreach (var f in forbidNoTargetCard)
                    sb.AppendLine($"            if ({IsCodeOr("owner", f.Card)} && ({TurnExpr(f)}){Exc(f)}) return true;");
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            if (effectBlocks.Count > 0 || needNegateVsImmune || needDestroyVsImmune)
            {
                sb.AppendLine("        // 특정 효과 발동 금지 (효과번호/턴)");
                sb.AppendLine("        private bool IsForbiddenEffect(ClientCard card, " + (ctx.IsIceygo ? "int" : "long") + " desc)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (card == null) return false;");
                if (needNegateVsImmune)
                {
                    sb.AppendLine("            // 2026-11-02: 무효화 카드(뵐러/포영)가 효과 면역 카드의 효과에 체인 → 아무 효과 없음 → 발동 금지");
                    sb.AppendLine("            if (NegateVsEffectImmune(card))");
                    sb.AppendLine("            {");
                    if (debugLog) sb.AppendLine("                LogForbid(\"negate-immune\", card);");
                    sb.AppendLine("                return true;");
                    sb.AppendLine("            }");
                }
                if (needDestroyVsImmune)
                {
                    sb.AppendLine("            // 2026-11-02: 파괴 카드(유령토끼 등)가 파괴 내성 카드의 효과에 체인 → 파괴 무효 → 발동 금지");
                    sb.AppendLine("            if (DestroyVsImmune(card))");
                    sb.AppendLine("            {");
                    if (debugLog) sb.AppendLine("                LogForbid(\"destroy-immune\", card);");
                    sb.AppendLine("                return true;");
                    sb.AppendLine("            }");
                }
                foreach (var f in effectBlocks)
                {
                    var parts = new List<string> { IsCodeOr("card", f.Card) };
                    if (f.EffectDesc >= 0) parts.Add($"desc == {DescLiteral(f.EffectDesc)}");
                    parts.Add(TurnExpr(f));
                    // 2026-11-01: 조건 지원 — deny = "조건 충족 시 차단", allow = "조건은 예외(충족하면 허용)"
                    var exc2 = ExceptionExpr(f);
                    if (exc2 != null) parts.Add(IsDeny(f) ? "(" + exc2 + ")" : "!(" + exc2 + ")");
                    sb.AppendLine("            if (" + string.Join(" && ", parts) + ") return true;");
                }
                sb.AppendLine("            return false;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            // R10 Phase 2: iceygo 전용 무-LINQ 호환 헬퍼 (Battle/Overlays 대체) — legacy 타깃은 0줄(무회귀)
            if (ctx.IsIceygo)
            {
                sb.AppendLine();
                sb.AppendLine("        // ---- iceygo 호환 헬퍼 (--target iceygo) ----");
                sb.AppendLine("        private bool _CanMainPhaseTwo()");
                sb.AppendLine("        {");
                sb.AppendLine("            // legacy Executor.Battle 이 iceygo 에는 없음 → 같은 값을 가진 Duel.BattlePhase.CanMainPhaseTwo 사용");
                sb.AppendLine("            return Duel != null && Duel.BattlePhase != null && Duel.BattlePhase.CanMainPhaseTwo;");
                sb.AppendLine("        }");
                sb.AppendLine("        private static int _OverlayCount(ClientCard c)");
                sb.AppendLine("        {");
                sb.AppendLine("            return c == null ? 0 : c.OverlayCount;");
                sb.AppendLine("        }");
                sb.AppendLine("        private static List<int> _OverlayList(ClientCard c)");
                sb.AppendLine("        {");
                sb.AppendLine("            List<int> list = new List<int>();");
                sb.AppendLine("            if (c != null && c.Overlays != null)");
                sb.AppendLine("                foreach (int id in c.Overlays) list.Add(id);");
                sb.AppendLine("            return list;");
                sb.AppendLine("        }");
            }
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
