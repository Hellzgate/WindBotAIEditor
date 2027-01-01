using System;
using System.Windows;

namespace WindBotAIEditor
{
    /// <summary>
    /// 2026-11-02: 포팅 스캐폴드의 `rawBody`(원본 C# handler 본문) 편집 창.
    /// **검증(csc v4.0)을 통과해야 저장**된다 — C#6+ 문법이나 구버전에 없는 API 를 막기 위해.
    /// </summary>
    public partial class RawBodyWindow : Window
    {
        private readonly string _original;
        public string Body { get; private set; } = "";

        /// <summary>본문 검증기 주입 (생성 코드 전체를 컴파일해 결과를 돌려준다)</summary>
        public Func<string, Services.CSharp5Verifier.Result>? Verify { get; set; }

        public RawBodyWindow(string title, string body)
        {
            InitializeComponent();
            _original = body ?? "";
            TxtBody.Text = _original;
            Body = _original;
            if (TxtTitle != null && !string.IsNullOrWhiteSpace(title))
                TxtTitle.Text = title + " — 조건은 ① 그리드에서, 본문은 여기서 편집합니다";
            SetState("검증 후 저장할 수 있습니다", "#A0A4AA");
        }

        private void SetState(string text, string color)
        {
            if (TxtState == null) return;
            TxtState.Text = text;
            try { TxtState.Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color)); }
            catch { }
        }

        private void OnVerify(object sender, RoutedEventArgs e)
        {
            if (Verify == null) { SetState("검증기를 사용할 수 없습니다", "#E0A030"); return; }
            Cursor = System.Windows.Input.Cursors.Wait;
            try
            {
                var r = Verify(TxtBody.Text ?? "");
                if (TxtDiag != null) TxtDiag.Text = r.Ok ? "" : string.Join(Environment.NewLine, r.Items.ConvertAll(d => d.ToString()).ToArray());
                if (BtnSave != null) BtnSave.IsEnabled = r.Ok;
                SetState(r.Ok ? "C#5 OK — 저장할 수 있습니다" : r.Summary + " — 수정 후 다시 검증하세요",
                         r.Ok ? "#6FCF97" : "#EB5757");
            }
            catch (Exception ex)
            {
                SetState("검증 실패: " + ex.Message, "#EB5757");
            }
            finally { Cursor = System.Windows.Input.Cursors.Arrow; }
        }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            Body = TxtBody.Text ?? "";
            DialogResult = true;
        }

        private void OnRevert(object sender, RoutedEventArgs e)
        {
            TxtBody.Text = _original;
            if (TxtDiag != null) TxtDiag.Text = "";
            if (BtnSave != null) BtnSave.IsEnabled = false;
            SetState("원래 본문으로 되돌렸습니다", "#A0A4AA");
        }

        private void OnClose(object sender, RoutedEventArgs e) { DialogResult = false; }

        /// <summary>R15c: TryCustomSelectCard 4인자 메서드 뼈대 (rawMembers 에 선언하면 SelectCard 최상단 훅으로 승격).</summary>
        public const string Snippet4 =
            "// R15c 단일 커스텀 선택 훅 (4인자) — null 을 반환하면 아래 기본 규칙/필터로 폴백합니다\n" +
            "private IList<ClientCard> TryCustomSelectCard(IList<ClientCard> cards, int min, int max, int hint)\n" +
            "{\n" +
            "    if (cards == null) return null;\n" +
            "    // for (int i = 0; i < cards.Count; i++)\n" +
            "    // {\n" +
            "    //     if (cards[i].IsCode(12345678))\n" +
            "    //     {\n" +
            "    //         IList<ClientCard> picked = new List<ClientCard>();\n" +
            "    //         picked.Add(cards[i]);\n" +
            "    //         return picked;\n" +
            "    //     }\n" +
            "    // }\n" +
            "    return null;\n" +
            "}\n";

        /// <summary>R15c: TryCustomSelectCard 5인자(cancelable 포함) 메서드 뼈대.</summary>
        public const string Snippet5 =
            "// R15c 단일 커스텀 선택 훅 (5인자, cancelable 포함) — null 을 반환하면 기본 규칙/필터로 폴백합니다\n" +
            "private IList<ClientCard> TryCustomSelectCard(IList<ClientCard> cards, int min, int max, int hint, bool cancelable)\n" +
            "{\n" +
            "    if (cards == null) return null;\n" +
            "    // cancelable && 0장 반환 = 선택 취소 (-1 응답 — 코스트 미지불)\n" +
            "    // for (int i = 0; i < cards.Count; i++)\n" +
            "    // {\n" +
            "    //     if (cards[i].IsCode(12345678))\n" +
            "    //     {\n" +
            "    //         IList<ClientCard> picked = new List<ClientCard>();\n" +
            "    //         picked.Add(cards[i]);\n" +
            "    //         return picked;\n" +
            "    //     }\n" +
            "    // }\n" +
            "    return null;\n" +
            "}\n";

        private void InsertSnippet(string snippet)
        {
            if (TxtBody == null) return;
            var text = TxtBody.Text ?? "";
            var pos = TxtBody.SelectionStart;
            if (pos < 0 || pos > text.Length) pos = text.Length;
            var before = text.Substring(0, pos);
            var after = text.Substring(pos);
            var prefix = before.Length == 0 || before.EndsWith("\n") ? "" : "\n";
            var insert = prefix + snippet;
            TxtBody.Text = before + insert + after;
            TxtBody.SelectionStart = pos + insert.Length;
            TxtBody.SelectionLength = 0;
            TxtBody.Focus();
            if (BtnSave != null) BtnSave.IsEnabled = false;
            SetState("스니펫을 삽입했습니다 — [검증 (C#5)] 후 저장하세요", "#A0A4AA");
        }

        private void OnInsertSnippet4(object sender, RoutedEventArgs e) => InsertSnippet(Snippet4);
        private void OnInsertSnippet5(object sender, RoutedEventArgs e) => InsertSnippet(Snippet5);
    }
}
