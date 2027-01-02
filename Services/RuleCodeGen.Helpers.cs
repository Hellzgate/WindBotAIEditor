using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Services
{
    public static partial class RuleCodeGen
    {
        // ================= helpers =================

        // ---- B-12: 같은 이름 카드(대체 일러 / 재록) 별칭 ----

        /// <summary>별칭을 최대 몇 개까지 코드에 쓸지 (초과분은 경고 후 버린다 — 코드 폭증 방지)</summary>
        private const int AliasMax = 8;

        /// <summary>
        /// P2-1: Generate 호출 하나당 하나씩 만드는 인스턴스 컨텍스트.
        /// 정적 가변 필드(_aliasesOn / _aliasMemo / Warnings)를 없애 병렬 호출 안전성을 확보한다.
        /// </summary>
        private sealed class GeneratorContext
        {
            public readonly bool AliasesOn;
            public readonly BuildTarget Target;
            public bool IsIceygo { get { return Target == BuildTarget.Iceygo; } }
            public readonly Dictionary<int, IReadOnlyList<int>> AliasMemo = new Dictionary<int, IReadOnlyList<int>>();
            public readonly List<string> Warnings = new List<string>();

            public GeneratorContext(bool aliasesOn, BuildTarget target = BuildTarget.Legacy)
            {
                AliasesOn = aliasesOn;
                Target = target;
            }

            /// <summary>카드 ID 의 같은 이름 별칭 목록 (첫 값은 항상 자기 자신). 설정 OFF/이름 없음 → 자기 자신만.</summary>
            public IReadOnlyList<int> AliasIds(int id)
            {
                if (id <= 0) return Array.Empty<int>();
                if (!AliasesOn) return new[] { id };
                IReadOnlyList<int> cached;
                if (AliasMemo.TryGetValue(id, out cached)) return cached;

                IReadOnlyList<int> list;
                try { list = CardDatabase.Instance.AliasesOf(id); }
                catch { list = new[] { id }; }
                if (list == null || list.Count == 0) list = new[] { id };

                if (list.Count > AliasMax)
                {
                    Warnings.Add("카드 " + id + " 의 같은 이름 카드가 " + list.Count + "개 → 앞 " + AliasMax + "개만 사용");
                    var cut = new List<int>(AliasMax);
                    for (int i = 0; i < AliasMax && i < list.Count; i++) cut.Add(list[i]);
                    list = cut;
                }
                AliasMemo[id] = list;
                return list;
            }
        }

        /// <summary>현재 스레드에서 진행 중인 Generate 의 컨텍스트 (호출별로 교체·복원).</summary>
        [ThreadStatic]
        private static GeneratorContext? _generatorContext;

        /// <summary>Generate 밖(PreviewConditions 등)에서는 별칭 OFF 컨텍스트를 쓴다.</summary>
        private static GeneratorContext Ctx => _generatorContext ?? new GeneratorContext(false);

        // ---- R10 Phase 2: 듀얼 타깃 방출 헬퍼 (legacy 경로는 기존 문자열 그대로) ----
        private static bool IsIceygo => Ctx.IsIceygo;

        /// <summary>effectDesc/forbid desc 리터럴 — iceygo 는 ConvertDesc64(int32) 만 사용(NormalizeOptionDesc 금지).</summary>
        private static string DescLiteral(long raw) =>
            Ctx.IsIceygo ? IceygoDesc.ConvertDesc64(raw).ToString() : raw.ToString();

        /// <summary>OnSelectOption 전용 optionDesc 리터럴 — iceygo 는 NormalizeOptionDesc(ConvertDesc64(raw)).</summary>
        private static string OptionDescLiteral(long raw) =>
            Ctx.IsIceygo ? IceygoDesc.ConvertOptionDesc64(raw).ToString() : LongLiteral(raw);

        /// <summary>whenHint 비교 리터럴 — iceygo 는 OnHint(type 1..4) 가 ConvertDesc64 를 거치므로 카드 고유 힌트도 변환.</summary>
        private static string HintLiteral(long hint) =>
            (Ctx.IsIceygo && hint >= 0x100000) ? IceygoDesc.ConvertDesc64(hint).ToString() : hint.ToString();

        /// <summary>마지막 Generate 에서 수집한 경고 (호환용 public static API).</summary>
        public static List<string> Warnings { get; } = new List<string>();

        /// <summary>카드 ID 의 같은 이름 별칭 목록 — 현재 컨텍스트에 위임.</summary>
        private static IReadOnlyList<int> AliasIds(int id) => Ctx.AliasIds(id);

        /// <summary>P1-4: SelectUnselect 는 WindBot 이 OnSelectCard 로 라우팅하므로 SelectCard 로 합쳐 방출한다.</summary>
        private static string EffectiveCallback(string on) =>
            string.Equals(on, "SelectUnselect", StringComparison.Ordinal) ? "SelectCard" : (on ?? "");

        /// <summary>P1-7: 목록형 선택 콜백(IList&lt;ClientCard&gt; 반환)인지 — 후보 필터 공통 적용 대상.</summary>
        private static bool IsListCallback(string on)
        {
            var cb = EffectiveCallback(on);
            return cb == "SelectCard" || cb == "SelectSum" || cb == "RitualTribute" || cb == "FusionMaterial"
                || cb == "SynchroMaterial" || cb == "XyzMaterial" || cb == "LinkMaterial" || cb == "PendulumSummon"
                || cb == "CardSorting";
        }

        /// <summary>R11: TokenPlaceOrder 문자열(쉼표 구분 0..6) → 존 인덱스 목록. 비었거나 유효 항목이 없으면 기본 "0,4,1,3,2".</summary>
        private static List<int> ParseTokenPlaceOrder(string order)
        {
            var result = new List<int>();
            if (!string.IsNullOrWhiteSpace(order))
            {
                foreach (var raw in order.Split(','))
                {
                    int z;
                    if (int.TryParse(raw.Trim(), out z) && z >= 0 && z <= 6 && !result.Contains(z)) result.Add(z);
                }
            }
            if (result.Count == 0) result.AddRange(new[] { 0, 4, 1, 3, 2 });
            return result;
        }

        // ---- P1-9: 안정 RuleId / JSONL 로그용 문자열 헬퍼 ----
        private static string CsStr(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        }

        private static string RuleIdOf(string prefix, string explicitId, string signature)
        {
            var id = (explicitId ?? "").Trim();
            if (id.Length > 0) return id;
            uint h = 2166136261u;
            var sig = signature ?? "";
            unchecked
            {
                for (int i = 0; i < sig.Length; i++)
                {
                    h ^= sig[i];
                    h *= 16777619u;
                }
            }
            return prefix + "-" + h.ToString("x8");
        }

        private static string ConditionsSignature(List<Condition> conds)
        {
            if (conds == null || conds.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var c in conds)
            {
                if (c == null) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(c.Kind).Append(',').Append(c.Card).Append(',').Append(c.Op).Append(',').Append(c.Value)
                  .Append(',').Append(c.Count).Append(',').Append(c.Side).Append(',').Append(c.ThemeCode)
                  .Append(',').Append(c.RaceId).Append(',').Append(c.Group).Append(',').Append(c.Join)
                  .Append(',').Append(c.Not ? 1 : 0).Append(',').Append(c.MonsterOnly ? 1 : 0)
                  .Append(',').Append(c.OncePerTurnKey ?? "");
            }
            return sb.ToString();
        }

        private static string ActionSignature(ActionRule a) =>
            "action|" + (a.Type ?? "") + "|" + a.Card + "|" + a.Priority + "|" + a.EffectDesc + "|" + (a.Note ?? "")
            + "|" + (a.SummonZone ?? "") + "|" + (a.SummonPosition ?? "") + "|" + a.OptionIndex + "|" + (a.Attributes ?? "")
            + "|" + (a.OncePerTurnKey ?? "") + "|" + ConditionsSignature(a.Conditions);

        private static string ChoiceSignature(ChoiceRule c) =>
            "choice|" + (c.On ?? "") + "|" + (c.Pick ?? "") + "|" + c.WhenCard + "|" + c.WhenHint + "|" + c.WhenMax
            + "|" + c.OptionDesc + "|" + c.Priority + "|" + c.Card + "|" + c.RevealLimit
            + (c.RevealMinPicked > 0 ? "|" + c.RevealMinPicked : "") + "|" + ConditionsSignature(c.Conditions)
            + (c.PreferDisabled && !c.SkipDisabled ? "|pd" : "");   // R11: 미설정 규칙의 RuleId 해시 100% 보존

        private static string ForbidSignature(ForbidRule f) =>
            "forbid|" + (f.Action ?? "") + "|" + f.Card + "|" + f.Priority + "|" + f.EffectDesc + "|" + (f.Note ?? "")
            + "|" + (f.ConditionMode ?? "") + "|" + (f.TurnScope ?? "") + "|" + f.ThemeCode + "|" + f.ChainLimit
            + "|" + ConditionsSignature(f.Conditions);

        private static string RuleIdLiteral(Dictionary<ChoiceRule, string> ids, ChoiceRule c)
        {
            string v;
            if (!ids.TryGetValue(c, out v)) v = RuleIdOf("c", c.RuleId, ChoiceSignature(c));
            return "\"" + CsStr(v) + "\"";
        }

        /// <summary>"card.IsCode(1)" 또는 "(card.IsCode(1) || card.IsCode(2))"</summary>
        private static string IsCodeOr(string varExpr, int id)
        {
            var ids = AliasIds(id);
            if (ids.Count <= 1) return varExpr + ".IsCode(" + id + ")";
            var sb = new StringBuilder();
            for (int i = 0; i < ids.Count; i++)
            {
                if (i > 0) sb.Append(" || ");
                sb.Append(varExpr).Append(".IsCode(").Append(ids[i]).Append(")");
            }
            return "(" + sb + ")";
        }

        /// <summary>"Bot.HasInHand(1)" 또는 "(Bot.HasInHand(1) || Bot.HasInHand(2))" — 호출형 조건/트리거 공용</summary>
        private static string CallOr(Func<int, string> make, int id)
        {
            var ids = AliasIds(id);
            if (ids.Count <= 1) return make(id);
            var parts = new List<string>(ids.Count);
            for (int i = 0; i < ids.Count; i++) parts.Add(make(ids[i]));
            return "(" + string.Join(" || ", parts) + ")";
        }

        /// <summary>"cardId == 1" 또는 "(cardId == 1 || cardId == 2)" — long cardId 인자 비교용</summary>
        private static string IdEqOr(string varExpr, int id)
        {
            var ids = AliasIds(id);
            if (ids.Count <= 1) return varExpr + " == " + id;
            var parts = new List<string>(ids.Count);
            for (int i = 0; i < ids.Count; i++) parts.Add(varExpr + " == " + ids[i]);
            return "(" + string.Join(" || ", parts) + ")";
        }

        /// <summary>
        /// 이 프로필의 규칙에 등장하는 카드 ID 중 별칭이 2개 이상인 그룹 (생성 소스 머리말/검증용).
        /// </summary>
        private static List<KeyValuePair<int, IReadOnlyList<int>>> AliasGroupsOf(AiProfile p)
        {
            var result = new List<KeyValuePair<int, IReadOnlyList<int>>>();
            if (!Ctx.AliasesOn) return result;

            var ids = new SortedSet<int>();
            void Add(int id) { if (id > 0) ids.Add(id); }
            void AddConds(IEnumerable<Condition> conds)
            {
                if (conds == null) return;
                foreach (var c in conds) if (c != null) Add(c.Card);
            }

            foreach (var a in p.Actions ?? new List<ActionRule>()) { if (a == null) continue; Add(a.Card); AddConds(a.Conditions); }
            foreach (var f in p.Forbids ?? new List<ForbidRule>()) { if (f == null) continue; Add(f.Card); AddConds(f.Conditions); }
            foreach (var c in p.Choices ?? new List<ChoiceRule>()) { if (c == null) continue; Add(c.Card); Add(c.WhenCard); AddConds(c.Conditions); }
            foreach (var t in p.Triggers ?? new List<FinishTrigger>()) if (t != null) Add(t.Card);
            foreach (var o in p.OppTriggers ?? new List<OppTrigger>()) { if (o == null) continue; Add(o.Card); Add(o.ResponseCard); }
            Add(p.AvoidColumnCard);
            if (p.FreePlaySetSpellExclude != null)   // B-15: 자유 플레이 세트 제외 카드
                foreach (var id in p.FreePlaySetSpellExclude) Add(id);
            foreach (var set in (p.Routes ?? new ObservableCollection<RouteSet>()).Concat(p.RoutesSecond ?? new ObservableCollection<RouteSet>()))
            {
                if (set == null) continue;
                AddConds(set.Conditions);
                foreach (var st in RouteSteps(set))
                    foreach (var opt in OptionsOf(st))
                    {
                        if (opt == null) continue;
                        Add(opt.Card);
                        AddConds(opt.Conditions);
                    }
            }

            foreach (var id in ids)
            {
                var group = AliasIds(id);
                if (group.Count > 1) result.Add(new KeyValuePair<int, IReadOnlyList<int>>(id, group));
            }
            return result;
        }

        /// <summary>
        /// ② 선택 규칙 codeMatch 용 — 코드 하나를 그룹 전체와 비교하는 헬퍼 (별칭이 있을 때만 배출).
        /// Pick(...) 은 int code 하나만 받으므로, 그 코드가 속한 그룹을 static 으로 펼쳐 둔다.
        /// </summary>
        private static void EmitAliasCodeMatchHelper(StringBuilder sb, List<IReadOnlyList<int>> groups)
        {
            sb.AppendLine("        // B-12: 같은 이름 카드(대체 일러/재록)까지 '특정 카드 우선' 매칭");
            sb.AppendLine("        private static bool IsCodeAlias(ClientCard c, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (c == null) return false;");
            foreach (var g in groups)
            {
                var any = IsCodeOr("c", g[0]);
                for (int i = 0; i < g.Count; i++)
                    sb.AppendLine("            if (code == " + g[i] + ") return " + any + ";");
            }
            sb.AppendLine("            return c.IsCode(code);");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        private static void EmitFreePlay(StringBuilder sb, List<ActionRule> actions, List<FinishTrigger> triggers,
            bool stopOthers, bool debugLog, bool hasEffectBlock, bool hasSummonForbid, bool hasNoUseForbid,
            bool setSpell, string setSpellKind, List<int> setSpellExclude, bool tributeGuard, bool themeNormalForbid,
            List<int> tributeGuardExcept, bool smartRepos)
        {
            // B-46: 제물 여력 가드에 예외 카드가 있으면 판정을 OR 로 완화한다
            string tribGuardExpr = "";
            if (tributeGuard)
                tribGuardExpr = (tributeGuardExcept != null && tributeGuardExcept.Count > 0)
                    ? " && (!NeedsTributeFodder(Bot, Card) || IsTributeGuardExempt(Card))"
                    : " && !NeedsTributeFodder(Bot, Card)";
            // P1-8: 행동 타입이 하나라도 있으면 폴백을 지우던 문제 — **카드 무관 + 무조건(조건 없음)** 범용 규칙이
            //   있을 때만 그 타입의 자유 플레이 폴백을 생략한다. 카드별/조건부 규칙만 있으면 범용 폴백을 뒤에 유지한다.
            bool usedSummon = HasGenericUnconditionalAction(actions, "Summon") || HasGenericUnconditionalAction(actions, "SummonOrSet");
            bool usedSpSummon = HasGenericUnconditionalAction(actions, "SpSummon");
            bool usedActivate = HasGenericUnconditionalAction(actions, "Activate");
            bool usedMonsterSet = HasGenericUnconditionalAction(actions, "MonsterSet") || HasGenericUnconditionalAction(actions, "SummonOrSet");
            bool usedSpellSet = HasGenericUnconditionalAction(actions, "SpellSet");
            bool usedBattle = HasGenericUnconditionalAction(actions, "GoToBattlePhase");
            string condGuard = stopOthers ? "!BuildComplete() && " : "";
            var guardParts = new List<string>();
            if (hasSummonForbid) guardParts.Add("!IsForbiddenSummon(Card)");
            if (hasNoUseForbid) guardParts.Add("!IsForbiddenNoUse(Card)");
            string cardGuard = guardParts.Count == 0 ? "true" : "(Card == null || (" + string.Join(" && ", guardParts) + "))";
            string activateGuard = debugLog
                ? ", () => CheckActivate()" + (hasEffectBlock ? " && !IsForbiddenEffect(Card, ActivateDescription)" : "")
                : (hasEffectBlock ? ", () => !IsForbiddenEffect(Card, ActivateDescription)" : "");
            if (!usedSummon)
                sb.AppendLine("            AddExecutor(ExecutorType.Summon, () => " + condGuard + cardGuard
                              + (themeNormalForbid ? " && !IsForbiddenThemeNormalSummon(Card)" : "")
                              + tribGuardExpr
                              + (tributeGuard
                                  ? "); // 자유 플레이: 제물 여력 없으면 소환 시도 안 함"
                                  : "); // 자유 플레이"));
            if (!usedSpSummon)
                sb.AppendLine("            AddExecutor(ExecutorType.SpSummon, () => " + condGuard + cardGuard + "); // 자유 플레이");   // B-26: 특수소환은 테마 금지 대상 아님
            if (!usedActivate)
                sb.AppendLine("            AddExecutor(ExecutorType.Activate" + activateGuard + "); // 자유 플레이");
            if (!usedMonsterSet)
                sb.AppendLine("            AddExecutor(ExecutorType.MonsterSet, () => " + condGuard + cardGuard
                              + (themeNormalForbid ? " && !IsForbiddenThemeNormalSummon(Card)" : "")
                              + tribGuardExpr
                              + (tributeGuard
                                  ? "); // 자유 플레이: 제물 여력 없으면 세트 시도 안 함"
                                  : "); // 자유 플레이"));
            // B-15: 함정/속공은 패에서 발동할 수 없어 세트만 가능 → 세트 실행기를 추가 (기본 OFF)
            //   소환/발동 뒤에 두어야 "먼저 소환·발동" 순서가 유지된다 (GameAI 는 등록 순서대로 판정).
            if (setSpell && !usedSpellSet)
                sb.AppendLine("            AddExecutor(ExecutorType.SpellSet, () => " + condGuard + "Card != null && Card.Data != null && "
                              + SpellSetKindExpression(setSpellKind) + SpellSetExcludeExpression(setSpellExclude)
                              + "); // 자유 플레이: 마함 세트");
            // R19: 스마트 수비→공격 전환 — 모든 Main1 액션 뒤 · GoToBattlePhase 직전 (개별 Repos 액션 우선순위 보존)
            if (smartRepos)
                sb.AppendLine("            AddExecutor(ExecutorType.Repos, SmartMonsterRepos); // R19: 수비→공격 스마트 전환");
            if (!usedBattle && triggers.Count == 0)
            {
                // R20 항목 5: SmartMonsterRepos 가 켜진 프로필만 가드 부착 (false 인 프로필은 기존과 바이트 0-diff)
                string bCond = smartRepos
                    ? "Enemy.GetMonsterCount() == 0 && !SrHasPendingRepos()"
                    : "Enemy.GetMonsterCount() == 0";
                sb.AppendLine("            AddExecutor(ExecutorType.GoToBattlePhase, () => " + bCond + "); // 자유 플레이");
            }
        }

        /// <summary>P1-8: 카드 무관(전체) + 조건 없는 범용 규칙이 있는지 (이 타입만 자유 플레이 폴백 생략).</summary>
        private static bool HasGenericUnconditionalAction(List<ActionRule> actions, string type)
        {
            if (actions == null) return false;
            for (int i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null) continue;
                if (!string.Equals(a.Type, type, StringComparison.OrdinalIgnoreCase)) continue;
                if (a.Card > 0) continue;
                if (a.Conditions != null && a.Conditions.Count > 0) continue;
                if (!string.IsNullOrWhiteSpace(a.OncePerTurnKey)) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// R19 (2027-01-02): OnSelectCard min/max 무결성 2중 가드 헬퍼 — EnsureMinCount / IsInIntArray (C#5).
        /// 반환 카드가 min 미만이면 pool 에서 패딩(1차: excludeIds 회피, 2차: 최후 안전망)해 Invalid card selection(WRONG)을 원천 차단한다.
        /// </summary>
        private static void EmitEnsureMinCountHelpers(StringBuilder sb)
        {
            sb.AppendLine("        // ==== R19 RuleCodeGen: SelectCard min/max 무결성 2중 가드 (C#5) ====");
            sb.AppendLine("        private IList<ClientCard> EnsureMinCount(IList<ClientCard> picked, IList<ClientCard> pool, int min, int max, int[] excludeIds)");
            sb.AppendLine("        {");
            sb.AppendLine("            List<ClientCard> res = new List<ClientCard>();");
            sb.AppendLine("            if (pool == null) return res;");
            sb.AppendLine("            int effMax = (max > 0 && max < pool.Count) ? max : pool.Count;");
            sb.AppendLine("            int effMin = (min < 0) ? 0 : (min > effMax ? effMax : min);");
            sb.AppendLine("            if (picked != null)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < picked.Count && res.Count < effMax; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = picked[i];");
            sb.AppendLine("                    if (c != null && pool.Contains(c) && !res.Contains(c))");
            sb.AppendLine("                        res.Add(c);");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            // 1차 패딩: excludeIds 제외 후보로 min 충족");
            sb.AppendLine("            if (res.Count < effMin)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < pool.Count && res.Count < effMin; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = pool[i];");
            sb.AppendLine("                    if (c == null || res.Contains(c)) continue;");
            sb.AppendLine("                    if (IsInIntArray(c.Id, excludeIds)) continue;");
            sb.AppendLine("                    res.Add(c);");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            // 2차 패딩(최후 안전망): excludeIds 무시하고 전체 pool 에서 min 강제 충족");
            sb.AppendLine("            if (res.Count < effMin)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < pool.Count && res.Count < effMin; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = pool[i];");
            sb.AppendLine("                    if (c == null || res.Contains(c)) continue;");
            sb.AppendLine("                    res.Add(c);");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            return res;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private bool IsInIntArray(int id, int[] arr)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (arr == null) return false;");
            sb.AppendLine("            for (int i = 0; i < arr.Length; i++)");
            sb.AppendLine("                if (arr[i] == id) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>
        /// R19 (2027-01-02): (A) SmartMonsterRepos — smartRepos == true 일 때만 방출하는 C#5 헬퍼 묶음.
        /// 수비→공격 전환: 2턴 이후 Main1 · 앞면 수비 · ATK > 0 · 절대수비 제외, 킬각(Tier 1) → Lethal-Only 경계 → 빈 필드 직공(Tier 2) → 전투 우위(Tier 3).
        /// </summary>
        private static void EmitSmartReposHelpers(StringBuilder sb, AiProfile p)
        {
            int minAtk = p.ReposMinAttack;
            var keep = new List<int>();
            if (p.ReposKeepDefenseCards != null)
                foreach (var id in p.ReposKeepDefenseCards) if (id > 0 && !keep.Contains(id)) keep.Add(id);
            var lethal = new List<int>();
            if (p.ReposLethalOnlyCards != null)
                foreach (var id in p.ReposLethalOnlyCards) if (id > 0 && !lethal.Contains(id)) lethal.Add(id);

            sb.AppendLine("        // ==== R19 RuleCodeGen: SmartMonsterRepos (C#5 / .NET 4.0 · legacy/iceygo 공용) ====");
            sb.AppendLine("        private int _srSnapTurn = -1;");
            sb.AppendLine("        private readonly List<ClientCard> _srPrevTurnMons = new List<ClientCard>();");
            sb.AppendLine();
            sb.AppendLine("        private void SrEnsureTurnSnapshot()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel == null || Bot == null) return;");
            sb.AppendLine("            if (_srSnapTurn == Duel.Turn) return;");
            sb.AppendLine("            _srSnapTurn = Duel.Turn;");
            sb.AppendLine("            _srPrevTurnMons.Clear();");
            sb.AppendLine("            IList<ClientCard> mons = Bot.GetMonsters();");
            sb.AppendLine("            for (int i = 0; i < mons.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (mons[i] != null) _srPrevTurnMons.Add(mons[i]);");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private bool IsReposHardKeepDefense(int id)");
            sb.AppendLine("        {");
            if (keep.Count == 0) sb.AppendLine("            return false;");
            else sb.AppendLine("            return " + string.Join(" || ", keep.Select(id => "id == " + id).ToArray()) + ";");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private bool IsReposLethalOnly(int id)");
            sb.AppendLine("        {");
            if (lethal.Count == 0) sb.AppendLine("            return false;");
            else sb.AppendLine("            return " + string.Join(" || ", lethal.Select(id => "id == " + id).ToArray()) + ";");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private bool SrIsPrevTurnMonster(ClientCard m)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (m == null) return false;");
            sb.AppendLine("            for (int i = 0; i < _srPrevTurnMons.Count; i++)");
            sb.AppendLine("                if (_srPrevTurnMons[i] == m) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private bool SmartMonsterRepos()");
            sb.AppendLine("        {");
            sb.AppendLine("            return SmartMonsterReposFor(Card);");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        // R20 항목 5: 단일 카드 평가 본체 (SrHasPendingRepos 가 ReposableCards 를 순회할 때도 재사용)");
            sb.AppendLine("        private bool SmartMonsterReposFor(ClientCard target)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel == null || Bot == null || Enemy == null || target == null) return false;");
            sb.AppendLine("            if (Duel.Player != 0) return false;");
            sb.AppendLine("            if (target.Location != CardLocation.MonsterZone) return false;");
            if (p.ReposAllowAtkToDef)
                sb.AppendLine("            if (target.IsFaceup() && target.IsAttack() && target.Attack == 0) return true;");
            sb.AppendLine("            // [공용 하드 게이트] 2턴 이후 + Main1 + 앞면 수비 + ATK > 0 + 절대수비 제외");
            sb.AppendLine("            if (Duel.Turn <= 1 || Duel.Phase != DuelPhase.Main1) return false;");
            sb.AppendLine("            if (!target.IsFaceup() || !target.IsDefense()) return false;");
            sb.AppendLine("            if (target.Attack <= 0) return false;");
            sb.AppendLine("            if (IsReposHardKeepDefense(target.Id)) return false;");
            sb.AppendLine();
            sb.AppendLine("            // 카오스 MAX(55410871) 2배 관통 방어 예외");
            sb.AppendLine("            if (Enemy.HasInMonstersZone(55410871, true)");
            sb.AppendLine("                && (4000 - target.Defense) * 2 > (4000 - target.Attack))");
            sb.AppendLine("                return true;");
            sb.AppendLine();
            sb.AppendLine("            // 보드 스탯 집계");
            sb.AppendLine("            int enemyCount = 0;");
            sb.AppendLine("            int enemyFacedown = 0;");
            sb.AppendLine("            int maxEnemyAtk = -1;");
            sb.AppendLine("            bool hasBeatable = false;");
            sb.AppendLine("            IList<ClientCard> ems = Enemy.GetMonsters();");
            sb.AppendLine("            for (int i = 0; i < ems.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard e = ems[i];");
            sb.AppendLine("                if (e == null) continue;");
            sb.AppendLine("                enemyCount++;");
            sb.AppendLine("                if (e.IsFacedown())");
            sb.AppendLine("                {");
            sb.AppendLine("                    enemyFacedown++;");
            sb.AppendLine("                    continue;");
            sb.AppendLine("                }");
            sb.AppendLine("                int ePow = e.GetDefensePower();");
            sb.AppendLine("                if (e.IsAttack() && e.Attack > maxEnemyAtk) maxEnemyAtk = e.Attack;");
            sb.AppendLine("                if (ePow >= 0 && target.Attack > ePow) hasBeatable = true;");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            int atkBoardSum = 0;");
            sb.AppendLine("            int myMaxAtk = target.Attack;");
            sb.AppendLine("            int extraReposableDefSum = 0;");
            sb.AppendLine("            IList<ClientCard> bms = Bot.GetMonsters();");
            sb.AppendLine("            for (int i = 0; i < bms.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard m = bms[i];");
            sb.AppendLine("                if (m == null || !m.IsFaceup()) continue;");
            sb.AppendLine("                if (m.IsAttack())");
            sb.AppendLine("                {");
            sb.AppendLine("                    if (m.Attack > 0) atkBoardSum += m.Attack;");
            sb.AppendLine("                    if (m.Attack > myMaxAtk) myMaxAtk = m.Attack;");
            sb.AppendLine("                }");
            sb.AppendLine("                else if (m.IsDefense() && m != target && m.Attack > 0");
            sb.AppendLine("                    && !IsReposHardKeepDefense(m.Id) && SrIsPrevTurnMonster(m))");
            sb.AppendLine("                {");
            sb.AppendLine("                    extraReposableDefSum += m.Attack;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            // [Tier 1] 킬각 확정 (Lethal) — Lethal-Only 포함 전면 개방");
            sb.AppendLine("            if (enemyCount == 0)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (atkBoardSum + target.Attack + extraReposableDefSum >= Enemy.LifePoints)");
            sb.AppendLine("                    return true;");
            sb.AppendLine("            }");
            sb.AppendLine("            else if (enemyFacedown == 0)");
            sb.AppendLine("            {");
            sb.AppendLine("                int enemyPowerSum = 0;");
            sb.AppendLine("                int maxEnemyPower = -1;");
            sb.AppendLine("                bool allClearable = true;");
            sb.AppendLine("                for (int i = 0; i < ems.Count; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard e = ems[i];");
            sb.AppendLine("                    if (e == null) continue;");
            sb.AppendLine("                    int p = e.GetDefensePower();");
            sb.AppendLine("                    if (p > maxEnemyPower) maxEnemyPower = p;");
            sb.AppendLine("                    if (e.IsAttack()) enemyPowerSum += e.Attack;");
            sb.AppendLine("                    else enemyPowerSum += myMaxAtk;");
            sb.AppendLine("                }");
            sb.AppendLine("                if (myMaxAtk <= maxEnemyPower) allClearable = false;");
            sb.AppendLine("                int projectedDmg = (atkBoardSum + target.Attack + extraReposableDefSum) - enemyPowerSum;");
            sb.AppendLine("                if (allClearable && projectedDmg >= Enemy.LifePoints)");
            sb.AppendLine("                    return true;");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            // [Lethal-Only 경계선] 고수비 벽 카드는 비킬각에서 무조건 수비 유지");
            sb.AppendLine("            if (IsReposLethalOnly(target.Id)) return false;");
            sb.AppendLine();
            sb.AppendLine("            // [Tier 2] 상대 몬스터 0장 직공 가치 확보");
            sb.AppendLine("            if (enemyCount == 0)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (target.Attack >= " + minAtk + " || target.Attack >= target.Defense)");
            sb.AppendLine("                    return true;");
            sb.AppendLine("                return false;");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            // [Tier 3] 전투 우위 (격파 가능 대상 존재 + ATK >= DEF + 역공 치명타 방어)");
            sb.AppendLine("            if (target.Attack >= " + minAtk + " && target.Attack >= target.Defense && hasBeatable)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (maxEnemyAtk <= target.Attack || myMaxAtk > maxEnemyAtk || Bot.LifePoints >= 3000)");
            sb.AppendLine("                    return true;");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        // R20 항목 5: 상대 필드 0장에서도 전환 대상이 남아 있으면 GoToBattlePhase 선점을 막는다 (ReposableCards 만 순회)");
            sb.AppendLine("        private bool SrHasPendingRepos()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel == null || Duel.Player != 0 || Duel.Turn <= 1 || Duel.Phase != DuelPhase.Main1)");
            sb.AppendLine("                return false;");
            sb.AppendLine("            if (Duel.MainPhase == null || Duel.MainPhase.ReposableCards == null)");
            sb.AppendLine("                return false;");
            sb.AppendLine("            IList<ClientCard> reposable = Duel.MainPhase.ReposableCards;");
            sb.AppendLine("            for (int i = 0; i < reposable.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (SmartMonsterReposFor(reposable[i]))");
            sb.AppendLine("                    return true;");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>
        /// B-15: 세트 가능한 카드 종류 판정식 (TYPE_SPELL 0x2 / TYPE_TRAP 0x4 / TYPE_QUICKPLAY 0x10000).
        /// </summary>
        private static string SpellSetKindExpression(string kind)
        {
            switch ((kind ?? "all").ToLowerInvariant())
            {
                case "trap": return "(Card.Data.Type & 0x4) != 0";
                case "quick": return "(Card.Data.Type & 0x2) != 0 && (Card.Data.Type & 0x10000) != 0";
                default: return "(Card.Data.Type & 0x6) != 0";
            }
        }

        /// <summary>
        /// B-15: 제외 카드 판정식 " && !(Card.IsCode(a) || …)". 목록이 비면 빈 문자열(부분 생략).
        /// sameNameAliases 가 ON 이면 <see cref="IsCodeOr"/> 로 별칭까지 펼쳐진다.
        /// </summary>
        private static string SpellSetExcludeExpression(List<int> exclude)
        {
            if (exclude == null || exclude.Count == 0) return "";
            var seen = new HashSet<int>();
            var parts = new List<string>();
            foreach (var id in exclude)
            {
                if (id <= 0 || !seen.Add(id)) continue;
                parts.Add(IsCodeOr("Card", id));
            }
            if (parts.Count == 0) return "";
            return " && !(" + string.Join(" || ", parts) + ")";
        }

        private static string ForbidHelper(string name, List<ForbidRule> rules, Func<ForbidRule, string> cond, bool withTurn,
            Dictionary<ForbidRule, string>? ruleIds = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"        private bool {name}(ClientCard card)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (card == null) return false;");
            foreach (var f in rules)
            {
                string fid;
                if (ruleIds != null && ruleIds.TryGetValue(f, out fid))
                    sb.AppendLine("            // ruleId=" + OneLine(fid));
                var expr = cond(f);
                // 2026-11-01: ③ 금지의 '효과번호' — 발동 금지(IsForbiddenActivate)에서만 의미가 있다.
                //   같은 카드의 여러 효과 중 하나만 막을 때 쓴다(예: 라피 e1/e2 는 허용, e3 만 조건부 금지).
                if (name == "IsForbiddenActivate" && f.EffectDesc >= 0)
                    expr += " && ActivateDescription == " + DescLiteral(f.EffectDesc);
                if (withTurn) expr += " && (" + TurnExpr(f) + ")";
                var exc = ExceptionExpr(f);
                if (exc != null) expr += IsDeny(f) ? " && (" + exc + ")" : " && !(" + exc + ")";
                sb.AppendLine($"            if ({expr}) return true;");
            }
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            return sb.ToString();
        }

        /// <summary>
        /// B-26: 테마 일반소환·세트 금지 헬퍼.
        /// 자유 플레이가 만드는 <c>Summon</c>/<c>MonsterSet</c> 실행기에만 붙는다 — <b>특수소환은 막지 않는다</b>.
        /// 예외 카드는 별칭(sameNameAliases)까지 OR 확장한다.
        /// </summary>
        private static string ThemeSummonForbidHelper(List<ForbidRule> rules, Dictionary<ForbidRule, string>? ruleIds = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("        // B-26: 테마 일반소환·세트 금지 (특수소환은 허용)");
            sb.AppendLine("        private bool IsForbiddenThemeNormalSummon(ClientCard card)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (card == null) return false;");
            sb.AppendLine("            if (card.Data == null || (card.Data.Type & 0x1) == 0) return false;   // 몬스터만 일반소환 대상");
            foreach (var f in rules)
            {
                string fid;
                if (ruleIds != null && ruleIds.TryGetValue(f, out fid))
                    sb.AppendLine("            // ruleId=" + OneLine(fid));
                string expr = "HasSetcode(card, " + f.ThemeCode + ")";
                if (f.ThemeExceptionCards != null && f.ThemeExceptionCards.Count > 0)
                    expr += " && !(" + string.Join(" || ", f.ThemeExceptionCards.Select(id => IsCodeOr("card", id))) + ")";
                expr += " && (" + TurnExpr(f) + ")";
                var exc = ExceptionExpr(f);
                if (exc != null) expr += IsDeny(f) ? " && (" + exc + ")" : " && !(" + exc + ")";
                sb.AppendLine("            if (" + expr + ") return true;");
            }
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            return sb.ToString();
        }

        /// <summary>
        /// 2026-10-30: 효과가 무효된 카드 제외 필터(`ClientCard.IsDisabled()`).
        /// 실행기 73개에서 349회 사용된 판정으로, 이미 무효된 몬스터에 자원을 쓰지 않게 한다.
        /// </summary>
        /// <summary>
        /// 2026-11-02: **파괴 카드**(유령토끼 등)가 '파괴 내성 카드'의 효과에 체인하는 상황인가.
        /// 목록에 있는 파괴 카드만 막는다.
        /// </summary>
        private static void EmitDestroyVsImmuneHelper(StringBuilder sb, AiProfile p)
        {
            var ids = new List<int>();
            foreach (var did in (p.DestroyCardIds ?? new List<int>()))
                foreach (var aid in AliasIds(did))
                    if (!ids.Contains(aid)) ids.Add(aid);

            sb.AppendLine("        // 2026-11-02: 파괴 카드(목록)가 파괴 내성 카드의 효과에 체인하는지 — 발동 낭비 방지");
            sb.AppendLine("        private bool DestroyVsImmune(ClientCard card)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (card == null) return false;");
            sb.AppendLine("            if (!(" + string.Join(" || ", ids.Select(x => "card.IsCode(" + x + ")").ToArray()) + ")) return false;");
            sb.AppendLine("            if (Duel.CurrentChain == null || Duel.CurrentChain.Count == 0) return false;");
            sb.AppendLine("            ClientCard last = Duel.CurrentChain[Duel.CurrentChain.Count - 1];");
            sb.AppendLine("            return IsDestructionImmune(last);");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>
        /// 2026-11-02: **무효화 카드**가 '효과 면역 카드'의 효과에 체인하는 상황인가.
        /// 목록(뵐러/포영)에 있는 카드만 막는다 — 노모어벳처럼 정당한 체인은 통과시킨다.
        /// </summary>
        private static void EmitNegateVsImmuneHelper(StringBuilder sb, AiProfile p)
        {
            var negs = new List<int>();
            foreach (var nid in (p.NegateCardIds ?? new List<int>()))
                foreach (var aid in AliasIds(nid))
                    if (!negs.Contains(aid)) negs.Add(aid);

            sb.AppendLine("        // 2026-11-02: 무효화 카드(목록)가 효과 면역 카드의 효과에 체인하는지 — 단일 후보(n=1) 낭비 방지");
            sb.AppendLine("        private bool NegateVsEffectImmune(ClientCard card)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (card == null) return false;");
            sb.AppendLine("            if (!(" + string.Join(" || ", negs.Select(x => "card.IsCode(" + x + ")").ToArray()) + ")) return false;");
            sb.AppendLine("            if (Duel.CurrentChain == null || Duel.CurrentChain.Count == 0) return false;");
            sb.AppendLine("            ClientCard last = Duel.CurrentChain[Duel.CurrentChain.Count - 1];");
            sb.AppendLine("            // R15c: 묘지/패/제외 발동(필드 앞면 몬스터가 아님)은 효과 면역 상태가 아니다 → 오판 방지");
            sb.AppendLine("            if (last == null || last.Controller != 1 || last.Location != CardLocation.MonsterZone || !last.IsFaceup() || last.IsDisabled()) return false;");
            sb.AppendLine("            return IsEffectImmune(last);");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>
        /// 2026-11-02: '효과를 받지 않는 카드' 목록으로 대상 후보를 거른다(릴리스는 호출부에서 제외).
        /// 전부 걸러지면 **원본 유지**(엔진이 요구한 최소 선택 수 보장).
        /// </summary>
        private static void EmitEffectImmuneHelper(StringBuilder sb, AiProfile p)
        {
            var ids = new List<int>();
            foreach (var iid in (p.EffectImmuneCards ?? new List<int>()))
                foreach (var aid in AliasIds(iid))
                    if (!ids.Contains(aid)) ids.Add(aid);

            sb.AppendLine("        // 2026-11-02: 효과를 받지 않는 카드(목록) — 대상 선택에서 제외. 릴리스(hint=Release)에는 쓰지 않는다");
            sb.AppendLine("        private static bool IsEffectImmune(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (c == null) return false;");
            sb.AppendLine("            return " + string.Join(" || ", ids.Select(x => "c.IsCode(" + x + ")").ToArray()) + ";");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static IList<ClientCard> FilterEffectImmune(IList<ClientCard> cards, int min)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (cards == null) return cards;");
            sb.AppendLine("            List<ClientCard> keep = new List<ClientCard>();");
            sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = cards[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                // R15c (2027-01-01): 상대 필드 앞면 몬스터에만 적용 — 내 카드(Controller 0)/패/덱/엑덱/묘지/제외 카드 무손상");
            sb.AppendLine("                if (c.Controller == 1 && c.Location == CardLocation.MonsterZone && c.IsFaceup() && !c.IsDisabled() && IsEffectImmune(c)) continue;");
            sb.AppendLine("                keep.Add(c);");
            sb.AppendLine("            }");
            sb.AppendLine("            if (keep.Count < min || keep.Count == 0) return cards;   // 남는 후보가 없으면 원본(최소 선택 보장)");
            if (p.DebugEffectLog)
                sb.AppendLine("            if (keep.Count != cards.Count) LogLine(\"[AI-EDITOR] effect-immune before=\" + cards.Count.ToString() + \" after=\" + keep.Count.ToString());");
            sb.AppendLine("            return keep;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        // =====================================================================================
        // R15c (2027-01-01): 엔진 영구 업그레이드 ③ ④ 공통 방출
        //   design: D:\rea-out\_probe\r15c\engine_upgrade_neon_design.md §3 §4
        //   factpack: D:\rea-out\_probe\r15c\engine_upgrade_factpack.md §3 §4
        // =====================================================================================

        private static List<int> ExpandImmunityAliases(List<int> ids)
        {
            var set = new SortedSet<int>();
            if (ids != null)
            {
                foreach (var id in ids)
                {
                    if (id > 0 && id < 500000000) set.Add(id);
                    foreach (var aid in AliasIds(id))
                        if (aid > 0 && aid < 500000000) set.Add(aid);
                }
            }
            return set.ToList();
        }

        private static string JoinIntArray(List<int> ids)
        {
            if (ids == null || ids.Count == 0) return "";
            return string.Join(", ", ids.Select(x => x.ToString()).ToArray());
        }

        /// <summary>
        /// R15c ③: 빌드 시 열린 CDB(40개) 텍스트 스캔 결과로 4종 자동 내성 테이블 + 공통 헬퍼를 C#5 로 방출.
        /// 정적 테이블은 static readonly int[] + Array.BinarySearch (mscorlib 전용 · Android/Mono 안전).
        /// 헬퍼는 상대 필드 앞면 몬스터(EngineImmBase)만 판정 — 내 필드/패/덱/묘지/제외는 항상 false.
        /// </summary>
        private static void EmitEngineAutoImmunity(StringBuilder sb)
        {
            var scan = (CardDatabase.Instance != null && CardDatabase.Instance.IsOpen)
                ? CardDatabase.Instance.ScanAutoImmunities()
                : new CardDatabase.AutoImmunityScanResult();
            var full = ExpandImmunityAliases(scan.FullImmune);
            var nonTarget = ExpandImmunityAliases(scan.NonTargetImmune);
            var monEff = ExpandImmunityAliases(scan.MonsterEffectImmune);
            var destroy = ExpandImmunityAliases(scan.DestroyImmune);

            sb.AppendLine();
            sb.AppendLine("        // ==== R15c 엔진 업그레이드 ③: CDB 텍스트 자동 내성 4종 테이블 (공식 ID self_uncond · 별칭 확장 · 오름차순) ====");
            sb.AppendLine("        // 열린 CDB texts.desc 스캔: unique " + scan.ScannedCards.ToString() + " · 공식 " + scan.OfficialCards.ToString()
                + " · AutoFullImmune=" + full.Count.ToString() + " AutoNonTargetImmune=" + nonTarget.Count.ToString()
                + " AutoMonsterEffectImmune=" + monEff.Count.ToString() + " AutoDestroyImmune=" + destroy.Count.ToString());
            sb.AppendLine("        private static readonly int[] AutoFullImmune = new int[] { " + JoinIntArray(full) + " };");
            sb.AppendLine("        private static readonly int[] AutoNonTargetImmune = new int[] { " + JoinIntArray(nonTarget) + " };");
            sb.AppendLine("        private static readonly int[] AutoMonsterEffectImmune = new int[] { " + JoinIntArray(monEff) + " };");
            sb.AppendLine("        private static readonly int[] AutoDestroyImmune = new int[] { " + JoinIntArray(destroy) + " };");
            sb.AppendLine("        private static bool EngineImmBase(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            return c != null && c.Controller == 1 && c.Location == CardLocation.MonsterZone && c.IsFaceup() && !c.IsDisabled();");
            sb.AppendLine("        }");
            sb.AppendLine("        private bool EngineIsFullImmune(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (!EngineImmBase(c)) return false;");
            sb.AppendLine("            if (Array.BinarySearch(AutoFullImmune, c.Id) >= 0) return true;");
            sb.AppendLine("            if (c.IsCode(60465049) && Enemy != null && Bot != null && Enemy.LifePoints <= Bot.LifePoints) return true;   // 사이코 엔드 퍼니셔(조건부)");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine("        private bool EngineIsNonTargetImmune(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (!EngineImmBase(c)) return false;");
            sb.AppendLine("            if (EngineIsFullImmune(c) || Array.BinarySearch(AutoNonTargetImmune, c.Id) >= 0) return true;");
            sb.AppendLine("            if (c.IsCode(98127546) || c.IsCode(98127547)) return true;   // 사로스=에레스 쿠르누기아스(필드 앞면 링크몹 실전 가드)");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine("        private bool EngineIsMonsterEffectImmune(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (!EngineImmBase(c)) return false;");
            sb.AppendLine("            if (EngineIsFullImmune(c) || Array.BinarySearch(AutoMonsterEffectImmune, c.Id) >= 0) return true;");
            sb.AppendLine("            if (c.HasType(CardType.Synchro) && Enemy != null && Enemy.MonsterZone != null)   // 카오스 앙헬 팀 부여(빛)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < Enemy.MonsterZone.Length; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard m = Enemy.MonsterZone[i];");
            sb.AppendLine("                    if (EngineImmBase(m) && (m.IsCode(22850702) || m.IsCode(22850703))) return true;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine("        private bool EngineIsDestroyImmune(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (!EngineImmBase(c)) return false;");
            sb.AppendLine("            return EngineIsFullImmune(c) || Array.BinarySearch(AutoDestroyImmune, c.Id) >= 0;");
            sb.AppendLine("        }");
        }

        /// <summary>
        /// R15c ④: 런타임 "헛발동 자동 학습" 안전벨트 공통 헬퍼.
        /// <para>opt-in 카드(NoopBlockCards)가 발동(OnChaining player==0)하면 상대 몬스터존 상태 키를 스냅샷하고,
        /// OnChainEnd 에서 상태가 그대로면(헛발동) 그 턴 같은 보드 상태의 재발동을 OnPreActivate 에서 veto 한다.
        /// 상태가 바뀌면 키가 달라져 자동 해제. 모든 상태는 인스턴스 필드(게임/BO3 격리)이고 OnNewTurn 에서 리셋한다.
        /// legacy OnPreActivate 안에서는 Card/ActivatingCard() 가 이전 카드일 수 있으므로 인자 card 만 사용한다.</para>
        /// </summary>
        private static void EmitNoopBeltHelpers(StringBuilder sb, AiProfile p)
        {
            var ids = new List<int>();
            if (p.NoopBlockCards != null)
            {
                foreach (var id in p.NoopBlockCards)
                    if (id > 0 && !ids.Contains(id)) ids.Add(id);
            }
            sb.AppendLine();
            sb.AppendLine("        // ==== R15c 엔진 업그레이드 ④: 런타임 헛발동 자동 학습 안전벨트 (인스턴스 격리 · OnNewTurn 리셋) ====");
            sb.AppendLine("        //   NoopBlockCards = [" + JoinIntArray(ids) + "] — 비어 있으면 학습 비활성(CheckNoopBelt 즉시 반환)");
            sb.AppendLine("        private int _nbTurn = -1;");
            sb.AppendLine("        private int _nbCardId = 0;");
            sb.AppendLine("        private long _nbBeforeKey = 0;");
            sb.AppendLine("        private readonly List<string> _nbBlocked = new List<string>();");
            sb.AppendLine("        private static bool IsNoopBeltCard(int id)");
            sb.AppendLine("        {");
            if (ids.Count == 0)
                sb.AppendLine("            return false;");
            else
                sb.AppendLine("            return " + string.Join(" || ", ids.Select(x => "id == " + x.ToString()).ToArray()) + ";");
            sb.AppendLine("        }");
            sb.AppendLine("        // B-1: 벨트 대상 카드의 실제 발동 문맥만 학습한다 — 몬스터는 몬스터존, 마법/함정은 필드(마함존)만.");
            sb.AppendLine("        //   묘지 소생(②)·엔드 페이즈(④) 등 오프필드/엔드페이즈 발동은 ③ 제거 시도와 무관하므로 안전벨트 대상에서 제외.");
            sb.AppendLine("        private static bool IsNoopBeltContext(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (c == null || !IsNoopBeltCard(c.Id)) return false;");
            sb.AppendLine("            if (c.Data != null && (c.Data.Type & 0x1) != 0) return c.Location == CardLocation.MonsterZone;");
            sb.AppendLine("            return (c.Location & CardLocation.Onfield) != 0;");
            sb.AppendLine("        }");
            sb.AppendLine("        private long EngineEnemyMZoneKey()");
            sb.AppendLine("        {");
            sb.AppendLine("            long k = 17;");
            sb.AppendLine("            if (Enemy != null && Enemy.MonsterZone != null)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < Enemy.MonsterZone.Length; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = Enemy.MonsterZone[i];");
            sb.AppendLine("                    k = k * 31 + (c == null ? 0 : ((long)c.Id * 1000003L + (long)c.Sequence * 97L + (long)c.Position * 7L));");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            return k;");
            sb.AppendLine("        }");
            sb.AppendLine("        private void EngineRecordRemovalAttempt(int cardId)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (cardId <= 0) return;");
            sb.AppendLine("            _nbTurn = Duel.Turn;");
            sb.AppendLine("            _nbCardId = cardId;");
            sb.AppendLine("            _nbBeforeKey = EngineEnemyMZoneKey();");
            sb.AppendLine("        }");
            sb.AppendLine("        private bool EngineIsRemovalBlockedThisTurn(int cardId)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (cardId <= 0) return false;");
            sb.AppendLine("            string key = Duel.Turn.ToString() + \"|\" + cardId.ToString() + \"|\" + EngineEnemyMZoneKey().ToString();");
            sb.AppendLine("            return _nbBlocked.Contains(key);");
            sb.AppendLine("        }");
            sb.AppendLine("        private void EngineResetNoopBelt()");
            sb.AppendLine("        {");
            sb.AppendLine("            _nbBlocked.Clear();");
            sb.AppendLine("            _nbCardId = 0;");
            sb.AppendLine("            _nbTurn = -1;");
            sb.AppendLine("        }");
            sb.AppendLine("        private void CheckNoopBelt()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (_nbCardId <= 0) return;");
            sb.AppendLine("            if (_nbTurn != Duel.Turn) { _nbCardId = 0; return; }");
            sb.AppendLine("            long now = EngineEnemyMZoneKey();");
            sb.AppendLine("            if (now == _nbBeforeKey)");
            sb.AppendLine("            {");
            sb.AppendLine("                string key = Duel.Turn.ToString() + \"|\" + _nbCardId.ToString() + \"|\" + now.ToString();");
            sb.AppendLine("                if (!_nbBlocked.Contains(key))");
            sb.AppendLine("                {");
            sb.AppendLine("                    _nbBlocked.Add(key);");
            sb.AppendLine("                    LogLine(\"[AI-EDITOR] noop-block card=\" + _nbCardId.ToString() + \" turn=\" + Duel.Turn.ToString());");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            _nbCardId = 0;");
            sb.AppendLine("        }");
        }

        /// <summary>
        /// 2026-11-01: `enemyUnusedEffectCount` 조건 또는 ② `skipEffectUsed` 필터를 쓰는가.
        /// (상태 필드/OnChaining 를 조기에 배출해야 해서 Generate 초반에 계산한다)
        /// </summary>
        private static bool UsesEffectUsed(AiProfile p, List<ChoiceRule> choices, List<RouteSet> firstSets, List<RouteSet> secondSets)
        {
            foreach (var ch in choices)
            {
                if (IsListCallback(ch.On) && ch.SkipEffectUsed) return true;   // P1-7: 목록형 콜백 공통
                if ((ch.Conditions ?? new List<Condition>()).Any(x => x.Kind == "enemyUnusedEffectCount")) return true;
            }
            foreach (var a in p.Actions ?? new List<ActionRule>())
                if ((a.Conditions ?? new List<Condition>()).Any(x => x.Kind == "enemyUnusedEffectCount")) return true;
            foreach (var f in p.Forbids ?? new List<ForbidRule>())
                if ((f.Conditions ?? new List<Condition>()).Any(x => x.Kind == "enemyUnusedEffectCount")) return true;
            foreach (var set in firstSets.Concat(secondSets))
            {
                if ((set.Conditions ?? new List<Condition>()).Any(x => x.Kind == "enemyUnusedEffectCount")) return true;
                foreach (var st in RouteSteps(set))
                    foreach (var o in OptionsOf(st))
                        if ((o.Conditions ?? new List<Condition>()).Any(x => x.Kind == "enemyUnusedEffectCount")) return true;
            }
            return false;
        }

        /// <summary>
        /// 2026-11-01: "이번 턴 효과를 사용한 상대 몬스터" 추적 헬퍼.
        /// <para>뵐러/포영은 **지금 효과를 낼 수 있는 몬스터**에게 써야 한다. 이미 효과를 쓴 몬스터에게 날리면 낭비이므로
        /// `OnChaining` 에서 기록한 (카드ID|존) 목록으로 후보를 거른다. 기록은 매 턴 `OnNewTurn` 에서 초기화.</para>
        /// </summary>
        private static void EmitEffectUsedHelpers(StringBuilder sb, bool debugLog)
        {
            sb.AppendLine("        // 2026-11-01: 이번 턴 효과를 사용한 상대 몬스터 — (카드ID|존) 키");
            sb.AppendLine("        private static long EffectKey(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (c == null) return -1;");
            sb.AppendLine("            return ((long)c.Id * 256L) + (long)(c.Sequence & 0xFF);");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private void MarkEffectUsed(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            long key = EffectKey(c);");
            sb.AppendLine("            if (key < 0) return;");
            sb.AppendLine("            if (!_usedEffectKeys.Contains(key)) _usedEffectKeys.Add(key);");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private bool UsedEffect(ClientCard c)");
            sb.AppendLine("        {");
            sb.AppendLine("            long key = EffectKey(c);");
            sb.AppendLine("            if (key < 0) return false;");
            sb.AppendLine("            return _usedEffectKeys.Contains(key);");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        // 이번 턴 효과를 아직 발동하지 않은 몬스터 수 (조건 enemyUnusedEffectCount)");
            sb.AppendLine("        private int CountUnusedEffect(ClientField f)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.MonsterZone == null) return 0;");
            sb.AppendLine("            int n = 0;");
            sb.AppendLine("            for (int i = 0; i < f.MonsterZone.Length; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = f.MonsterZone[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                if (UsedEffect(c)) continue;");
            sb.AppendLine("                n++;");
            sb.AppendLine("            }");
            sb.AppendLine("            return n;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        // ② skipEffectUsed — 이번 턴 효과를 사용한 몬스터 제외");
            sb.AppendLine("        private IList<ClientCard> FilterNotEffectUsed(IList<ClientCard> cards)");
            sb.AppendLine("        {");
            sb.AppendLine("            IList<ClientCard> result = new List<ClientCard>();");
            sb.AppendLine("            if (cards == null) return result;");
            sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = cards[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                if (UsedEffect(c)) continue;");
            sb.AppendLine("                result.Add(c);");
            sb.AppendLine("            }");
            if (debugLog) sb.AppendLine("            if (result.Count != (cards == null ? 0 : cards.Count)) LogLine(\"[AI-EDITOR] skipEffectUsed before=\" + (cards == null ? 0 : cards.Count).ToString() + \" after=\" + result.Count.ToString());");
            sb.AppendLine("            return result;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        private static void EmitDisabledFilterHelper(StringBuilder sb, bool debugLog)
        {
            sb.AppendLine("        // 2026-10-30: 효과 무효 카드 제외 — IsDisabled()");
            sb.AppendLine("        private static IList<ClientCard> FilterNotDisabled(IList<ClientCard> cards)");
            sb.AppendLine("        {");
            sb.AppendLine("            IList<ClientCard> result = new List<ClientCard>();");
            sb.AppendLine("            if (cards == null) return result;");
            sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = cards[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                if (c.IsDisabled()) continue;");
            sb.AppendLine("                result.Add(c);");
            sb.AppendLine("            }");
            if (debugLog) sb.AppendLine("            if (result.Count != (cards == null ? 0 : cards.Count)) LogLine(\"[AI-EDITOR] skipDisabled before=\" + (cards == null ? 0 : cards.Count).ToString() + \" after=\" + result.Count.ToString());");
            sb.AppendLine("            return result;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>
        /// 2026-10-30: **대상 기준** 무효 판정.
        /// `cardIsDisabled` 는 '발동하려는 카드'(Card) 기준이라 "이미 무효된 상대 몬스터에 뵐러를 또 쓰는" 낭비를 막지 못한다.
        /// 여기서는 <c>Duel.CurrentChain</c> 의 마지막 링크(= 내가 지금 응답하려는 카드)를 본다.
        /// </summary>
        private static void EmitChainDisabledHelpers(StringBuilder sb, bool withLast, bool withHas)
        {
            if (withLast)
            {
            sb.AppendLine("        // 2026-10-30: 체인 마지막 링크가 이미 효과 무효인지 (내 카드는 아직 체인에 없다)");
            sb.AppendLine("        private bool ChainLastDisabled()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel.CurrentChain == null || Duel.CurrentChain.Count == 0) return false;");
            sb.AppendLine("            ClientCard c = Duel.CurrentChain[Duel.CurrentChain.Count - 1];");
            sb.AppendLine("            return c != null && c.IsDisabled();");
            sb.AppendLine("        }");
            sb.AppendLine();
            }
            if (withHas)
            {
            sb.AppendLine("        // 2026-10-30: 체인 링크 중 하나라도 효과 무효인 카드가 있는지");
            sb.AppendLine("        private bool ChainHasDisabled()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel.CurrentChain == null) return false;");
            sb.AppendLine("            for (int i = 0; i < Duel.CurrentChain.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = Duel.CurrentChain[i];");
            sb.AppendLine("                if (c != null && c.IsDisabled()) return true;");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            }
        }

        /// <summary>
        /// 2026-10-30: 표시 상태 필터 — 뒷면 제외(`skipFaceDown`) / 앞면만(`onlyFaceUp`).
        /// `FilterNotDisabled` 와 같은 규칙: 제거 후 후보가 `min` 미만이면 그 규칙을 건너뛴다(억지 선택 금지).
        /// </summary>
        /// <summary>
        /// 2026-11-01: 체인 마지막 링크가 **상대 필드의 몬스터**인가.
        /// 뵐러/무한포영은 "앞면 몬스터의 효과를 무효화"하는 카드라, **패·묘지에서 발동한 효과에 체인하면 아무것도 못 막는다**.
        /// 리플레이 `2026-11-01 21-58-42.yrpX`: 패에서 발동한 효과(101403001)에 뵐러를 체인해 카드만 버렸다.
        /// </summary>
        private static void EmitChainLastMonsterHelper(StringBuilder sb)
        {
            sb.AppendLine("        // 2026-11-01: 체인 마지막 링크가 상대 **필드 몬스터**인가 (패/묘지 발동이면 false)");
            sb.AppendLine("        private bool ChainLastEnemyFieldMonster()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel.CurrentChain == null || Duel.CurrentChain.Count == 0) return false;");
            sb.AppendLine("            ClientCard c = Duel.CurrentChain[Duel.CurrentChain.Count - 1];");
            sb.AppendLine("            if (c == null) return false;");
            sb.AppendLine("            if (c.Controller == 0) return false;   // 내 카드는 대상이 아니다");
            sb.AppendLine("            return c.Location == CardLocation.MonsterZone;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        private static void EmitFaceFilterHelpers(StringBuilder sb, bool withNotFaceDown, bool withFaceUpOnly, bool withEnemyOnly, bool debugLog)
        {
            if (withNotFaceDown)
            {
                sb.AppendLine("        // 2026-10-30: 뒷면 카드 제외 — IsFacedown()");
                sb.AppendLine("        private static IList<ClientCard> FilterNotFaceDown(IList<ClientCard> cards)");
                sb.AppendLine("        {");
                sb.AppendLine("            IList<ClientCard> result = new List<ClientCard>();");
                sb.AppendLine("            if (cards == null) return result;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = cards[i];");
                sb.AppendLine("                if (c == null) continue;");
                sb.AppendLine("                if (c.IsFacedown()) continue;");
                sb.AppendLine("                result.Add(c);");
                sb.AppendLine("            }");
                if (debugLog) sb.AppendLine("            if (result.Count != (cards == null ? 0 : cards.Count)) LogLine(\"[AI-EDITOR] skipFaceDown before=\" + (cards == null ? 0 : cards.Count).ToString() + \" after=\" + result.Count.ToString());");
                sb.AppendLine("            return result;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
            if (withFaceUpOnly)
            {
                sb.AppendLine("        // 2026-10-30: 앞면 카드만 — IsFaceup()");
                sb.AppendLine("        private static IList<ClientCard> FilterFaceUp(IList<ClientCard> cards)");
                sb.AppendLine("        {");
                sb.AppendLine("            IList<ClientCard> result = new List<ClientCard>();");
                sb.AppendLine("            if (cards == null) return result;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = cards[i];");
                sb.AppendLine("                if (c == null) continue;");
                sb.AppendLine("                if (!c.IsFaceup()) continue;");
                sb.AppendLine("                result.Add(c);");
                sb.AppendLine("            }");
                if (debugLog) sb.AppendLine("            if (result.Count != (cards == null ? 0 : cards.Count)) LogLine(\"[AI-EDITOR] onlyFaceUp before=\" + (cards == null ? 0 : cards.Count).ToString() + \" after=\" + result.Count.ToString());");
                sb.AppendLine("            return result;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
            if (withEnemyOnly)
            {
                sb.AppendLine("        // B-77 (2026-11-02): 상대(컨트롤러 != 0) 카드만 — 네필 e2 처럼 '상대 몹만 소재로' 쓸 때");
                sb.AppendLine("        private static IList<ClientCard> FilterEnemyOnly(IList<ClientCard> cards)");
                sb.AppendLine("        {");
                sb.AppendLine("            IList<ClientCard> result = new List<ClientCard>();");
                sb.AppendLine("            if (cards == null) return result;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = cards[i];");
                sb.AppendLine("                if (c == null) continue;");
                sb.AppendLine("                if (c.Controller == 0) continue;   // 내 카드 제외");
                sb.AppendLine("                result.Add(c);");
                sb.AppendLine("            }");
                if (debugLog) sb.AppendLine("            if (result.Count != (cards == null ? 0 : cards.Count)) LogLine(\"[AI-EDITOR] onlyEnemy before=\" + (cards == null ? 0 : cards.Count).ToString() + \" after=\" + result.Count.ToString());");
                sb.AppendLine("            return result;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
        }

        /// <summary>
        /// B-29: 내성 몬스터 제외 필터. WindBot 내장 목록(`CardExtension`)을 그대로 쓴다.
        /// 몬스터: IsMonsterInvincible / IsShouldNotBeTarget / IsShouldNotBeMonsterTarget
        /// 마함: IsShouldNotBeSpellTrapTarget
        /// </summary>
        private static void EmitResistFilterHelper(StringBuilder sb, bool debugLog, bool iceygo)
        {
            sb.AppendLine("        // B-29: 내성 몹(대상/효과 보호) 제외 — WindBot 내장 목록 사용");
            if (!iceygo)
            {
                sb.AppendLine("        private static IList<ClientCard> FilterResistant(IList<ClientCard> cards)");
                sb.AppendLine("        {");
                sb.AppendLine("            IList<ClientCard> result = new List<ClientCard>();");
                sb.AppendLine("            if (cards == null) return result;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = cards[i];");
                sb.AppendLine("                if (c == null) continue;");
                sb.AppendLine("                if (c.Data != null && (c.Data.Type & 0x1) != 0)   // 몬스터");
                sb.AppendLine("                {");
                sb.AppendLine("                    if (c.IsMonsterInvincible() || c.IsShouldNotBeTarget() || c.IsShouldNotBeMonsterTarget()) continue;");
                sb.AppendLine("                }");
                sb.AppendLine("                else if (c.Data != null && (c.Data.Type & 0x6) != 0)   // 마법/함정");
                sb.AppendLine("                {");
                sb.AppendLine("                    if (c.IsShouldNotBeSpellTrapTarget()) continue;");
                sb.AppendLine("                }");
                sb.AppendLine("                result.Add(c);");
                sb.AppendLine("            }");
                if (debugLog) sb.AppendLine("            if (result.Count != (cards == null ? 0 : cards.Count)) LogLine(\"[AI-EDITOR] skipResistant before=\" + (cards == null ? 0 : cards.Count).ToString() + \" after=\" + result.Count.ToString());");
                sb.AppendLine("            return result;");
                sb.AppendLine("        }");
                sb.AppendLine();
                return;
            }
            // R10/R11: iceygo 한정 — 비대상 선택(소재 4종·릴리스/파괴)에서 대상 내성 체크를 스킵하고, 필터 후 min 미만이면 원본 후보로 복원
            sb.AppendLine("        // R10/R11: iceygo 한정 — 비대상 선택(소재 511/512/513/533·릴리스 500·파괴 502) 동적 대상 내성 스킵 + 필드 밖/아군/뒷면 보존 + 후보 증발(min 미만) 안전 복원");
            sb.AppendLine("        private static IList<ClientCard> FilterResistant(IList<ClientCard> cards, int hint, int min)");
            sb.AppendLine("        {");
            sb.AppendLine("            IList<ClientCard> result = new List<ClientCard>();");
            sb.AppendLine("            if (cards == null) return result;");
            sb.AppendLine("            if (hint == HintMsg.FusionMaterial || hint == HintMsg.SynchroMaterial || hint == HintMsg.XyzMaterial || hint == HintMsg.LinkMaterial)");
            sb.AppendLine("                return new List<ClientCard>(cards);   // 소재 선택은 비대상 — OCG 코어가 불법 소재를 이미 제외하고 후보를 넘긴다");
            sb.AppendLine("            bool isRelease = hint == HintMsg.Release;");
            sb.AppendLine("            bool isDestroy = hint == HintMsg.Destroy;");
            sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = cards[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                if (c.Controller != 1 || (c.Location & CardLocation.Onfield) == 0 || c.IsFacedown()) { result.Add(c); continue; }   // R11: 상대 필드 앞면만 내성 검사(묘지/패/제외/아군/뒷면 보존)");
            sb.AppendLine("                if (c.Data != null && (c.Data.Type & 0x1) != 0)   // 몬스터");
            sb.AppendLine("                {");
            sb.AppendLine("                    if (isRelease)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        if (c.IsMonsterInvincible()) continue;   // 릴리스(비대상): 전투 무적만 유지");
            sb.AppendLine("                    }");
            sb.AppendLine("                    else if (isDestroy)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        // R11: 파괴(502)는 비대상일 수 있다 → Spright Elf 등 동적 링크 대상 내성(IsShouldNotBeTarget) 스킵, 정적 enum 완전 내성만 유지");
            sb.AppendLine("                        if (c.IsMonsterInvincible() || c.IsShouldNotBeMonsterTarget() || (!c.IsDisabled() && c.IsFaceup() && !c.HasType(CardType.Normal) && Enum.IsDefined(typeof(WindBot.Game.AI.Enums.ShouldNotBeTarget), c.Id))) continue;");
            sb.AppendLine("                    }");
            sb.AppendLine("                    else if (c.IsMonsterInvincible() || c.IsShouldNotBeTarget() || c.IsShouldNotBeMonsterTarget()) continue;");
            sb.AppendLine("                }");
            sb.AppendLine("                else if (c.Data != null && (c.Data.Type & 0x6) != 0)   // 마법/함정");
            sb.AppendLine("                {");
            sb.AppendLine("                    if (c.IsShouldNotBeSpellTrapTarget()) continue;");
            sb.AppendLine("                }");
            sb.AppendLine("                result.Add(c);");
            sb.AppendLine("            }");
            if (debugLog) sb.AppendLine("            if (result.Count != (cards == null ? 0 : cards.Count)) LogLine(\"[AI-EDITOR] skipResistant before=\" + (cards == null ? 0 : cards.Count).ToString() + \" after=\" + result.Count.ToString());");
            sb.AppendLine("            if (result.Count < min)   // R10: 후보 증발(min 미만) 안전 복원 — 빈 목록 대신 원본 반환");
            sb.AppendLine("            {");
            if (debugLog) sb.AppendLine("                LogLine(\"[AI-EDITOR] resist restore before=\" + cards.Count.ToString() + \" after=\" + result.Count.ToString() + \" min=\" + min.ToString());");
            sb.AppendLine("                return new List<ClientCard>(cards);");
            sb.AppendLine("            }");
            sb.AppendLine("            return result;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>
        /// 2026-10-29: 내 엑스트라 덱에 특정 카드가 있는지 (예: 플뢰르 드 바로네스 84815190).
        /// `extraHas` 조건이 있을 때만 생성된다.
        /// </summary>
        private static void EmitExtraHasHelper(StringBuilder sb)
        {
            sb.AppendLine("        // 내 엑스트라 덱에 특정 카드 (extraHas)");
            sb.AppendLine("        private static bool ExtraHas(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.ExtraDeck == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.ExtraDeck.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = f.ExtraDeck[i];");
            sb.AppendLine("                if (c != null && c.IsCode(code)) return true;");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        private static string StaticHelper(string name, string ret, string args, params string[] body)        {
            var sb = new StringBuilder();
            sb.AppendLine($"        private static {ret} {name}({args})");
            sb.AppendLine("        {");
            foreach (var line in body) sb.AppendLine(line);
            sb.AppendLine("        }");
            sb.AppendLine();
            return sb.ToString();
        }

        /// <summary>이 엔진 전용 대사: 런타임에 WindBot Dialogs 인스턴스의 문자열을 교체한다.</summary>
        private static void EmitDialogs(StringBuilder sb, string file, string cls)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(file ?? "");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = new string(name.Where(ch => ch != '"' && ch != '\\' && ch != '/' && ch != ':').ToArray());
            if (name.Length == 0) return;

            var fields = new (string Field, string Type)[]
            {
                ("_welcome", "string[]"), ("_deckerror", "string[]"), ("_duelstart", "string[]"),
                ("_newturn", "string[]"), ("_endturn", "string[]"), ("_directattack", "string[]"),
                ("_attack", "string[]"), ("_ondirectattack", "string[]"), ("_facedownmonstername", "string"),
                ("_activate", "string[]"), ("_summon", "string[]"), ("_setmonster", "string[]"),
                ("_chaining", "string[]"), ("_surrender", "string[]"), ("_custom", "string[]"),
            };

            sb.AppendLine();
            sb.AppendLine("        // ---- 이 엔진 전용 대사 (Dialogs/" + name + ".json) ----");
            sb.AppendLine("        private static bool _dlgApplied;");
            sb.AppendLine();
            sb.AppendLine("        private static void ApplyDialogs(GameAI ai)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (_dlgApplied || ai == null) return;");
            sb.AppendLine("            _dlgApplied = true;");
            sb.AppendLine("            try");
            sb.AppendLine("            {");
            sb.AppendLine("                // B-43: 대사 파일 경로 후보 — 실행기 DLL 위치(Executors) 기준 → AppDomain → 상대 경로");
            sb.AppendLine("                //   (안드로이드에서는 AppDomain.BaseDirectory 가 WindBot 폴더가 아니라서 못 찾는다)");
            sb.AppendLine("                string path = null;");
            sb.AppendLine("                string asmDir = null;");
            sb.AppendLine("                try { asmDir = Path.GetDirectoryName(typeof(" + cls + ").Assembly.Location); } catch { }");
            sb.AppendLine("                string root = null;");
            sb.AppendLine("                if (asmDir != null && asmDir.Length > 0) root = Path.GetDirectoryName(asmDir);");
            sb.AppendLine("                string[] cand = new string[3];");
            sb.AppendLine("                cand[0] = (root != null && root.Length > 0) ? Path.Combine(Path.Combine(root, \"Dialogs\"), \"" + name + ".json\") : null;");
            sb.AppendLine("                cand[1] = Path.Combine(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, \"Dialogs\"), \"" + name + ".json\");");
            sb.AppendLine("                cand[2] = Path.Combine(\"Dialogs\", \"" + name + ".json\");");
            sb.AppendLine("                for (int i = 0; i < cand.Length; i++)");
            sb.AppendLine("                    if (cand[i] != null && cand[i].Length > 0 && File.Exists(cand[i])) { path = cand[i]; break; }");
            sb.AppendLine("                if (path == null)");
            sb.AppendLine("                {");
            sb.AppendLine("                    Console.WriteLine(\"[AI-EDITOR] dialog file not found. tried: \" + (cand[0] == null ? \"-\" : cand[0]) + \" | \" + cand[1]);");
            sb.AppendLine("                    return;");
            sb.AppendLine("                }");
            sb.AppendLine("                DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(DlgData));");
            sb.AppendLine("                DlgData d;");
            sb.AppendLine("                using (FileStream fs = File.OpenRead(path)) d = (DlgData)ser.ReadObject(fs);");
            sb.AppendLine("                FieldInfo fi = typeof(GameAI).GetField(\"_dialogs\", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);");
            sb.AppendLine("                object dlg = fi == null ? null : fi.GetValue(ai);");
            sb.AppendLine("                if (dlg == null) return;");
            foreach (var (field, _) in fields)
                sb.AppendLine("                SetDlg(dlg, \"" + field + "\", d." + field.TrimStart('_') + ");");
            sb.AppendLine("                Console.WriteLine(\"[AI-EDITOR] dialog applied: " + name + "\");");
            sb.AppendLine("            }");
            sb.AppendLine("            catch (Exception ex) { Console.WriteLine(\"[AI-EDITOR] dialog apply failed: \" + ex.Message); }");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static void SetDlg(object dlg, string name, object value)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (value == null) return;");
            sb.AppendLine("            FieldInfo f = dlg.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);");
            sb.AppendLine("            if (f != null) f.SetValue(dlg, value);");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        [DataContract]");
            sb.AppendLine("        private class DlgData");
            sb.AppendLine("        {");
            foreach (var (field, type) in fields)
                sb.AppendLine("            [DataMember] public " + type + " " + field.TrimStart('_') + " { get; set; }");
            sb.AppendLine("        }");
        }

        /// <summary>내 발동 조건 헬퍼 (체인에 내 카드가 올라가 있는지).</summary>
        private static void EmitMyActivatedHelper(StringBuilder sb)
        {
            sb.AppendLine("        // ---- 지금 체인에 내가 발동한 카드가 있는지 (handOnly = 패에서 발동) ----");
            sb.AppendLine("        private bool MyCardActivated(bool handOnly)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel.CurrentChain == null) return false;");
            sb.AppendLine("            for (int i = 0; i < Duel.CurrentChain.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = Duel.CurrentChain[i];");
            sb.AppendLine("                if (c == null || c.Controller != 0) continue;");
            sb.AppendLine("                if (!handOnly || c.Location == CardLocation.Hand) return true;");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>상대 발동 조건 헬퍼 (0=몬스터 1=마법 2=함정).</summary>
        private static void EmitOppActivatedHelper(StringBuilder sb)
        {
            sb.AppendLine("        // ---- 지금 체인에서 '상대가' 마지막으로 발동한 카드의 종류 ----");
            sb.AppendLine("        private bool OppActivated(int kind)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel.CurrentChain == null) return false;");
            sb.AppendLine("            for (int i = Duel.CurrentChain.Count - 1; i >= 0; i--)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = Duel.CurrentChain[i];");
            sb.AppendLine("                if (c == null || c.Controller != 1) continue;   // 상대 카드만");
            sb.AppendLine("                if (kind == 0) return c.IsMonster();");
            sb.AppendLine("                if (kind == 1) return c.IsSpell();");
            sb.AppendLine("                return c.IsTrap();");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>테마(아키타입) setcode 판정 헬퍼 생성 (B-14 에서 분리).</summary>
        private static void EmitHasSetcodeHelper(StringBuilder sb, bool iceygo = false)
        {
            sb.AppendLine("        // ---- 테마(아키타입) 판정: ClientCard.Data.Setcode 4슬롯 비교 ----");
            sb.AppendLine("        private static bool HasSetcode(ClientCard c, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (c == null) return false;");
            sb.AppendLine("            if (code == 0) return true;   // 전체(테마 무관)");
            if (iceygo)
            {
                // R14b W-4: iceygo HasSetcode 는 settype/setsubtype 마스크 비교 (원시 16비트 비교는 오판)
                sb.AppendLine("            return c.HasSetcode(code);");
            }
            else
            {
                sb.AppendLine("            if (c.Data == null) return false;");
                sb.AppendLine("            long sc = c.Data.Setcode;");
                sb.AppendLine("            if ((sc & 0xFFFF) == code) return true;");
                sb.AppendLine("            if (((sc >> 16) & 0xFFFF) == code) return true;");
                sb.AppendLine("            if (((sc >> 32) & 0xFFFF) == code) return true;");
                sb.AppendLine("            if (((sc >> 48) & 0xFFFF) == code) return true;");
                sb.AppendLine("            return false;");
            }
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>테마(아키타입) 조건 헬퍼 생성.</summary>
        /// <summary>
        /// B-32: 테마 조건 + **제외 카드** 헬퍼 (Hand/Field/Gy × 전체/몬스터만).
        /// `handHasTheme` 등에 `excludeCards` 가 있을 때만 생성된다.
        /// </summary>
        private static void EmitThemeExceptHelpers(StringBuilder sb)
        {
            sb.AppendLine("        // B-32: 테마 조건에서 특정 카드 제외 (예: 스퀴즈는 콤보 대상이 아님)");
            sb.AppendLine("        private static bool HasThemeExcept(ClientCard c, int code, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (c == null || c.Data == null) return false;");
            sb.AppendLine("            if (!HasSetcode(c, code)) return false;");
            sb.AppendLine("            for (int i = 0; i < except.Length; i++) if (c.IsCode(except[i])) return false;");
            sb.AppendLine("            return true;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool IsThemeMonsterExcept(ClientCard c, int code, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (c == null || c.Data == null) return false;");
            sb.AppendLine("            if ((c.Data.Type & 0x1) == 0) return false;   // TYPE_MONSTER");
            sb.AppendLine("            return HasThemeExcept(c, code, except);");
            sb.AppendLine("        }");
            sb.AppendLine();
            // Hand
            sb.AppendLine("        private static bool HandHasThemeExcept(ClientField f, int code, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Hand == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.Hand.Count; i++) if (HasThemeExcept(f.Hand[i], code, except)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool HandHasThemeMonsterExcept(ClientField f, int code, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Hand == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.Hand.Count; i++) if (IsThemeMonsterExcept(f.Hand[i], code, except)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            // Graveyard
            sb.AppendLine("        private static bool GyHasThemeExcept(ClientField f, int code, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Graveyard == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.Graveyard.Count; i++) if (HasThemeExcept(f.Graveyard[i], code, except)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool GyHasThemeMonsterExcept(ClientField f, int code, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Graveyard == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.Graveyard.Count; i++) if (IsThemeMonsterExcept(f.Graveyard[i], code, except)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            // Field
            sb.AppendLine("        private static bool FieldHasThemeExcept(ClientField f, int code, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.MonsterZone == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.MonsterZone.Length; i++) if (HasThemeExcept(f.MonsterZone[i], code, except)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool FieldHasThemeMonsterExcept(ClientField f, int code, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.MonsterZone == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.MonsterZone.Length; i++) if (IsThemeMonsterExcept(f.MonsterZone[i], code, except)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        private static void EmitThemeHelpers(StringBuilder sb, bool monsterOnly)
        {
            sb.AppendLine("        private static bool FieldHasTheme(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.MonsterZone == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.MonsterZone.Length; i++)");
            sb.AppendLine("                if (HasSetcode(f.MonsterZone[i], code)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool HandHasTheme(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Hand == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.Hand.Count; i++)");
            sb.AppendLine("                if (HasSetcode(f.Hand[i], code)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool GyHasTheme(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Graveyard == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.Graveyard.Count; i++)");
            sb.AppendLine("                if (HasSetcode(f.Graveyard[i], code)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            // 2026-12-03: 테마 장수 조건(value>1) — boolean 헬퍼와 같은 존/조건을 센다.
            sb.AppendLine("        private static int CountFieldTheme(ClientField f, int code, bool monsterOnly, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.MonsterZone == null) return 0;");
            sb.AppendLine("            int n = 0;");
            sb.AppendLine("            for (int i = 0; i < f.MonsterZone.Length; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = f.MonsterZone[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                if (monsterOnly && (c.Data == null || (c.Data.Type & 0x1) == 0)) continue;");
            sb.AppendLine("                if (!HasSetcode(c, code)) continue;");
            sb.AppendLine("                if (except != null && System.Array.IndexOf(except, c.Id) >= 0) continue;");
            sb.AppendLine("                n++;");
            sb.AppendLine("            }");
            sb.AppendLine("            return n;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static int CountHandTheme(ClientField f, int code, bool monsterOnly, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Hand == null) return 0;");
            sb.AppendLine("            int n = 0;");
            sb.AppendLine("            for (int i = 0; i < f.Hand.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = f.Hand[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                if (monsterOnly && (c.Data == null || (c.Data.Type & 0x1) == 0)) continue;");
            sb.AppendLine("                if (!HasSetcode(c, code)) continue;");
            sb.AppendLine("                if (except != null && System.Array.IndexOf(except, c.Id) >= 0) continue;");
            sb.AppendLine("                n++;");
            sb.AppendLine("            }");
            sb.AppendLine("            return n;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static int CountGyTheme(ClientField f, int code, bool monsterOnly, int[] except)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Graveyard == null) return 0;");
            sb.AppendLine("            int n = 0;");
            sb.AppendLine("            for (int i = 0; i < f.Graveyard.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = f.Graveyard[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                if (monsterOnly && (c.Data == null || (c.Data.Type & 0x1) == 0)) continue;");
            sb.AppendLine("                if (!HasSetcode(c, code)) continue;");
            sb.AppendLine("                if (except != null && System.Array.IndexOf(except, c.Id) >= 0) continue;");
            sb.AppendLine("                n++;");
            sb.AppendLine("            }");
            sb.AppendLine("            return n;");
            sb.AppendLine("        }");
            sb.AppendLine();
            if (!monsterOnly) return;
            sb.AppendLine("        // B-14: 테마 + 몬스터만 (Data.Type & 0x1)");
            sb.AppendLine("        private static bool IsThemeMonster(ClientCard c, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (c == null || c.Data == null) return false;");
            sb.AppendLine("            if ((c.Data.Type & 0x1) == 0) return false;   // TYPE_MONSTER");
            sb.AppendLine("            return HasSetcode(c, code);");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool FieldHasThemeMonster(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.MonsterZone == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.MonsterZone.Length; i++)");
            sb.AppendLine("                if (IsThemeMonster(f.MonsterZone[i], code)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool HandHasThemeMonster(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Hand == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.Hand.Count; i++)");
            sb.AppendLine("                if (IsThemeMonster(f.Hand[i], code)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool GyHasThemeMonster(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null || f.Graveyard == null) return false;");
            sb.AppendLine("            for (int i = 0; i < f.Graveyard.Count; i++)");
            sb.AppendLine("                if (IsThemeMonster(f.Graveyard[i], code)) return true;");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>B-14: 규칙별 '테마 카드 우선' 선택 헬퍼 생성.</summary>
        private static void EmitThemePickHelpers(StringBuilder sb, List<ChoiceRule> themeRules)
        {
            for (int n = 1; n <= themeRules.Count; n++)
            {
                var r = themeRules[n - 1];
                sb.AppendLine("        // B-14: 테마 카드 우선 — setcode " + r.ThemeCode +
                              (r.ThemeMonsterOnly ? " · 몬스터만" : "") +
                              " · 제외 " + (r.ExcludeCards == null ? 0 : r.ExcludeCards.Count));
                sb.AppendLine("        private static IList<ClientCard> PickByTheme_" + n + "(IList<ClientCard> cards, int max)");
                sb.AppendLine("        {");
                sb.AppendLine("            List<ClientCard> picked = new List<ClientCard>();");
                sb.AppendLine("            for (int i = 0; i < cards.Count && picked.Count < max; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = cards[i];");
                sb.AppendLine("                if (c == null) continue;");
                sb.AppendLine("                if (!HasSetcode(c, " + r.ThemeCode + ")) continue;");
                if (r.ThemeMonsterOnly)
                {
                    sb.AppendLine("                if (c.Data == null || (c.Data.Type & 0x1) == 0) continue;   // 몬스터만");
                }
                if (r.ExcludeCards != null)
                {
                    foreach (var id in r.ExcludeCards)
                    {
                        if (id <= 0) continue;
                        sb.AppendLine("                if (" + IsCodeOr("c", id) + ") continue;   // 제외 카드");
                    }
                }
                sb.AppendLine("                picked.Add(c);");
                sb.AppendLine("            }");
                sb.AppendLine("            return picked;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
        }

        /// <summary>B-22: 규칙별 '제외 카드' 후보 필터 헬퍼 생성 (SelectCard 전용).</summary>
        /// <summary>
        /// P1-5: 덱 잔량 조건 헬퍼 — ClientField.Deck 안전 조회(null 허용).
        /// Android Mono ILLink 트리밍 환경에서도 안전한 기본 컬렉션 API 만 사용한다.
        /// </summary>
        private static void EmitDeckHasHelpers(StringBuilder sb, bool iceygo = false)
        {
            sb.AppendLine("        // P1-5: 덱에 특정 카드 존재/장수 — ClientField.Deck null 안전 조회");
            if (iceygo)
            {
                // R14b C-1: iceygo 덱 카드는 Id=0 으로 초기화됨 → HasInDeck/GetCardCountInDeck.
                // DeckTrackingActive 가드로 상대 덱(숨김) 조회 시 CanQueryDeck 에러로그 차단.
                sb.AppendLine("        private static bool DeckHas(ClientField f, int code)");
                sb.AppendLine("        { if (f == null || !f.DeckTrackingActive) return false; return f.HasInDeck(code); }");
                sb.AppendLine("        private static int DeckCardCount(ClientField f, int code)");
                sb.AppendLine("        { if (f == null || !f.DeckTrackingActive) return 0; return f.GetCardCountInDeck(code); }");
                sb.AppendLine();
                return;
            }
            sb.AppendLine("        private static bool DeckHas(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null) return false;");
            sb.AppendLine("            if (f.Deck != null)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < f.Deck.Count; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = f.Deck[i];");
            sb.AppendLine("                    if (c != null && c.IsCode(code)) return true;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static int DeckCardCount(ClientField f, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null) return 0;");
            sb.AppendLine("            int n = 0;");
            sb.AppendLine("            if (f.Deck != null)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < f.Deck.Count; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = f.Deck[i];");
            sb.AppendLine("                    if (c != null && c.IsCode(code)) n++;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            return n;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        private static void EmitExcludeCodeHelpers(StringBuilder sb, List<ChoiceRule> excludeRules)
        {
            for (int n = 1; n <= excludeRules.Count; n++)
            {
                var r = excludeRules[n - 1];
                var ids = (r.ExcludeCards ?? new List<int>()).Where(id => id > 0).ToList();
                sb.AppendLine("        // B-22 / P1-7: 제외 카드 — 정책과 무관하게 목록형 콜백 후보에서 먼저 제거 (" + string.Join(", ", ids) + ")");
                sb.AppendLine("        private static IList<ClientCard> ExcludeCodes_" + n + "(IList<ClientCard> cards)");
                sb.AppendLine("        {");
                sb.AppendLine("            List<ClientCard> kept = new List<ClientCard>();");
                sb.AppendLine("            if (cards == null) return kept;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = cards[i];");
                sb.AppendLine("                if (c == null) continue;");
                foreach (var id in ids)
                    sb.AppendLine("                if (" + IsCodeOr("c", id) + ") continue;   // 제외 카드");
                sb.AppendLine("                kept.Add(c);");
                sb.AppendLine("            }");
                sb.AppendLine("            return kept;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
        }

        /// <summary>B-17: 규칙별 '발동 중인 카드(체인)' 선택 헬퍼 생성.</summary>
        private static void EmitChainPickHelpers(StringBuilder sb, List<ChoiceRule> chainRules)
        {
            for (int n = 1; n <= chainRules.Count; n++)
            {
                sb.AppendLine("        // B-17: 발동 중인 카드(체인) 우선 — 체인을 뒤에서부터 훑어 상대 카드 중 후보에 있는 것을 고른다");
                sb.AppendLine("        private IList<ClientCard> PickChainCard_" + n + "(IList<ClientCard> cards, int max)");
                sb.AppendLine("        {");
                sb.AppendLine("            List<ClientCard> picked = new List<ClientCard>();");
                sb.AppendLine("            if (cards == null || Duel.CurrentChain == null) return picked;");
                sb.AppendLine("            for (int i = Duel.CurrentChain.Count - 1; i >= 0 && picked.Count < max; i--)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard lc = Duel.CurrentChain[i];");
                sb.AppendLine("                if (lc == null) continue;");
                sb.AppendLine("                if (lc.Controller == 0) continue;   // 상대(플레이어)가 발동한 카드만");
                sb.AppendLine("                int hit = -1;");
                sb.AppendLine("                for (int j = 0; j < cards.Count; j++)   // 1순위: 같은 존/시퀀스 (같은 카드 2장 구분)");
                sb.AppendLine("                {");
                sb.AppendLine("                    ClientCard c = cards[j];");
                sb.AppendLine("                    if (c == null) continue;");
                sb.AppendLine("                    if (c.Id != lc.Id || c.Controller != lc.Controller) continue;");
                sb.AppendLine("                    if (c.Location != lc.Location || c.Sequence != lc.Sequence) continue;");
                sb.AppendLine("                    hit = j; break;");
                sb.AppendLine("                }");
                sb.AppendLine("                if (hit < 0) for (int j = 0; j < cards.Count; j++)   // 2순위(폴백): 카드ID+컨트롤러");
                sb.AppendLine("                {");
                sb.AppendLine("                    ClientCard c = cards[j];");
                sb.AppendLine("                    if (c == null) continue;");
                sb.AppendLine("                    if (c.Id != lc.Id || c.Controller != lc.Controller) continue;");
                sb.AppendLine("                    hit = j; break;");
                sb.AppendLine("                }");
                sb.AppendLine("                if (hit < 0) continue;");
                sb.AppendLine("                if (!picked.Contains(cards[hit])) picked.Add(cards[hit]);");
                sb.AppendLine("                }");
                sb.AppendLine("            return picked;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
        }

        /// <summary>이번 턴 이벤트 카운터(서치/소환/묘지 이동/드로우) 생성.</summary>
        private static void EmitEventCounters(StringBuilder sb)
        {
            sb.AppendLine("        // ---- 이번 턴 이벤트 카운터 (존 이동량 기반 추정) ----");
            sb.AppendLine("        // 0=서치(덱→패) 1=일반소환 2=특수소환 3=묘지→제외 4=묘지→패 5=묘지→특소 6=덱→묘지 7=덱→특소 8=드로우");
            sb.AppendLine("        private int _evtTurn = -1;");
            sb.AppendLine("        private bool _prevReady;");
            sb.AppendLine("        private int[] _evt = new int[20];");
            sb.AppendLine("        private int[] _prev = new int[12];");
            sb.AppendLine("        private int[] _draws = new int[2];");
            sb.AppendLine("        private List<ClientCard> _prevBotMon = new List<ClientCard>();");
            sb.AppendLine("        private List<ClientCard> _prevEnemyMon = new List<ClientCard>();");
            sb.AppendLine();
            sb.AppendLine("        public override void OnDraw(int player)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (player >= 0 && player <= 1) _draws[player]++;");
            sb.AppendLine("            base.OnDraw(player);");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static int ZoneCount(ClientField f, int idx)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (f == null) return 0;");
            sb.AppendLine("            if (idx == 0) return f.Deck == null ? 0 : f.Deck.Count;");
            sb.AppendLine("            if (idx == 1) return f.Hand == null ? 0 : f.Hand.Count;");
            sb.AppendLine("            if (idx == 2) return f.Graveyard == null ? 0 : f.Graveyard.Count;");
            sb.AppendLine("            if (idx == 3) return f.Banished == null ? 0 : f.Banished.Count;");
            sb.AppendLine("            if (idx == 4) return f.GetMonsterCount();");
            sb.AppendLine("            return f.ExtraDeck == null ? 0 : f.ExtraDeck.Count;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private int EventCount(ClientField f, int id)");
            sb.AppendLine("        {");
            sb.AppendLine("            UpdateEvents();");
            sb.AppendLine("            return _evt[((f == Bot) ? 0 : 1) * 10 + id];");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private void CaptureEvents()");
            sb.AppendLine("        {");
            sb.AppendLine("            for (int s = 0; s < 2; s++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientField f = (s == 0) ? Bot : Enemy;");
            sb.AppendLine("                for (int i = 0; i < 6; i++) _prev[s * 6 + i] = ZoneCount(f, i);");
            sb.AppendLine("            }");
            sb.AppendLine("            if (Bot.MonsterZone != null) _prevBotMon = Bot.GetMonsters();");
            sb.AppendLine("            if (Enemy.MonsterZone != null) _prevEnemyMon = Enemy.GetMonsters();");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private void UpdateEvents()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Bot == null || Enemy == null) return;");
            sb.AppendLine("            if (!_prevReady)");
            sb.AppendLine("            {");
            sb.AppendLine("                _prevReady = true;");
            sb.AppendLine("                _evtTurn = Duel.Turn;");
            sb.AppendLine("                CaptureEvents();");
            sb.AppendLine("                return;");
            sb.AppendLine("            }");
            sb.AppendLine("            if (_evtTurn != Duel.Turn)");
            sb.AppendLine("            {");
            sb.AppendLine("                _evtTurn = Duel.Turn;");
            sb.AppendLine("                for (int i = 0; i < _evt.Length; i++) _evt[i] = 0;");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            for (int s = 0; s < 2; s++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientField f = (s == 0) ? Bot : Enemy;");
            sb.AppendLine("                int o = s * 6;");
            sb.AppendLine("                int e = s * 10;");
            sb.AppendLine("                int deck = ZoneCount(f, 0) - _prev[o + 0];");
            sb.AppendLine("                int hand = ZoneCount(f, 1) - _prev[o + 1];");
            sb.AppendLine("                int gy = ZoneCount(f, 2) - _prev[o + 2];");
            sb.AppendLine("                int ban = ZoneCount(f, 3) - _prev[o + 3];");
            sb.AppendLine("                int draw = _draws[s];");
            sb.AppendLine("                _draws[s] = 0;");
            sb.AppendLine();
            sb.AppendLine("                if (draw > 0) _evt[e + 8] += draw;                             // 드로우");
            sb.AppendLine("                if (deck < 0 && hand > 0)");
            sb.AppendLine("                {");
            sb.AppendLine("                    int n = Math.Min(-deck, hand) - draw;");
            sb.AppendLine("                    if (n > 0) _evt[e + 0] += n;            // 서치(드로우 제외)");
            sb.AppendLine("                }");
            sb.AppendLine("                if (gy < 0 && ban > 0) _evt[e + 3] += Math.Min(-gy, ban);      // 묘지→제외");
            sb.AppendLine("                if (gy < 0 && hand > 0) _evt[e + 4] += Math.Min(-gy, hand);    // 묘지→패");
            sb.AppendLine("                if (deck < 0 && gy > 0) _evt[e + 6] += Math.Min(-deck, gy);    // 덱→묘지");
            sb.AppendLine();
            sb.AppendLine("                List<ClientCard> prevMon = (s == 0) ? _prevBotMon : _prevEnemyMon;");
            sb.AppendLine("                List<ClientCard> curMon = (f.MonsterZone == null) ? new List<ClientCard>() : f.GetMonsters();");
            sb.AppendLine("                int norm = 0;");
            sb.AppendLine("                int spec = 0;");
            sb.AppendLine("                for (int i = 0; i < curMon.Count; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = curMon[i];");
            sb.AppendLine("                    if (c == null || prevMon.Contains(c)) continue;");
            sb.AppendLine("                    if (c.IsSpecialSummoned) spec++; else norm++;");
            sb.AppendLine("                }");
            sb.AppendLine("                if (norm > 0) _evt[e + 1] += norm;             // 일반 소환");
            sb.AppendLine("                if (spec > 0)");
            sb.AppendLine("                {");
            sb.AppendLine("                    _evt[e + 2] += spec;                        // 특수 소환");
            sb.AppendLine("                    int fromGy = Math.Min(spec, Math.Max(0, -gy));");
            sb.AppendLine("                    if (fromGy > 0) _evt[e + 5] += fromGy;      // 묘지→특수소환");
            sb.AppendLine("                    int fromDeck = Math.Min(spec - fromGy, Math.Max(0, -deck));");
            sb.AppendLine("                    if (fromDeck > 0) _evt[e + 7] += fromDeck;  // 덱→특수소환");
            sb.AppendLine("                }");
            sb.AppendLine("                if (s == 0) _prevBotMon = curMon; else _prevEnemyMon = curMon;");
            sb.AppendLine("                for (int i = 0; i < 6; i++) _prev[o + i] = ZoneCount(f, i);");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine();
        }
    }
}
