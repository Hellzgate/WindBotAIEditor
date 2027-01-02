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
        private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ").Trim();

        /// <summary>
        /// R10 Phase 2: rawBody/rawMembers 안의 자유 문자열 코드를 iceygo 타깃용으로 결정론적 변환한다.
        /// <para>legacy 타깃은 원문 그대로(무회귀). iceygo 만 ① raw64 desc 비교 → ConvertDesc64, ② options.Contains(raw64) → NormalizeOptionDesc,
        /// ③ Battle != null &amp;&amp; Battle.CanMainPhaseTwo → _CanMainPhaseTwo(), ④ x.Overlays.Count / x.Overlays[i] → 무-LINQ 헬퍼.</para>
        /// </summary>
        private static string AdaptRawCodeForIceygo(string code, GeneratorContext ctx, bool attackParity = false)
        {
            if (!ctx.IsIceygo || string.IsNullOrEmpty(code)) return code;

            // 1) ActivateDescription / desc == <raw64>L? -> ConvertDesc64
            code = Regex.Replace(code,
                @"\b(ActivateDescription|desc)\s*(==|!=)\s*(\d{10,})L?\b",
                m => m.Groups[1].Value + " " + m.Groups[2].Value + " " + IceygoDesc.ConvertDesc64(long.Parse(m.Groups[3].Value)));

            // 2) options.Contains(<raw64>L?) -> NormalizeOptionDesc(ConvertDesc64)
            code = Regex.Replace(code,
                @"\boptions\.Contains\(\s*(\d{10,})L?\s*\)",
                m => "options.Contains(" + IceygoDesc.ConvertOptionDesc64(long.Parse(m.Groups[1].Value)) + ")");

            // 3) Battle != null && Battle.CanMainPhaseTwo -> _CanMainPhaseTwo()
            code = Regex.Replace(code,
                @"\bBattle\s*!=\s*null\s*&&\s*Battle\.CanMainPhaseTwo\b",
                "_CanMainPhaseTwo()");

            // 4) <var>.Overlays.Count / <var>.Overlays[<idx>] -> 무-LINQ 헬퍼 (iceygo Overlays = IEnumerable<int>)
            // R14b W-5: `.Overlays.Count()` 메서드 호출 보호 — (?![A-Za-z0-9_(]) 가드
            code = Regex.Replace(code, @"\b([A-Za-z_]\w*)\.Overlays\.Count\b(?![A-Za-z0-9_(])", "_OverlayCount($1)");
            code = Regex.Replace(code, @"\b([A-Za-z_]\w*)\.Overlays\[([^\]]+)\]", "_OverlayList($1)[$2]");

            // 4b) R11 Commit 1: iceygo + 목록형 선택 콜백 존재 시 rawMembers OnBattle → _RawOnBattle 리네임 + 얇은 OnBattle 래퍼
            //     + _RawOnBattle 내부의 2인자 AI.Attack(a, d) 만 _AttackParity(a, d) 로 치환 (중첩 괄호 안전 파서).
            if (attackParity) code = ApplyRawBattleParity(code);

            // 5) 잔존 10자리 이상 정수 리터럴 중 int32 범위 초과 또는 L 접미사(= 미변환 raw64)만 경고 기록
            //    (변환된 int32 desc 는 10자리일 수 있다 — 예: 1226092993 — 오탐 금지)
            foreach (Match rem in Regex.Matches(code, @"(?<![\w.])\d{10,}L?(?![\w.])"))
            {
                var lit = rem.Value;
                var hasL = lit.EndsWith("L", StringComparison.Ordinal);
                var num = hasL ? lit.Substring(0, lit.Length - 1) : lit;
                long parsed;
                if (hasL || !long.TryParse(num, out parsed) || parsed > int.MaxValue)
                    ctx.Warnings.Add("ICEYGO_RAW64_REMAINING: " + lit);
            }

            return code;
        }

        /// <summary>
        /// R11 Commit 1: rawMembers 의 OnBattle 오버라이드를 _RawOnBattle 로 리네임하고
        /// _lastDefenders 저장/해제 래퍼를 앞에 삽입한 뒤, 그 본문 안의 2인자 AI.Attack(a, d) 만 _AttackParity(a, d) 로 바꾼다.
        /// 1인자 AI.Attack(a)(직공)과 2인자라도 d == null 인 직공 호출은 호출 형태를 유지한다(런타임 _AttackParity 가 통과).
        /// </summary>
        private static string ApplyRawBattleParity(string code)
        {
            if (string.IsNullOrEmpty(code)) return code;
            var m = Regex.Match(code, @"public\s+override\s+BattlePhaseAction\s+OnBattle\s*\(");
            if (!m.Success) return code;
            int parenOpen = code.IndexOf('(', m.Index);
            int parenClose = FindBalancedForward(code, parenOpen, '(', ')');
            if (parenOpen < 0 || parenClose < 0) return code;
            int braceOpen = code.IndexOf('{', parenClose);
            if (braceOpen < 0) return code;
            int braceClose = FindBalancedForward(code, braceOpen, '{', '}');
            if (braceClose < 0) return code;

            string decl = code.Substring(m.Index, parenClose - m.Index + 1);
            int nameIdx = decl.IndexOf("OnBattle", StringComparison.Ordinal);
            if (nameIdx < 0) return code;
            // "public override BattlePhaseAction OnBattle(...)" → "private BattlePhaseAction _RawOnBattle(...)"
            string renamedDecl = "private BattlePhaseAction _RawOnBattle" + decl.Substring(nameIdx + "OnBattle".Length);
            string body = code.Substring(braceOpen, braceClose - braceOpen + 1);
            string newBody = ReplaceTwoArgAiAttack(body);
            string wrapper =
                "public override BattlePhaseAction OnBattle(IList<ClientCard> attackers, IList<ClientCard> defenders)\n" +
                "{\n" +
                "    _lastDefenders = defenders;\n" +
                "    try { return _RawOnBattle(attackers, defenders); }\n" +
                "    finally { _lastDefenders = null; }\n" +
                "}\n\n";
            return code.Substring(0, m.Index) + wrapper + renamedDecl
                + code.Substring(parenClose + 1, braceOpen - (parenClose + 1)) + newBody
                + code.Substring(braceClose + 1);
        }

        private static string ReplaceTwoArgAiAttack(string body)
        {
            var sb = new StringBuilder(body.Length + 16);
            int i = 0;
            int n = body.Length;
            while (i < n)
            {
                char ch = body[i];
                // comments / string / char literals copied verbatim
                if (ch == '/' && i + 1 < n && body[i + 1] == '/')
                {
                    int e = SkipLineComment(body, i);
                    sb.Append(body, i, e - i + 1);
                    i = e + 1;
                    continue;
                }
                if (ch == '/' && i + 1 < n && body[i + 1] == '*')
                {
                    int e = SkipBlockComment(body, i);
                    sb.Append(body, i, e - i + 1);
                    i = e + 1;
                    continue;
                }
                if (ch == '"' || (ch == '@' && i + 1 < n && body[i + 1] == '"'))
                {
                    int q = ch == '@' ? i + 1 : i;
                    int e = SkipQuoted(body, q, ch == '@');
                    sb.Append(body, i, e - i + 1);
                    i = e + 1;
                    continue;
                }
                if (ch == '\'')
                {
                    int e = SkipCharLiteral(body, i);
                    sb.Append(body, i, e - i + 1);
                    i = e + 1;
                    continue;
                }
                if (IsIdentStart(ch))
                {
                    int j = i;
                    while (j < n && IsIdentChar(body[j])) j++;
                    string tok = body.Substring(i, j - i);
                    if (tok == "AI" && j + 7 < n && body[j] == '.'
                        && string.CompareOrdinal(body, j, ".Attack", 0, 7) == 0
                        && body[j + 7] == '(')
                    {
                        int open = j + 7;
                        int close = FindBalancedForward(body, open, '(', ')');
                        if (close > 0)
                        {
                            string inner = body.Substring(open + 1, close - open - 1);
                            if (CountTopLevelArgs(inner) == 2)
                            {
                                sb.Append("_AttackParity");
                                i = j + 7;   // skip "AI.Attack" → "_AttackParity", keep "(...)" intact
                                continue;
                            }
                        }
                    }
                    sb.Append(tok);
                    i = j;
                    continue;
                }
                sb.Append(ch);
                i++;
            }
            return sb.ToString();
        }

        private static bool IsIdentStart(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';

        private static bool IsIdentChar(char c) => IsIdentStart(c) || (c >= '0' && c <= '9');

        private static int SkipLineComment(string s, int i)
        {
            int nl = s.IndexOf('\n', i);
            return nl < 0 ? s.Length - 1 : nl - 1;
        }

        private static int SkipBlockComment(string s, int i)
        {
            int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
            return end < 0 ? s.Length - 1 : end + 1;
        }

        private static int SkipQuoted(string s, int quoteIdx, bool verbatim)
        {
            for (int i = quoteIdx + 1; i < s.Length; i++)
            {
                if (verbatim)
                {
                    if (s[i] == '"')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '"') { i++; continue; }
                        return i;
                    }
                }
                else
                {
                    if (s[i] == '\\') { i++; continue; }
                    if (s[i] == '"') return i;
                }
            }
            return s.Length - 1;
        }

        private static int SkipCharLiteral(string s, int quoteIdx)
        {
            for (int i = quoteIdx + 1; i < s.Length; i++)
            {
                if (s[i] == '\\') { i++; continue; }
                if (s[i] == '\'') return i;
            }
            return s.Length - 1;
        }

        private static int FindBalancedForward(string s, int openIdx, char open, char close)
        {
            if (openIdx < 0 || openIdx >= s.Length) return -1;
            int depth = 0;
            int n = s.Length;
            for (int i = openIdx; i < n; i++)
            {
                char ch = s[i];
                if (ch == '/' && i + 1 < n && s[i + 1] == '/') { i = SkipLineComment(s, i); continue; }
                if (ch == '/' && i + 1 < n && s[i + 1] == '*') { i = SkipBlockComment(s, i); continue; }
                if (ch == '"' || (ch == '@' && i + 1 < n && s[i + 1] == '"'))
                {
                    int q = ch == '@' ? i + 1 : i;
                    i = SkipQuoted(s, q, ch == '@');
                    continue;
                }
                if (ch == '\'') { i = SkipCharLiteral(s, i); continue; }
                if (ch == open) depth++;
                else if (ch == close)
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        /// <summary>괄호/중괄호/대괄호 깊이 0 의 쉼표로 나눈 인자 수(빈 문자열은 0). 문자열/주석 무시.</summary>
        private static int CountTopLevelArgs(string inner)
        {
            if (string.IsNullOrWhiteSpace(inner)) return 0;
            int depth = 0;
            int commas = 0;
            int n = inner.Length;
            for (int i = 0; i < n; i++)
            {
                char ch = inner[i];
                if (ch == '/' && i + 1 < n && inner[i + 1] == '/') { i = SkipLineComment(inner, i); continue; }
                if (ch == '/' && i + 1 < n && inner[i + 1] == '*') { i = SkipBlockComment(inner, i); continue; }
                if (ch == '"' || (ch == '@' && i + 1 < n && inner[i + 1] == '"'))
                {
                    int q = ch == '@' ? i + 1 : i;
                    i = SkipQuoted(inner, q, ch == '@');
                    continue;
                }
                if (ch == '\'') { i = SkipCharLiteral(inner, i); continue; }
                if (ch == '(' || ch == '[' || ch == '{') depth++;
                else if (ch == ')' || ch == ']' || ch == '}') depth--;
                else if (ch == ',' && depth == 0) commas++;
            }
            return commas + 1;
        }
    }
}
