using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace WindBotAIEditor.Models
{
    /// <summary>코드 + 이름 목록 항목 (종족/테마 검색 상자 공용)</summary>
    public interface ICodeOption
    {
        int Code { get; }
        string Name { get; }
    }

    public abstract class ObservableModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void Raise([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    /// <summary>AI 행동 규칙 한 줄 = AddExecutor(...) 한 번.</summary>
    public class ActionRule : ObservableModel
    {
        private int _card;

        /// <summary>우선순위 (낮을수록 먼저 평가)</summary>
        public int Priority { get; set; } = 100;
        /// <summary>2026-11-03: 루트 게이트를 무시하고 **다른 어떤 실행기보다 먼저** 등록한다(예: 어둠으로 서치).</summary>
        public bool AlwaysFirst { get; set; }

        /// <summary>ExecutorType 이름 (Summon, SpSummon, Activate ...) — 저장값은 영문 그대로</summary>
        public string Type { get; set; } = "Activate";

        /// <summary>2026-11-01: 콤보 바인딩용 한글 라벨 (저장값 Type 은 영문 유지)</summary>
        [JsonIgnore]
        public ExecutorTypeOption TypeName
        {
            get => ExecutorTypeOption.Find(Type);
            set { if (value != null) Type = value.Id; }
        }

        /// <summary>0 이면 카드 무관 (전체 상황 규칙)</summary>
        public int Card
        {
            get => _card;
            set
            {
                if (Set(ref _card, value)) Raise(nameof(CardName));
            }
        }

        public string Note { get; set; } = "";

        /// <summary>P1-9: 안정 규칙 식별자. 비어 있으면 코드젠이 내용 기반 안정 ID 를 자동 생성한다.</summary>
        public string RuleId { get; set; } = "";

        /// <summary>
        /// P1-6: 1턴 1회(OPT) 추적 키. 비어 있으면 추적하지 않는다.
        /// 값이 있으면 같은 턴에 이 키가 이미 사용된 경우 실행하지 않고, 매칭 시 사용으로 기록한다.
        /// </summary>
        public string OncePerTurnKey { get; set; } = "";

        public List<Condition> Conditions { get; set; } = new List<Condition>();

        /// <summary>소환 존: any(자동) | main(메인 몬스터 존) | extra(엑스트라 몬스터 존)</summary>
        public string SummonZone { get; set; } = "any";

        /// <summary>소환 시 표시형식: any(자동) | attack(공격) | defense(수비)</summary>
        public string SummonPosition { get; set; } = "any";

        /// <summary>B-45: 효과번호(ActivateDescription) 필터 — -1 = 무관. Activate 행에서만 사용</summary>
        public long EffectDesc { get; set; } = -1;

        /// <summary>
        /// 2026-11-02: 발동 시 **선언할 속성**(쉼표 구분, 예 `"Dark,Wind"`).
        /// `Activate` 행에서만 사용하며, 생성 코드가 `AI.SelectAttributes(new CardAttribute[]{...})` 로 큐잉한다.
        /// (파워 오브 더 듀얼리스트처럼 "속성을 선언"하는 카드용 — 선언 속성의 몬스터 효과를 그 턴 발동하지 않으면
        ///  엔드 페이즈에 내 카드가 전부 묻히므로, 이 덱에서 **실제로 발동 가능한 속성**만 적는다)
        /// </summary>
        public string Attributes { get; set; } = "";

        /// <summary>
        /// 2026-11-02: 발동 시 **옵션 인덱스**(0부터, -1 = 무관) — `AI.SelectOption(n)` 으로 큐잉.
        /// `SelectEffect` 로 옵션을 고르는 카드(파워 오브 더 듀얼리스트 등)에서 **속성 개수와 옵션을 한 세트로 고정**할 때 쓴다.
        /// </summary>
        public int OptionIndex { get; set; } = -1;

        /// <summary>
        /// 2026-11-02: **포팅 원본 handler 본문**(C#). 값이 있으면 생성 코드가
        /// `AddExecutor(type, card, () =&gt; { if (!(조건)) return false; &lt;본문&gt; })` 로 방출한다.
        /// 조건은 UI에서 편집하고, 본문은 원본 동작을 그대로 보존한다(포팅 스캐폴드 전용).
        /// </summary>
        public string RawBody { get; set; } = "";

        /// <summary>그리드 편집용 문자열 (−1/빈칸 = 무관)</summary>
        [JsonIgnore]
        public string EffectDescText
        {
            get => EffectDesc < 0 ? "" : EffectDesc.ToString();
            set
            {
                var t = (value ?? "").Trim();
                EffectDesc = (t.Length > 0 && long.TryParse(t, out var v)) ? v : -1;
                Raise(nameof(EffectDescValue));
                Raise(nameof(EffectDescText));
            }
        }

        /// <summary>
        /// 2026-11-01: 그리드 콤보(SelectedValue) 바인딩용 — **−1 = 무관(모든 효과)**.
        /// 편집형 콤보 대신 **일반 콤보**를 쓰면 칸 아무 곳이나 눌러도 목록이 열린다(클릭 안 먹는 문제 해결).
        /// </summary>
        [JsonIgnore]
        public long EffectDescValue
        {
            get { return EffectDesc; }
            set
            {
                if (EffectDesc == value) return;
                EffectDesc = value;
                Raise(nameof(EffectDescText));
                Raise(nameof(EffectDescValue));
            }
        }

        [JsonIgnore]
        public PositionOption SummonPositionName
        {
            get => PositionOption.Find(SummonPosition);
            set { if (value != null) SummonPosition = value.Id; }
        }

        [JsonIgnore]
        public SummonZoneOption SummonZoneName
        {
            get => SummonZoneOption.Find(SummonZone);
            set { if (value != null) SummonZone = value.Id; }
        }

        [JsonIgnore]
        public string Display => Card > 0 ? $"{Type} / {Card}" : Type;

        /// <summary>카드명 표시용 (DB 연동)</summary>
        [JsonIgnore]
        public string CardName => Card > 0 ? Services.CardDatabase.Instance.NameOf(Card) : "(전체)";
    }

    /// <summary>조건 한 줄.</summary>
    public class Condition : ObservableModel
    {
        private int _card;
        private string _kind = "enemyMonsterCount";
        private string _side = "enemy";

        /// <summary>ConditionKind 의 Id</summary>
        public string Kind
        {
            get => _kind;
            set
            {
                if (Set(ref _kind, value))
                {
                    Raise(nameof(SideEditable));
                    Raise(nameof(ThemeEditable));
                    Raise(nameof(KindName));
                }
            }
        }

        /// <summary>대상(누가)을 직접 고를 수 있는지 (이벤트 조건은 kind 에 포함)</summary>
        [JsonIgnore]
        public bool SideEditable => string.IsNullOrEmpty(ConditionKind.Find(_kind).FixedSide);

        /// <summary>테마 선택이 의미 있는 조건인지</summary>
        [JsonIgnore]
        public bool ThemeEditable => ConditionKind.Find(_kind).NeedsTheme;

        public string Op { get; set; } = ">=";
        public int Value { get; set; }

        /// <summary>
        /// B-20: 장수(개수) — <c>fieldLevelCount</c> 에서 "N레벨 몬스터가 M장 이상" 의 M.
        /// 구형 JSON 에는 키가 없으므로 0 으로 읽히고, 0 이면 1장으로 취급한다.
        /// </summary>
        public int Count { get; set; }

        public int Card
        {
            get => _card;
            set
            {
                if (Set(ref _card, value)) Raise(nameof(CardName));
            }
        }

        /// <summary>"me" 또는 "enemy"</summary>
        public string Side
        {
            get => _side;
            set => Set(ref _side, value);
        }

        /// <summary>앞 조건과의 연결: "and" | "or" (첫 조건은 무시)</summary>
        public string Join { get; set; } = "and";

        /// <summary>
        /// 2026-11-01: 화면 표시용 — **첫 조건은 연결값이 무시**되므로 콤보 대신 `—` 로 보여준다.
        /// (그리드 갱신 때 RefreshGroupBadges 가 인덱스 0 에 대해 false 로 설정)
        /// </summary>
        [JsonIgnore]
        public bool JoinEnabled { get; set; } = true;

        /// <summary>
        /// 2026-11-01: **조건 그룹(괄호)** — 같은 번호끼리 먼저 묶이고, 그룹 사이는
        /// **그룹의 첫 조건**의 <see cref="Join"/> 으로 연결된다. 0 = 기본 그룹.
        /// 예: `A(그룹0)` · `B(그룹1,and)` · `C(그룹1,or)` → `A &amp;&amp; (B || C)`.
        /// (기존 JSON 은 키가 없어 0 → 지금까지와 완전히 동일한 식이 나온다)
        /// </summary>
        public int Group
        {
            get => _group;
            set
            {
                if (Set(ref _group, value))
                {
                    Raise(nameof(GroupBadge));   // 배지((1 / 1) …) 즉시 갱신
                }
            }
        }
        private int _group;

        /// <summary>
        /// 2026-11-01: 화면 표시용 배지 문자열 — 같은 **연속된** 그룹의 첫 행에 `(`, 마지막 행에 `)` 를 붙인다.
        /// (그룹은 "연속된 같은 번호" 단위다. 중간에 다른 번호가 끼면 별개 그룹)
        /// </summary>
        [JsonIgnore]
        public string GroupBadge { get; set; } = "";

        /// <summary>B-14: 조건 부정 — 식 전체를 !(...) 로 감싼다</summary>
        public bool Not { get; set; }

        /// <summary>
        /// P1-6: OPT 추적 키 — <c>myEffectActivatedThisTurn</c> 조건에서 사용한다.
        /// 비어 있고 Card 가 있으면 카드 ID 기준으로, 둘 다 없으면 항상 false 로 판정한다.
        /// </summary>
        public string OncePerTurnKey { get; set; } = "";

        /// <summary>B-14: 테마 조건에서 몬스터만 (Data.Type &amp; 0x1)</summary>
        public bool MonsterOnly { get; set; }

        /// <summary>종족 조건(fieldHasRace)에서 사용할 종족 비트값 (0 = 전체/종족 무관)</summary>
        public int RaceId { get; set; } = 0;

        /// <summary>테마 조건에서 사용할 setcode (0 = 전체/테마 무관)</summary>
        public int ThemeCode { get; set; }

        /// <summary>
        /// B-32: 테마 조건에서 **제외**할 카드 ID 목록 (예: 테마 몬스터지만 콤보 대상이 아닌 카드).
        /// `handHasTheme` / `gyHasTheme` / `fieldHasTheme` 에서만 쓰인다.
        /// </summary>
        public List<int> ExcludeCards { get; set; } = new List<int>();

        private int _excludeCardAdd;

        /// <summary>B-32: 제외 카드 입력 (카드를 고르면 목록에 추가)</summary>
        [JsonIgnore]
        public int ExcludeCardAdd
        {
            get => _excludeCardAdd;
            set
            {
                if (!Set(ref _excludeCardAdd, value)) return;
                if (value <= 0) return;
                ExcludeCards ??= new List<int>();
                if (!ExcludeCards.Contains(value)) ExcludeCards.Add(value);
                Raise(nameof(ExcludeCardText));
            }
        }

        /// <summary>B-32: 제외 카드 목록이 바뀌면 표시 문자열을 갱신</summary>
        public void NotifyExcludeCards()
        {
            Raise(nameof(ExcludeCardText));
            Raise(nameof(ExcludeCardAdd));
        }

        /// <summary>B-32: 제외 카드 목록 표시</summary>
        [JsonIgnore]
        public string ExcludeCardText
        {
            get
            {
                if (ExcludeCards == null || ExcludeCards.Count == 0) return "";
                var sb = new System.Text.StringBuilder();
                foreach (var id in ExcludeCards)
                {
                    if (sb.Length > 0) sb.Append(", ");
                    var n = Services.CardDatabase.Instance.NameOf(id);
                    sb.Append(string.IsNullOrEmpty(n) ? id.ToString() : id.ToString() + " " + n);
                }
                return sb.ToString();
            }
        }

        /// <summary>DataGrid ComboBox 바인딩용 (ThemeCode 와 동기화)</summary>
        [JsonIgnore]
        public ThemeOption ThemeName
        {
            get => Services.ThemeCatalog.Instance.Find(ThemeCode);
            set { if (value != null) ThemeCode = value.Code; }
        }

        /// <summary>DataGrid ComboBox 바인딩용 (RaceId 와 동기화)</summary>
        [JsonIgnore]
        public RaceOption RaceName
        {
            get => RaceOption.Find(RaceId);
            set { if (value != null) RaceId = value.Id; }
        }

        /// <summary>DataGrid ComboBox 바인딩용 (Kind 와 동기화)</summary>
        [JsonIgnore]
        public ConditionKind KindName
        {
            get => ConditionKind.Find(Kind);
            set
            {
                if (value == null) return;
                Kind = value.Id;
                if (!string.IsNullOrEmpty(value.FixedSide)) Side = value.FixedSide;
            }
        }

        [JsonIgnore]
        public string CardName => Card > 0 ? Services.CardDatabase.Instance.NameOf(Card) : "";
    }

    /// <summary>게임이 선택을 요구할 때의 정책.</summary>
    public class ChoiceRule : ObservableModel
    {
        private int _whenCard;
        private string _pick = "enemyHighestAttack";
        private string _on = "SelectCard";

        /// <summary>우선순위 (낮을수록 먼저 매칭)</summary>
        public int Priority { get; set; } = 100;

        /// <summary>P1-9: 안정 규칙 식별자. 비어 있으면 코드젠이 내용 기반 안정 ID 를 자동 생성한다.</summary>
        public string RuleId { get; set; } = "";

        /// <summary>R16: 선택 규칙 메모(문서화용 — 코드젠/판정에 영향 없음). GUI 무손실 왕복 보존용.</summary>
        public string Note { get; set; } = "";

        /// <summary>
        /// P1-4: 공개/다중 선택 조기 완료 한도. Pick="finish" 일 때
        /// 남은 후보(cards.Count)가 이 값 이하이고 min == 0 이면 빈 목록을 반환해 선택을 끝낸다.
        /// 0 이면 한도 없이 min == 0 조건만 본다.
        /// </summary>
        public int RevealLimit { get; set; }

        /// <summary>
        /// R20 항목 9-3: pick="finish" 최소 공개/선택 장수 (0 = 미사용, 기존 생성 코드 무변화).
        /// 양수이면 OnSelectCard 에 선택 누적 카운터(_unselectPicked)를 방출하고,
        /// finish 조건에 _unselectPicked >= RevealMinPicked 를 추가한다.
        /// </summary>
        public int RevealMinPicked { get; set; }

        /// <summary>
        /// B-77/v16c: SelectCard 선택 장수 상한 (0 = 상한 없음).
        /// 양수이면 생성 OnSelectCard 의 Pick 에 전달하는 max 를
        /// Math.Max(min, Math.Min(max, PickMax)) 로 캡한다(min 미달 방지).
        /// </summary>
        public int PickMax { get; set; } = 0;

        /// <summary>콜백 이름 (SelectCard, SelectSum, RitualTribute, FusionMaterial ...)</summary>
        public string On
        {
            get => _on;
            set
            {
                if (Set(ref _on, value)) Raise(nameof(IsSelectOption));
            }
        }

        /// <summary>PickPolicy Id</summary>
        public string Pick
        {
            get => _pick;
            set
            {
                if (Set(ref _pick, value))
                {
                    Raise(nameof(IsThemeMatch));
                    Raise(nameof(ThemePickText));
                }
            }
        }

        /// <summary>B-14: 정책이 "테마 카드 우선" 인지 (테마 칸 표시 여부)</summary>
        [JsonIgnore]
        public bool IsThemeMatch => _pick == "themeMatch";

        /// <summary>B-14: 선택 콜백이 SelectOption 인지 (옵션 desc 칸 표시 여부)</summary>
        [JsonIgnore]
        public bool IsSelectOption => On == "SelectOption";

        /// <summary>B-14: 테마 카드 우선 정책의 테마 setcode (0 = 전체)</summary>
        public int ThemeCode { get; set; }

        /// <summary>B-14: 테마 카드 우선 정책에서 몬스터만 고르기</summary>
        public bool ThemeMonsterOnly { get; set; }

        /// <summary>B-14: 테마 카드 우선 정책에서 제외할 카드 ID 목록</summary>
        public List<int> ExcludeCards { get; set; } = new List<int>();

        private int _excludeAdd;

        /// <summary>B-14: 제외 카드 입력 상자 (카드를 고르면 ExcludeCards 에 추가)</summary>
        [JsonIgnore]
        public int ExcludeCardAdd
        {
            get => _excludeAdd;
            set
            {
                if (!Set(ref _excludeAdd, value)) return;
                if (value <= 0) return;
                ExcludeCards ??= new List<int>();
                if (!ExcludeCards.Contains(value)) ExcludeCards.Add(value);
                Raise(nameof(ExcludeCardText));
            }
        }

        /// <summary>B-14: 제외 카드 목록 표시</summary>
        [JsonIgnore]
        public string ExcludeCardText
        {
            get
            {
                if (ExcludeCards == null || ExcludeCards.Count == 0) return "(없음)";
                var sb = new System.Text.StringBuilder();
                foreach (var id in ExcludeCards)
                {
                    if (sb.Length > 0) sb.Append(", ");
                    var name = Services.CardDatabase.Instance.NameOf(id);
                    sb.Append(name.Length > 0 ? name : id.ToString());
                }
                return sb.ToString();
            }
        }

        /// <summary>B-14: 제외 카드 목록 비우기 (UI 버튼)</summary>
        public void ClearExcludeCards()
        {
            ExcludeCards?.Clear();
            _excludeAdd = 0;
            Raise(nameof(ExcludeCardAdd));
            Raise(nameof(ExcludeCardText));
        }

        /// <summary>B-14: SelectOption 옵션 desc(문자열 ID). 0 = 무관</summary>
        public long OptionDesc { get; set; }

        private ObservableCollection<Services.EffectDescOption>? _optionChoices;

        /// <summary>
        /// 2026-11-01: `옵션desc` 콤보 후보 — **whenCard 카드**의 cdb `texts.strN`(=`aux.Stringid` 선택지 문자열).
        /// 숫자(105337874022402)를 외우지 않고 `#2 · Return 1 card to the Deck, then draw 1 card` 로 고른다.
        /// </summary>
        [JsonIgnore]
        public ObservableCollection<Services.EffectDescOption> OptionChoices
        {
            get
            {
                if (_optionChoices == null)
                    _optionChoices = new ObservableCollection<Services.EffectDescOption>(
                        Services.EffectDescCatalog.BuildChoices(WhenCard, OptionDesc));
                return _optionChoices;
            }
        }

        /// <summary>카드 지정/카드DB 변경 시 후보를 다시 만든다</summary>
        public void ResetOptionChoices()
        {
            _optionChoices = null;
            Raise(nameof(OptionChoices));
        }

        [JsonIgnore]
        public string ThemePickText => IsThemeMatch
            ? "테마 " + ThemeCode + (ThemeMonsterOnly ? " · 몬스터만" : "") + " · 제외 " + (ExcludeCards?.Count ?? 0)
            : "테마 무관";

        /// <summary>codeMatch 정책에서 사용</summary>
        public int Card { get; set; }

        /// <summary>이 선택 규칙을 적용할 카드(발동한 카드). 0 = 기본 규칙</summary>
        public int WhenCard
        {
            get => _whenCard;
            set
            {
                if (Set(ref _whenCard, value))
                {
                    Raise(nameof(WhenCardName));
                    ResetOptionChoices();   // 2026-11-01: 옵션desc 후보는 카드마다 다르다
                }
            }
        }

        /// <summary>최대 선택 수(max)가 이 값일 때만 적용 (0 = 무관)</summary>
        public int WhenMax { get; set; }

        /// <summary>
        /// B-29: 후보에서 **내성 몬스터**를 제외한다 (WindBot 내장 목록 —
        /// `IsMonsterInvincible` / `IsShouldNotBeTarget` / `IsShouldNotBeMonsterTarget` / `IsShouldNotBeSpellTrapTarget`).
        /// 제외 후 후보가 `min` 미만이면 이 규칙을 건너뛰고 다음 규칙으로 간다(억지 선택 금지).
        /// 예: 금운수-마룡(93125329)의 묘지 효과 대상 — 내성 몹을 골라 효과를 날리지 않게.
        /// </summary>
        public bool SkipResistant { get; set; }

        /// <summary>
        /// 2026-11-01: 내성 몹 제외 **3상태** — "" (미지정, 구형 JSON 호환) / auto (전역 설정 따름) /
        /// on (항상 제외) / off (제외 안 함). 비어 있으면 `SkipResistant` 값을 사용한다.
        /// </summary>
        public string ResistantMode { get; set; } = "";

        /// <summary>실효 모드 — 구형 `skipResistant:true` 를 "on" 으로 승격.</summary>
        [JsonIgnore]
        public string EffectiveResistantMode
        {
            get
            {
                if (ResistantMode == "on" || ResistantMode == "off" || ResistantMode == "auto") return ResistantMode;
                return SkipResistant ? "on" : "auto";
            }
        }

        /// <summary>② 그리드 콤보 바인딩용</summary>
        [JsonIgnore]
        public ResistantModeOption ResistantModeName
        {
            get => ResistantModeOption.Find(EffectiveResistantMode);
            set
            {
                if (value == null) return;
                ResistantMode = value.Id;
                Raise(nameof(EffectiveResistantMode));
                Raise(nameof(FilterSummary));
            }
        }

        private bool _skipDisabled;
        public bool SkipDisabled
        {
            get => _skipDisabled;
            set { if (Set(ref _skipDisabled, value)) Raise(nameof(FilterSummary)); }
        }

        /// <summary>
        /// R11: 목록형 선택에서 무효(IsDisabled) 카드를 **우선** 고른다(제거하지 않음). 기본 false.
        /// onlyEnemy=true(상대 필드 대상)면 반대로 **정상** 개체를 우선한다(무효 우선 = preferNormal).
        /// skipDisabled=true 와 함께 쓰면 이미 무효 카드가 제거되므로 코드젠은 이 옵션을 무시한다.
        /// </summary>
        private bool _preferDisabled;
        public bool PreferDisabled
        {
            get => _preferDisabled;
            set { if (Set(ref _preferDisabled, value)) Raise(nameof(FilterSummary)); }
        }

        private bool _skipFaceDown;
        public bool SkipFaceDown
        {
            get => _skipFaceDown;
            set { if (Set(ref _skipFaceDown, value)) Raise(nameof(FilterSummary)); }
        }

        private bool _onlyFaceUp;
        public bool OnlyFaceUp
        {
            get => _onlyFaceUp;
            set { if (Set(ref _onlyFaceUp, value)) Raise(nameof(FilterSummary)); }
        }

        private bool _skipEffectUsed;
        public bool SkipEffectUsed
        {
            get => _skipEffectUsed;
            set { if (Set(ref _skipEffectUsed, value)) Raise(nameof(FilterSummary)); }
        }

        private bool _onlyEnemy;
        public bool OnlyEnemy
        {
            get => _onlyEnemy;
            set { if (Set(ref _onlyEnemy, value)) Raise(nameof(FilterSummary)); }
        }
        /// <summary>
        /// 2026-11-07: ② 그리드 **필터 열** 요약 — 내성/무효/뒷면/앞면/사용됨/상대 중 켜진 것만 짧게.
        /// (예전에는 6개 열을 각각 체크박스로 두어 표가 창보다 넓어졌다 → 한 열 + 팝업으로 접었다)
        /// </summary>
        [JsonIgnore]
        public string FilterSummary
        {
            get
            {
                var parts = new System.Collections.Generic.List<string>();
                var mode = EffectiveResistantMode;
                if (mode == "on") parts.Add("내성");
                else if (mode == "off") parts.Add("내성무시");
                if (SkipDisabled) parts.Add("무효");
                if (PreferDisabled && !SkipDisabled) parts.Add(OnlyEnemy ? "정상우선" : "무효우선");
                if (SkipFaceDown) parts.Add("뒷면");
                if (OnlyFaceUp) parts.Add("앞면");
                if (SkipEffectUsed) parts.Add("사용됨");
                if (OnlyEnemy) parts.Add("상대");
                return parts.Count == 0 ? "—" : string.Join(" ", parts);
            }
        }

        /// <summary>필터 팝업에서 바꾼 뒤 그리드 요약을 갱신한다.</summary>
        public void NotifyFilters() => Raise(nameof(FilterSummary));

        /// <summary>
        /// B-25: 선택 힌트(<c>hint</c>)가 이 값일 때만 적용 (0 = 무관).
        /// 같은 카드가 같은 콜백을 여러 번 띄울 때 구분한다
        /// (예: 526 = 공개 확인 `HINTMSG_CONFIRM`, 504 = 묘지로 `HINTMSG_TOGRAVE`, 502 = 파괴).
        /// 주의: `MSG_SELECT_UNSELECT_CARD`(공개/다중 선택)는 **항상 max = 1** 로 오므로
        /// 이 값으로만 구분할 수 있다.
        /// </summary>
        public long WhenHint { get; set; }

        /// <summary>B-25: 힌트 선택지 (DataGrid ComboBox 바인딩)</summary>
        [JsonIgnore]
        public HintOption WhenHintName
        {
            get => HintOption.Find(WhenHint);
            set { if (value != null) WhenHint = value.Id; }
        }

        /// <summary>
        /// 적용 조건 (B-6). 비어 있으면 무조건 적용(기존 동작과 동일).
        /// 기존 적용 조건(On/WhenCard/WhenMax)과 **AND** 로 결합하며,
        /// 불충족이면 이 규칙만 건너뛰고 다음 우선순위 규칙을 평가한다.
        /// </summary>
        public List<Condition> Conditions { get; set; } = new List<Condition>();

        [JsonIgnore]
        public string ConditionBadge => Conditions == null || Conditions.Count == 0
            ? "조건 없음"
            : "조건 " + Conditions.Count;

        /// <summary>조건 목록이 바뀌면 배지를 갱신</summary>
        public void NotifyConditions() => Raise(nameof(ConditionBadge));

        /// <summary>SelectYesNo: true/false</summary>
        public bool YesNo { get; set; } = true;

        public int OptionIndex { get; set; }

        /// <summary>DataGrid ComboBox 바인딩용 (Pick 과 동기화)</summary>
        [JsonIgnore]
        public PickPolicy PickName
        {
            get => PickPolicy.All.Find(p => p.Id == Pick) ?? PickPolicy.All[0];
            set { if (value != null) Pick = value.Id; }
        }

        /// <summary>표시형식/존 선택용: attack | defence | first</summary>
        public string Position { get; set; } = "attack";

        /// <summary>존 선택 인덱스 (SelectPlace 에서 first 가 아닐 때)</summary>
        public int PlaceIndex { get; set; } = 0;

        [JsonIgnore]
        public string WhenCardName => WhenCard > 0 ? Services.CardDatabase.Instance.NameOf(WhenCard) : "(기본)";

        /// <summary>DataGrid ComboBox 바인딩용 (On 과 동기화)</summary>
        [JsonIgnore]
        public ChoiceKind OnName
        {
            get => ChoiceKind.All.Find(k => k.Id == On) ?? ChoiceKind.All[0];
            set { if (value != null) On = value.Id; }
        }
    }

    /// <summary>특정 카드가 있으면 "빌드 완성"으로 보고 다음 단계(배틀/턴 종료)로 넘어가는 트리거.</summary>
    public class FinishTrigger : ObservableModel
    {
        private int _card;

        public int Card
        {
            get => _card;
            set { if (Set(ref _card, value)) Raise(nameof(CardName)); }
        }

        /// <summary>myField | hand | graveyard | enemyField</summary>
        public string Zone { get; set; } = "myField";

        /// <summary>완료 시 동작: battle | end | none</summary>
        public string WhenDone { get; set; } = "battle";

        /// <summary>완료 후 다른 행동 규칙을 중단할지</summary>
        public bool StopOthers { get; set; } = true;

        public int Priority { get; set; } = 10;

        /// <summary>트리거 묶음 번호 (같은 번호끼리 AND/OR 결합, 다른 번호는 OR)</summary>
        public int Group { get; set; } = 1;

        /// <summary>같은 그룹 안에서 앞 트리거와의 연결: and | or</summary>
        public string Join { get; set; } = "and";

        public string Note { get; set; } = "";

        [JsonIgnore]
        public string CardName => Card > 0 ? Services.CardDatabase.Instance.NameOf(Card) : "";

        [JsonIgnore]
        public FinishZone ZoneName
        {
            get => FinishZone.Find(Zone);
            set { if (value != null) Zone = value.Id; }
        }

        [JsonIgnore]
        public FinishAction DoneName
        {
            get => FinishAction.Find(WhenDone);
            set { if (value != null) WhenDone = value.Id; }
        }
    }

    /// <summary>상대가 특정 카드를 발동/사용했을 때 내 카드로 대응하는 트리거.</summary>
    public class OppTrigger : ObservableModel
    {
        private int _card;
        private int _responseCard;

        /// <summary>상대가 사용한 카드 ID</summary>
        public int Card
        {
            get => _card;
            set { if (Set(ref _card, value)) Raise(nameof(CardName)); }
        }

        /// <summary>내가 대응해서 발동할 카드 ID (0이면 플래그만 설정)</summary>
        public int ResponseCard
        {
            get => _responseCard;
            set { if (Set(ref _responseCard, value)) Raise(nameof(ResponseCardName)); }
        }

        public int Priority { get; set; } = 100;

        public string Note { get; set; } = "";

        [JsonIgnore]
        public string CardName => Card > 0 ? Services.CardDatabase.Instance.NameOf(Card) : "";

        [JsonIgnore]
        public string ResponseCardName => ResponseCard > 0 ? Services.CardDatabase.Instance.NameOf(ResponseCard) : "(플래그만)";
    }

    public class FinishZone
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<FinishZone> All = new List<FinishZone>
        {
            new FinishZone { Id = "myField",    Label = "내 필드" },
            new FinishZone { Id = "hand",       Label = "내 패" },
            new FinishZone { Id = "graveyard",  Label = "내 묘지" },
            new FinishZone { Id = "enemyField", Label = "상대 필드" },
        };
        public static FinishZone Find(string id) => All.Find(z => z.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    public class FinishAction
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<FinishAction> All = new List<FinishAction>
        {
            new FinishAction { Id = "battle", Label = "배틀 페이즈로" },
            new FinishAction { Id = "end",    Label = "턴 종료" },
            new FinishAction { Id = "none",   Label = "아무것도 안 함" },
        };
        public static FinishAction Find(string id) => All.Find(a => a.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>
    /// 전개 루트의 한 단계. 대안(순위) 여러 개를 가질 수 있고,
    /// 낮은 순위부터 조건을 검사해 처음 만족하는 대안 하나만 실행한다.
    /// </summary>
    public class RouteStep : ObservableModel
    {
        private int _order;
        private int _card;

        /// <summary>실행 순서 (0부터)</summary>
        public int Order
        {
            get => _order;
            set { if (Set(ref _order, value)) Raise(nameof(Title)); }
        }

        public string Note { get; set; } = "";

        /// <summary>이 단계의 대안(순위). 앞에서부터(순위 낮은 것부터) 조건을 검사한다.</summary>
        public ObservableCollection<RouteOption> Options { get; set; } = new ObservableCollection<RouteOption>();

        /// <summary>하위 호환용: 예전 JSON 의 단일 카드. 읽을 때 Options[0] 으로 옮긴다.</summary>
        public int Card
        {
            get => _card;
            set { if (Set(ref _card, value)) Raise(nameof(CardName)); }
        }

        /// <summary>하위 호환용: 예전 JSON 의 단일 행동. 읽을 때 Options[0] 으로 옮긴다.</summary>
        public string Action { get; set; } = "Activate";

        [JsonIgnore]
        public string Title => "단계 " + (_order + 1);

        [JsonIgnore]
        public string CardName => Card > 0 ? Services.CardDatabase.Instance.NameOf(Card) : "";

        [JsonIgnore]
        public string OptionSummary => Options == null || Options.Count == 0 ? "순위 없음" : Options.Count + "순위";
    }

    /// <summary>전개 루트 한 단계의 대안(순위). 조건이 비어 있으면 "무조건 만족".</summary>
    public class RouteOption : ObservableModel
    {
        private int _rank = 1;
        private int _card;
        private bool _editing;

        /// <summary>1순위, 2순위 … (낮을수록 먼저 검사)</summary>
        public int Rank
        {
            get => _rank;
            set { if (Set(ref _rank, value)) Raise(nameof(RankLabel)); }
        }

        public int Card
        {
            get => _card;
            set { if (Set(ref _card, value)) Raise(nameof(CardName)); }
        }

        /// <summary>ExecutorType 이름 — 저장값은 영문 그대로</summary>
        public string Action { get; set; } = "Summon";

        /// <summary>2026-11-01: 콤보 바인딩용 한글 라벨 (저장값 Action 은 영문 유지)</summary>
        [JsonIgnore]
        public ExecutorTypeOption ActionTypeName
        {
            get => ExecutorTypeOption.Find(Action);
            set { if (value != null) Action = value.Id; }
        }

        /// <summary>이 순위를 실행할 조건. 비어 있으면 무조건 만족.</summary>
        public List<Condition> Conditions { get; set; } = new List<Condition>();

        public string Note { get; set; } = "";

        [JsonIgnore]
        public string CardName => Card > 0 ? Services.CardDatabase.Instance.NameOf(Card) : "";

        [JsonIgnore]
        public string RankLabel => Rank >= 1 && Rank <= 20 ? ((char)(0x2460 + Rank - 1)).ToString() : Rank + "순위";

        /// <summary>지금 조건을 편집 중인 순위인지 (UI 표시용)</summary>
        [JsonIgnore]
        public bool IsEditing
        {
            get => _editing;
            set { if (Set(ref _editing, value)) Raise(nameof(ConditionBadge)); }
        }

        [JsonIgnore]
        public string ConditionBadge
        {
            get
            {
                var n = Conditions?.Count ?? 0;
                var text = n == 0 ? "조건 없음" : "조건 " + n;
                return _editing ? "● " + text : text;
            }
        }

        /// <summary>조건 목록이 바뀌면 배지/개수 표시를 갱신</summary>
        public void NotifyConditions()
        {
            Raise(nameof(ConditionBadge));
        }
    }

    /// <summary>
    /// 전개 루트 한 벌 (B-5). 트랙(선공/후공)마다 여러 벌을 둘 수 있다.
    /// 실행 순서: <see cref="IsDefault"/> 가 아닌 루트를 목록 순서대로 조건 검사 → 처음 만족한 1벌만 실행.
    /// 아무것도 만족하지 못하면 기본 루트, 기본 루트도 없으면 그 턴에는 전개하지 않는다.
    /// </summary>
    public class RouteSet : ObservableModel
    {
        private string _name = "";
        private bool _isDefault;

        /// <summary>루트 이름 (예: "A콤보")</summary>
        public string Name
        {
            get => _name;
            set { if (Set(ref _name, value)) Raise(nameof(DisplayName)); }
        }

        /// <summary>이 트랙의 기본 루트 (트랙당 1개만 true — 라디오)</summary>
        public bool IsDefault
        {
            get => _isDefault;
            set { if (Set(ref _isDefault, value)) Raise(nameof(DefaultBadge)); }
        }

        /// <summary>진입 조건 — 비어 있으면 "항상 만족"</summary>
        public List<Condition> Conditions { get; set; } = new List<Condition>();

        /// <summary>단계 목록 (B-1/B-2 카드형 스텝)</summary>
        public ObservableCollection<RouteStep> Steps { get; set; } = new ObservableCollection<RouteStep>();

        [JsonIgnore]
        public string DefaultBadge => _isDefault ? "★ 기본" : "";

        [JsonIgnore]
        public string DisplayName => string.IsNullOrWhiteSpace(_name) ? "(이름 없음)" : _name;

        [JsonIgnore]
        public string ConditionBadge => Conditions == null || Conditions.Count == 0
            ? "조건 없음"
            : "조건 " + Conditions.Count;

        [JsonIgnore]
        public string StepBadge => (Steps == null ? 0 : Steps.Count) + "단계";

        /// <summary>조건 목록이 바뀌면 배지를 갱신</summary>
        public void NotifyConditions() => Raise(nameof(ConditionBadge));

        /// <summary>단계 목록이 바뀌면 배지를 갱신</summary>
        public void NotifySteps() => Raise(nameof(StepBadge));
    }

    /// <summary>한 엔진(덱)의 전체 AI 프로필 — 파일로 저장/복원.</summary>
    public class AiProfile
    {
        /// <summary>P2-5: 현재 규칙 스키마 버전 단일 소스 (모델·코드젠 헤더·문서가 같은 값을 쓴다).</summary>
        public const int CurrentSchemaVersion = 13;

        public string Engine { get; set; } = "MyDeck";
        public string Description { get; set; } = "";
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        /// <summary>2026-11-02: 포팅 스캐폴드 원본 경로(참고용)</summary>
        public string ScaffoldSource { get; set; } = "";

        /// <summary>R16: 외부 스크립트 산출물이 남긴 선택적 deck 힌트 — 편집기에서는 미사용, 무손실 왕복 보존용(없으면 기록 안 함).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Deck { get; set; }

        /// <summary>2026-11-02: 원본 실행기의 추가 using (예: System.Linq)</summary>
        public List<string> RawUsings { get; set; } = new List<string>();

        /// <summary>
        /// 2026-11-02: 클래스 본문에 **그대로** 넣을 멤버 텍스트 — `CardId` 상수 클래스, 상태 필드, 헬퍼 메서드, override 등.
        /// 포팅 스캐폴드에서 원본 실행기의 나머지 부분을 보존한다(RawBody 가 참조하는 심볼들).
        /// </summary>
        public string RawMembers { get; set; } = "";

        /// <summary>
        /// 2026-11-02 (B-70): **신버전 호환 베이스** 사용 여부.
        /// <para>true 면 생성 클래스가 `WindBot.Compat.CompatDefaultExecutor` 를 상속하고
        /// `WindBotCompat.dll` 을 참조한다(신버전 IceYGO 실행기를 구버전 WindBot 에서 돌리기 위한 계층).</para>
        /// <para>이 모드에서는 `OnSelectCard`/`OnSelectOption`/`OnSelectYesNo`/`OnSelectPlace`/`OnSelectPosition`
        /// 콜백을 **생성기가 만들지 않는다** — 원본 본문(`rawMembers`)이 `...New` 이름으로 제공한다.</para>
        /// </summary>
        public bool CompatBase { get; set; }
        public List<ActionRule> Actions { get; set; } = new List<ActionRule>();
        public List<ChoiceRule> Choices { get; set; } = new List<ChoiceRule>();
        public List<ForbidRule> Forbids { get; set; } = new List<ForbidRule>();
        public List<FinishTrigger> Triggers { get; set; } = new List<FinishTrigger>();
        public List<OppTrigger> OppTriggers { get; set; } = new List<OppTrigger>();

        /// <summary>전개 루트 — 선공 N벌 (B-5)</summary>
        public ObservableCollection<RouteSet> Routes { get; set; } = new ObservableCollection<RouteSet>();

        /// <summary>전개 루트 — 후공 N벌. 비어 있으면 선공 트랙을 그대로 사용한다.</summary>
        public ObservableCollection<RouteSet> RoutesSecond { get; set; } = new ObservableCollection<RouteSet>();

        /// <summary>
        /// B-73 (2026-11-02): 루트 순서 강제. 켜면 ① 행동이 **선택된 루트의 해당 단계 전에는** 나가지 못한다
        /// (루트가 '권장 순서'가 아니라 실제 시퀀서가 된다). 루트가 없으면 아무 영향도 없다.
        /// </summary>
        public bool RouteAuthoritative { get; set; } = true;

        /// <summary>
        /// 2026-11-02 (⑤ 루트 목표 보호): 루트가 선택돼 있으면
        /// ① 루트 **잔여 단계의 카드**를 릴리스·버리기·소재(융합/싱크로/엑시즈/링크/디태치)에서 제외하고,
        /// ② 진행 중인 단계가 살아 있으면 **루트 밖 ① 행동을 뒤로 미루며**,
        /// ③ 남은 단계에 쓸 수 있는 카드가 하나도 없으면 **다른 루트로 재선택**한다.
        /// </summary>
        public bool RouteGuard { get; set; } = true;

        /// <summary>
        /// 하위 호환 전용 — 예전 단일 루트(선공). 읽을 때 <see cref="Routes"/> 1벌로 이관하고 비운다.
        /// 새 스키마로 저장할 때는 쓰지 않는다(빈 값이면 JSON 에도 나오지 않는다).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<RouteStep>? Route { get; set; }

        /// <summary>하위 호환 전용 — 예전 단일 루트(후공). <see cref="RoutesSecond"/> 로 이관 후 비운다.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<RouteStep>? RouteSecond { get; set; }

        /// <summary>규칙이 없는 행동 유형은 기본(자유) 플레이 규칙을 자동 추가</summary>
        public bool FreePlay { get; set; } = true;

        /// <summary>발동 시 카드/효과번호(desc)를 로그로 기록 (효과번호 확인용)</summary>
        public bool DebugEffectLog { get; set; }

        /// <summary>
        /// P1-9: 로그를 기계 판독용 JSONL 한 줄 형식으로 출력한다 (기본 false = 기존 텍스트 로그).
        /// true 이면 DebugEffectLog 를 켜지 않아도 핵심 히트/선택 로그가 생성된다.
        /// </summary>
        public bool DebugLogJsonl { get; set; } = false;

        /// <summary>가위바위보 선택: random | 1 | 2 | 3</summary>
        public string RpsHand { get; set; } = "random";

        /// <summary>가위바위보 승리 시 진영 선택: random | first | second</summary>
        public string TurnChoice { get; set; } = "random";

        /// <summary>이 엔진이 사용할 대사 파일 (Dialogs/&lt;이름&gt;.json). 빈 값이면 기본 대사.</summary>
        public string DialogFile { get; set; } = "";

        /// <summary>체인 중복 판정 기준: code | name | theme</summary>
        public string ChainBasis { get; set; } = "code";

        /// <summary>이 카드가 놓인 세로열을 피해 마법/함정을 배치한다 (0 = 사용 안 함)</summary>
        public int AvoidColumnCard { get; set; }

        /// <summary>
        /// B-12: cdb 카드 이름이 같으면 같은 카드로 취급한다 (대체 일러 / 재록 = 다른 ID).
        /// 예) 금지 59438930 → 생성 코드가 59438931 도 함께 판정. 구형 JSON 에 없으면 true 로 읽힌다.
        /// </summary>
        public bool SameNameAliases { get; set; } = true;

        /// <summary>
        /// B-28: 카드 검색에 **에라타 전**(이름에 `(Pre-Errata)`) 카드를 표시한다. 기본 **false**(숨김).
        /// 에라타 전 카드는 EDOPro 에서 별개 ID 이고 스크립트도 다르므로, 쓰지 않는 사용자는 검색에서 숨기는 게 안전하다.
        /// </summary>
        public bool ShowPreErrata { get; set; }

        /// <summary>
        /// B-36: **이길 수 있는 상대가 없으면 공격하지 않는다** (기본 true).
        /// 모든 상대(공격 표시=공격력, 수비 표시=수비력)를 비교해 이길 수 있는 대상이 하나도 없으면
        /// 배틀 페이즈를 종료한다. 이길 수 있으면 그 대상 중 **가장 위협적인(공격력 높은) 몬스터**를,
        /// 그를 이길 수 있는 **가장 약한 내 몬스터**로 공격한다.
        /// </summary>
        public bool AttackOnlyWinnable { get; set; } = true;

        /// <summary>
        /// N-5: 링크 마커 기반 존 선택 (기본 **OFF**).
        /// 켜면 `OnSelectPlace` 에서 **상대 링크 몬스터가 링크 중인 존을 피하고**, 내 링크 존을 선호한다.
        /// (`ClientCard.GetLinkedZones()` 사용 — 마커→존 계산은 WindBot 이 이미 해줌)
        /// </summary>
        public bool LinkPlaceAware { get; set; } = false;

        /// <summary>
        /// R11: 토큰 <c>3129528</c>(수면의 희생양)의 OnSelectPlace 존 우선순위. 쉼표 구분 0..6 (예: SG "4,0,3,1,2", DTW "0,4,1,3,2").
        /// 빈 문자열(기본)이면 이 기능 OFF → 기존 생성 코드와 완전 동일.
        /// </summary>
        public string TokenPlaceOrder { get; set; } = "";

        /// <summary>
        /// R11: 토큰 3129528 배치 시 링크 몬스터의 <c>GetLinkedZones()</c> 존을 회피한다. 기본 false.
        /// <see cref="TokenPlaceOrder"/> 가 비어 있고 이것만 true 면 기본 순서 "0,4,1,3,2" 를 쓴다.
        /// 회피 가능한 존이 없으면(available &amp; ~linked == 0) available 원본으로 폴백한다.
        /// </summary>
        public bool TokenAvoidLinkedZones { get; set; } = false;

        /// <summary>
        /// B-31: 소환 시 **기본 표시형식** (`attack` | `defense`). 기본 **attack**(공격 표시).
        /// ① 행동/② 선택 규칙에서 명시하지 않은 카드는 이 값을 쓴다 (규칙 값 `any` 도 이 값을 따른다).
        /// </summary>
        public string DefaultSummonPosition { get; set; } = "attack";

        /// <summary>B-31: 콤보 바인딩</summary>
        [JsonIgnore]
        public PositionOption DefaultSummonPositionName
        {
            get => PositionOption.Find(DefaultSummonPosition);
            set { if (value != null) DefaultSummonPosition = value.Id; }
        }

        /// <summary>
        /// B-15: 자유 플레이에 마법/함정 세트(<c>ExecutorType.SpellSet</c>)도 추가한다. 기본 OFF.
        /// 함정·속공은 패에서 발동할 수 없어 세트만 가능하므로, 이 옵션이 없으면 패에서 썩는다.
        /// </summary>
        public bool FreePlaySetSpell { get; set; } = false;

        /// <summary>B-15: 세트할 카드 종류 — all(마법+함정) | trap(함정만) | quick(속공 마법만)</summary>
        public string FreePlaySetSpellKind { get; set; } = "all";

        /// <summary>B-15: 세트하지 않을 카드 ID 목록 (패트랩 등). sameNameAliases 규칙으로 OR 확장된다.</summary>
        public List<int> FreePlaySetSpellExclude { get; set; } = new List<int>();

        /// <summary>
        /// B-16: 릴리스/제물 후보에서 엑스트라 덱 몬스터(융합·싱크로·엑시즈·링크)를 뺀다. 기본 <b>ON</b>.
        /// 키가 없는 구형 JSON 은 이니셜라이저 기본값(ON)으로 읽히고, <see cref="RuleMigration.NormalizeFreePlayProtectExtra"/>
        /// 가 스키마 버전을 11 로 올려 한 번만 보정한다. (소재 사용은 그대로 허용 — 릴리스만 막는다)
        /// </summary>
        public bool FreePlayProtectExtra { get; set; } = true;

        /// <summary>
        /// B-46: **제물 여력 가드(B-18) 예외 카드**. 기본 빈 목록.
        /// `EFFECT_SUMMON_PROC` 로 **무제물 일반소환**이 가능한 카드(예: 레이즈 문의 고풍 캐롤 100458017)는
        /// 제물이 부족해도 소환을 시도해야 하는데, B-18 가드가 막아버린다 → 이 목록의 카드는 가드를 통과시킨다.
        /// `NeedsTributeFodder` 판정만 우회하며, 실제 소환 가능 여부는 엔진(MSG_SELECT_IDLECMD 목록)이 결정한다.
        /// </summary>
        public List<int> FreePlayTributeGuardExcept { get; set; } = new List<int>();

        /// <summary>
        /// 2026-11-01: **전역** 내성 몹 제외 — ② 선택 규칙의 기본값. 기본 <b>ON</b>.
        /// WindBot 실행기 73개 중 **56개(77%)** 가 대상 선택 전에 내성 몹을 걸러낸다(가드 277회).
        /// 규칙별 `resistantMode` 로 `제외 안 함` 을 고르면 이 전역값을 무시한다.
        /// </summary>
        public bool SkipResistantGlobal { get; set; } = true;

        /// <summary>
        /// 2026-11-01: **파괴 선택**(`hint == HintMsg.Destroy`)일 때 "파괴되지 않는 카드"를 후보에서 제외한다 (기본 ON).
        /// 파괴 내성은 대상 내성과 다르다 — `Unaffected by other cards' effects` 같은 카드는 대상은 되지만 죽지 않는다.
        /// 판정 = WindBot 내장 `IsMonsterInvincible()` + 사용자 목록 `DestructibleImmuneCards`(커스텀 카드용).
        /// 전부 파괴 불가면 원본 목록을 쓴다(엔진이 요구한 최소 선택 수 보장).
        /// </summary>
        public bool SkipDestructImmuneOnDestroy { get; set; } = true;

        /// <summary>
        /// 2026-11-02: **효과를 받지 않는 카드** 목록 (`Unaffected by other cards' effects` 등).
        /// 예: 17242023 붉은 눈의 초월흑룡 = "Unaffected by your opponent's activated monster and Spell effects" (뵐러/포영 무효).
        /// 대상 선택에서 제외한다 — 단 **릴리스(hint=Release)는 제외하지 않는다**(제물로는 쓸 수 있으므로).
        /// </summary>
        public List<int> EffectImmuneCards { get; set; } = new List<int>();

        /// <summary>2026-11-02: 효과 면역 카드를 대상에서 제외할지 (전역, 기본 ON · 목록이 비면 생성 코드 0줄)</summary>
        public bool SkipEffectImmuneTargets { get; set; } = true;

        /// <summary>
        /// 2026-11-02: **무효화 카드** 목록 (뵐러 97268402 · 무한포영 10045474 등).
        /// '효과 면역 카드'의 효과에 이 카드들이 체인하면 아무 효과도 없으므로 **발동 자체를 막는다**.
        /// 목록에 없는 카드(노모어벳 등)는 막지 않는다 — 정당한 체인을 살리기 위해.
        /// </summary>
        public List<int> NegateCardIds { get; set; } = new List<int>();

        /// <summary>
        /// 2026-11-02: **Android 안전 검사** — 생성 코드가 안드로이드 트리밍 BCL 에 없는 API 를 쓰면 빌드를 막는다(기본 ON).
        /// Windows/Android **둘 다** 같은 DLL 로 돌아가야 하므로 기본값을 켜 둔다.
        /// </summary>
        public bool AndroidSafeCheck { get; set; } = true;

        /// <summary>2026-11-02: 무효화 카드가 효과 면역 카드의 효과에 체인하는 것을 막을지 (전역, 기본 ON)</summary>
        public bool SkipEffectImmuneNegate { get; set; } = true;

        /// <summary>
        /// 2026-11-02: **파괴 카드** 목록 (유령토끼 59438930/59438931 등 — "그 카드를 파괴한다").
        /// '파괴 내성 카드'의 효과에 체인하면 파괴가 무효이므로 **발동 자체를 막는다**.
        /// </summary>
        public List<int> DestroyCardIds { get; set; } = new List<int>();

        /// <summary>2026-11-02: 파괴 카드가 파괴 내성 카드의 효과에 체인하는 것을 막을지 (전역, 기본 ON)</summary>
        public bool SkipDestructImmuneDestroy { get; set; } = true;

        /// <summary>
        /// 2026-11-01: **카드 효과로 파괴 불가**인 카드 목록(사용자 지정). `enemyDestructibleCount` /
        /// `myDestructibleCount` 계산에서 제외한다. WindBot 내장 목록(`IsMonsterInvincible`)에 없는 카드
        /// (예: 태양신의 수호자-갓 슬라임 101403073 — `EFFECT_INDESTRUCTABLE_EFFECT`)를 보완한다.
        /// </summary>
        public List<int> DestructibleImmuneCards { get; set; } = new List<int>();

        /// <summary>
        /// R15c (2027-01-01): 런타임 "헛발동 자동 학습" 안전벨트 대상 카드 목록 (opt-in).
        /// 여기 등록된 카드는 발동 후 체인 종료 시점에 상대 몬스터 존 상태가 발동 전과 같으면(헛발동)
        /// 그 턴 같은 보드 상태에서의 재발동을 엔진(OnPreActivate)이 자동 차단한다.
        /// 예: 라의 익신룡-불사조 10000090/10000091 ③ (비-HOPT 1000 LP 제거 반복).
        /// 기본 빈 목록 = 벨트 비활성(생성 코드의 학습 훅은 no-op).
        /// </summary>
        public List<int> NoopBlockCards { get; set; } = new List<int>();

        /// <summary>
        /// R19 (2027-01-02): 스마트 수비→공격 전환(SmartMonsterRepos) 코드젠 opt-in. 기본 <b>false</b>.
        /// true 일 때만 SmartMonsterRepos() 헬퍼와 <c>AddExecutor(ExecutorType.Repos, SmartMonsterRepos)</c> 를 방출한다.
        /// false 인 기존 프로필(SG·DTW·LDR 등)은 생성 코드가 1줄도 바뀌지 않는다.
        /// </summary>
        public bool SmartRepos { get; set; } = false;

        /// <summary>R19: 비킬각 전환(빈 필드 직공 / 전투 우위) 시 요구되는 최소 공격력 하한. 기본 1500.</summary>
        public int ReposMinAttack { get; set; } = 1500;

        /// <summary>R19: 절대 수비 유지(Hard Keep Defense) 카드 ID 목록 — 킬각이어도 공격 전환 금지 (예: 촐킨 1686814).</summary>
        public List<int> ReposKeepDefenseCards { get; set; } = new List<int>();

        /// <summary>R19: 킬각 전용 전환(Lethal-Only) 카드 ID 목록 — 확정 킬각에서만 공격 전환 (예: 잭팟 9484285 · 이리스필 64626565).</summary>
        public List<int> ReposLethalOnlyCards { get; set; } = new List<int>();

        /// <summary>R19: true 이면 앞면 공격 표시 ATK == 0 몬스터만 수비로 전환 허용. 기본 false(비0 타점 수동 수비 전환 금지).</summary>
        public bool ReposAllowAtkToDef { get; set; } = false;

    }

    /// <summary>특정 카드의 특정 행동을 금지하는 규칙.</summary>
    public class ForbidRule : ObservableModel
    {
        private int _card;

        public int Card
        {
            get => _card;
            set
            {
                if (Set(ref _card, value)) Raise(nameof(CardName));
            }
        }

        /// <summary>금지할 행동 Id (ForbidAction)</summary>
        public string Action { get; set; } = "Activate";

        public string Note { get; set; } = "";

        /// <summary>P1-9: 안정 규칙 식별자. 비어 있으면 코드젠이 내용 기반 안정 ID 를 자동 생성한다.</summary>
        public string RuleId { get; set; } = "";

        /// <summary>우선순위 (낮을수록 먼저 적용)</summary>
        public int Priority { get; set; } = 100;

        /// <summary>특정 효과 번호 (ActivateDescription). -1 = 카드의 모든 효과</summary>
        public long EffectDesc { get; set; } = -1;

        /// <summary>B-45: 그리드 편집용 문자열 (−1/빈칸 = 모든 효과)</summary>
        [JsonIgnore]
        public string EffectDescText
        {
            get => EffectDesc < 0 ? "" : EffectDesc.ToString();
            set
            {
                var t = (value ?? "").Trim();
                EffectDesc = (t.Length > 0 && long.TryParse(t, out var v)) ? v : -1;
                Raise(nameof(EffectDescValue));
                Raise(nameof(EffectDescText));
            }
        }

        /// <summary>
        /// 2026-11-01: 그리드 콤보(SelectedValue) 바인딩용 — **−1 = 무관(모든 효과)**.
        /// 편집형 콤보 대신 **일반 콤보**를 쓰면 칸 아무 곳이나 눌러도 목록이 열린다(클릭 안 먹는 문제 해결).
        /// </summary>
        [JsonIgnore]
        public long EffectDescValue
        {
            get { return EffectDesc; }
            set
            {
                if (EffectDesc == value) return;
                EffectDesc = value;
                Raise(nameof(EffectDescText));
                Raise(nameof(EffectDescValue));
            }
        }

        /// <summary>체인당 허용 횟수 (ChainLimit 규칙에서 사용)</summary>
        public int ChainLimit { get; set; } = 1;

        /// <summary>예외 조건: 이 조건을 만족하면 금지를 해제한다</summary>
        public List<Condition> Conditions { get; set; } = new List<Condition>();

        /// <summary>조건 해석: allow(조건 충족 시 허용) | deny(조건 충족 시에만 금지)</summary>
        public string ConditionMode { get; set; } = "allow";

        [JsonIgnore]
        public ConditionModeOption ConditionModeName
        {
            get => ConditionModeOption.Find(ConditionMode);
            set { if (value != null) ConditionMode = value.Id; }
        }

        [JsonIgnore]
        public string ExceptionText => Conditions.Count == 0 ? "" : Conditions.Count + "개 조건";

        /// <summary>턴 제한: any | my | opponent</summary>
        public string TurnScope { get; set; } = "any";

        /// <summary>B-26: 테마 일반소환·세트 금지의 테마 setcode (0 = 테마 무관 → 규칙 무시)</summary>
        public int ThemeCode { get; set; }

        /// <summary>B-26: 테마 일반소환·세트 금지에서 예외로 둘 카드 ID 목록 (N장)</summary>
        public List<int> ThemeExceptionCards { get; set; } = new List<int>();

        private int _themeExceptionAdd;

        /// <summary>B-26: 예외 카드 입력 상자 (카드를 고르면 목록에 추가)</summary>
        [JsonIgnore]
        public int ThemeExceptionAdd
        {
            get => _themeExceptionAdd;
            set
            {
                if (!Set(ref _themeExceptionAdd, value)) return;
                if (value <= 0) return;
                ThemeExceptionCards ??= new List<int>();
                if (!ThemeExceptionCards.Contains(value)) ThemeExceptionCards.Add(value);
                Raise(nameof(ThemeExceptionText));
            }
        }

        /// <summary>B-26: 예외 카드 목록 표시</summary>
        [JsonIgnore]
        public string ThemeExceptionText
        {
            get
            {
                if (ThemeExceptionCards == null || ThemeExceptionCards.Count == 0) return "(없음)";
                var sb = new System.Text.StringBuilder();
                foreach (var id in ThemeExceptionCards)
                {
                    if (sb.Length > 0) sb.Append(", ");
                    var n = Services.CardDatabase.Instance.NameOf(id);
                    sb.Append(string.IsNullOrEmpty(n) ? id.ToString() : id + " " + n);
                }
                return sb.ToString();
            }
        }

        /// <summary>B-26: 예외 카드 목록이 바뀌면 표시 문자열을 갱신한다</summary>
        public void NotifyThemeExceptions()
        {
            Raise(nameof(ThemeExceptionText));
            Raise(nameof(ThemeExceptionAdd));
        }

        /// <summary>B-26: 이 행동이 테마 일반소환·세트 금지인지 (UI 칸 표시)</summary>
        [JsonIgnore]
        public bool IsSummonSetTheme => Action == "SummonSetTheme";

        /// <summary>B-26: 테마 콤보 바인딩</summary>
        [JsonIgnore]
        public ThemeOption ThemeName
        {
            get => Services.ThemeCatalog.Instance.Find(ThemeCode);
            set
            {
                if (value == null) return;
                ThemeCode = value.Code;
            }
        }

        /// <summary>B-26: 예외 카드 목록 비우기 (UI 버튼)</summary>
        [JsonIgnore]
        public bool ClearThemeExceptions
        {
            get => false;
            set
            {
                if (!value) return;
                ThemeExceptionCards = new List<int>();
                Raise(nameof(ThemeExceptionText));
            }
        }

        [JsonIgnore]
        public string CardName => Card > 0 ? Services.CardDatabase.Instance.NameOf(Card) : "";

        [JsonIgnore]
        public ForbidAction ActionName
        {
            get => ForbidAction.Find(Action);
            set { if (value != null) Action = value.Id; }
        }

        [JsonIgnore]
        public TurnScopeOption TurnScopeName
        {
            get => TurnScopeOption.Find(TurnScope);
            set { if (value != null) TurnScope = value.Id; }
        }
    }

    public class TurnScopeOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<TurnScopeOption> All = new List<TurnScopeOption>
        {
            new TurnScopeOption { Id = "any",      Label = "턴 무관" },
            new TurnScopeOption { Id = "my",       Label = "내 턴에만" },
            new TurnScopeOption { Id = "opponent", Label = "상대 턴에만" },
        };
        public static TurnScopeOption Find(string id) => All.Find(t => t.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>B-25: 선택 힌트(hint) 선택지 — 같은 콜백을 여러 번 띄우는 카드를 구분한다</summary>
    public class HintOption
    {
        public long Id { get; set; }
        public string Label { get; set; } = "";
        public static readonly List<HintOption> All = new List<HintOption>
        {
            new HintOption { Id = 0,   Label = "무관" },
            new HintOption { Id = 526, Label = "공개 확인 (526)" },
            new HintOption { Id = 504, Label = "묘지로 (504)" },
            new HintOption { Id = 502, Label = "파괴 (502)" },
            new HintOption { Id = 500, Label = "릴리스 (500)" },
            new HintOption { Id = 505, Label = "패로 (505)" },
            new HintOption { Id = 506, Label = "패에 추가 (506)" },
            new HintOption { Id = 507, Label = "덱으로 (507)" },
            new HintOption { Id = 514, Label = "앞면 표시 (514)" },
            new HintOption { Id = 515, Label = "뒷면 표시 (515)" },
            new HintOption { Id = 531, Label = "제물 (531)" },
            new HintOption { Id = 549, Label = "공격 대상 (549)" },
            new HintOption { Id = 551, Label = "효과 대상 (551)" },
        };
        public static HintOption Find(long id) => All.Find(t => t.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>
    /// 2026-11-01: 실행기 타입(ExecutorType) 콤보 — 저장값은 **영문 Id 그대로**, 화면에는 한글 라벨을 보여준다.
    /// (코드 생성이 `ExecutorType.Summon` 처럼 영문 이름을 쓰므로 Id 는 절대 바꾸면 안 된다)
    /// </summary>
    public class ExecutorTypeOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";

        public static readonly List<ExecutorTypeOption> All = new List<ExecutorTypeOption>
        {
            new ExecutorTypeOption { Id = "Activate",         Label = "발동" },
            new ExecutorTypeOption { Id = "Summon",           Label = "일반 소환" },
            new ExecutorTypeOption { Id = "SpSummon",         Label = "특수 소환" },
            new ExecutorTypeOption { Id = "SummonOrSet",      Label = "일반 소환 또는 세트" },
            new ExecutorTypeOption { Id = "MonsterSet",       Label = "몬스터 세트" },
            new ExecutorTypeOption { Id = "SpellSet",         Label = "마법·함정 세트" },
            new ExecutorTypeOption { Id = "Repos",            Label = "표시형식 변경" },
            new ExecutorTypeOption { Id = "GoToBattlePhase",  Label = "배틀 페이즈로" },
            new ExecutorTypeOption { Id = "GoToMainPhase2",   Label = "메인 페이즈 2로" },
            new ExecutorTypeOption { Id = "GoToEndPhase",     Label = "엔드 페이즈로" },
        };

        public static ExecutorTypeOption Find(string id)
        {
            var found = All.Find(t => t.Id == id);
            if (found != null) return found;
            // 목록에 없는 값(구형 JSON 등)은 그대로 보여준다 — 저장값을 잃지 않기 위해 임시 항목을 만든다
            return new ExecutorTypeOption { Id = id ?? "", Label = id ?? "" };
        }

        public override string ToString() => Label;
    }

    /// <summary>② 선택 규칙의 내성 몹 제외 3상태 (2026-11-01)</summary>
    public class ResistantModeOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";

        public static readonly List<ResistantModeOption> All = new List<ResistantModeOption>
        {
            new ResistantModeOption { Id = "auto", Label = "전역 설정 따름" },
            new ResistantModeOption { Id = "on",   Label = "제외" },
            new ResistantModeOption { Id = "off",  Label = "제외 안 함" },
        };

        public static ResistantModeOption Find(string id)
        {
            var found = All.Find(t => t.Id == id);
            return found ?? All[0];
        }

        public override string ToString() => Label;
    }

    /// <summary>금지 조건 해석 방식</summary>
    public class ConditionModeOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<ConditionModeOption> All = new List<ConditionModeOption>
        {
            new ConditionModeOption { Id = "allow", Label = "조건 충족 시 허용(예외)" },
            new ConditionModeOption { Id = "deny",  Label = "조건 충족 시에만 금지" },
        };
        public static ConditionModeOption Find(string id) => All.Find(t => t.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>체인 중복 판정 기준</summary>
    public class ChainBasisOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<ChainBasisOption> All = new List<ChainBasisOption>
        {
            new ChainBasisOption { Id = "code",  Label = "같은 카드ID" },
            new ChainBasisOption { Id = "name",  Label = "같은 카드명" },
            new ChainBasisOption { Id = "theme", Label = "같은 테마" },
        };
        public static ChainBasisOption Find(string id) => All.Find(t => t.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>B-15: 자유 플레이에서 세트(SpellSet)할 마법/함정 종류</summary>
    public class FreePlaySetKindOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";

        public static readonly List<FreePlaySetKindOption> All = new List<FreePlaySetKindOption>
        {
            new FreePlaySetKindOption { Id = "all",   Label = "전체 (마법 + 함정)" },
            new FreePlaySetKindOption { Id = "trap",  Label = "함정만" },
            new FreePlaySetKindOption { Id = "quick", Label = "속공 마법만" },
        };

        public static FreePlaySetKindOption Find(string id) => All.Find(t => t.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>2026-11-01: SelectOption 응답 인덱스 — 0=목록의 첫째 (0부터 시작)</summary>
    public class OptionIndexOption
    {
        public int Value { get; set; }
        public string Label { get; set; } = "";
        public static readonly List<OptionIndexOption> All = new List<OptionIndexOption>
        {
            new OptionIndexOption { Value = 0, Label = "0 · 첫째" },
            new OptionIndexOption { Value = 1, Label = "1 · 둘째" },
            new OptionIndexOption { Value = 2, Label = "2 · 셋째" },
            new OptionIndexOption { Value = 3, Label = "3 · 넷째" },
            new OptionIndexOption { Value = 4, Label = "4 · 다섯째" },
        };
        public static OptionIndexOption Find(int value) => All.Find(t => t.Value == value) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>소환 시 표시형식</summary>
    public class PositionOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<PositionOption> All = new List<PositionOption>
        {
            new PositionOption { Id = "any",     Label = "자동 (기본)" },
            new PositionOption { Id = "attack",  Label = "공격 표시" },
            new PositionOption { Id = "defense", Label = "수비 표시" },
        };
        public static PositionOption Find(string id) => All.Find(t => t.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>소환 존 선택</summary>
    public class SummonZoneOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<SummonZoneOption> All = new List<SummonZoneOption>
        {
            new SummonZoneOption { Id = "any",   Label = "자동 (기본)" },
            new SummonZoneOption { Id = "main",  Label = "메인 몬스터 존" },
            new SummonZoneOption { Id = "extra", Label = "엑스트라 몬스터 존" },
        };
        public static SummonZoneOption Find(string id) => All.Find(t => t.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>몬스터 종족 (CardRace 비트값)</summary>
    public class RaceOption : ICodeOption
    {
        public int Id { get; set; }
        public string Label { get; set; } = "";

        /// <summary>ICodeOption (검색 상자용)</summary>
        public int Code { get => Id; set => Id = value; }
        public string Name { get => Label; set => Label = value; }
        public static readonly List<RaceOption> All = new List<RaceOption>
        {
            new RaceOption { Id = 0,        Label = "전체 (종족 무관)" },
            new RaceOption { Id = 0x1,       Label = "전사" },
            new RaceOption { Id = 0x2,       Label = "마법사" },
            new RaceOption { Id = 0x4,       Label = "천사" },
            new RaceOption { Id = 0x8,       Label = "악마" },
            new RaceOption { Id = 0x10,      Label = "좀비" },
            new RaceOption { Id = 0x20,      Label = "기계" },
            new RaceOption { Id = 0x40,      Label = "물" },
            new RaceOption { Id = 0x80,      Label = "화염" },
            new RaceOption { Id = 0x100,     Label = "암석" },
            new RaceOption { Id = 0x200,     Label = "비행야수" },
            new RaceOption { Id = 0x400,     Label = "식물" },
            new RaceOption { Id = 0x800,     Label = "곤충" },
            new RaceOption { Id = 0x1000,    Label = "번개" },
            new RaceOption { Id = 0x2000,    Label = "드래곤" },
            new RaceOption { Id = 0x4000,    Label = "야수" },
            new RaceOption { Id = 0x8000,    Label = "야수전사" },
            new RaceOption { Id = 0x10000,   Label = "공룡" },
            new RaceOption { Id = 0x20000,   Label = "어류" },
            new RaceOption { Id = 0x40000,   Label = "해룡" },
            new RaceOption { Id = 0x80000,   Label = "파충류" },
            new RaceOption { Id = 0x100000,  Label = "사이킥" },
            new RaceOption { Id = 0x200000,  Label = "창생신" },
            new RaceOption { Id = 0x400000,  Label = "불사" },
            new RaceOption { Id = 0x800000,  Label = "환룡" },
            new RaceOption { Id = 0x1000000, Label = "사이버스" },
        };
        public static RaceOption Find(int id) => All.Find(t => t.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>가위바위보 / 선후공 선택 옵션</summary>
    public class ChoiceOption
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public override string ToString() => Label;
    }

    public class ForbidAction
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";

        /// <summary>③ 탭 콤보 툴팁 (항목 설명)</summary>
        public string Hint { get; set; } = "";

        public static readonly List<ForbidAction> All = new List<ForbidAction>
        {
            new ForbidAction { Id = "Activate",       Label = "발동 금지",                 Hint = "그 카드를 발동하지 않는다" },
            new ForbidAction { Id = "ActivateOnField",Label = "내 필드에서 발동 금지",      Hint = "필드에 있는 그 카드를 발동하지 않는다" },
            new ForbidAction { Id = "ActivateHand",  Label = "내 패에서 발동 금지",         Hint = "패에 있는 그 카드를 발동하지 않는다" },
            new ForbidAction { Id = "ActivateGrave", Label = "내 묘지에서 발동 금지",       Hint = "묘지에 있는 그 카드를 발동하지 않는다" },
            // B-13: 체인 방향 제한 — 상대 카드에 체인하는 것은 허용
            new ForbidAction { Id = "ActivateChainToMine", Label = "내 카드에 체인하여 발동 금지", Hint = "내 카드에 체인해서 발동하지 않는다 (상대 카드에는 허용)" },
            new ForbidAction { Id = "NoTargetMyField",   Label = "내(AI) 필드 카드에 대하여 발동 불가", Hint = "내 필드 카드를 대상으로 하는 발동을 하지 않는다" },
            new ForbidAction { Id = "NoTargetMyCard",    Label = "내(AI) 카드에 대하여 발동 금지",      Hint = "내 카드를 대상으로 하는 발동을 하지 않는다" },
            new ForbidAction { Id = "NoTargetEnemyCard", Label = "상대(플레이어) 카드에 대하여 발동 금지", Hint = "상대 카드를 대상으로 하는 발동을 하지 않는다" },
            new ForbidAction { Id = "BlockEffect",     Label = "특정 효과 발동 금지 (효과번호/턴)", Hint = "지정 효과번호의 발동을 막는다 (-1 = 모든 효과)" },
            new ForbidAction { Id = "Summon",         Label = "일반 소환 금지 (세트 유도)",   Hint = "일반 소환 대신 세트한다" },
            new ForbidAction { Id = "SummonSet",      Label = "일반 소환 금지 (세트도 금지)", Hint = "일반 소환과 세트를 모두 하지 않는다" },
            // B-26: 테마 단위 — 자유 플레이의 일반소환/세트만 막는다(특수소환은 그대로)
            new ForbidAction { Id = "SummonSetTheme", Label = "테마 일반소환·세트 금지", Hint = "그 테마 몬스터를 자유 플레이에서 일반소환/세트하지 않는다 (특수소환은 허용, 예외 카드 N장 지정 가능)" },
            new ForbidAction { Id = "Attack",         Label = "공격 금지",                 Hint = "공격 선언을 하지 않는다" },
            new ForbidAction { Id = "Target",         Label = "효과 대상 선택 금지",         Hint = "그 카드의 효과 대상을 선택하지 않는다" },
            new ForbidAction { Id = "Release",        Label = "릴리스/소재 사용 금지",       Hint = "그 카드를 릴리스/소재로 쓰지 않는다" },
            new ForbidAction { Id = "ChainLimit",     Label = "체인당 N회 제한",            Hint = "한 체인에 N회까지만 발동한다" },
        };
        public static ForbidAction Find(string id) => All.Find(a => a.Id == id) ?? All[0];
        public override string ToString() => Label;
    }

    /// <summary>조건 종류 정의 (UI 라벨 + 코드 생성 정보)</summary>
    public class ConditionKind
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public bool NeedsValue { get; set; } = true;
        public bool NeedsCard { get; set; }
        public bool NeedsSide { get; set; }

        /// <summary>이 조건이 대상(누가)을 고정하면 "me"/"enemy" (아니면 "")</summary>
        public string FixedSide { get; set; } = "";

        /// <summary>테마(아키타입) 선택이 필요한 조건</summary>
        public bool NeedsTheme { get; set; }

        /// <summary>B-21: 종족(RaceId) 선택을 함께 쓰는 조건 (<c>fieldHasThemeRaceXyz</c>)</summary>
        public bool NeedsRace { get; set; }

        public static readonly List<ConditionKind> All = new List<ConditionKind>
        {
            new ConditionKind { Id = "enemyMonsterCount", Label = "상대 필드 몬스터 수", NeedsValue = true },
            new ConditionKind { Id = "enemySpellCount",   Label = "상대 마법/함정 존 수", NeedsValue = true },
            new ConditionKind { Id = "enemyHandCount",    Label = "상대 패 수", NeedsValue = true },
            new ConditionKind { Id = "enemyAttackingCount",Label = "상대 공격 표시 몬스터 수", NeedsValue = true },
            new ConditionKind { Id = "enemyFaceUpMonsterCount", Label = "상대 필드 앞면 몬스터 수(토큰 제외)", NeedsValue = true },   // B-77 (2026-11-02)
            new ConditionKind { Id = "myFaceUpMonsterCount",    Label = "내 필드 앞면 몬스터 수(토큰 제외)", NeedsValue = true },
            new ConditionKind { Id = "enemyFaceUpCount",  Label = "상대 필드 앞면 카드 수", NeedsValue = true, NeedsSide = false },
            new ConditionKind { Id = "enemyFaceDownCount",Label = "상대 필드 뒷면 카드 수", NeedsValue = true, NeedsSide = false },
            // 2026-11-01: 앞면 마법/함정만 (지속·필드·장착) — 제거 대상 판단
            new ConditionKind { Id = "enemyFaceUpSpellCount", Label = "상대 필드 앞면 마법/함정 수", NeedsValue = true, NeedsSide = false },
            // 2026-11-01: 이번 턴 효과를 아직 발동하지 않은 상대 몬스터 수 (뵐러/포영을 쓸 가치가 있는지)
            new ConditionKind { Id = "enemyUnusedEffectCount", Label = "상대 필드 '효과 미사용' 몬스터 수", NeedsValue = true, NeedsSide = false },
            new ConditionKind { Id = "myMonsterCount",    Label = "내 필드 몬스터 수", NeedsValue = true },
            new ConditionKind { Id = "myHandCount",       Label = "내 패 수", NeedsValue = true },
            new ConditionKind { Id = "myLp",              Label = "내 LP", NeedsValue = true },
            new ConditionKind { Id = "enemyLp",           Label = "상대 LP", NeedsValue = true },
            new ConditionKind { Id = "lpDiff",            Label = "LP 차이 (내 LP − 상대 LP)", NeedsValue = true },
            new ConditionKind { Id = "turn",              Label = "현재 턴 수", NeedsValue = true },
            new ConditionKind { Id = "enemyBestAttack",   Label = "상대 최고 공격력", NeedsValue = true },
            new ConditionKind { Id = "myBestAttack",      Label = "내 최고 공격력", NeedsValue = true },
            new ConditionKind { Id = "cardAttack",        Label = "이 카드의 공격력", NeedsValue = true },
            new ConditionKind { Id = "cardLevel",         Label = "이 카드의 레벨", NeedsValue = true },
            new ConditionKind { Id = "hasInHand",         Label = "패에 특정 카드", NeedsValue = false, NeedsCard = true, NeedsSide = true },
              new ConditionKind { Id = "extraHas",          Label = "내 엑스트라 덱에 특정 카드", NeedsValue = false, NeedsCard = true, NeedsSide = false, FixedSide = "me" },   // 2026-10-29
            new ConditionKind { Id = "hasInGraveyard",    Label = "묘지에 특정 카드", NeedsValue = false, NeedsCard = true, NeedsSide = true },
            new ConditionKind { Id = "cardCount",         Label = "특정 카드 수 (패+필드+묘지+제외)", NeedsValue = true, NeedsCard = true, NeedsSide = true },
            // P1-5: 덱 잔량 조건 — ClientField.Deck 안전 조회 (내 덱 기준, 덱에서 패/필드/묘지/제외로 빠진 카드 판정)
            new ConditionKind { Id = "hasInDeck",         Label = "덱에 특정 카드 있음", NeedsValue = false, NeedsCard = true, NeedsSide = false, FixedSide = "me" },
            new ConditionKind { Id = "deckCardCount",     Label = "덱에 특정 카드 수", NeedsValue = true, NeedsCard = true, NeedsSide = false, FixedSide = "me" },
            new ConditionKind { Id = "hasOnField",        Label = "필드에 특정 카드", NeedsValue = false, NeedsCard = true, NeedsSide = true },
            new ConditionKind { Id = "fieldHasLevel", Label = "필드에 레벨 N 몬스터 있음", NeedsValue = true, NeedsSide = true },
            new ConditionKind { Id = "fieldHasRank",  Label = "필드에 랭크 N 몬스터 있음", NeedsValue = true, NeedsSide = true },
            new ConditionKind { Id = "fieldHasLink",  Label = "필드에 링크 N 몬스터 있음", NeedsValue = true, NeedsSide = true },
            new ConditionKind { Id = "fieldHasRace",  Label = "필드에 특정 종족 몬스터 있음", NeedsValue = false, NeedsSide = true },
            new ConditionKind { Id = "fieldHasTunerLevel", Label = "필드에 N레벨 튜너 몬스터 있음", NeedsValue = true, NeedsSide = true },
            new ConditionKind { Id = "fieldHasExtraMonster", Label = "필드에 엑덱 몬스터(엑시즈·싱크로·융합·링크) 있음", NeedsValue = false, NeedsSide = true },   // 2026-11-02 (A)
            new ConditionKind { Id = "fieldCardInEmz", Label = "필드(엑몹존)에 특정 카드", NeedsValue = false, NeedsCard = true, NeedsSide =true },
            // 2026-11-02: 몬스터존(메인 5 + 엑몹 2)에 특정 카드 — hasOnField 는 마함존까지 세므로 구분이 필요하다
            new ConditionKind { Id = "fieldCardInMonsterZone", Label = "필드(몬스터존)에 특정 카드", NeedsValue = false, NeedsCard = true, FixedSide = "me" },
            new ConditionKind { Id = "fieldLevelCount", Label = "필드에 레벨 N 몬스터 M장 이상", NeedsValue = true, NeedsSide = true },
            // B-21: 같은 카드가 테마 + 종족 + 엑시즈를 모두 만족해야 한다 (조건 3개로 쪼개면 다른 카드끼리도 통과)
            new ConditionKind { Id = "fieldHasThemeRaceXyz", Label = "필드에 테마·종족 엑시즈 몬스터 있음", NeedsValue = false, NeedsSide = true, NeedsTheme = true, NeedsRace = true },
            new ConditionKind { Id = "amFirst",  Label = "내가 선공일 때", NeedsValue = false },
            new ConditionKind { Id = "amSecond", Label = "내가 후공일 때", NeedsValue = false },
            new ConditionKind { Id = "fieldHasTheme", Label = "필드에 테마 몬스터 N장 이상 (1=존재)", NeedsValue = true, NeedsSide = true, NeedsTheme = true },
            new ConditionKind { Id = "handHasTheme",  Label = "패에 테마 카드 N장 이상 (1=존재)", NeedsValue = true, NeedsSide = true, NeedsTheme = true },
            new ConditionKind { Id = "gyHasTheme",    Label = "묘지에 테마 카드 N장 이상 (1=존재)", NeedsValue = true, NeedsSide = true, NeedsTheme = true },
            new ConditionKind { Id = "evtDraw",             Label = "내(AI) 이번 턴 드로우 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtDrawEnemy",        Label = "상대 이번 턴 드로우 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "evtSearch",           Label = "내(AI) 이번 턴 서치(덱→패) 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtSearchEnemy",      Label = "상대 이번 턴 서치(덱→패) 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "evtNormalSummon",     Label = "내(AI) 이번 턴 일반 소환 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtNormalSummonEnemy",Label = "상대 이번 턴 일반 소환 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "evtSpecialSummon",    Label = "내(AI) 이번 턴 특수 소환 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtSpecialSummonEnemy",Label = "상대 이번 턴 특수 소환 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "evtBanishFromGy",     Label = "내(AI) 이번 턴 묘지→제외 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtBanishFromGyEnemy",Label = "상대 이번 턴 묘지→제외 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "evtGyToHand",         Label = "내(AI) 이번 턴 묘지→패 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtGyToHandEnemy",    Label = "상대 이번 턴 묘지→패 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "evtSpecialFromGy",    Label = "내(AI) 이번 턴 묘지→특수소환 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtSpecialFromGyEnemy",Label = "상대 이번 턴 묘지→특수소환 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "evtDeckToGy",         Label = "내(AI) 이번 턴 덱→묘지 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtDeckToGyEnemy",    Label = "상대 이번 턴 덱→묘지 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "evtSpecialFromDeck",  Label = "내(AI) 이번 턴 덱→특수소환 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "evtSpecialFromDeckEnemy",Label = "상대 이번 턴 덱→특수소환 횟수", NeedsValue = true, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "myCardActivated",  Label = "내 카드가 발동 중일 때", NeedsValue = false, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "myHandActivated",  Label = "내 패에서 카드가 발동 중일 때", NeedsValue = false, NeedsSide = true, FixedSide = "me" },
            new ConditionKind { Id = "oppMonsterActivated", Label = "상대 몬스터 효과가 발동했을 때", NeedsValue = false, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "oppSpellActivated",   Label = "상대 마법 효과가 발동했을 때", NeedsValue = false, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "oppTrapActivated",    Label = "상대 함정 효과가 발동했을 때", NeedsValue = false, NeedsSide = true, FixedSide = "enemy" },
            new ConditionKind { Id = "enemyFieldEmpty",   Label = "상대 필드가 비어 있음", NeedsValue = false },
            new ConditionKind { Id = "enemyHasNoMonster", Label = "상대 몬스터 없음(직공 가능)", NeedsValue = false },
            new ConditionKind { Id = "cardIsMonster",     Label = "이 카드는 몬스터", NeedsValue = false },
            new ConditionKind { Id = "cardIsSpell",       Label = "이 카드는 마법", NeedsValue = false },
            new ConditionKind { Id = "cardIsTrap",        Label = "이 카드는 함정", NeedsValue = false },
            // N-6: 펜듈럼 (P존 = 마함존 0·4, 스케일은 ClientCard.LScale/RScale)
            new ConditionKind { Id = "fieldHasPendulum",  Label = "필드(P존)에 펜듈럼 카드 있음", NeedsValue = false, NeedsSide = true },
            new ConditionKind { Id = "pendulumScale",     Label = "펜듈럼 스케일이 N을 포함(레벨 N 소환 가능)", NeedsValue = true, NeedsSide = true },
            // 2026-10-30: 실행기 73개 판정 빈도 기반 신규 조건 (29-condition-candidates.md)
            new ConditionKind { Id = "isMyTurn",       Label = "지금이 내 턴", NeedsValue = false },
            new ConditionKind { Id = "phaseMain",      Label = "지금이 메인 페이즈", NeedsValue = false },
            new ConditionKind { Id = "phaseBattle",    Label = "지금이 배틀 페이즈", NeedsValue = false },
            new ConditionKind { Id = "phaseEnd",       Label = "지금이 엔드 페이즈", NeedsValue = false },
            new ConditionKind { Id = "chainLinkCount", Label = "체인 링크 수", NeedsValue = true },
            new ConditionKind { Id = "chainHasCard",   Label = "현재 체인에 특정 카드 있음", NeedsValue = false, NeedsCard = true },
            // 2026-11-02: 이번 턴 내가 그 카드를 발동했는가 (= OnChaining 기록). 같은 카드의 2번째 발동을 구분할 때 쓴다.
            new ConditionKind { Id = "myCardActivatedThisTurn", Label = "이번 턴 내가 발동한 카드", NeedsValue = false, NeedsCard = true, FixedSide = "me" },
            // P1-6: OnChaining 기반 내 효과 OPT 추적 (OncePerTurnKey 또는 카드 ID 기준)
            new ConditionKind { Id = "myEffectActivatedThisTurn", Label = "이번 턴 내 효과 발동됨 (OPT 키)", NeedsValue = false, NeedsCard = true, FixedSide = "me" },
            new ConditionKind { Id = "cardIsDisabled", Label = "이 카드는 효과 무효 상태", NeedsValue = false },
            // 2026-10-30: 대상 기준 무효 판정 — cardIsDisabled 는 '발동하는 카드' 기준이라 대상 판정에 못 쓴다
            new ConditionKind { Id = "chainLastDisabled", Label = "체인 마지막 카드가 무효", NeedsValue = false },
            new ConditionKind { Id = "chainHasDisabled",  Label = "체인에 무효 카드 있음", NeedsValue = false },
            // 2026-11-01: 체인 마지막 링크가 **상대 필드 몬스터**인가 — 뵐러/포영은 이때만 의미가 있다
            new ConditionKind { Id = "chainLastEnemyFieldMonster", Label = "체인 마지막 카드가 상대 필드 몬스터", NeedsValue = false },
            // 2026-10-30: 필드/자원 수치 + 이 카드의 표시 상태 (문서 29 P1 잔여분)
            new ConditionKind { Id = "myFaceUpCount",   Label = "내 필드 앞면 카드 수", NeedsValue = true },
            new ConditionKind { Id = "myFaceDownCount", Label = "내 필드 뒷면 카드 수", NeedsValue = true },
            new ConditionKind { Id = "mySetCount",      Label = "내 세트(뒷면 마함) 수", NeedsValue = true },
            new ConditionKind { Id = "graveCount",      Label = "내 묘지 수", NeedsValue = true },
            new ConditionKind { Id = "enemyGraveCount", Label = "상대 묘지 수", NeedsValue = true },
            new ConditionKind { Id = "banishedCount",   Label = "내 제외 카드 수", NeedsValue = true },
            new ConditionKind { Id = "deckCount",       Label = "내 덱 남은 장수", NeedsValue = true },
            new ConditionKind { Id = "extraCount",      Label = "내 엑스트라 덱 장수", NeedsValue = true },
            new ConditionKind { Id = "bestAttackDiff",  Label = "공격력 차이(내 최고 − 상대 최고)", NeedsValue = true },
            // 2026-11-01: 수비 표시 대응 — 상대 최고 수비력 / 내 공격력과의 차이
            new ConditionKind { Id = "enemyBestDefense",        Label = "상대 최고 수비력(수비 표시)", NeedsValue = true },
            new ConditionKind { Id = "bestAttackVsDefenseDiff", Label = "공격력-수비력 차이(내 최고 공격 − 상대 수비 표시 최고 수비)", NeedsValue = true },
            new ConditionKind { Id = "cardIsFaceup",    Label = "이 카드는 앞면", NeedsValue = false },
            new ConditionKind { Id = "cardIsFacedown",  Label = "이 카드는 뒷면", NeedsValue = false },
            new ConditionKind { Id = "cardIsDefense",   Label = "이 카드는 수비 표시", NeedsValue = false },
            // 2026-11-01: 파괴 효과 판단용 — "파괴 내성"만 제외한 수 (대상 내성과 별개)
            new ConditionKind { Id = "enemyDestructibleCount", Label = "상대 필드 파괴 가능 몬스터 수", NeedsValue = true },
            new ConditionKind { Id = "myDestructibleCount",    Label = "내 필드 파괴 가능 몬스터 수", NeedsValue = true },
            // R20 항목 9-2: 내 필드 "효과로 파괴 가능한" 몬스터 수 (파괴내성 + CDB 자동 내성 + 조건부 예외 반영)
            new ConditionKind { Id = "myEffectDestructibleCount", Label = "내 필드 효과로 파괴 가능 몬스터 수", NeedsValue = true },
            // 2026-11-01: "필드에 세트(뒷면)된 특정 카드" — hasOnField 는 앞/뒤면 구분이 없다
            new ConditionKind { Id = "fieldHasFacedownCard", Label = "필드에 뒷면(세트)인 특정 카드", NeedsValue = false, NeedsCard = true, NeedsSide = true },
            // 2026-11-01: "패 또는 필드에 세트" — AND/OR 좌결합 한계 때문에 한 조건으로 묶는다
            new ConditionKind { Id = "hasInHandOrSet", Label = "패 또는 필드에 세트로 보유", NeedsValue = false, NeedsCard = true, NeedsSide = true },
            // 2026-11-01: 갤럭시 라인 — 필드의 그 엑시즈가 소재 N개 이상 (안티매터 조건)
            new ConditionKind { Id = "xyzMaterialAtLeast", Label = "필드의 엑시즈 소재 N개 이상", NeedsValue = true, NeedsCard = true, NeedsSide = true },
        };

        public static ConditionKind Find(string id) =>
            All.Find(k => k.Id == id) ?? All[0];

        public override string ToString() => Label;
    }

    /// <summary>선택 정책 정의</summary>
    public class PickPolicy
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<PickPolicy> All = new List<PickPolicy>
        {
            new PickPolicy { Id = "enemyHighestAttack", Label = "공격력 높은 순" },
            new PickPolicy { Id = "enemyLowestAttack",  Label = "공격력 낮은 순" },
            new PickPolicy { Id = "enemyHighestDefense",Label = "수비력 높은 순" },
            new PickPolicy { Id = "lowestLevel",        Label = "레벨 낮은 순" },
            new PickPolicy { Id = "codeMatch",          Label = "특정 카드 우선" },
            new PickPolicy { Id = "themeMatch",         Label = "테마 카드 우선" },
            new PickPolicy { Id = "chainCard",          Label = "발동 중인 카드" },
            new PickPolicy { Id = "routeNext",          Label = "루트 다음 단계 카드" },
            new PickPolicy { Id = "firstAvailable",     Label = "목록 순서대로" },
            // P1-4: 공개/다중 선택(SelectUnselect) 에서 min == 0 일 때 빈 목록을 반환해 조기 완료
            new PickPolicy { Id = "finish",             Label = "즉시 완료 (빈 선택)" },
        };
        public override string ToString() => Label;
    }

    /// <summary>선택 콜백 종류</summary>
    public class ChoiceKind
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public static readonly List<ChoiceKind> All = new List<ChoiceKind>
        {
            new ChoiceKind { Id = "SelectCard",        Label = "카드 선택 (일반)" },
            // P1-4: 공개/다중 선택(MSG_SELECT_UNSELECT_CARD) — WindBot 은 OnSelectCard(min=0/1, max=1, hint)로 라우팅한다
            new ChoiceKind { Id = "SelectUnselect",    Label = "공개/다중 선택 (SelectUnselect)" },
            new ChoiceKind { Id = "SelectSum",         Label = "합계 선택 (릴리스/제물)" },
            new ChoiceKind { Id = "RitualTribute",     Label = "의식 릴리스" },
            new ChoiceKind { Id = "FusionMaterial",    Label = "융합 소재" },
            new ChoiceKind { Id = "SynchroMaterial",   Label = "싱크로 소재" },
            new ChoiceKind { Id = "XyzMaterial",       Label = "엑시즈 소재" },
            new ChoiceKind { Id = "LinkMaterial",      Label = "링크 소재" },
            new ChoiceKind { Id = "PendulumSummon",    Label = "펜듈럼 소환" },
            new ChoiceKind { Id = "CardSorting",       Label = "덱/패 정렬" },
            new ChoiceKind { Id = "SelectYesNo",       Label = "예/아니오" },
            new ChoiceKind { Id = "SelectOption",      Label = "옵션 선택" },
            new ChoiceKind { Id = "AnnounceCard",      Label = "카드 선언(종족/이름)" },
            new ChoiceKind { Id = "SelectPlace",       Label = "존(위치) 선택" },
            new ChoiceKind { Id = "SelectPosition",    Label = "표시형식 선택" },
        };
        public override string ToString() => Label;
    }

    /// <summary>예전 프로필(이벤트 조건 + 대상 열)을 새 형식(kind 에 나/상대 포함)으로 변환.</summary>
    public static class RuleMigration
    {
        private static readonly string[] EventKinds =
        {
            "evtSearch", "evtDraw", "evtNormalSummon", "evtSpecialSummon", "evtBanishFromGy",
            "evtGyToHand", "evtSpecialFromGy", "evtDeckToGy", "evtSpecialFromDeck"
        };

        public static void Normalize(AiProfile? p)
        {
            if (p == null) return;
            foreach (var a in p.Actions ?? new List<ActionRule>()) Fix(a.Conditions);
            foreach (var f in p.Forbids ?? new List<ForbidRule>()) Fix(f.Conditions);
            foreach (var c in p.Choices ?? new List<ChoiceRule>()) { if (c == null) continue; c.Conditions ??= new List<Condition>(); c.ExcludeCards ??= new List<int>(); Fix(c.Conditions); }
            NormalizeFreePlaySetSpell(p);
            NormalizeFreePlayProtectExtra(p);
            NormalizeSkipResistant(p);
            NormalizeDestructibleImmune(p);
            NormalizeNoopBlockCards(p);
            NormalizeSmartRepos(p);
            NormalizeRoutes(p);
        }

        /// <summary>
        /// 2026-11-01: 내성 몹 제외 — 전역 옵션 + 규칙별 3상태 마이그레이션.
        /// 스키마 11 이하(키 없음)는 전역 ON 으로 맞추고, 규칙별 `skipResistant:true` 는 `resistantMode:"on"` 으로 승격한다.
        /// 이미 `resistantMode` 가 있는 규칙은 건드리지 않는다.
        /// </summary>
        /// <summary>
        /// 2026-11-01: 파괴 내성 카드 목록 정규화 — 중복/0 제거. 스키마 12 이하도 목록은 빈 배열로 시작한다(스키마 13).
        /// </summary>
        public static void NormalizeDestructibleImmune(AiProfile? p)
        {
            if (p == null) return;
            var cleaned = new List<int>();
            foreach (var id in (p.DestructibleImmuneCards ?? new List<int>()))
                if (id > 0 && !cleaned.Contains(id)) cleaned.Add(id);
            p.DestructibleImmuneCards = cleaned;
            if (p.SchemaVersion < AiProfile.CurrentSchemaVersion) p.SchemaVersion = AiProfile.CurrentSchemaVersion;
        }

        /// <summary>R15c: 헛발동 학습 벨트 대상 목록 정규화 — null/0/중복 제거(순서 유지).</summary>
        public static void NormalizeNoopBlockCards(AiProfile? p)
        {
            if (p == null) return;
            var cleaned = new List<int>();
            foreach (var id in (p.NoopBlockCards ?? new List<int>()))
                if (id > 0 && !cleaned.Contains(id)) cleaned.Add(id);
            p.NoopBlockCards = cleaned;
        }

        /// <summary>R19: SmartMonsterRepos 설정 정규화 — null/0/중복 제거(순서 유지), reposMinAttack 기본 1500. 스키마 버전은 올리지 않는다(하위 호환).</summary>
        public static void NormalizeSmartRepos(AiProfile? p)
        {
            if (p == null) return;
            var keep = new List<int>();
            foreach (var id in (p.ReposKeepDefenseCards ?? new List<int>()))
                if (id > 0 && !keep.Contains(id)) keep.Add(id);
            p.ReposKeepDefenseCards = keep;
            var lethal = new List<int>();
            foreach (var id in (p.ReposLethalOnlyCards ?? new List<int>()))
                if (id > 0 && !lethal.Contains(id)) lethal.Add(id);
            p.ReposLethalOnlyCards = lethal;
            if (p.ReposMinAttack <= 0) p.ReposMinAttack = 1500;
        }

        public static void NormalizeSkipResistant(AiProfile? p)
        {
            if (p == null) return;
            if (p.SchemaVersion < 12)
            {
                p.SkipResistantGlobal = true;
                p.SchemaVersion = 12;
            }
            foreach (var c in p.Choices ?? new List<ChoiceRule>())
            {
                if (c == null) continue;
                if (c.ResistantMode != "on" && c.ResistantMode != "off" && c.ResistantMode != "auto")
                    c.ResistantMode = c.SkipResistant ? "on" : "auto";
            }
        }

        /// <summary>
        /// B-15: 자유 플레이 마함 세트 옵션 정규화.
        /// 구형 JSON 은 키가 없으므로 <c>false / "all" / 빈 목록</c> 으로 읽히고, 여기서 null·미지원 값만 바로잡는다.
        /// </summary>
        public static void NormalizeFreePlaySetSpell(AiProfile? p)
        {
            if (p == null) return;
            p.FreePlaySetSpellExclude ??= new List<int>();
            var cleaned = new List<int>();
            foreach (var id in p.FreePlaySetSpellExclude)
                if (id > 0 && !cleaned.Contains(id)) cleaned.Add(id);
            p.FreePlaySetSpellExclude = cleaned;
            p.FreePlaySetSpellKind = FreePlaySetKindOption.Find(p.FreePlaySetSpellKind).Id;   // null/미지원 → all
        }

        /// <summary>
        /// B-16: 자유 플레이 엑스트라 덱 릴리스 보호 옵션 마이그레이션.
        /// 스키마 10 이하(키가 없던 파일)는 기본값 <b>ON</b> 으로 맞추고 버전을 올린다.
        /// 한 번 올라간 뒤에는 사용자가 끈 값을 그대로 존중한다(스키마 11 파일은 손대지 않는다).
        /// </summary>
        public static void NormalizeFreePlayProtectExtra(AiProfile? p)
        {
            if (p == null) return;
            if (p.SchemaVersion < 11)
            {
                p.FreePlayProtectExtra = true;
                p.SchemaVersion = 11;
            }
        }

        /// <summary>
        /// 전개 루트 정규화 (B-5).
        /// ① 구형 단일 루트(<c>route</c>/<c>routeSecond</c>) → <c>routes</c>/<c>routesSecond</c> 1벌로 이관
        ///    (Name="기본", IsDefault=true, Conditions=[]).
        /// ② 각 벌의 이름/기본 표시(트랙당 1개)/단계·순위를 정리한다.
        /// </summary>
        public static void NormalizeRoutes(AiProfile? p)
        {
            if (p == null) return;

            p.Routes ??= new ObservableCollection<RouteSet>();
            p.RoutesSecond ??= new ObservableCollection<RouteSet>();

            if (p.Routes.Count == 0 && p.Route != null && p.Route.Count > 0)
                p.Routes.Add(MigratedSet(p.Route));
            if (p.RoutesSecond.Count == 0 && p.RouteSecond != null && p.RouteSecond.Count > 0)
                p.RoutesSecond.Add(MigratedSet(p.RouteSecond));

            // 이제 저장은 새 스키마만 쓴다 (구형 키는 비운다)
            p.Route = null;
            p.RouteSecond = null;

            NormalizeRouteSets(p.Routes);
            NormalizeRouteSets(p.RoutesSecond);
        }

        private static RouteSet MigratedSet(List<RouteStep> steps)
        {
            var set = new RouteSet { Name = "기본", IsDefault = true };
            foreach (var s in steps) if (s != null) set.Steps.Add(s);
            return set;
        }

        /// <summary>루트 목록 정리 — null 제거, 기본 루트는 트랙당 1개, 각 루트의 단계 정규화.</summary>
        public static void NormalizeRouteSets(IList<RouteSet>? sets)
        {
            if (sets == null) return;
            for (var i = sets.Count - 1; i >= 0; i--)
                if (sets[i] == null) sets.RemoveAt(i);

            var hasDefault = false;
            foreach (var s in sets)
            {
                s.Name ??= "";
                s.Conditions ??= new List<Condition>();
                s.Steps ??= new ObservableCollection<RouteStep>();
                NormalizeRoute(s.Steps);

                if (!s.IsDefault) continue;
                if (hasDefault) s.IsDefault = false;   // 라디오: 트랙당 1개
                else hasDefault = true;
            }
        }

        /// <summary>
        /// 전개 루트 정규화.
        /// 예전 형식(Card/Action 한 개)은 <c>Options = [ {Rank=1, Card, Action} ]</c> 로 옮긴다.
        /// 단계 번호(Order)와 순위 번호(Rank)는 1..N 으로 다시 매긴다.
        /// </summary>
        public static void NormalizeRoute(IList<RouteStep>? steps)
        {
            if (steps == null) return;
            int order = 0;
            foreach (var st in steps)
            {
                if (st == null) continue;

                st.Note ??= "";
                st.Options ??= new ObservableCollection<RouteOption>();
                foreach (var o in st.Options)
                {
                    if (o == null) continue;
                    o.Note ??= "";
                    o.Conditions ??= new List<Condition>();
                    if (string.IsNullOrWhiteSpace(o.Action)) o.Action = "Summon";
                }

                if (st.Options.Count == 0)
                {
                    // 예전 JSON: 단계에 카드/행동이 하나만 있었다 → 순위 1 대안으로 이관
                    st.Options.Add(new RouteOption
                    {
                        Rank = 1,
                        Card = st.Card,
                        Action = string.IsNullOrWhiteSpace(st.Action) ? "Summon" : st.Action
                    });
                }

                RenumberRanks(st.Options);
                st.Order = order++;

                // 저장 호환: 예전 리더도 읽을 수 있게 1순위 값을 Card/Action 에도 남긴다
                st.Card = st.Options[0].Card;
                st.Action = st.Options[0].Action;
            }
        }

        /// <summary>순위 번호를 목록 순서대로 1..N 으로 다시 매긴다 (개수 제한 없음).</summary>
        public static void RenumberRanks(IList<RouteOption>? options)
        {
            if (options == null) return;
            for (int i = 0; i < options.Count; i++)
                if (options[i] != null) options[i].Rank = i + 1;
        }

        private static void Fix(List<Condition>? conds)
        {
            if (conds == null) return;
            foreach (var c in conds)
            {
                if (c == null) continue;
                var k = c.Kind ?? "";
                bool isEvent = false;
                foreach (var e in EventKinds)
                    if (k == e || k == e + "Enemy") { isEvent = true; break; }
                if (!isEvent) continue;

                bool enemy = k.EndsWith("Enemy", StringComparison.Ordinal);
                if (!enemy && string.Equals(c.Side, "enemy", StringComparison.OrdinalIgnoreCase))
                {
                    c.Kind = k + "Enemy";
                    enemy = true;
                }
                c.Side = enemy ? "enemy" : "me";
            }
        }
    }
}

































