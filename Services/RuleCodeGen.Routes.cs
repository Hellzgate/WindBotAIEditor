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
        /// <summary>한 루트 벌의 단계를 Order 순서로 정렬하고 null 을 제거한다.</summary>
        private static List<RouteStep> RouteSteps(RouteSet set) =>
            set?.Steps == null
                ? new List<RouteStep>()
                : set.Steps.Where(s => s != null).OrderBy(s => s.Order).ToList();

        /// <summary>
        /// 트랙의 루트 목록. 구형 단일 루트(<c>route</c>/<c>routeSecond</c>)만 있으면 1벌로 승격해 읽는다.
        /// (RuleMigration 을 거치지 않은 프로필도 안전하게 처리)
        /// </summary>
        private static List<RouteSet> RouteSetsOf(IEnumerable<RouteSet>? sets, List<RouteStep>? legacy)
        {
            var list = (sets ?? Enumerable.Empty<RouteSet>()).Where(s => s != null).ToList();
            if (list.Count > 0) return list;
            if (legacy == null || legacy.All(s => s == null)) return list;

            var set = new RouteSet { Name = "기본", IsDefault = true };
            foreach (var s in legacy) if (s != null) set.Steps.Add(s);
            list.Add(set);
            return list;
        }

        /// <summary>메서드 이름 — 트랙/벌/단계/순위가 모두 들어가 충돌이 없다.</summary>
        private static string RouteFuncName(bool second, int setIndex, int step, int rank) =>
            (second ? "RouteSecond" : "RouteFirst") + setIndex + "Step" + step + "_R" + rank;

        private static string RouteSetStateName(bool second) => second ? "_routeSetSecond" : "_routeSetFirst";

        private static string RouteStateName(bool second) => second ? "_routeStepSecond" : "_routeStep";

        private static string RouteSelectName(bool second) => second ? "SelectRouteSecond" : "SelectRouteFirst";

        private static string RouteGateName(bool second) => second ? "OnRouteSecond()" : "OnRouteFirst()";

        /// <summary>
        /// 단계의 대안(순위)을 낮은 순위부터 반환.
        /// Options 가 비어 있으면 예전 형식(Card/Action)으로 1순위 대안을 만든다.
        /// </summary>
        private static List<RouteOption> OptionsOf(RouteStep st)
        {
            var list = (st.Options ?? new ObservableCollection<RouteOption>()).Where(o => o != null).ToList();
            if (list.Count == 0)
                list.Add(new RouteOption
                {
                    Rank = 1,
                    Card = st.Card,
                    Action = string.IsNullOrWhiteSpace(st.Action) ? "Activate" : st.Action
                });
            return list.OrderBy(o => o.Rank).ToList();
        }

        /// <summary>
        /// B-73: 루트 순서 강제 헬퍼 생성.
        /// <c>RoutePending(card, type)</c> = 선택된 루트에서 그 (카드,행동)의 **첫 단계보다 커서가 앞**이면 true → ① 액션 금지.
        /// 루트에 없는 카드 / 전개 종료(-1) / 미선택(-2) 은 막지 않는다.
        /// </summary>
        private static void EmitRoutePending(StringBuilder sb, List<RouteSet> firstSets, bool hasFirst,
            List<RouteSet> secondSets, bool hasSecond, bool guard, List<ChoiceRule> routePickRules, bool useAlias, bool dbg, List<ActionRule> actions)
        {
            sb.AppendLine();
            sb.AppendLine("        // ---- B-73: 루트 순서 강제 — ① 액션이 루트 단계를 앞지르지 못하게 한다 ----");
            if (hasFirst) EmitRouteStepMap(sb, firstSets, "RouteStepFirst", "_routeSetFirst");
            if (hasSecond) EmitRouteStepMap(sb, secondSets, "RouteStepSecond", "_routeSetSecond");
            if (hasFirst) EmitRouteStepCards(sb, firstSets, "RouteStepCardFirst", "_routeSetFirst", "_routeSetSecond");
            if (hasSecond) EmitRouteStepCards(sb, secondSets, "RouteStepCardSecond", "_routeSetSecond", "_routeSetFirst");
            if (hasFirst || hasSecond) EmitRouteSkipHelpers(sb, dbg);   // 두 트랙이 함께 쓰므로 1회만
            if (dbg) EmitRouteProbeHelper(sb);   // 2026-11-02: Main(idle 목록) 접근 가능 여부 진단
            EmitRouteActionGate(sb, actions);   // 2026-11-02: 루트 단계가 ① 액션 조건을 우회하지 않게
            if (routePickRules != null && routePickRules.Count > 0)
                EmitRouteNextHelpers(sb, routePickRules, hasFirst, hasSecond, useAlias, dbg);

            sb.AppendLine();
            sb.AppendLine("        private int _routeLogFirst = -99;  // 루트 선택 로그 중복 방지(-99 = 아직 로그 없음 → 첫 값(-2 포함)도 기록)");
            sb.AppendLine("        private int _routeLogSecond = -99;");
            sb.AppendLine("        private int _routeProbeTurn = -1;  // 턴당 1회 Main 진단 로그");
            sb.AppendLine("        private bool RoutePending(int card, int type)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel.Player != 0) return false;   // 2026-11-03: 루트 게이트는 **내 턴에만**(상대 턴 세트 함정/패트랩 차단 방지)");
            if (dbg)
            {
                string probeArg = "0";
                if (hasFirst && hasSecond) probeArg = "(Duel.IsFirst ? RouteStepCardFirst(_routeStep) : RouteStepCardSecond(_routeStepSecond))";
                else if (hasFirst) probeArg = "RouteStepCardFirst(_routeStep)";
                else if (hasSecond) probeArg = "RouteStepCardSecond(_routeStepSecond)";
                sb.AppendLine("            if (Duel.Turn != _routeProbeTurn) { _routeProbeTurn = Duel.Turn; LogLine(\"[AI-EDITOR] route probe turn=\" + Duel.Turn.ToString() + \" cursor=\" + _routeStep.ToString() + \"/\" + _routeStepSecond.ToString() + RouteProbe(" + probeArg + ")); }");
            }
            if (hasFirst)
            {
                sb.AppendLine("            if (Duel.IsFirst)");
                sb.AppendLine("            {");
                sb.AppendLine("                if (_routeSetFirst == -1) SelectRouteFirst();   // 지연 선택(멱등)");
                if (dbg) sb.AppendLine("                if (_routeSetFirst != _routeLogFirst) { _routeLogFirst = _routeSetFirst; LogLine(\"[AI-EDITOR] route first sel=\" + _routeSetFirst.ToString()); }");
                sb.AppendLine("                if (_routeSetFirst < 0) return false;           // -2: 전개 안 함");
                sb.AppendLine("                _routeStep = RouteAdvance(_routeSetFirst, _routeStep, RouteStepPrimaryFirst, RouteStepOfferedFirst, RouteStepAnywhereFirst);   // 엔진이 제시하지 않은 단계 건너뛰기");
                if (guard) sb.AppendLine("                RouteReselectIfStuck();   // ⑤ 남은 단계에 쓸 카드가 없으면 다른 루트로 재선택");
                sb.AppendLine("                if (_routeStep < 0) return false;               // 이번 턴 전개 종료 → 자유");
                sb.AppendLine("                int needF = RouteStepFirst(card, type);");
                // 2026-11-02 (D): 게이트 창 — 커서 이후 **2단계까지만** 막는다.
                //   카드가 손에 있어도 소환/발동 조건이 없으면(코스트·제물·대상 불가) 엔진이 그 액션을 제시하지 않아
                //   커서가 멈추고 **그 턴 전체가 막히는** 사고가 있었다(20:41 리플레이: 와이반 코스트 불가).
                //   먼 단계는 자유롭게 ① 액션으로 처리해 턴을 버리지 않는다.
                sb.AppendLine("                if (needF < 0)");
                sb.AppendLine("                {");
                if (dbg) sb.AppendLine("                    LogLine(\"[AI-EDITOR] route off card=\" + card.ToString() + \" type=\" + type.ToString() + \" set=\" + _routeSetFirst.ToString() + \" step=\" + _routeStep.ToString() + RouteProbe(card));");
                if (guard) sb.AppendLine("                    if (RouteHoldNonRoute()) { LogLine(\"[AI-EDITOR] route hold-off card=\" + card.ToString() + \" type=\" + type.ToString()); return true; }   // ⑤ 루트 우선: 진행 중 단계가 살아 있으면 루트 밖 행동은 뒤로");
                sb.AppendLine("                    return false;   // 루트에 없는 (카드,행동) → 자유");
                sb.AppendLine("                }");
                sb.AppendLine("                if (needF < _routeStep)");
                sb.AppendLine("                {");
                if (dbg) sb.AppendLine("                    LogLine(\"[AI-EDITOR] route past card=\" + card.ToString() + \" type=\" + type.ToString() + \" need=\" + needF.ToString() + \" step=\" + _routeStep.ToString());");
                sb.AppendLine("                    return false;   // 이미 지난 단계 → 자유");
                sb.AppendLine("                }");
                sb.AppendLine("                if (needF > _routeStep + 2)");
                sb.AppendLine("                {");
                if (dbg) sb.AppendLine("                    LogLine(\"[AI-EDITOR] route ahead card=\" + card.ToString() + \" type=\" + type.ToString() + \" need=\" + needF.ToString() + \" step=\" + _routeStep.ToString());");
                sb.AppendLine("                    return false;   // 2단계보다 뒤 → 자유(정지 시 턴 손실 방지)");
                sb.AppendLine("                }");
                if (dbg) sb.AppendLine("                LogLine(\"[AI-EDITOR] route hold set=\" + _routeSetFirst.ToString() + \" step=\" + _routeStep.ToString() + \" card=\" + card.ToString() + \" type=\" + type.ToString() + RouteProbe(card));");
                sb.AppendLine("                return true;");
                sb.AppendLine("            }");
            }
            if (hasSecond)
            {
                if (hasFirst) sb.AppendLine("            else");
                sb.AppendLine("            {");
                sb.AppendLine("                if (_routeSetSecond == -1) SelectRouteSecond();");
                if (dbg) sb.AppendLine("                if (_routeSetSecond != _routeLogSecond) { _routeLogSecond = _routeSetSecond; LogLine(\"[AI-EDITOR] route second sel=\" + _routeSetSecond.ToString()); }");
                sb.AppendLine("                if (_routeSetSecond < 0) return false;");
                sb.AppendLine("                _routeStepSecond = RouteAdvance(_routeSetSecond, _routeStepSecond, RouteStepPrimarySecond, RouteStepOfferedSecond, RouteStepAnywhereSecond);");
                if (guard) sb.AppendLine("                RouteReselectIfStuck();   // ⑤ 남은 단계에 쓸 카드가 없으면 다른 루트로 재선택");
                sb.AppendLine("                if (_routeStepSecond < 0) return false;");
                sb.AppendLine("                int needS = RouteStepSecond(card, type);");
                sb.AppendLine("                if (needS < 0)");
                sb.AppendLine("                {");
                if (dbg) sb.AppendLine("                    LogLine(\"[AI-EDITOR] route off card=\" + card.ToString() + \" type=\" + type.ToString() + \" set=\" + _routeSetSecond.ToString() + \" step=\" + _routeStepSecond.ToString() + RouteProbe(card));");
                if (guard) sb.AppendLine("                    if (RouteHoldNonRoute()) { LogLine(\"[AI-EDITOR] route hold-off card=\" + card.ToString() + \" type=\" + type.ToString()); return true; }   // ⑤ 루트 우선: 진행 중 단계가 살아 있으면 루트 밖 행동은 뒤로");
                sb.AppendLine("                    return false;   // 루트에 없는 (카드,행동) → 자유");
                sb.AppendLine("                }");
                sb.AppendLine("                if (needS < _routeStepSecond)");
                sb.AppendLine("                {");
                if (dbg) sb.AppendLine("                    LogLine(\"[AI-EDITOR] route past card=\" + card.ToString() + \" type=\" + type.ToString() + \" need=\" + needS.ToString() + \" step=\" + _routeStepSecond.ToString());");
                sb.AppendLine("                    return false;   // 이미 지난 단계 → 자유");
                sb.AppendLine("                }");
                sb.AppendLine("                if (needS > _routeStepSecond + 2)");
                sb.AppendLine("                {");
                if (dbg) sb.AppendLine("                    LogLine(\"[AI-EDITOR] route ahead card=\" + card.ToString() + \" type=\" + type.ToString() + \" need=\" + needS.ToString() + \" step=\" + _routeStepSecond.ToString());");
                sb.AppendLine("                    return false;   // 2단계보다 뒤 → 자유");
                sb.AppendLine("                }");
                if (dbg) sb.AppendLine("                LogLine(\"[AI-EDITOR] route hold set=\" + _routeSetSecond.ToString() + \" step=\" + _routeStepSecond.ToString() + \" card=\" + card.ToString() + \" type=\" + type.ToString() + RouteProbe(card));");
                sb.AppendLine("                return true;");
                sb.AppendLine("            }");
            }
            else
            {
                sb.AppendLine("            return false;   // 후공 루트 없음 → 막지 않는다");
            }
            sb.AppendLine("        }");
            if (guard) EmitRouteGuardHelpers(sb, hasFirst, hasSecond);
        }

        /// <summary>
        /// 2026-11-02 (⑤ 루트 목표): ① 잔여 단계 카드 보호(FilterRouteProtected) ② 루트 우선 홀드(RouteHoldNonRoute)
        /// ③ 막힌 루트 재선택(RouteReselectIfStuck). 옵션 RouteGuard ON 일 때만 배출된다.
        /// </summary>
        private static void EmitRouteGuardHelpers(StringBuilder sb, bool hasFirst, bool hasSecond)
        {
            sb.AppendLine();
            sb.AppendLine("        // ---- 2026-11-02 (⑤): 루트 목표 보호 / 루트 우선 / 막힌 루트 재선택 ----");

            // ── RouteProtected: 커서부터 2단계 안의 1순위 카드인가 ──
            sb.AppendLine();
            sb.AppendLine("        private bool RouteProtected(int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (code <= 0) return false;");
            if (hasFirst)
            {
                sb.AppendLine("            if (Duel.IsFirst)");
                sb.AppendLine("            {");
                sb.AppendLine("                if (_routeSetFirst < 0 || _routeStep < 0) return false;");
                sb.AppendLine("                for (int i = _routeStep; i <= _routeStep + 2; i++)");
                sb.AppendLine("                {");
                sb.AppendLine("                    int c = RouteStepPrimaryFirst(i);");
                sb.AppendLine("                    if (c == 0) break;");
                sb.AppendLine("                    if (c == code) return true;");
                sb.AppendLine("                }");
                sb.AppendLine("                return false;");
                sb.AppendLine("            }");
                if (!hasSecond) { sb.AppendLine("            return false;"); }
            }
            if (hasSecond)
            {
                sb.AppendLine("            if (_routeSetSecond < 0 || _routeStepSecond < 0) return false;");
                sb.AppendLine("            for (int i = _routeStepSecond; i <= _routeStepSecond + 2; i++)");
                sb.AppendLine("            {");
                sb.AppendLine("                int c = RouteStepPrimarySecond(i);");
                sb.AppendLine("                if (c == 0) break;");
                sb.AppendLine("                if (c == code) return true;");
                sb.AppendLine("            }");
                sb.AppendLine("            return false;");
            }
            else if (!hasFirst)
            {
                sb.AppendLine("            return false;");
            }
            sb.AppendLine("        }");

            // ── FilterRouteProtected ──
            sb.AppendLine();
            sb.AppendLine("        private IList<ClientCard> FilterRouteProtected(IList<ClientCard> cards, int min)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (cards == null || cards.Count <= min) return cards;");
            sb.AppendLine("            IList<ClientCard> kept = new List<ClientCard>();");
            sb.AppendLine("            for (int i = 0; i < cards.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = cards[i];");
            sb.AppendLine("                if (c == null || !RouteProtected(c.Id)) kept.Add(c);");
            sb.AppendLine("            }");
            sb.AppendLine("            if (kept.Count < min) return cards;   // 전부 보호 대상이면 원본");
            sb.AppendLine("            return kept;");
            sb.AppendLine("        }");

            // ── RouteHoldNonRoute: 진행 중 단계가 살아 있으면 루트 밖 행동은 미룬다 ──
            sb.AppendLine();
            sb.AppendLine("        private bool RouteHoldNonRoute()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (Duel.Player != 0) return false;   // 2026-11-03: **상대 턴에는 막지 않는다**(세트 함정 발동/견제가 루트에 묶여 멈추던 사고)");
            if (hasFirst)
            {
                sb.AppendLine("            if (Duel.IsFirst)");
                sb.AppendLine("            {");
                sb.AppendLine("                if (_routeSetFirst < 0 || _routeStep < 0) return false;");
                sb.AppendLine("                return RouteStepAnywhereFirst(_routeStep);   // 커서 단계의 카드가 지금 쓸 수 있음");
                sb.AppendLine("            }");
                if (!hasSecond) { sb.AppendLine("            return false;"); }
            }
            if (hasSecond)
            {
                sb.AppendLine("            if (_routeSetSecond < 0 || _routeStepSecond < 0) return false;");
                sb.AppendLine("            return RouteStepAnywhereSecond(_routeStepSecond);");
            }
            else if (!hasFirst)
            {
                sb.AppendLine("            return false;");
            }
            sb.AppendLine("        }");

            // ── RouteStuckRemaining / RouteReselectIfStuck ──
            sb.AppendLine();
            sb.AppendLine("        private bool RouteStuckRemaining()");
            sb.AppendLine("        {");
            if (hasFirst && hasSecond)
            {
                sb.AppendLine("            int set = Duel.IsFirst ? _routeSetFirst : _routeSetSecond;");
                sb.AppendLine("            int cur = Duel.IsFirst ? _routeStep : _routeStepSecond;");
            }
            else if (hasFirst)
            {
                sb.AppendLine("            int set = _routeSetFirst;");
                sb.AppendLine("            int cur = _routeStep;");
            }
            else
            {
                sb.AppendLine("            int set = _routeSetSecond;");
                sb.AppendLine("            int cur = _routeStepSecond;");
            }
            sb.AppendLine("            bool anyStep = false;");
            sb.AppendLine("            if (set < 0 || cur < 0) return false;");
            sb.AppendLine("            for (int i = cur; i < cur + 30; i++)");
            sb.AppendLine("            {");
            if (hasFirst && hasSecond)
            {
                sb.AppendLine("                int p = Duel.IsFirst ? RouteStepPrimaryFirst(i) : RouteStepPrimarySecond(i);");
                sb.AppendLine("                if (p == 0) break;   // 루트 끝");
                sb.AppendLine("                bool a = Duel.IsFirst ? RouteStepAnywhereFirst(i) : RouteStepAnywhereSecond(i);");
            }
            else if (hasFirst)
            {
                sb.AppendLine("                int p = RouteStepPrimaryFirst(i);");
                sb.AppendLine("                if (p == 0) break;");
                sb.AppendLine("                bool a = RouteStepAnywhereFirst(i);");
            }
            else
            {
                sb.AppendLine("                int p = RouteStepPrimarySecond(i);");
                sb.AppendLine("                if (p == 0) break;");
                sb.AppendLine("                bool a = RouteStepAnywhereSecond(i);");
            }
            sb.AppendLine("                anyStep = true;");
            sb.AppendLine("                if (a) return false;   // 지금 쓸 수 있는 단계가 있다");
            sb.AppendLine("            }");
            sb.AppendLine("            return anyStep;   // 단계가 있었는데 전부 쓸 수 없으면 막힘");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private void RouteReselectIfStuck()");
            sb.AppendLine("        {");
            sb.AppendLine("            if (_routeReselectTried) return;");
            sb.AppendLine("            if (!RouteStuckRemaining()) return;");
            sb.AppendLine("            _routeReselectTried = true;");
            if (hasFirst)
            {
                if (hasSecond) sb.AppendLine("            if (Duel.IsFirst)");
                sb.AppendLine("            {");
                sb.AppendLine("                int old = _routeSetFirst;");
                sb.AppendLine("                _routeSkipFirst = old;");
                sb.AppendLine("                _routeSetFirst = -1;");
                sb.AppendLine("                SelectRouteFirst();");
                sb.AppendLine("                _routeSkipFirst = -1;");
                sb.AppendLine("                if (_routeSetFirst >= 0) { _routeStep = 0; LogLine(\"[AI-EDITOR] route reselect \" + old.ToString() + \" -> \" + _routeSetFirst.ToString()); }");
                sb.AppendLine("                else { _routeStep = -1; LogLine(\"[AI-EDITOR] route reselect \" + old.ToString() + \" -> none\"); }");
                sb.AppendLine("            }");
            }
            if (hasSecond)
            {
                if (hasFirst) sb.AppendLine("            else");
                sb.AppendLine("            {");
                sb.AppendLine("                int old2 = _routeSetSecond;");
                sb.AppendLine("                _routeSkipSecond = old2;");
                sb.AppendLine("                _routeSetSecond = -1;");
                sb.AppendLine("                SelectRouteSecond();");
                sb.AppendLine("                _routeSkipSecond = -1;");
                sb.AppendLine("                if (_routeSetSecond >= 0) { _routeStepSecond = 0; LogLine(\"[AI-EDITOR] route reselect \" + old2.ToString() + \" -> \" + _routeSetSecond.ToString()); }");
                sb.AppendLine("                else { _routeStepSecond = -1; LogLine(\"[AI-EDITOR] route reselect \" + old2.ToString() + \" -> none\"); }");
                sb.AppendLine("            }");
            }
            sb.AppendLine("        }");
        }

        /// <summary>
        /// C (2026-11-02): 벌/단계 → 그 단계의 카드 ID. 커서가 가리키는 단계의 카드가 **손/필드/엑덱/묘지 어디에도 없으면**
        /// 다음 단계로 건너뛰어 "커서 정지 → 이후 단계 전부 차단" 을 막는다.
        /// </summary>
        private static void EmitRouteStepCards(StringBuilder sb, List<RouteSet> sets, string name, string setField, string otherSetField)
        {
            // ── (1) 1순위 카드 표 — 서치 대상(need) 판정용. 대안과 무관하게 그 단계의 대표 카드 ──
            string primaryName = name.Replace("RouteStepCard", "RouteStepPrimary");
            sb.AppendLine();
            sb.AppendLine("        private int " + primaryName + "(int step)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (" + setField + ")");
            sb.AppendLine("            {");
            for (int si = 0; si < sets.Count; si++)
            {
                var steps = RouteSteps(sets[si]);
                if (steps.Count == 0) continue;
                sb.AppendLine("                case " + si + ":");
                for (int i = 0; i < steps.Count; i++)
                {
                    var opts = OptionsOf(steps[i]);
                    int card = 0;
                    foreach (var o in opts) { if (o.Card > 0) { card = o.Card; break; } }
                    if (card > 0) sb.AppendLine("                    if (step == " + i + ") return " + card + ";");
                }
                sb.AppendLine("                    break;");
            }
            sb.AppendLine("            }");
            sb.AppendLine("            return 0;   // 단계 없음/끝");
            sb.AppendLine("        }");

            // ── (2) 스마트 카드 표 — 2026-11-02: 순위(대안)를 반영해 "지금 쓸 수 있는/제시된" 카드를 고른다 ──
            //      우선순위: 엔진 제시(1순위→2순위…) → 보유/사용가능(1순위→…) → 1순위
            sb.AppendLine();
            sb.AppendLine("        private int " + name + "(int step)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (" + setField + ")");
            sb.AppendLine("            {");
            for (int si = 0; si < sets.Count; si++)
            {
                var steps = RouteSteps(sets[si]);
                if (steps.Count == 0) continue;
                sb.AppendLine("                case " + si + ":");
                for (int i = 0; i < steps.Count; i++)
                {
                    var opts = OptionsOf(steps[i]);
                    var usable = new List<RouteOption>();
                    foreach (var o in opts) if (o.Card > 0) usable.Add(o);
                    if (usable.Count == 0) continue;
                    sb.AppendLine("                    if (step == " + i + ")");
                    sb.AppendLine("                    {");
                    if (usable.Count > 1 && !IsIceygo)
                    {
                        sb.AppendLine("                        if (Main != null)");
                        sb.AppendLine("                        {");
                        foreach (var o in usable)
                        {
                            int tid = RouteTypeId(o.Action);
                            if (tid < 0) continue;
                            sb.AppendLine("                            if (RouteOffered(" + o.Card + ", " + tid + ") == 1) return " + o.Card + ";");
                        }
                        sb.AppendLine("                        }");
                    }
                    foreach (var o in usable)
                    {
                        int tid = RouteTypeId(o.Action);
                        if (tid < 0) continue;
                        sb.AppendLine("                        if (RouteCardUsable(Bot, " + o.Card + ", " + tid + ")) return " + o.Card + ";");
                    }
                    sb.AppendLine("                        return " + usable[0].Card + ";   // 전부 불가 → 1순위(스킵 판정에서 걸러진다)");
                    sb.AppendLine("                    }");
                }
                sb.AppendLine("                    break;");
            }
            sb.AppendLine("            }");
            sb.AppendLine("            return 0;   // 단계 없음/끝");
            sb.AppendLine("        }");

            // ── (3) 단계 사용가능 표 — 대안 중 하나라도 '쓸 수 있으면' true (스킵 판정) ──
            string usableName = name.Replace("RouteStepCard", "RouteStepAnywhere");
            sb.AppendLine();
            sb.AppendLine("        private bool " + usableName + "(int step)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (" + setField + ")");
            sb.AppendLine("            {");
            for (int si = 0; si < sets.Count; si++)
            {
                var steps = RouteSteps(sets[si]);
                if (steps.Count == 0) continue;
                sb.AppendLine("                case " + si + ":");
                for (int i = 0; i < steps.Count; i++)
                {
                    var opts = OptionsOf(steps[i]);
                    var parts = new List<string>();
                    foreach (var o in opts)
                    {
                        int tid = RouteTypeId(o.Action);
                        if (o.Card <= 0 || tid < 0) continue;
                        parts.Add("RouteCardAvailable(Bot, " + o.Card + ")");
                    }
                    if (parts.Count > 0)
                        sb.AppendLine("                    if (step == " + i + ") return " + string.Join(" || ", parts.ToArray()) + ";");
                }
                sb.AppendLine("                    break;");
            }
            sb.AppendLine("            }");
            sb.AppendLine("            return false;   // 단계 없음/끝");
            sb.AppendLine("        }");

            // ── (4) 단계 '엔진 제시' 표 — 1=제시됨 / 0=아님 / -1=모름(Main 없음) ──
            string offeredName = name.Replace("RouteStepCard", "RouteStepOffered");
            sb.AppendLine();
            sb.AppendLine("        private int " + offeredName + "(int step)");
            sb.AppendLine("        {");
            if (IsIceygo)
            {
                // iceygo: Executor.Main 프로퍼티가 없다 → '모름(-1)' 고정 (호출부는 -1 이면 커서를 유지한다)
                sb.AppendLine("            return -1;   // iceygo: Executor.Main 없음 → 제시 여부 모름");
            }
            else
            {
                sb.AppendLine("            switch (" + setField + ")");
                sb.AppendLine("            {");
                for (int si = 0; si < sets.Count; si++)
                {
                    var steps = RouteSteps(sets[si]);
                    if (steps.Count == 0) continue;
                    sb.AppendLine("                case " + si + ":");
                    for (int i = 0; i < steps.Count; i++)
                    {
                        var opts = OptionsOf(steps[i]);
                        var calls = new List<string>();
                        foreach (var o in opts)
                        {
                            int tid = RouteTypeId(o.Action);
                            if (o.Card <= 0 || tid < 0) continue;
                            calls.Add("RouteOffered(" + o.Card + ", " + tid + ")");
                        }
                        if (calls.Count == 0) continue;
                        sb.AppendLine("                    if (step == " + i + ")");
                        sb.AppendLine("                    {");
                        sb.AppendLine("                        int r = -1;");
                        int xi = 0;
                        foreach (var c in calls)
                        {
                            xi++;
                            sb.AppendLine("                        int x" + xi + " = " + c + ";");
                            sb.AppendLine("                        if (x" + xi + " == 1) return 1;");
                            sb.AppendLine("                        if (x" + xi + " >= 0) r = 0;");
                        }
                        sb.AppendLine("                        return r;   // 전부 '아님'이면 0, 하나라도 모름이면 -1");
                        sb.AppendLine("                    }");
                    }
                    sb.AppendLine("                    break;");
                }
                sb.AppendLine("            }");
                sb.AppendLine("            return 0;   // 단계 없음/끝");
            }
            sb.AppendLine("        }");

            // ── (5) 단계 → 행동 타입 (1순위 기준, 진단/호환용) ──
            string typeName = name.Replace("RouteStepCard", "RouteStepType");
            sb.AppendLine();
            sb.AppendLine("        private int " + typeName + "(int step)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (" + setField + ")");
            sb.AppendLine("            {");
            for (int si = 0; si < sets.Count; si++)
            {
                var steps = RouteSteps(sets[si]);
                if (steps.Count == 0) continue;
                sb.AppendLine("                case " + si + ":");
                for (int i = 0; i < steps.Count; i++)
                {
                    var opts = OptionsOf(steps[i]);
                    int tid = -1;
                    foreach (var o in opts) { if (o.Card > 0) { tid = RouteTypeId(o.Action); break; } }
                    if (tid >= 0) sb.AppendLine("                    if (step == " + i + ") return " + tid + ";");
                }
                sb.AppendLine("                    break;");
            }
            sb.AppendLine("            }");
            sb.AppendLine("            return -1;   // 단계 없음/끝");
            sb.AppendLine("        }");
        }

        /// <summary>
        /// 2026-11-02 (D-2): 루트 대기 진단용 — **엔진이 이번 idle 프롬프트에서 무엇을 제시했는지**를 로그로 남긴다.
        /// `Executor.Main`(WindBot.Game.MainPhase) 이 실제로 채워지는지, 커서 단계의 카드가 제시되는지를 확인하기 위한 1단계.
        /// (값이 나오면 다음 단계로 `Main` 기반 정확 판정으로 교체할 수 있다)
        /// </summary>
        private static void EmitRouteProbeHelper(StringBuilder sb)
        {
            sb.AppendLine();
            if (IsIceygo)
            {
                // iceygo: Executor.Main 프로퍼티가 없다 → Main 참조를 방출하지 않고 진단 스텁만 남긴다
                sb.AppendLine("        // 진단: iceygo 에는 Executor.Main 이 없어 제시 목록 진단 불가");
                sb.AppendLine("        private string RouteProbe(int code)");
                sb.AppendLine("        {");
                sb.AppendLine("            return \" main=unavailable\";");
                sb.AppendLine("        }");
                sb.AppendLine();
                return;
            }
            sb.AppendLine("        // 진단: Main(idle 목록) 접근 여부 + 커서 카드가 제시됐는지. 이번 프롬프트 목록을 최대 12장까지 함께 남긴다.");
            sb.AppendLine("        private string RouteProbe(int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            MainPhase m = Main;");
            sb.AppendLine("            if (m == null) return \" main=null\";");
            sb.AppendLine("            IList<ClientCard>[] lists = new IList<ClientCard>[] { m.ActivableCards, m.SpecialSummonableCards, m.SummonableCards, m.MonsterSetableCards, m.SpellSetableCards, m.ReposableCards };");
            sb.AppendLine("            string[] names = new string[] { \"act\", \"sps\", \"sum\", \"mset\", \"sset\", \"repos\" };");
            sb.AppendLine("            bool offered = false;");
            sb.AppendLine("            string ids = \"\";");
            sb.AppendLine("            int n = 0;");
            sb.AppendLine("            for (int k = 0; k < lists.Length; k++)");
            sb.AppendLine("            {");
            sb.AppendLine("                IList<ClientCard> list = lists[k];");
            sb.AppendLine("                if (list == null) continue;");
            sb.AppendLine("                for (int i = 0; i < list.Count && n < 12; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = list[i];");
            sb.AppendLine("                    if (c == null) continue;");
            sb.AppendLine("                    if (c.IsCode(code)) offered = true;");
            sb.AppendLine("                    ids = ids + (n == 0 ? \"\" : \",\") + names[k] + \":\" + c.Id.ToString();");
            sb.AppendLine("                    n++;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            return \" main=ok offer=\" + (offered ? \"yes\" : \"no\") + \" list=[\" + ids + \"]\";");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>
        /// 2026-11-02 (사용자 승인): 루트 단계 실행 전에 **같은 (카드, 행동)의 ① 액션 조건**을 확인한다.
        /// 같은 카드·행동의 ① 규칙이 여러 개면 **OR** 로 본다(하나라도 만족하면 허용). ① 규칙이 없으면 항상 허용.
        /// (예: Varudras/불사의 태양신의 lpDiff·turn 게이트가 루트 단계에서도 지켜진다)
        /// </summary>
        private static void EmitRouteActionGate(StringBuilder sb, List<ActionRule> actions)
        {
            var map = new Dictionary<string, List<string>>();
            if (actions != null)
            {
                foreach (var a in actions)
                {
                    if (a == null || a.Card <= 0) continue;
                    if (a.Conditions == null || a.Conditions.Count == 0) continue;
                    int tid = RouteTypeId(a.Type);
                    if (tid < 0) continue;
                    string key = a.Card + "|" + tid;
                    if (!map.ContainsKey(key)) map[key] = new List<string>();
                    map[key].Add(ConditionExpression(a.Conditions));
                }
            }
            sb.AppendLine();
            sb.AppendLine("        // 루트 단계도 ① 액션 조건을 지킨다(같은 카드·행동의 ① 조건 OR). ① 규칙이 없으면 true");
            sb.AppendLine("        private bool RouteActionAllowed(int card, int type)");
            sb.AppendLine("        {");
            foreach (var kv in map)
            {
                var parts = kv.Key.Split('|');
                var exprs = kv.Value;
                sb.AppendLine("            if (card == " + parts[0] + " && type == " + parts[1] + ")");
                sb.AppendLine("                return (" + string.Join(") || (", exprs.ToArray()) + ");");
            }
            sb.AppendLine("            return true;");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        /// <summary>C (2026-11-02): 단계 건너뛰기 공용 헬퍼 — 두 트랙이 함께 쓰므로 **한 번만** 배출한다.</summary>
        private static void EmitRouteSkipHelpers(StringBuilder sb, bool dbg)
        {
            sb.AppendLine();
            sb.AppendLine("        // 카드가 손·필드(양쪽)·엑스트라·묘지 어디에도 없으면 그 단계는 이번 턴 불가 (서치 대상 판정용)");
            sb.AppendLine("        private static bool RouteCardAvailable(ClientField me, int code)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (code <= 0) return true;");
            sb.AppendLine("            if (me == null) return false;");
            sb.AppendLine("            if (me.HasInHand(code)) return true;");
            sb.AppendLine("            for (int i = 0; i < me.MonsterZone.Length; i++) { ClientCard c = me.MonsterZone[i]; if (c != null && c.IsCode(code)) return true; }");
            sb.AppendLine("            for (int i = 0; i < me.SpellZone.Length; i++) { ClientCard c = me.SpellZone[i]; if (c != null && c.IsCode(code)) return true; }");
            sb.AppendLine("            if (me.ExtraDeck != null) for (int i = 0; i < me.ExtraDeck.Count; i++) { ClientCard c = me.ExtraDeck[i]; if (c != null && c.IsCode(code)) return true; }");
            sb.AppendLine("            if (me.Graveyard != null) for (int i = 0; i < me.Graveyard.Count; i++) { ClientCard c = me.Graveyard[i]; if (c != null && c.IsCode(code)) return true; }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        // 2026-11-02 (E): 행동 타입별 '지금 쓸 수 있는가' —");
            sb.AppendLine("        //   Summon/MonsterSet/SpellSet 은 **패에 있어야** 한다(묘지/필드의 같은 카드를 보유로 오인하지 않는다).");
            sb.AppendLine("        //   SpSummon 은 패·엑스트라·묘지(부활) 가능. Activate 는 패·필드(+ 묘지 발동 카드는 **이번 턴 미발동**일 때만).");
            sb.AppendLine("        private bool RouteCardUsable(ClientField me, int code, int type)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (code <= 0) return true;");
            sb.AppendLine("            if (me == null) return false;");
            sb.AppendLine("            if (type == 0 || type == 3 || type == 4 || type == 6)   // 일반소환/세트/마함세트 → 패");
            sb.AppendLine("                return me.HasInHand(code);");
            sb.AppendLine("            if (type == 2)   // 표시형식 변경 → 필드");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < me.MonsterZone.Length; i++) { ClientCard c = me.MonsterZone[i]; if (c != null && c.IsCode(code)) return true; }");
            sb.AppendLine("                return false;");
            sb.AppendLine("            }");
            sb.AppendLine("            // SpSummon(1) · Activate(5) · 그 외 → 패/필드/엑덱");
            sb.AppendLine("            if (me.HasInHand(code)) return true;");
            sb.AppendLine("            for (int i = 0; i < me.MonsterZone.Length; i++) { ClientCard c = me.MonsterZone[i]; if (c != null && c.IsCode(code)) return true; }");
            sb.AppendLine("            for (int i = 0; i < me.SpellZone.Length; i++) { ClientCard c = me.SpellZone[i]; if (c != null && c.IsCode(code)) return true; }");
            sb.AppendLine("            if (me.ExtraDeck != null) for (int i = 0; i < me.ExtraDeck.Count; i++) { ClientCard c = me.ExtraDeck[i]; if (c != null && c.IsCode(code)) return true; }");
            sb.AppendLine("            if (me.Graveyard != null)");
            sb.AppendLine("            {");
            sb.AppendLine("                for (int i = 0; i < me.Graveyard.Count; i++)");
            sb.AppendLine("                {");
            sb.AppendLine("                    ClientCard c = me.Graveyard[i];");
            sb.AppendLine("                    if (c == null || !c.IsCode(code)) continue;");
            sb.AppendLine("                    if (type == 1) return true;                    // 묘지 부활/특소는 정상");
            sb.AppendLine("                    if (type == 5 && !IsActivatedThisTurn(code)) return true;   // 묘지 발동 효과(도굴꾼 등)");
            sb.AppendLine("                    return false;                                   // 이번 턴 이미 발동한 카드 → 불가");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private int RouteSkip(int set, int cur, System.Func<int, int> stepPrimary, System.Func<int, bool> stepAnywhere)");
            sb.AppendLine("        {");
            sb.AppendLine("            int guard = 0;");
            sb.AppendLine("            int start = cur;");
            sb.AppendLine("            while (cur >= 0 && guard++ < 64)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (stepPrimary(cur) == 0) return cur;                     // 단계 없음/끝 → 그대로");
            sb.AppendLine("                if (stepAnywhere(cur)) return cur;                          // 대안 중 하나라도 손/필드/엑덱/묘지에 있다(덱만 있으면 대기)");
            sb.AppendLine("                cur++;                                                      // 전부 불가 → 다음 단계");
            sb.AppendLine("            }");
            if (dbg) sb.AppendLine("            if (cur != start) LogLine(\"[AI-EDITOR] route skip set=\" + set.ToString() + \" \" + start.ToString() + \"->\" + cur.ToString());");
            sb.AppendLine("            return cur;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        // 2026-11-02 (F): 엔진이 이번 idle 프롬프트에 제시한 액션인가? 1=제시됨 / 0=아님 / -1=모름(Main 없음)");
            sb.AppendLine("        private int RouteOffered(int code, int type)");
            sb.AppendLine("        {");
            if (IsIceygo)
            {
                sb.AppendLine("            return -1;   // iceygo: Executor.Main 없음 → 제시 여부 모름");
            }
            else
            {
                sb.AppendLine("            MainPhase m = Main;");
                sb.AppendLine("            if (m == null) return -1;");
                sb.AppendLine("            bool hit = RouteInList(m.ActivableCards, code, type == 5);");
                sb.AppendLine("            if (!hit && (type == 0 || type == 6)) hit = RouteInList(m.SummonableCards, code, true);");
                sb.AppendLine("            if (!hit && type == 1) hit = RouteInList(m.SpecialSummonableCards, code, true);");
                sb.AppendLine("            if (!hit && (type == 3 || type == 6)) hit = RouteInList(m.MonsterSetableCards, code, true);");
                sb.AppendLine("            if (!hit && type == 4) hit = RouteInList(m.SpellSetableCards, code, true);");
                sb.AppendLine("            if (!hit && type == 2) hit = RouteInList(m.ReposableCards, code, true);");
                sb.AppendLine("            return hit ? 1 : 0;");
            }
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        private static bool RouteInList(IList<ClientCard> list, int code, bool use)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (list == null) return false;");
            sb.AppendLine("            for (int i = 0; i < list.Count; i++)");
            sb.AppendLine("            {");
            sb.AppendLine("                ClientCard c = list[i];");
            sb.AppendLine("                if (c != null && c.IsCode(code)) return true;");
            sb.AppendLine("            }");
            sb.AppendLine("            return false;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        // 제시되지 않은 단계는 이번 턴 불가 → 다음 단계로 (Main 을 못 읽으면 아무 것도 하지 않는다)");
            sb.AppendLine("        private int RouteAdvance(int set, int cur, System.Func<int, int> stepPrimary, System.Func<int, int> stepOffered, System.Func<int, bool> stepAnywhere)");
            sb.AppendLine("        {");
            sb.AppendLine("            int guard = 0;");
            sb.AppendLine("            int start = cur;");
            sb.AppendLine("            while (cur >= 0 && guard++ < 64)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (stepPrimary(cur) == 0) return cur;");
            sb.AppendLine("                if (stepOffered(cur) != 0) return cur;              // 대안 중 하나라도 제시됨(또는 모름) → 그대로");
sb.AppendLine("                if (!stepAnywhere(cur)) return cur;                // 아직 덱에만 있다(서치 전) → 커서를 지키고 기다린다");
            sb.AppendLine("                cur++;");
            sb.AppendLine("            }");
            if (dbg) sb.AppendLine("            if (cur != start) LogLine(\"[AI-EDITOR] route adv set=\" + set.ToString() + \" \" + start.ToString() + \"->\" + cur.ToString());");
            sb.AppendLine("            return cur;");
            sb.AppendLine("        }");
        }

        /// <summary>
        /// B-76 (2026-11-02): 선택 정책 "루트 다음 단계 카드" — 서치가 **루트가 곧 필요로 하는 카드**를 가져온다.
        /// 커서 이후 단계를 순서대로 보며 (a) 아직 손/필드/엑덱/묘지에 없고 (b) 지금 후보 목록에 있는 첫 카드를 고른다.
        /// 루트가 없거나(-2) 전개가 끝났으면(_routeStep &lt; 0) 또는 루트 자체가 없으면 빈 목록 → 다음 규칙(고정 사슬)로 폴백.
        /// </summary>
        private static void EmitRouteNextHelpers(StringBuilder sb, List<ChoiceRule> rules, bool hasFirst, bool hasSecond, bool useAlias, bool dbg)
        {
            sb.AppendLine();
            sb.AppendLine("        // ---- B-76: 루트 다음 단계 카드 (서치 대상 = 루트가 필요로 하는 카드) ----");
            if (hasFirst || hasSecond)
            {
                sb.AppendLine("        private List<int> RouteNeedCards()");
                sb.AppendLine("        {");
                sb.AppendLine("            List<int> need = new List<int>();");
                if (hasFirst)
                {
                    sb.AppendLine("            if (Duel.IsFirst)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                if (_routeSetFirst == -1) SelectRouteFirst();");
                    sb.AppendLine("                if (_routeSetFirst < 0 || _routeStep < 0) return need;   // 루트 없음/전개 종료");
                    sb.AppendLine("                for (int s = _routeStep; s < 512; s++)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    int code = RouteStepPrimaryFirst(s);");
                    sb.AppendLine("                    if (code == 0) break;");
                    sb.AppendLine("                    if (RouteCardAvailable(Bot, code)) continue;   // 이미 보유 → 그 단계는 필요 없음");
                    sb.AppendLine("                    need.Add(code);");
                    sb.AppendLine("                }");
                    sb.AppendLine("            }");
                }
                if (hasSecond)
                {
                    sb.AppendLine(hasFirst ? "            else" : "            if (true)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                if (_routeSetSecond == -1) SelectRouteSecond();");
                if (dbg) sb.AppendLine("                if (_routeSetSecond != _routeLogSecond) { _routeLogSecond = _routeSetSecond; LogLine(\"[AI-EDITOR] route second sel=\" + _routeSetSecond.ToString()); }");
                    sb.AppendLine("                if (_routeSetSecond < 0 || _routeStepSecond < 0) return need;");
                    sb.AppendLine("                for (int s = _routeStepSecond; s < 512; s++)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    int code = RouteStepPrimarySecond(s);");
                    sb.AppendLine("                    if (code == 0) break;");
                    sb.AppendLine("                    if (RouteCardAvailable(Bot, code)) continue;");
                    sb.AppendLine("                    need.Add(code);");
                    sb.AppendLine("                }");
                    sb.AppendLine("            }");
                }
                else if (hasFirst)
                {
                    // 후공 트랙이 없으면 선공 루트를 그대로 쓴다
                    sb.AppendLine("            else");
                    sb.AppendLine("            {");
                    sb.AppendLine("                if (_routeSetFirst == -1) SelectRouteFirst();");
                    sb.AppendLine("                if (_routeSetFirst < 0 || _routeStep < 0) return need;");
                    sb.AppendLine("                for (int s = _routeStep; s < 512; s++)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    int code = RouteStepPrimaryFirst(s);");
                    sb.AppendLine("                    if (code == 0) break;");
                    sb.AppendLine("                    if (RouteCardAvailable(Bot, code)) continue;");
                    sb.AppendLine("                    need.Add(code);");
                    sb.AppendLine("                }");
                    sb.AppendLine("            }");
                }
                sb.AppendLine("            return need;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }

            string aliasCall = useAlias ? "IsCodeAlias(c, need[i])" : "c.IsCode(need[i])";
            for (int n = 1; n <= rules.Count; n++)
            {
                sb.AppendLine("        private IList<ClientCard> PickRouteNext_" + n + "(IList<ClientCard> cards, int max)");
                sb.AppendLine("        {");
                sb.AppendLine("            List<ClientCard> picked = new List<ClientCard>();");
                sb.AppendLine("            if (cards == null) return picked;");
                if (hasFirst || hasSecond)
                {
                    sb.AppendLine("            List<int> need = RouteNeedCards();");
                    sb.AppendLine("            for (int i = 0; i < need.Count && picked.Count < max; i++)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                for (int j = 0; j < cards.Count && picked.Count < max; j++)");
                    sb.AppendLine("                {");
                    sb.AppendLine("                    ClientCard c = cards[j];");
                    sb.AppendLine("                    if (c == null) continue;");
                    sb.AppendLine("                    if (!" + aliasCall + ") continue;");
                    sb.AppendLine("                    if (!picked.Contains(c)) picked.Add(c);");
                    sb.AppendLine("                }");
                    sb.AppendLine("            }");
                }
                else
                {
                    sb.AppendLine("            return picked;   // 루트가 없으면 다음 규칙(고정 사슬)로 폴백");
                }
                sb.AppendLine("            return picked;");
                sb.AppendLine("        }");
                sb.AppendLine();
            }
        }

        /// <summary>B-73: 벌별 (카드,행동) → 첫 단계 표. 같은 조합이 여러 단계면 가장 이른 단계를 쓴다.</summary>
        private static void EmitRouteStepMap(StringBuilder sb, List<RouteSet> sets, string name, string setField)
        {
            sb.AppendLine();
            sb.AppendLine("        private int " + name + "(int card, int type)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (" + setField + ")");
            sb.AppendLine("            {");
            for (int si = 0; si < sets.Count; si++)
            {
                var steps = RouteSteps(sets[si]);
                if (steps.Count == 0) continue;
                var map = new Dictionary<string, int>();
                for (int i = 0; i < steps.Count; i++)
                {
                    var opts = OptionsOf(steps[i]);
                    foreach (var o in opts)
                    {
                        if (o.Card <= 0) continue;
                        int tid = RouteTypeId(o.Action);
                        if (tid < 0) continue;
                        foreach (var cid in AliasIds(o.Card))
                        {
                            var key = tid + "|" + cid;
                            int cur;
                            if (!map.TryGetValue(key, out cur) || i < cur) map[key] = i;
                        }
                    }
                }
                if (map.Count == 0) continue;
                sb.AppendLine("                case " + si + ":   // " + OneLine(sets[si].Name));
                foreach (var g in map.GroupBy(kv => kv.Value).OrderBy(x => x.Key))
                {
                    var parts = g.Select(kv =>
                    {
                        var p = kv.Key.Split('|');
                        return "type == " + p[0] + " && card == " + p[1];
                    });
                    sb.AppendLine("                    if (" + string.Join(" || ", parts.ToArray()) + ") return " + g.Key + ";");
                }
                sb.AppendLine("                    break;");
            }
            sb.AppendLine("            }");
            sb.AppendLine("            return -1;   // 루트에 없는 (카드,행동) → 막지 않는다");
            sb.AppendLine("        }");
        }

        /// <summary>전개 루트 실행기 등록 — 벌/단계마다 각 순위의 AddExecutor 한 줄.</summary>
        private static void EmitRouteRegistrations(StringBuilder sb, List<RouteSet> sets, bool second)
        {
            for (int si = 0; si < sets.Count; si++)
            {
                var set = sets[si];
                var steps = RouteSteps(set);
                if (steps.Count == 0) continue;

                sb.AppendLine("            // [" + (second ? "후공 " : "선공 ") + (si + 1) + "벌] " + OneLine(set.Name)
                              + (set.IsDefault ? " (기본)" : "") + " · 진입 조건 "
                              + ((set.Conditions != null && set.Conditions.Count > 0) ? set.Conditions.Count + "개" : "없음(항상 선택)"));

                for (int i = 0; i < steps.Count; i++)
                {
                    var st = steps[i];
                    if (!string.IsNullOrWhiteSpace(st.Note))
                        sb.AppendLine("            //   " + (i + 1) + "단계: " + OneLine(st.Note));

                    var opts = OptionsOf(st);
                    for (int k = 0; k < opts.Count; k++)
                    {
                        var o = opts[k];
                        var fn = RouteFuncName(second, si, i, k + 1);
                        var cond = (o.Conditions != null && o.Conditions.Count > 0) ? " / 조건 " + o.Conditions.Count : " / 조건 없음";
                        sb.AppendLine("            //   " + (k + 1) + "순위: " + o.Action + (o.Card > 0 ? " " + o.Card : "") + cond);
                        if (o.Card > 0)
                        {
                            foreach (var cid in AliasIds(o.Card))   // B-12: 같은 이름 카드도 같은 단계로
                                sb.AppendLine("            AddExecutor(ExecutorType." + o.Action + ", " + cid + ", () => " + fn + "());");
                        }
                        else
                        {
                            sb.AppendLine("            AddExecutor(ExecutorType." + o.Action + ", () => " + fn + "());");
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 루트 선택 메서드 생성 (B-5).
        /// 기본(<c>IsDefault</c>)이 아닌 루트를 위에서부터 조건 검사해 처음 만족한 1벌을 고르고,
        /// 아무것도 만족하지 못하면 기본 루트를 고른다. 기본 루트도 없으면 <c>-2</c>(전개 안 함).
        /// </summary>
        private static void EmitRouteSelect(StringBuilder sb, List<RouteSet> sets, bool second)
        {
            var setState = RouteSetStateName(second);
            var stepState = RouteStateName(second);

            var defaultIndex = -1;
            for (int i = 0; i < sets.Count; i++)
                if (sets[i].IsDefault && RouteSteps(sets[i]).Count > 0) { defaultIndex = i; break; }

            sb.AppendLine();
            sb.AppendLine("        // ---- " + (second ? "후공" : "선공") + " 루트 선택 ----");
            sb.AppendLine("        // 기본이 아닌 루트를 목록 순서대로 조건 검사 → 처음 만족한 1벌");
            sb.AppendLine("        // 아무것도 만족 못하면 기본 루트 / 기본 루트도 없으면 -2 (이번 턴 전개 안 함)");
            sb.AppendLine("        private void " + RouteSelectName(second) + "()");
            sb.AppendLine("        {");
            sb.AppendLine("            " + stepState + " = 0;   // 고른 루트의 1단계부터");

            for (int i = 0; i < sets.Count; i++)
            {
                var set = sets[i];
                if (set.IsDefault) continue;
                if (RouteSteps(set).Count == 0) continue;

                bool hasCond = set.Conditions != null && set.Conditions.Count > 0;
                sb.AppendLine("            // " + (i + 1) + "벌 " + OneLine(set.Name) + (hasCond ? " (조건 " + set.Conditions.Count + "개)" : " (조건 없음 → 항상 선택)"));
                if (hasCond)
                    sb.AppendLine("            if (" + (second ? "_routeSkipSecond" : "_routeSkipFirst") + " != " + i + " && (" + ConditionExpression(set.Conditions) + ")) { " + setState + " = " + i + "; return; }");
                else
                {
                    sb.AppendLine("            if (" + (second ? "_routeSkipSecond" : "_routeSkipFirst") + " != " + i + ") { " + setState + " = " + i + "; return; }   // 조건 없음 → 항상 이 루트(재선택 제외는 건너뜀)");
                    sb.AppendLine("            return;");
                    sb.AppendLine("        }");
                    return;   // 뒤쪽 루트는 평가되지 않는다 (조건 없는 루트가 첫 번째로 확정)
                }
            }

            if (defaultIndex >= 0)
                sb.AppendLine("            " + setState + " = " + defaultIndex + ";   // 기본 루트: " + OneLine(sets[defaultIndex].Name));
            else
                sb.AppendLine("            " + setState + " = -2;   // 기본 루트 없음 → 이번 턴 전개 안 함");

            sb.AppendLine("        }");
        }

        /// <summary>
        /// 전개 루트 단계 메서드.
        /// ① 선공/후공 게이트 ② 루트 선택(첫 평가 때) ③ 선택된 루트인지 ④ 이 단계 차례인지 ⑤ 순위 조건.
        /// 순위 조건이 맞으면 그 단계를 확정(<c>_routeStep = N+1</c>)하고 true.
        /// 마지막 순위까지 불충족이면 <c>_routeStep = -1</c> → 그 턴의 이후 단계는 실행되지 않는다.
        /// </summary>
        private static void EmitRouteMethods(StringBuilder sb, List<RouteSet> sets, bool second, bool hasEffectBlock)
        {
            var setState = RouteSetStateName(second);
            var state = RouteStateName(second);

            for (int si = 0; si < sets.Count; si++)
            {
                var set = sets[si];
                var steps = RouteSteps(set);
                if (steps.Count == 0) continue;

                for (int i = 0; i < steps.Count; i++)
                {
                    var opts = OptionsOf(steps[i]);
                    for (int k = 0; k < opts.Count; k++)
                    {
                        var o = opts[k];
                        bool last = k == opts.Count - 1;
                        bool hasCond = o.Conditions != null && o.Conditions.Count > 0;

                        sb.AppendLine();
                        sb.AppendLine("        // " + (second ? "[후공] " : "[선공] ") + (si + 1) + "벌 " + OneLine(set.Name)
                                      + " · " + (i + 1) + "단계 · " + (k + 1) + "순위"
                                      + (string.IsNullOrWhiteSpace(o.Note) ? "" : " — " + OneLine(o.Note)));
                        sb.AppendLine("        private bool " + RouteFuncName(second, si, i, k + 1) + "()");
                        sb.AppendLine("        {");
                        sb.AppendLine("            if (!" + RouteGateName(second) + ") return false;   // 선공/후공 게이트");
                        sb.AppendLine("            if (" + setState + " == -1) " + RouteSelectName(second) + "();   // 이번 턴 루트 선택");
                        sb.AppendLine("            if (" + setState + " != " + si + ") return false;   // 다른 루트가 선택됨");
                        sb.AppendLine("            if (" + state + " != " + i + ") return false;   // 이 단계 차례인가");
                        if (hasCond)
                        {
                            var expr = ConditionExpression(o.Conditions);
                            if (last)
                            {
                                sb.AppendLine("            if (!(" + expr + "))");
                                sb.AppendLine("            {");
                                sb.AppendLine("                " + state + " = -1;   // 어떤 순위도 불충족 → 이번 턴 전개 종료");
                                sb.AppendLine("                return false;");
                                sb.AppendLine("            }");
                            }
                            else
                            {
                                sb.AppendLine("            if (!(" + expr + ")) return false;   // 불충족 → 다음 순위로");
                            }
                        }
                        int optTypeId = RouteTypeId(o.Action);
                        if (optTypeId >= 0)
                            sb.AppendLine("            if (!RouteActionAllowed(" + o.Card + ", " + optTypeId + ")) return false;   // ① 액션 조건도 만족(게이트 우회 방지)");
                            if (hasEffectBlock)
                                sb.AppendLine("            if (IsForbiddenEffect(Card, ActivateDescription)) return false;   // ③ 효과번호 금지도 루트에서 지킨다");
                        sb.AppendLine("            " + state + " = " + (i + 1) + ";   // 이 단계 확정");
                        sb.AppendLine("            return true;");
                        sb.AppendLine("        }");
                    }
                }
            }
        }
    }
}
