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
        private sealed class Sig
        {
            public string ReturnType = "IList<ClientCard>";
            public string Name = "";
            public string Params = "";
            public string MaxExpr = "max";
            public string MinExpr = "min";

            /// <summary>B-25: hint 인자 이름 (없으면 빈 문자열 → whenHint 규칙은 항상 불일치)</summary>
            public string HintExpr = "";

            public string BaseArgs = "cards";
        }

        private static readonly Dictionary<string, Sig> CallbackSig = new Dictionary<string, Sig>
        {
            ["SelectCard"] = new Sig { Name = "OnSelectCard", Params = "IList<ClientCard> cards, int min, int max, long hint, bool cancelable", BaseArgs = "cards, min, max, hint, cancelable", HintExpr = "hint" },
            // P1-4: SelectUnselect(MSG_SELECT_UNSELECT_CARD) — WindBot 41.0.2 은 OnSelectCard(min=0/1, max=1, hint, cancelable)로
            //   라우팅한다(ExecutorBase 에 OnSelectUnselectCard 가상 메서드 없음). EffectiveCallback 이 SelectCard 로 합친다.
            ["SelectUnselect"] = new Sig { Name = "OnSelectCard", Params = "IList<ClientCard> cards, int min, int max, long hint, bool cancelable", BaseArgs = "cards, min, max, hint, cancelable", HintExpr = "hint" },
            ["SelectSum"] = new Sig { Name = "OnSelectSum", Params = "IList<ClientCard> cards, int sum, int min, int max, long hint, bool mode", BaseArgs = "cards, sum, min, max, hint, mode", HintExpr = "hint" },
            ["RitualTribute"] = new Sig { Name = "OnSelectRitualTribute", Params = "IList<ClientCard> cards, int sum, int min, int max", BaseArgs = "cards, sum, min, max" },
            ["FusionMaterial"] = new Sig { Name = "OnSelectFusionMaterial", Params = "IList<ClientCard> cards, int min, int max", BaseArgs = "cards, min, max" },
            ["SynchroMaterial"] = new Sig { Name = "OnSelectSynchroMaterial", Params = "IList<ClientCard> cards, int sum, int min, int max", BaseArgs = "cards, sum, min, max" },
            ["XyzMaterial"] = new Sig { Name = "OnSelectXyzMaterial", Params = "IList<ClientCard> cards, int min, int max", BaseArgs = "cards, min, max" },
            ["LinkMaterial"] = new Sig { Name = "OnSelectLinkMaterial", Params = "IList<ClientCard> cards, int min, int max", BaseArgs = "cards, min, max" },
            ["PendulumSummon"] = new Sig { Name = "OnSelectPendulumSummon", Params = "IList<ClientCard> cards, int max", MinExpr = "", BaseArgs = "cards, max" },
            ["CardSorting"] = new Sig { Name = "OnCardSorting", Params = "IList<ClientCard> cards", MaxExpr = "cards.Count", MinExpr = "", BaseArgs = "cards" },
        };

        /// <summary>
        /// R10 Phase 2: iceygo(WindBot.exe v6) 가상 메서드 시그니처 — Phase 0 실측 기준 8종.
        /// legacy 와 다른 6종(SelectCard/SelectSum/RitualTribute/YesNo/Option/Place) + 미사용 2종(SynchroMaterial/PendulumSummon).
        /// OnSelectSum: legacy bool mode == "True for exact equal" / iceygo bool exactEqual = (packet.ReadByte() == 0) → 극성 동일.
        /// </summary>
        private static readonly Dictionary<string, Sig> IceygoCallbackSig = new Dictionary<string, Sig>
        {
            ["SelectCard"] = new Sig { Name = "OnSelectCard", Params = "IList<ClientCard> cards, int min, int max, int hint, bool cancelable", BaseArgs = "cards, min, max, hint, cancelable", HintExpr = "hint" },
            ["SelectUnselect"] = new Sig { Name = "OnSelectCard", Params = "IList<ClientCard> cards, int min, int max, int hint, bool cancelable", BaseArgs = "cards, min, max, hint, cancelable", HintExpr = "hint" },
            ["SelectSum"] = new Sig { Name = "OnSelectSum", Params = "IList<ClientCard> cards, IList<ClientCard> mandatoryCards, int sum, int min, int max, int hint, bool exactEqual", BaseArgs = "cards, mandatoryCards, sum, min, max, hint, exactEqual", HintExpr = "hint" },
            ["RitualTribute"] = new Sig { Name = "OnSelectRitualTribute", Params = "IList<ClientCard> cards, IList<ClientCard> mandatoryCards, int sum, int min, int max, bool exactEqual", BaseArgs = "cards, mandatoryCards, sum, min, max, exactEqual" },
            ["FusionMaterial"] = new Sig { Name = "OnSelectFusionMaterial", Params = "IList<ClientCard> cards, int min, int max", BaseArgs = "cards, min, max" },
            ["SynchroMaterial"] = new Sig { Name = "OnSelectSynchroMaterial", Params = "IList<ClientCard> cards, IList<ClientCard> mandatoryCards, int sum, int min, int max", BaseArgs = "cards, mandatoryCards, sum, min, max" },
            ["XyzMaterial"] = new Sig { Name = "OnSelectXyzMaterial", Params = "IList<ClientCard> cards, int min, int max", BaseArgs = "cards, min, max" },
            ["LinkMaterial"] = new Sig { Name = "OnSelectLinkMaterial", Params = "IList<ClientCard> cards, int min, int max", BaseArgs = "cards, min, max" },
            ["PendulumSummon"] = new Sig { Name = "OnSelectPendulumSummon", Params = "IList<ClientCard> cards, int min, int max", MinExpr = "min", BaseArgs = "cards, min, max" },
            ["CardSorting"] = new Sig { Name = "OnCardSorting", Params = "IList<ClientCard> cards", MaxExpr = "cards.Count", MinExpr = "", BaseArgs = "cards" },
        };
    }
}
