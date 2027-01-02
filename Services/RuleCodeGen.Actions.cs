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
        /// <summary>long 리터럴 (int 범위면 접미사 없이 → options.Contains(1607328404) 모양 유지)</summary>
        private static string LongLiteral(long v) =>
            (v >= int.MinValue && v <= int.MaxValue) ? v.ToString() : v + "L";

        /// <summary>B-73: ActionRule.Type 문자열 → ExecutorType 값 (Summon=0, SpSummon=1, Repos=2, MonsterSet=3, SpellSet=4, Activate=5, SummonOrSet=6)</summary>
        private static int RouteTypeId(string action)
        {
            switch (action)
            {
                case "Summon": return 0;
                case "SpSummon": return 1;
                case "Repos": return 2;
                case "MonsterSet": return 3;
                case "SpellSet": return 4;
                case "Activate": return 5;
                case "SummonOrSet": return 6;
                default: return -1;
            }
        }

        private static string ActionCall(ActionRule a, int card, bool stopWhenComplete, bool guardEffect, bool routeGate)
        {
            bool hasCond = a.Conditions != null && a.Conditions.Count > 0;
            bool needGuard = guardEffect && string.Equals(a.Type, "Activate", StringComparison.OrdinalIgnoreCase);
            bool hasDesc = string.Equals(a.Type, "Activate", StringComparison.OrdinalIgnoreCase) && a.EffectDesc >= 0;   // B-45
            // P1-6: OncePerTurnKey 가 있으면 같은 턴에 이미 쓴 경우 차단하고, 매칭(실행 시도) 시 기록한다
            bool hasOpt = !string.IsNullOrWhiteSpace(a.OncePerTurnKey);
            string optKeyLit = hasOpt ? "\"" + CsStr(a.OncePerTurnKey.Trim()) + "\"" : "";
            var attrExpr = AttributeDeclareExpr(a);
            // B-73: 루트 순서 강제 — 카드가 지정된 ① 행동에만, 루트 단계 전이면 막는다
            int routeType = RouteTypeId(a.Type);
            bool needRouteGate = routeGate && routeType >= 0 && card > 0;
            string routeGateExpr = needRouteGate ? "!RoutePending(" + card + ", " + routeType + ")" : "";

            // 2026-11-02: 포팅 스캐폴드 — 원본 handler 본문이 있으면 블록 람다로 감싸서 방출
            if (!string.IsNullOrWhiteSpace(a.RawBody))
            {
                var gate = hasCond ? ConditionExpression(a.Conditions) : "";
                if (hasDesc)
                {
                    var descExpr = "ActivateDescription == " + DescLiteral(a.EffectDesc);
                    gate = gate.Length > 0 ? "(" + descExpr + ") && (" + gate + ")" : descExpr;
                }
                if (needGuard)
                    gate = gate.Length > 0 ? "!IsForbiddenEffect(Card, ActivateDescription) && (" + gate + ")" : "!IsForbiddenEffect(Card, ActivateDescription)";
                if (needRouteGate)
                    gate = gate.Length > 0 ? "(" + gate + ") && " + routeGateExpr : routeGateExpr;
                if (hasOpt)
                    gate = gate.Length > 0 ? "!IsOptUsed(" + optKeyLit + ") && (" + gate + ")" : "!IsOptUsed(" + optKeyLit + ")";

                var sbRaw = new StringBuilder();
                sbRaw.Append("AddExecutor(ExecutorType.").Append(a.Type);
                if (card > 0) sbRaw.Append(", ").Append(card);
                sbRaw.Append(", () =>\n{\n");
                if (gate.Length > 0) sbRaw.Append("    if (!(").Append(gate).Append(")) return false;\n");
                if (hasOpt) sbRaw.Append("    MarkOptUsed(").Append(optKeyLit).Append(");   // P1-6: OPT 기록\n");
                var rawBody = AdaptRawCodeForIceygo(a.RawBody, Ctx);
                foreach (var ln in rawBody.Replace("\r\n", "\n").Split('\n'))
                    sbRaw.Append("    ").Append(ln.TrimEnd()).Append('\n');
                sbRaw.Append("})");
                return sbRaw.ToString();
            }

            if (!hasCond && !stopWhenComplete && !needGuard && !hasDesc && attrExpr.Length == 0 && a.OptionIndex < 0 && !needRouteGate && !hasOpt)
            {
                return card > 0
                    ? $"AddExecutor(ExecutorType.{a.Type}, {card})"
                    : $"AddExecutor(ExecutorType.{a.Type})";
            }

            var expr = hasCond ? ConditionExpression(a.Conditions) : "true";
            if (stopWhenComplete) expr = "!BuildComplete() && (" + expr + ")";
            // B-45: 효과번호(desc) 필터 — Activate 행에서만
            if (string.Equals(a.Type, "Activate", StringComparison.OrdinalIgnoreCase) && a.EffectDesc >= 0)
                expr = "(ActivateDescription == " + DescLiteral(a.EffectDesc) + ") && (" + expr + ")";
            if (needGuard) expr = "!IsForbiddenEffect(Card, ActivateDescription) && (" + expr + ")";
            // B-73: 루트 순서 강제
            if (needRouteGate) expr = expr == "true" ? routeGateExpr : "(" + expr + ") && " + routeGateExpr;
            // P1-6: OPT 게이트
            if (hasOpt) expr = expr == "true" ? "!IsOptUsed(" + optKeyLit + ")" : "!IsOptUsed(" + optKeyLit + ") && (" + expr + ")";

            // 2026-11-02: 속성 선언(AI.SelectAttributes) / P1-6 OPT 기록 — 문장 람다로 방출
            if (attrExpr.Length > 0 || a.OptionIndex >= 0 || hasOpt)
            {
                var sbAttr = new StringBuilder();
                sbAttr.Append("AddExecutor(ExecutorType.").Append(a.Type);
                if (card > 0) sbAttr.Append(", ").Append(card);
                sbAttr.Append(", () =>\n{\n");
                if (expr != "true") sbAttr.Append("    if (!(").Append(expr).Append(")) return false;\n");
                if (hasOpt) sbAttr.Append("    MarkOptUsed(").Append(optKeyLit).Append(");   // P1-6: OPT 기록\n");
                if (a.OptionIndex >= 0)
                    sbAttr.Append("    AI.SelectOption(").Append(a.OptionIndex).Append(");   // 옵션 인덱스 고정\n");
                if (attrExpr.Length > 0)
                    sbAttr.Append("    AI.SelectAttributes(new CardAttribute[] { ").Append(attrExpr).Append(" });   // 속성 선언\n");
                sbAttr.Append("    return true;\n})");
                return sbAttr.ToString();
            }

            var func = "() => " + expr;

            return card > 0
                ? $"AddExecutor(ExecutorType.{a.Type}, {card}, {func})"
                : $"AddExecutor(ExecutorType.{a.Type}, {func})";
        }

        /// <summary>B-14: 조건 부정(Not)을 식 전체에 적용</summary>
        /// <summary>
        /// 2026-11-02: `ActionRule.Attributes`("Dark,Wind" 등) → `CardAttribute.Dark, CardAttribute.Wind`.
        /// 발동(Activate) 행이 아니거나 값이 비면 빈 문자열(코드 미생성).
        /// </summary>
        private static string AttributeDeclareExpr(ActionRule a)
        {
            if (a == null) return "";
            if (!string.Equals(a.Type, "Activate", StringComparison.OrdinalIgnoreCase)) return "";
            var raw = (a.Attributes ?? "").Trim();
            if (raw.Length == 0) return "";
            var parts = raw.Split(new[] { ',', ';', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var list = new List<string>();
            foreach (var p in parts)
            {
                switch (p.Trim().ToLowerInvariant())
                {
                    case "earth": case "땅": list.Add("CardAttribute.Earth"); break;
                    case "water": case "물": list.Add("CardAttribute.Water"); break;
                    case "fire": case "화염": list.Add("CardAttribute.Fire"); break;
                    case "wind": case "바람": list.Add("CardAttribute.Wind"); break;
                    case "light": case "빛": list.Add("CardAttribute.Light"); break;
                    case "dark": case "어둠": list.Add("CardAttribute.Dark"); break;
                    case "divine": case "신": list.Add("CardAttribute.Divine"); break;
                }
            }
            return list.Count == 0 ? "" : string.Join(", ", list.ToArray());
        }
    }
}
