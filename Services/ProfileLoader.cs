using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// 2026-12-22 (P1-2): 규칙 프로필 JSON 을 읽는 **단일 진입점**.
    /// <para>UI(<c>TryLoadProfile</c>/<c>LoadProfileFile</c>/<c>OnImportOtherJson</c>)와
    /// CLI(<c>--build</c>/<c>--check</c> 등)가 모두 이 로더를 거치게 해서
    /// 분석 덤프(decks-json)를 규칙으로 오인하거나 빈 프로필로 빌드하는 사고를 막는다.</para>
    /// <para>순서: 파일 읽기 → <see cref="ProfileJsonGuard.IsEditorProfile"/> 형식 검사 →
    /// 역직렬화 → <see cref="RuleMigration.Normalize"/> 마이그레이션 → 기본 유효성 검사.</para>
    /// </summary>
    public static class ProfileLoader
    {
        /// <summary>
        /// 파일에서 AiProfile 을 읽는다. 성공하면 true 와 정규화된 프로필, 실패하면 false 와 이유를 돌려준다.
        /// </summary>
        public static bool Read(string path, out AiProfile? profile, out string error)
        {
            profile = null;
            error = "";
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "규칙 파일 경로가 비어 있습니다";
                return false;
            }
            if (!File.Exists(path))
            {
                error = "규칙 파일이 없습니다: " + path;
                return false;
            }

            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                error = "규칙 파일을 읽지 못했습니다: " + ex.Message;
                return false;
            }

            return ReadText(text, out profile, out error);
        }

        /// <summary>
        /// 문자열에서 AiProfile 을 읽는다(파일 선택/임포트 UI 용).
        /// </summary>
        public static bool ReadText(string? text, out AiProfile? profile, out string error)
        {
            profile = null;
            error = "";

            if (!ProfileJsonGuard.IsEditorProfile(text, out error))
                return false;

            AiProfile? p;
            try
            {
                p = JsonSerializer.Deserialize<AiProfile>(text!, WindBotProject.JsonOpts);
            }
            catch (JsonException ex)
            {
                error = "규칙 JSON 형식이 올바르지 않습니다: " + ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = "규칙 JSON 해석 실패: " + ex.Message;
                return false;
            }

            if (p == null)
            {
                error = "규칙 JSON 형식이 아닙니다";
                return false;
            }

            NormalizeCollections(p);
            try
            {
                RuleMigration.Normalize(p);
            }
            catch (Exception ex)
            {
                error = "규칙 프로필 정규화 실패: " + ex.Message;
                return false;
            }
            NormalizeCollections(p);

            if (string.IsNullOrWhiteSpace(p.Engine))
            {
                error = "엔진 이름(engine)이 비어 있습니다";
                return false;
            }
            p.Engine = p.Engine.Trim();

            profile = p;
            return true;
        }

        /// <summary>
        /// 역직렬화 결과에 null 컬렉션/항목이 섞여도 이후 코드젠·UI 가 안전하게 돌도록 최소 보정한다.
        /// </summary>
        private static void NormalizeCollections(AiProfile p)
        {
            p.Actions ??= new List<ActionRule>();
            p.Choices ??= new List<ChoiceRule>();
            p.Forbids ??= new List<ForbidRule>();
            p.Triggers ??= new List<FinishTrigger>();
            p.OppTriggers ??= new List<OppTrigger>();
            p.RawUsings ??= new List<string>();
            p.FreePlaySetSpellExclude ??= new List<int>();
            p.FreePlayTributeGuardExcept ??= new List<int>();
            p.EffectImmuneCards ??= new List<int>();
            p.NegateCardIds ??= new List<int>();
            p.DestroyCardIds ??= new List<int>();
            p.DestructibleImmuneCards ??= new List<int>();
            p.NoopBlockCards ??= new List<int>();
            p.ReposKeepDefenseCards ??= new List<int>();
            p.ReposLethalOnlyCards ??= new List<int>();

            p.Actions.RemoveAll(a => a is null);
            p.Choices.RemoveAll(c => c is null);
            p.Forbids.RemoveAll(f => f is null);
            p.Triggers.RemoveAll(t => t is null);
            p.OppTriggers.RemoveAll(t => t is null);

            foreach (var a in p.Actions) { a.Conditions ??= new List<Condition>(); }
            foreach (var c in p.Choices)
            {
                c.Conditions ??= new List<Condition>();
                c.ExcludeCards ??= new List<int>();
            }
            foreach (var f in p.Forbids) { f.Conditions ??= new List<Condition>(); }
        }
    }
}
