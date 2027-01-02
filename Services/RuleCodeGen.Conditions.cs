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
        /// <summary>
        /// B-32: 테마 조건식. `excludeCards` 가 있으면 "그 카드를 뺀 테마 [몬스터]" 판정 헬퍼로 바꾼다.
        /// 예: 패에 테마 몬스터가 있지만 그게 스퀴즈뿐이면 콤보 대상이 아니다.
        /// 2026-12-03: `value &gt; 1` 이면 **장수 조건**으로 생성한다(기존 저장 규칙의 value 를 존중).
        /// </summary>
        private static string ThemeCond(Condition c, string helper)
        {
            if (c.Value > 1)
            {
                string fn = helper.StartsWith("Field") ? "CountFieldTheme"
                    : helper.StartsWith("Hand") ? "CountHandTheme" : "CountGyTheme";
                string mon = c.MonsterOnly ? "true" : "false";
                string ex = (c.ExcludeCards == null || c.ExcludeCards.Count == 0)
                    ? ", null"
                    : ", new int[] { " + string.Join(", ", c.ExcludeCards.Select(id => id.ToString()).ToArray()) + " }";
                return fn + "(" + SideExpr(c) + ", " + c.ThemeCode + ", " + mon + ex + ") >= " + c.Value;
            }
            if (c.ExcludeCards == null || c.ExcludeCards.Count == 0)
                return helper + "(" + SideExpr(c) + ", " + c.ThemeCode + ")";
            string arr = "new int[] { " + string.Join(", ", c.ExcludeCards.Select(id => id.ToString()).ToArray()) + " }";
            return helper + "Except(" + SideExpr(c) + ", " + c.ThemeCode + ", " + arr + ")";
        }

        /// <summary>
        /// B-33: `whenCard` 게이트 식. 기존에는 `Card`/`ActivatingCard()` 만 봤는데,
        /// **해결 중인 링크보다 나중 링크가 카드**일 때(예: 반짝임 해결 중 마지막 링크가 증식의 G)
        /// `Card` 가 엉뚱한 카드가 되어 규칙이 통째로 빗나갔다.
        /// → 현재 체인(`Duel.CurrentChain`)에 그 카드가 있으면 매칭으로 본다.
        /// </summary>
        /// <summary>
        /// 2026-11-02: **체인(InChain) 판정 없이** 카드 자신(Card/ActivatingCard)만 본다.
        /// routeNext 처럼 "그 카드의 프롬프트"에서만 동작해야 하는 규칙에 쓴다
        /// (InChain 까지 보면 다른 카드의 선택 프롬프트를 가로챈다 — 22:22 판에서 마큐라의 세트 프롬프트를 와이반 규칙이 먹었다).
        /// </summary>
        private static string WhenCardExprNoChain(int whenCard)
        {
            return "((Card != null && " + IsCodeOr("Card", whenCard) + ") || (ActivatingCard() != null && " + IsCodeOr("ActivatingCard()", whenCard) + "))";
        }

        private static string WhenCardExpr(int whenCard)
        {
            var sb = new StringBuilder();
            sb.Append("((Card != null && ").Append(IsCodeOr("Card", whenCard))
              .Append(") || (ActivatingCard() != null && ").Append(IsCodeOr("ActivatingCard()", whenCard)).Append(")");
            foreach (var id in AliasIds(whenCard))
                sb.Append(" || InChain(").Append(id).Append(")");
            sb.Append(")");
            return sb.ToString();
        }

        /// <summary>
        /// B-35: 공격 대상 선택(hint = <c>HintMsg.AttackTarget</c>) 기본 정책.
        /// 상대가 수비 표시면 실제 전투력은 <c>Defense</c>이므로 <c>IsDefense() ? Defense : Attack</c>로 비교한다.
        /// 1차: <c>myAtk &gt; pow</c>인 후보만(공격자 생존), 위협도(ATK) 최대 → 동률이면 소모 최소(전투력 최소).
        /// 2차: 이길 대상이 없으면 피해 최소화(전투력 최소)로 폴백한다(OnBattle이 먼저 걸러내는 경로).
        /// </summary>
        private static void EmitAttackTargetHelper(StringBuilder sb, bool iceygo = false)
        {
            sb.AppendLine("        // B-35: 공격 대상 기본 정책 — 이길 수 있는 상대(방어력 반영), 없으면 최소 피해 폴백");
            sb.AppendLine("        private IList<ClientCard> PickAttackTarget(IList<ClientCard> cards)");
            sb.AppendLine("        {");
            sb.AppendLine("            List<ClientCard> picked = new List<ClientCard>();");
            sb.AppendLine("            if (cards == null || cards.Count == 0) return picked;");
            sb.AppendLine("            int myAtk = (Card != null ? Card.Attack : 0);");
            sb.AppendLine("            ClientCard best = null;");
            sb.AppendLine("            int bestThreat = -1;");
            sb.AppendLine("            int bestPow = int.MaxValue;");
            sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = cards[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                int pow = c.IsDefense() ? c.Defense : c.Attack;");
            sb.AppendLine("                if (myAtk <= pow) continue;   // 동률(상호 파괴)도 제외");
            sb.AppendLine("                int threat = c.Attack;");
            sb.AppendLine("                if (threat > bestThreat || (threat == bestThreat && pow < bestPow))");
            sb.AppendLine("                {");
            sb.AppendLine("                    best = c;");
            sb.AppendLine("                    bestThreat = threat;");
            sb.AppendLine("                    bestPow = pow;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            if (best != null) { picked.Add(best); return picked; }");
            sb.AppendLine("            // 이길 대상 없음 → 피해 최소(전투력 최소) 후보로 폴백");
            sb.AppendLine("            int fallbackPow = int.MaxValue;");
            sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = cards[i];");
            sb.AppendLine("                if (c == null) continue;");
            sb.AppendLine("                int pow = c.IsDefense() ? c.Defense : c.Attack;");
            sb.AppendLine("                if (pow < fallbackPow)");
            sb.AppendLine("                {");
            sb.AppendLine("                    fallbackPow = pow;");
            sb.AppendLine("                    best = c;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            if (best != null) picked.Add(best);");
            sb.AppendLine("            return picked;");
            sb.AppendLine("        }");
            if (iceygo)
            {
                // R11 Commit 1: iceygo 전용 — 공격자 지정 공격 대상 헬퍼 + 2인자 AI.Attack 패리티 + OnSelectAttackTarget 오버라이드
                sb.AppendLine("        // R11: iceygo — 공격자 지정 공격 대상 기본 정책(legacy OnSelectCard hint=549 와 동일 로직)");
                sb.AppendLine("        private IList<ClientCard> PickAttackTargetFor(ClientCard attacker, IList<ClientCard> cards)");
                sb.AppendLine("        {");
                sb.AppendLine("            List<ClientCard> picked = new List<ClientCard>();");
                sb.AppendLine("            if (cards == null || cards.Count == 0) return picked;");
                sb.AppendLine("            int myAtk = (attacker != null ? attacker.Attack : 0);");
                sb.AppendLine("            ClientCard best = null;");
                sb.AppendLine("            int bestThreat = -1;");
                sb.AppendLine("            int bestPow = int.MaxValue;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = cards[i];");
                sb.AppendLine("                if (c == null) continue;");
                sb.AppendLine("                int pow = c.IsDefense() ? c.Defense : c.Attack;");
                sb.AppendLine("                if (myAtk <= pow) continue;   // 동률(상호 파괴)도 제외");
                sb.AppendLine("                int threat = c.Attack;");
                sb.AppendLine("                if (threat > bestThreat || (threat == bestThreat && pow < bestPow))");
                sb.AppendLine("                {");
                sb.AppendLine("                    best = c;");
                sb.AppendLine("                    bestThreat = threat;");
                sb.AppendLine("                    bestPow = pow;");
                sb.AppendLine("                }");
                sb.AppendLine("            }");
                sb.AppendLine("            if (best != null) { picked.Add(best); return picked; }");
                sb.AppendLine("            // 이길 대상 없음 → 피해 최소(전투력 최소) 후보로 폴백");
                sb.AppendLine("            int fallbackPow = int.MaxValue;");
                sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                ClientCard c = cards[i];");
                sb.AppendLine("                if (c == null) continue;");
                sb.AppendLine("                int pow = c.IsDefense() ? c.Defense : c.Attack;");
                sb.AppendLine("                if (pow < fallbackPow)");
                sb.AppendLine("                {");
                sb.AppendLine("                    fallbackPow = pow;");
                sb.AppendLine("                    best = c;");
                sb.AppendLine("                }");
                sb.AppendLine("            }");
                sb.AppendLine("            if (best != null) picked.Add(best);");
                sb.AppendLine("            return picked;");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        private IList<ClientCard> _lastDefenders;   // R11: OnBattle 진행 중 defenders 저장");
                sb.AppendLine();
                sb.AppendLine("        // R11: iceygo — 2인자 AI.Attack 을 legacy OnSelectCard(hint=549) PickAttackTarget 선택으로 패리티");
                sb.AppendLine("        private BattlePhaseAction _AttackParity(ClientCard attacker, ClientCard defender)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (defender != null && attacker != null && _lastDefenders != null && _lastDefenders.Count > 0)");
                sb.AppendLine("            {");
                sb.AppendLine("                IList<ClientCard> picked = PickAttackTargetFor(attacker, _lastDefenders);");
                sb.AppendLine("                if (picked != null && picked.Count > 0) defender = picked[0];");
                sb.AppendLine("            }");
                sb.AppendLine("            return AI.Attack(attacker, defender);");
                sb.AppendLine("        }");
                sb.AppendLine();
                sb.AppendLine("        public override BattlePhaseAction OnSelectAttackTarget(ClientCard attacker, IList<ClientCard> defenders)");
                sb.AppendLine("        {");
                sb.AppendLine("            if (attacker != null && defenders != null && defenders.Count > 0)");
                sb.AppendLine("            {");
                sb.AppendLine("                IList<ClientCard> picked = PickAttackTargetFor(attacker, defenders);");
                sb.AppendLine("                if (picked != null && picked.Count > 0) return AI.Attack(attacker, picked[0]);");
                sb.AppendLine("            }");
                sb.AppendLine("            return base.OnSelectAttackTarget(attacker, defenders);");
                sb.AppendLine("        }");
            }
            sb.AppendLine();
        }

        private static string GroupExpression(List<FinishTrigger> group)
        {
            string acc = null;
            foreach (var t in group)
            {
                var text = TriggerCondition(t);
                if (acc == null) { acc = text; continue; }
                var op = string.Equals(t.Join, "or", StringComparison.OrdinalIgnoreCase) ? "||" : "&&";
                acc = "(" + acc + " " + op + " " + text + ")";
            }
            return acc ?? "true";
        }

        private static string TriggerCondition(FinishTrigger t)
        {
            switch (t.Zone)
            {
                case "hand": return CallOr(x => "Bot.HasInHand(" + x + ")", t.Card);
                case "graveyard": return CallOr(x => "Bot.HasInGraveyard(" + x + ")", t.Card);
                case "enemyField": return CallOr(x => "OnField(Enemy, " + x + ")", t.Card);
                default: return CallOr(x => "OnField(Bot, " + x + ")", t.Card);
            }
        }

        /// <summary>
        /// 2026-11-01: UI 미리보기용 — 조건 목록이 실제로 어떤 C# 식이 되는지 문자열로 돌려준다.
        /// 그룹(괄호)이 의도대로 묶였는지 화면에서 바로 확인할 때 쓴다.
        /// </summary>
        public static string PreviewConditions(IEnumerable<Condition> conds)
        {
            if (conds == null) return "true";
            return ConditionExpression(new List<Condition>(conds));
        }

        private static string ConditionExpression(List<Condition> conds)
        {
            // 2026-11-01: 그룹(괄호) 지원 — 같은 Group 끼리 먼저 결합하고, 그룹 사이는 그룹 첫 조건의 Join 으로 연결.
            //   Group 이 모두 0 이면 아래 결과는 기존과 **완전히 동일**하다(좌결합).
            string acc = null;          // 완료된 그룹들의 누적식
            string groupAcc = null;     // 진행 중인 그룹 내부식
            int curGroup = 0;
            string groupOp = "&&";      // 이 그룹을 이전 누적식과 연결하는 연산자
            bool started = false;

            foreach (var c in conds)
            {
                var text = ConditionText(c);
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (c.Not) text = "!(" + text + ")";   // B-14: 부정

                if (!started)
                {
                    started = true;
                    curGroup = c.Group;
                    groupAcc = text;
                    continue;
                }

                if (c.Group == curGroup)
                {
                    var op = string.Equals(c.Join, "or", StringComparison.OrdinalIgnoreCase) ? "||" : "&&";
                    groupAcc = "(" + groupAcc + " " + op + " " + text + ")";
                    continue;
                }

                // 그룹 경계: 지금까지 그룹을 누적하고 새 그룹 시작
                acc = acc == null ? groupAcc : "(" + acc + " " + groupOp + " " + groupAcc + ")";
                curGroup = c.Group;
                groupOp = string.Equals(c.Join, "or", StringComparison.OrdinalIgnoreCase) ? "||" : "&&";
                groupAcc = text;
            }

            if (!started) return "true";
            acc = acc == null ? groupAcc : "(" + acc + " " + groupOp + " " + groupAcc + ")";
            return acc;
        }

        /// <summary>조건의 대상 필드 식 (me → Bot, 그 외 → Enemy)</summary>
        private static string SideExpr(Condition c) => c.Side == "me" ? "Bot" : "Enemy";

        /// <summary>P1-5: deckCardCount 조건식 — 별칭이 있으면 각 별칭의 덱 장수를 합산한다.</summary>
        private static string DeckCountExpr(Condition c)
        {
            var ids = AliasIds(c.Card);
            if (ids.Count <= 1) return "DeckCardCount(Bot, " + c.Card + ") " + c.Op + " " + c.Value;
            var parts = new List<string>();
            for (int i = 0; i < ids.Count; i++)
                parts.Add("DeckCardCount(Bot, " + ids[i] + ")");
            return "(" + string.Join(" + ", parts) + ") " + c.Op + " " + c.Value;
        }

        /// <summary>이벤트 조건 kind → 내부 이벤트 번호 (-1 = 아님). "Enemy" 접미사는 상대 기준.</summary>
        private static int EventId(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return -1;
            var k = kind.EndsWith("Enemy", StringComparison.Ordinal) ? kind.Substring(0, kind.Length - 5) : kind;
            switch (k)
            {
                case "evtSearch": return 0;
                case "evtNormalSummon": return 1;
                case "evtSpecialSummon": return 2;
                case "evtBanishFromGy": return 3;
                case "evtGyToHand": return 4;
                case "evtSpecialFromGy": return 5;
                case "evtDeckToGy": return 6;
                case "evtSpecialFromDeck": return 7;
                case "evtDraw": return 8;
                default: return -1;
            }
        }

        private static bool IsEnemyEvent(string kind) =>
            !string.IsNullOrEmpty(kind) && kind.EndsWith("Enemy", StringComparison.Ordinal);

        /// <summary>B-20: 장수 조건의 비교 연산자 (빈 값/이상한 값은 ">=" 로 보정)</summary>
        private static string CountOp(Condition c)
        {
            switch (c.Op)
            {
                case ">=": case "<=": case "==": case "!=": case ">": case "<": return c.Op;
                default: return ">=";
            }
        }

        private static string ConditionText(Condition c)
        {
            switch (c.Kind)
            {
                case "enemyMonsterCount": return $"Enemy.GetMonsterCount() {c.Op} {c.Value}";
                case "enemySpellCount": return $"Enemy.GetSpellCount() {c.Op} {c.Value}";
                case "enemyHandCount": return $"Enemy.GetHandCount() {c.Op} {c.Value}";
                case "enemyAttackingCount": return $"CountAttacking(Enemy) {c.Op} {c.Value}";
                case "fieldHasExtraMonster": return (c.Side == "enemy" ? "FieldHasExtraMonster(Enemy)" : "FieldHasExtraMonster(Bot)");   // 2026-11-02 (A)
                case "enemyFaceUpCount": return $"CountFaceUp(Enemy) {c.Op} {c.Value}";
                case "enemyFaceUpMonsterCount": return $"CountFaceUpMonster(Enemy) {c.Op} {c.Value}";   // B-77 (2026-11-02)
                case "myFaceUpMonsterCount": return $"CountFaceUpMonster(Bot) {c.Op} {c.Value}";
            case "enemyUnusedEffectCount": return $"CountUnusedEffect(Enemy) {c.Op} {c.Value}";   // 2026-11-01
                case "enemyFaceDownCount": return $"CountFaceDown(Enemy) {c.Op} {c.Value}";
                case "enemyFaceUpSpellCount": return $"CountFaceUpSpell(Enemy) {c.Op} {c.Value}";   // 2026-11-01
                case "myMonsterCount": return $"Bot.GetMonsterCount() {c.Op} {c.Value}";
                case "myHandCount": return $"Bot.GetHandCount() {c.Op} {c.Value}";
                case "myLp": return $"Bot.LifePoints {c.Op} {c.Value}";
                case "lpDiff": return $"(Bot.LifePoints - Enemy.LifePoints) {c.Op} {c.Value}";   // 2026-11-02
                case "enemyLp": return $"Enemy.LifePoints {c.Op} {c.Value}";
                case "turn": return $"Duel.Turn {c.Op} {c.Value}";
                case "enemyBestAttack": return $"BestAttack(Enemy) {c.Op} {c.Value}";
                case "myBestAttack": return $"BestAttack(Bot) {c.Op} {c.Value}";
                case "cardAttack": return $"Card.Attack {c.Op} {c.Value}";
                case "cardLevel": return $"Card.Level {c.Op} {c.Value}";
                case "extraHas": return CallOr(x => "ExtraHas(Bot, " + x + ")", c.Card);   // 2026-10-29: 내 엑스트라 덱
                case "hasInHand": return c.Side == "me"
                    ? CallOr(x => "Bot.HasInHand(" + x + ")", c.Card)
                    : CallOr(x => "Enemy.HasInHand(" + x + ")", c.Card);
                case "cardCount": return $"CountCard({SideExpr(c)}, {c.Card}) {c.Op} {c.Value}";   // 2026-11-02
                // P1-5: 덱 잔량 조건 — ClientField.Deck 안전 조회 (내 덱 고정, 별칭은 OR/합산 확장)
                case "hasInDeck": return CallOr(x => "DeckHas(Bot, " + x + ")", c.Card);
                case "deckCardCount": return DeckCountExpr(c);
                case "hasInGraveyard": return c.Side == "me"
                    ? CallOr(x => "Bot.HasInGraveyard(" + x + ")", c.Card)
                    : CallOr(x => "Enemy.HasInGraveyard(" + x + ")", c.Card);
                case "hasOnField": return c.Side == "me"
                    ? CallOr(x => "OnField(Bot, " + x + ")", c.Card)
                    : CallOr(x => "OnField(Enemy, " + x + ")", c.Card);
                case "fieldHasLevel": return $"FieldHasLevel({SideExpr(c)}, {c.Value})";
                case "fieldHasRank": return $"FieldHasRank({SideExpr(c)}, {c.Value})";
                case "fieldHasLink": return $"FieldHasLink({SideExpr(c)}, {c.Value})";
                case "fieldHasRace": return $"FieldHasRace({SideExpr(c)}, {c.RaceId})";
                case "fieldHasTunerLevel": return $"FieldHasTuner({SideExpr(c)}, {c.Value})";
                case "fieldCardInEmz": return CallOr(x => "FieldHasCardInEmz(" + SideExpr(c) + ", " + x + ")", c.Card);
                case "fieldCardInMonsterZone": return CallOr(x => "FieldHasCardInMonsterZone(" + SideExpr(c) + ", " + x + ")", c.Card);   // 2026-11-02
                case "fieldLevelCount": return $"CountLevels({SideExpr(c)}, {c.Value}, true) {CountOp(c)} {Math.Max(1, c.Count)}";
                // N-6: 펜듈럼
                case "fieldHasPendulum": return $"PendulumCount({SideExpr(c)}) > 0";
                case "pendulumScale": return $"PendulumCovers({SideExpr(c)}, {c.Value})";
                // B-21: 테마 + 종족 + 엑시즈를 "같은 카드"가 모두 만족 (0 = 해당 검사 생략)
                case "fieldHasThemeRaceXyz": return $"FieldHasThemeRaceXyz({SideExpr(c)}, {c.ThemeCode}, {c.RaceId})";
                // 2026-10-30: 빈도 기반 신규 조건 (isMyTurn/phase/chain/무효) — 29-condition-candidates.md
                case "isMyTurn": return "Duel.Player == 0";
                case "phaseMain": return "((Duel.Phase & DuelPhase.Main1) != 0 || (Duel.Phase & DuelPhase.Main2) != 0)";
                case "phaseBattle": return "(Duel.Phase & (DuelPhase.BattleStart | DuelPhase.BattleStep | DuelPhase.Damage | DuelPhase.DamageCal | DuelPhase.Battle)) != 0";
                case "phaseEnd": return "(Duel.Phase & DuelPhase.End) != 0";
                case "chainLinkCount": return $"(Duel.CurrentChain != null && Duel.CurrentChain.Count {CountOp(c)} {c.Value})";
                case "chainHasCard": return CallOr(x => "InChain(" + x + ")", c.Card);
                // 2026-11-02: 이번 턴 내가 그 카드를 발동했는가 (OnChaining 기록 → 새 턴에 초기화)
                case "myCardActivatedThisTurn": return CallOr(x => "IsActivatedThisTurn(" + x + ")", c.Card);
                // P1-6: 내 효과 OPT 추적 — OncePerTurnKey 우선, 없으면 카드 ID 기준
                case "myEffectActivatedThisTurn":
                    if (!string.IsNullOrWhiteSpace(c.OncePerTurnKey))
                        return "IsOptUsed(\"" + CsStr(c.OncePerTurnKey.Trim()) + "\")";
                    if (c.Card > 0) return CallOr(x => "IsOptCardUsed(" + x + ")", c.Card);
                    return "false";
                case "cardIsDisabled": return "(Card != null && Card.IsDisabled())";
                // 2026-10-30: 대상 기준 무효 판정 — 체인 마지막(= 응답 대상) / 체인 전체
                case "chainLastDisabled": return "ChainLastDisabled()";
                case "chainHasDisabled": return "ChainHasDisabled()";
                // 2026-11-01: 체인 마지막 링크가 상대 필드 몬스터인가 (뵐러/포영은 이때만 무효화가 의미 있다)
                case "chainLastEnemyFieldMonster": return "ChainLastEnemyFieldMonster()";
                // 2026-10-30: 필드/자원 수치 + 이 카드의 표시 상태
                case "myFaceUpCount": return $"CountFaceUp(Bot) {c.Op} {c.Value}";
                case "myFaceDownCount": return $"CountFaceDown(Bot) {c.Op} {c.Value}";
                case "mySetCount": return $"CountSetSpell(Bot) {c.Op} {c.Value}";
                case "graveCount": return $"Bot.Graveyard.Count {c.Op} {c.Value}";
                case "enemyGraveCount": return $"Enemy.Graveyard.Count {c.Op} {c.Value}";
                case "banishedCount": return $"Bot.Banished.Count {c.Op} {c.Value}";
                case "deckCount": return $"Bot.Deck.Count {c.Op} {c.Value}";
                case "extraCount": return $"Bot.ExtraDeck.Count {c.Op} {c.Value}";
                case "bestAttackDiff": return $"(BestAttack(Bot) - BestAttack(Enemy)) {c.Op} {c.Value}";
                // 2026-11-01: 수비 표시 대응
                case "enemyBestDefense": return $"BestDefense(Enemy) {c.Op} {c.Value}";
                case "bestAttackVsDefenseDiff": return $"(BestAttack(Bot) - BestDefense(Enemy)) {c.Op} {c.Value}";
                case "cardIsFaceup": return "(Card != null && Card.IsFaceup())";
                case "cardIsFacedown": return "(Card != null && Card.IsFacedown())";
                case "cardIsDefense": return "(Card != null && Card.IsDefense())";
                // 2026-11-01: 파괴 효과 판단 — 파괴 내성(IsMonsterInvincible)만 제외한 수
                case "enemyDestructibleCount": return $"CountDestructible(Enemy) {c.Op} {c.Value}";
                case "myDestructibleCount": return $"CountDestructible(Bot) {c.Op} {c.Value}";
                case "myEffectDestructibleCount": return $"CountMyEffectDestructible() {c.Op} {c.Value}";   // R20 항목 9-2
                // 2026-11-01: 필드에 뒷면(세트)인 특정 카드 — hasOnField(앞/뒤면 무구분) 보완
                case "fieldHasFacedownCard": return CallOr(x => "FieldHasFacedownCard(" + SideExpr(c) + ", " + x + ")", c.Card);
                case "hasInHandOrSet": return CallOr(x => "HasInHandOrSet(" + SideExpr(c) + ", " + x + ")", c.Card);
                // 2026-11-01: 그 엑시즈가 소재 N개 이상 (ClientCard.Overlays = List<int>)
                case "xyzMaterialAtLeast": return CallOr(x => "XyzMaterialAtLeast(" + SideExpr(c) + ", " + x + ", " + Math.Max(1, c.Value) + ")", c.Card);
                case "amFirst": return "Duel.IsFirst";
                case "amSecond": return "!Duel.IsFirst";
                case "fieldHasTheme": return ThemeCond(c, c.MonsterOnly
                    ? "FieldHasThemeMonster" : "FieldHasTheme");
                case "handHasTheme": return ThemeCond(c, c.MonsterOnly
                    ? "HandHasThemeMonster" : "HandHasTheme");
                case "gyHasTheme": return ThemeCond(c, c.MonsterOnly
                    ? "GyHasThemeMonster" : "GyHasTheme");
                case "myCardActivated": return "MyCardActivated(false)";
                case "myHandActivated": return "MyCardActivated(true)";
                case "oppMonsterActivated": return "OppActivated(0)";
                case "oppSpellActivated": return "OppActivated(1)";
                case "oppTrapActivated": return "OppActivated(2)";
                case "enemyFieldEmpty": return "Enemy.IsFieldEmpty()";
                case "enemyHasNoMonster": return "Enemy.GetMonsterCount() == 0";
                case "cardIsMonster": return "Card.IsMonster()";
                case "cardIsSpell": return "Card.IsSpell()";
                case "cardIsTrap": return "Card.IsTrap()";
                default:
                    {
                        int eid = EventId(c.Kind);
                        if (eid >= 0) return $"EventCount({(IsEnemyEvent(c.Kind) ? "Enemy" : "Bot")}, {eid}) {c.Op} {c.Value}";
                        return null;
                    }
            }
        }
    }
}
