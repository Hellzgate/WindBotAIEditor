using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Windows;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor;

public partial class App : Application
{
    /// <summary>현재 열린 WindBot 폴더 (카드 DB / Lua 경로 계산용)</summary>
    public static string WindBotRoot { get; set; } = "";

    /// <summary>현재 열린 EDOPro 폴더 (script/ 경로 등)</summary>
    public static string EdoproRoot { get; set; } = "";
    /// <summary>
    /// 명령줄 진입점 (P2-6) — 인자가 하나라도 있으면 GUI 창을 띄우지 않고 CLI 로만 처리한다.
    /// 알 수 없는 --플래그/인자는 stderr 안내 + exit 2.
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        var a = e.Args;
        if (a.Length > 0)
        {
            int code;
            switch (a[0])
            {
                case "--help":
                case "-h":
                case "/?":
                case "/help":
                    PrintHelp();
                    Shutdown(0);
                    return;
                case "--version":
                case "-v":
                    PrintVersion();
                    Shutdown(0);
                    return;

                // 헤드리스 빌드: --build <profile.json> [<windbotFolder>] [--cdb-root <폴더|cdb>] [--skip-preverify] [--allow-android-unsafe]
                case "--build":
                    code = RunHeadlessBuild(a);
                    Shutdown(code);
                    return;

                // 소스만 생성: --gen <profile.json> <out.cs> [<windbotFolder>]
                case "--gen":
                    code = RunGenSource(a);
                    Shutdown(code);
                    return;

                // 배포용 ZIP: --export <봇이름> <out.zip> [<windbotFolder>] [--target legacy|iceygo]
                case "--export":
                    code = RunExport(a);
                    Shutdown(code);
                    return;

                // R16 포터블 런타임 자가 점검: --runtime-check [--iceygo-exe <path>] [--json]
                case "--runtime-check":
                    code = RunRuntimeCheck(a);
                    Shutdown(code);
                    return;

                // R16 dist 번들 검증: --bundle-verify <dist폴더|zip> [--json]
                case "--bundle-verify":
                    code = RunBundleVerify(a);
                    Shutdown(code);
                    return;

                // R17 런타임 manifest 재빌드: --rebuild-runtime-manifest <runtimeDir>
                case "--rebuild-runtime-manifest":
                    code = RunRebuildRuntimeManifest(a);
                    Shutdown(code);
                    return;

                // R16 프로필 무손실 왕복 검증(GUI 로드→저장 파이프라인): --roundtrip <rules.json> <out.json>
                case "--roundtrip":
                    code = RunRoundTrip(a);
                    Shutdown(code);
                    return;

                // 카드 효과번호 목록: --effectdesc <카드ID> [EDOPro폴더]
                case "--effectdesc":
                    code = RunEffectDesc(a);
                    Shutdown(code);
                    return;

                // C#5 검증만: --check <rules.json> [EDOPro폴더] [--cdb-root <폴더|cdb>] [--allow-android-unsafe]
                case "--check":
                    code = RunCheck(a);
                    Shutdown(code);
                    return;

                // P1-12: 덱 정적 분석: --analyze-deck <ydk> [<edoproDir>] [--out <json>] [--cdb-root <폴더|cdb>]
                case "--analyze-deck":
                    code = RunAnalyzeDeck(a);
                    Shutdown(code);
                    return;

                // P1-12: 규칙 논리 검증: --validate <rules.json> [--json] [--strict]
                case "--validate":
                    code = RunValidate(a);
                    Shutdown(code);
                    return;

                // P1-11: NAS 배포(기본 dry-run): --deploy-nas <rules.json> [--dry-run] [--apply] [--windbot <폴더>] [--key <ssh키>]
                case "--deploy-nas":
                    code = RunDeployNas(a);
                    Shutdown(code);
                    return;

                // 실행기(.cs) → 우리 규칙 JSON 스캐폴드: --scaffold <executor.cs> [out.json] [_CardId소스]
                case "--scaffold":
                    code = RunScaffold(a);
                    Shutdown(code);
                    return;

                // 카드 DB 확인: --dbinfo <cards.cdb>
                case "--dbinfo":
                    code = a.Length >= 2 ? RunDbInfo(a[1]) : UsageError("--dbinfo <cards.cdb>");
                    Shutdown(code);
                    return;

                // 후보 탐색 확인: --dbscan <windbotFolder>
                case "--dbscan":
                    code = a.Length >= 2 ? RunDbScan(a[1]) : UsageError("--dbscan <windbotFolder>");
                    Shutdown(code);
                    return;

                // 덱 저장/재읽기 왕복 검사: --decktest (라이브 Decks 미오염 · D:\rea-out\_probe\decktest 임시 폴더)
                case "--decktest":
                    code = RunDeckTest(a);
                    Shutdown(code);
                    return;

                // 리플레이 파싱/추출 확인: --replay <파일.yrpX> [내쪽 0|1] [EDOPro폴더]
                case "--replay":
                    code = RunReplay(a);
                    Shutdown(code);
                    return;

                // 루트 JSON 왕복 검사: --routetest <rules.json> [<out.json>] (기본 출력 D: 우선)
                case "--routetest":
                    code = RunRouteTest(a);
                    Shutdown(code);
                    return;

                // 화면을 띄우지 않고 XAML/⑤ 탭 자기검사: --uicheck [<rules.json>] [--only <필터>]
                case "--uicheck":
                    code = RunUiCheck(a);
                    Shutdown(code);
                    return;

                // 창을 띄우지 않고 화면을 PNG 로 저장(디자인 확인용): --shot <폴더|파일.png> [--size 1560x1000] [--profile x.json]
                case "--shot":
                    code = a.Length >= 2 ? RunShot(a) : UsageError("--shot <폴더|파일.png> [--size 1560x1000] [--profile x.json]");
                    Shutdown(code);
                    return;

                // 프리릴리즈(pre) → 정규 카드 ID 검사: --prerelease <EDOPro폴더|rules.json|*.ydk> [--convert] [--edopro <폴더>] [--limit N]
                case "--prerelease":
                    code = RunPreRelease(a);
                    Shutdown(code);
                    return;

                default:
                    Console.Error.WriteLine("알 수 없는 옵션/인자: " + a[0]);
                    Console.Error.WriteLine("사용법: WindBotAIEditor.exe --help");
                    Shutdown(2);
                    return;
            }
        }
        base.OnStartup(e);
    }

    /// <summary>
    /// R10 Phase 2: 공용 듀얼 타깃 인자 파서 — `--target legacy|iceygo`, `--iceygo-exe <path>`, `--out-dir <dir>`.
    /// 처리했으면 true (i 를 소비). 알 수 없는 --target 값은 ArgumentException.
    /// </summary>
    private static bool TryParseTargetFlag(string[] args, ref int i, ref BuildTarget target, ref string? iceygoExe, ref string? outDir)
    {
        var a = args[i];
        if (string.Equals(a, "--target", StringComparison.OrdinalIgnoreCase))
        {
            if (i + 1 >= args.Length) throw new ArgumentException("--target 뒤에 legacy|iceygo 가 필요합니다");
            var v = args[++i].Trim().ToLowerInvariant();
            if (v == "legacy") { target = BuildTarget.Legacy; return true; }
            if (v == "iceygo") { target = BuildTarget.Iceygo; return true; }
            throw new ArgumentException("Unknown --target value: " + v + " (expected legacy|iceygo)");
        }
        if (string.Equals(a, "--iceygo-exe", StringComparison.OrdinalIgnoreCase))
        {
            if (i + 1 >= args.Length) throw new ArgumentException("--iceygo-exe 뒤에 경로가 필요합니다");
            iceygoExe = args[++i];
            return true;
        }
        if (string.Equals(a, "--out-dir", StringComparison.OrdinalIgnoreCase))
        {
            if (i + 1 >= args.Length) throw new ArgumentException("--out-dir 뒤에 경로가 필요합니다");
            outDir = args[++i];
            return true;
        }
        return false;
    }

    /// <summary>CLI 사용법 오류 — stderr 안내 + exit 2.</summary>
    private static int UsageError(string usage)
    {
        Console.Error.WriteLine("사용법 오류. 예: WindBotAIEditor.exe " + usage);
        Console.Error.WriteLine("전체 도움말: WindBotAIEditor.exe --help");
        return 2;
    }

    /// <summary>앱 버전 (csproj &lt;Version&gt;) — InformationalVersion 우선.</summary>
    private static string AppVersion()
    {
        try
        {
            var asm = typeof(App).Assembly;
            var info = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault();
            if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                return info.InformationalVersion.Split('+')[0].Trim();
            var v = asm.GetName().Version;
            return v == null ? "0.0.0" : v.Major + "." + v.Minor + "." + v.Build;
        }
        catch { return "0.0.0"; }
    }

    private static void PrintVersion()
    {
        var version = AppVersion();
        var schema = new AiProfile().SchemaVersion;
        Console.WriteLine("WindBotAIEditor " + version + " (rules schema v" + schema + ")");
        Console.WriteLine("version=" + version + " schema=" + schema + " schemaVersion=" + schema);
    }

    private static void PrintHelp()
    {
        var version = AppVersion();
        var schema = new AiProfile().SchemaVersion;
        Console.WriteLine("WindBotAIEditor " + version + " — WindBot AI 규칙 편집·코드 생성·빌드 CLI (schema v" + schema + ")");
        Console.WriteLine();
        Console.WriteLine("사용법: WindBotAIEditor.exe <명령> [옵션]   (인자 없이 실행하면 GUI 창)");
        Console.WriteLine();
        Console.WriteLine("[파이프라인 · 검증]");
        Console.WriteLine("  --analyze-deck <ydk> [<edoproDir>] [--out <json>] [--cdb-root <폴더|cdb>]");
        Console.WriteLine("      .ydk 정적 분석: cdb 메타(이름·타입·레벨·ATK/DEF·Setcode·str1~16·별칭) +");
        Console.WriteLine("      c<ID>.lua 사실(optionDesc 후보, HINTMSG/SelectUnselectGroup, 파괴내성, 무제물소환, SetCountLimit, EVENT_TO_GRAVE)");
        Console.WriteLine("  --validate <rules.json> [--json] [--strict]");
        Console.WriteLine("      rules.json 논리 검증 (whenMax>1 SelectUnselect, 규칙 가림, themeCode=0, optionDesc 누락/중복, 빈 규칙/스키마)");
        Console.WriteLine("  --check <rules.json> [<EDOPro폴더>] [--cdb-root <폴더|cdb>] [--allow-android-unsafe]");
        Console.WriteLine("      생성 코드를 csc(C#5)로 컴파일 검증 + Android 금지 API 스캔 (파일 쓰기 없음)");
        Console.WriteLine("  --build <profile.json> [<windbotFolder>] [--cdb-root <폴더|cdb>] [--skip-preverify] [--allow-android-unsafe]");
        Console.WriteLine("      생성 + 사전검증(C#5/Android) + Executors/<엔진>.dll 빌드 + 빌드 스탬프");
        Console.WriteLine("  --gen <profile.json> <out.cs> [<windbotFolder>]");
        Console.WriteLine("      C# 소스만 생성 (컴파일 없음)");
        Console.WriteLine("  --deploy-nas <rules.json> [--dry-run] [--apply] [--windbot <폴더>] [--key <ssh키>]");
        Console.WriteLine("      로컬 DLL/덱 SHA-256·MD5 계산 + NAS 백업/scp -O 업로드/해시 비교");
        Console.WriteLine("      (기본은 dry-run — 실제 업로드는 --apply 명시. 실행 중 프로세스 종료 안 함)");
        Console.WriteLine();
        Console.WriteLine("[진단 · 도구]");
        Console.WriteLine("  --uicheck [<rules.json>] [--only <필터>]    HeadlessMode 로 XAML/규칙 UI 자기검사 (예: --only B-21)");
        Console.WriteLine("  --replay <파일.yrpX> [내쪽 0|1] [EDOPro폴더] 리플레이 파싱 + ⑤ 루트 추출");
        Console.WriteLine("  --routetest <rules.json> [<out.json>]       루트 JSON 왕복 검사 (기본 출력 D:\\rea-out\\_probe)");
        Console.WriteLine("  --prerelease <EDOPro폴더|rules.json|*.ydk> [--convert] [--edopro <폴더>] [--deck <ydk>] [--limit N]");
        Console.WriteLine("  --effectdesc <카드ID> [EDOPro폴더]          카드 효과번호/설명 문자열(strN)");
        Console.WriteLine("  --scaffold <executor.cs> [out.json] [전역CardId소스]  실행기 .cs → rules.json 스캐폴드");
        Console.WriteLine("  --dbinfo <cards.cdb> | --dbscan <windbotFolder>");
        Console.WriteLine("  --decktest                                  덱 저장/재읽기 왕복 검사 (임시 폴더 · 라이브 Decks 미오염)");
        Console.WriteLine("  --export <봇이름> <out.zip> [<windbotFolder>] [--target legacy|iceygo]  배포용 봇 ZIP (iceygo = 포터블 런타임 패키지)");
        Console.WriteLine("  --runtime-check [--iceygo-exe <path>] [--json]  포터블 iceygo 런타임 자가 점검 (exit 0 정상 / 1 불일치·경고)");
        Console.WriteLine("  --bundle-verify <dist폴더|zip> [--json]         dist 번들 필수·금지 파일 + manifest MD5 검증");
        Console.WriteLine("  --rebuild-runtime-manifest <runtimeDir>         런타임 폴더 전체 파일로 manifest.json 재생성 (_src\\*.rules.json 허용)");
        Console.WriteLine("  --roundtrip <rules.json> <out.json>            GUI 로드→저장 파이프라인 무손실 왕복 검증 (출력은 별도 경로)");
        Console.WriteLine("  --shot <폴더|파일.png> [--size 1560x1000] [--profile x.json]  화면 PNG 저장");
        Console.WriteLine();
        Console.WriteLine("[공통]");
        Console.WriteLine("  --target legacy|iceygo   빌드 대상 런타임 (기본 legacy) — --gen/--check/--build/--validate/--export");
        Console.WriteLine("  --iceygo-exe <path>      --target iceygo 의 WindBot.exe 직접 참조 경로 (또는 WINDBOT_ICEYGO_EXE)");
        Console.WriteLine("  --out-dir <dir>          출력 디렉토리 (iceygo 기본: <iceygo exe 폴더>\\Executors · legacy 도 격리 빌드에 사용 가능)");
        Console.WriteLine("  --cdb-root <폴더|cdb>    읽기 전용 CDB 경로 우선순위 최상위 (--check/--build/--gen/--analyze-deck)");
        Console.WriteLine("  --json                   --runtime-check / --bundle-verify 출력을 JSON 으로");
        Console.WriteLine("  --help, -h       이 도움말");
        Console.WriteLine("  --version, -v    앱 버전/스키마 버전");
        Console.WriteLine();
        Console.WriteLine("종료 코드: 0 성공 · 1 검증 실패 · 2 사용법/인자 오류 · 3 컴파일/생성 실패 · 4 Android 금지 API · 5 JSON 형식 오류(ProfileJsonGuard)");
    }

    /// <summary>
    /// 창을 표시하지 않고 MainWindow 를 생성/레이아웃해 XAML 파싱·리소스·탭 분리·⑤ 탭 편집 동작을 검사한다.
    /// (사용자 화면을 건드리지 않는 검증용 CLI · P1-10 HeadlessMode)
    /// 사용: --uicheck [&lt;rules.json&gt;] [--only &lt;필터&gt;]
    ///   --only 는 체크 이름/ID 부분 문자열(대소문자 무시) — 예: --only B-21, --only layout, --only b65
    /// </summary>
    private static int RunUiCheck(string[] args)
    {
        try
        {
            string? profilePath = null;
            string? only = null;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--only", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length) { Console.Error.WriteLine("--only 뒤에 필터가 필요합니다"); return 2; }
                    only = args[++i];
                    continue;
                }
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --uicheck 옵션: " + a);
                    return 2;
                }
                profilePath ??= a;
            }

            var w = CreateMainWindow(headless: true);
            var loaded = false;
            if (profilePath != null)
            {
                profilePath = Path.GetFullPath(profilePath);
                loaded = w.LoadProfileFile(profilePath);
                if (!loaded) Console.WriteLine("profile=" + profilePath + " LOAD_FAILED");
            }

            // (체크 이름, 실행) — 이름에 별칭(B-xx · bxx · 키워드)을 넣어 --only 로 고를 수 있다.
            var checks = new (string Name, Func<MainWindow, List<string>> Run)[]
            {
                ("layout verifyLayout B-7", mw => mw.VerifyLayoutUi()),
                ("route B-5 verifyRoute", mw => mw.VerifyRouteUi()),
                ("freePlaySet B-15", mw => mw.VerifyFreePlaySetUi()),
                ("protectExtra B-16", mw => mw.VerifyProtectExtraUi()),
                ("chainPick B-17", mw => mw.VerifyChainPickUi()),
                ("tributeFodder B-18", mw => mw.VerifyTributeFodderUi()),
                ("b20 B-20", mw => mw.VerifyB20Ui()),
                ("b21 B-21", mw => mw.VerifyB21Ui()),
                ("resistant", mw => mw.VerifyResistantUi()),
                ("executorTypeLabel", mw => mw.VerifyExecutorTypeLabelUi()),
                ("effectPicker B-51", mw => mw.VerifyEffectPickerUi()),
                ("optionPicker B-52", mw => mw.VerifyOptionPickerUi()),
                ("effectUsed B-53", mw => mw.VerifyEffectUsedUi()),
                ("destructImmune B-54", mw => mw.VerifyDestructImmuneUi()),
                ("destructCand B-55", mw => mw.VerifyDestructCandUi()),
                ("duelLogPaths B-56", mw => mw.VerifyDuelLogPathsUi()),
                ("effectImmune B-57", mw => mw.VerifyEffectImmuneUi()),
                ("negateImmune B-58", mw => mw.VerifyNegateImmuneUi()),
                ("destroyCard B-59", mw => mw.VerifyDestroyCardUi()),
                ("routeDelete B-72", mw => mw.VerifyRouteDeleteUi()),
                ("routeAuthoritative B-73", mw => mw.VerifyRouteAuthoritativeUi()),
                ("generatedCode", mw => mw.VerifyGeneratedCodeUi()),
                ("routeSearch", mw => mw.VerifyRouteSearchUi()),
                ("routeStepPopup", mw => mw.VerifyRouteStepPopupUi()),
                ("condPreview", mw => mw.VerifyCondPreviewUi()),
                ("routeWindow", mw => mw.VerifyRouteWindowUi()),
                ("routeProbe", mw => mw.VerifyRouteProbeUi()),
                ("routeExact", mw => mw.VerifyRouteExactUi()),
                ("importJson B-61", mw => mw.VerifyImportJsonUi()),
                ("mergeProfile B-62", mw => mw.VerifyMergeProfileUi()),
                ("csharp5Verifier B-63", mw => mw.VerifyCSharp5VerifierUi()),
                ("hitLog B-65 b65", mw => mw.VerifyHitLogUi()),
                ("settingsSearch B-66", mw => mw.VerifySettingsSearchUi()),
                ("settingBadges B-67", mw => mw.VerifySettingBadgesUi()),
                ("profileJsonGuard B-68", mw => mw.VerifyProfileJsonGuardUi()),
                ("b24 B-24 prerelease", mw => mw.VerifyB24Ui()),
                // R16 신규 4종 (기존 36 + 신규 4 = 40)
                ("noopBlock R16", mw => mw.VerifyNoopBlockUi()),
                ("sideboard R16", mw => mw.VerifySideboardUi()),
                ("runtimeTarget R16", mw => mw.VerifyRuntimeTargetUi()),
                ("autoImmunity R16", mw => mw.VerifyAutoImmunityUi()),
                // R17 신규 1종 (기존 40 + 신규 1 = 41)
                ("profilePicker R17", mw => mw.VerifyProfilePickerUi())
            };

            var selected = string.IsNullOrWhiteSpace(only)
                ? checks.ToList()
                : checks.Where(c => c.Name.IndexOf(only!, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (selected.Count == 0)
            {
                Console.Error.WriteLine("--only '" + only + "' 와 일치하는 체크가 없습니다. 사용 가능: " +
                                        string.Join(", ", checks.Select(c => c.Name.Split(' ')[0]).ToArray()));
                return 2;
            }

            var needLayout = selected.Any(c => c.Name.StartsWith("layout", StringComparison.OrdinalIgnoreCase));
            if (needLayout && w.Content is FrameworkElement root)
            {
                root.Measure(new Size(1560, 1000));
                root.Arrange(new Rect(0, 0, 1560, 1000));
                root.UpdateLayout();
            }

            var problems = new List<string>();
            foreach (var chk in selected)
            {
                var total = problems.Count;
                List<string> found;
                try { found = chk.Run(w) ?? new List<string>(); }
                catch (Exception ex) { found = new List<string> { "[" + chk.Name.Split(' ')[0] + "] 예외: " + ex.GetType().Name + ": " + ex.Message }; }
                problems.AddRange(found);
                for (var i = total; i < problems.Count; i++)
                    Console.Error.WriteLine("UICHECK PROBLEM " + problems[i]);
            }

            Console.WriteLine(problems.Count == 0 ? "UICHECK OK" : "UICHECK FAIL " + problems.Count);
            if (!string.IsNullOrWhiteSpace(only))
                Console.WriteLine("only=" + only + " checks=" + selected.Count + "/" + checks.Length);
            Console.WriteLine("tabs=" + w.MainTabCount +
                              " ruleSubTabs=" + w.RuleSubTabCount +
                              " ruleSubTabsOk=" + (w.RuleSubTabsOk ? "OK" : "NG") +
                              " deckTab=" + (w.HasMainTab("덱") ? "OK" : "NG") +
                              " settingsTab=" + (w.HasMainTab("⚙ AI 설정") ? "OK" : "NG") +
                              " runtimeTab=" + (w.HasMainTab("런타임 · 검증 · 배포") ? "OK" : "NG") +
                              " controls=" + w.LayoutControlsFound + "/" + w.LayoutControlsChecked +
                              " minSize=" + w.MinWidth + "x" + w.MinHeight +
                              " routeSets=" + w.RouteSetCount(false) + "/" + w.RouteSetCount(true) +
                              " routeSteps=" + w.RouteStepCount(false) + "/" + w.RouteStepCount(true));
            Console.WriteLine("layout(min " + w.MinWidth + "x" + w.MinHeight + ") " + w.LayoutMetrics);
            Console.WriteLine("settings expandedCardH=" + Math.Round(w.SettingsExpandedHeight) +
                              " (1100x700) ruleTabsH=" + Math.Round(w.RuleTabsHeight));
            Console.WriteLine("r16 " + w.R16Metrics);
            Console.WriteLine("r17 " + w.R17Metrics);
            Console.WriteLine("routeListH=" + Math.Round(w.RouteListHeight) + " stepsH=" + Math.Round(w.StepsHeight) +
                              " (1100x700) / routeListH=" + Math.Round(w.RouteListHeightDefault) +
                              " stepsH=" + Math.Round(w.StepsHeightDefault) + " (1560x1000)");
            Console.WriteLine("trackBtn " + w.TrackButtonMetrics);
            Console.WriteLine("b14 " + w.B14Metrics);
            Console.WriteLine("b15 " + w.B15Metrics);
            Console.WriteLine("b16 " + w.B16Metrics);
            Console.WriteLine("b17 " + w.B17Metrics);
            Console.WriteLine("b18 " + w.B18Metrics);
            Console.WriteLine("b20 " + w.B20Metrics);
            Console.WriteLine("b21 " + w.B21Metrics);
            Console.WriteLine("b49 " + w.B49Metrics);
            Console.WriteLine("b50 " + w.B50Metrics);
            Console.WriteLine("b24 " + w.B24Metrics);
            Console.WriteLine("profile=" + (profilePath == null ? "(없음)" : Path.GetFileName(profilePath) + (loaded ? " OK" : " FAIL")) +
                              " summary=\"" + w.RuleSummaryText + "\"");
            return problems.Count == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("UICHECK FAIL " + ex);
            return 2;
        }
    }

    /// <summary>
    /// MainWindow 생성 어댑터 — P1-10: headless 일 때 (bool) 생성자 또는 HeadlessMode 속성을 리플렉션으로 적용한다.
    /// (ui-ux-fixer 가 MainWindow(bool headless) 생성자 또는 writable HeadlessMode 속성을 추가하면 자동 연결)
    /// </summary>
    private static MainWindow CreateMainWindow(bool headless)
    {
        if (!headless) return new MainWindow();
        try
        {
            var ctor = typeof(MainWindow).GetConstructor(new[] { typeof(bool) });
            if (ctor != null) return (MainWindow)ctor.Invoke(new object[] { true });
            var w = new MainWindow();
            var prop = typeof(MainWindow).GetProperty("HeadlessMode", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (prop != null && prop.CanWrite && prop.PropertyType == typeof(bool)) prop.SetValue(w, true);
            return w;
        }
        catch
        {
            return new MainWindow();
        }
    }

    /// <summary>
    /// 창을 띄우지 않고 리플레이(.yrpX)를 파싱해 ⑤ 전개 루트 추출 결과를 콘솔에 출력한다.
    /// 사용: --replay &lt;파일&gt; [내쪽 0|1] [EDOPro폴더]
    /// </summary>
    private static int RunReplay(string[] args)
    {
        try
        {
            if (args.Length < 2) return UsageError("--replay <파일.yrpX> [내쪽 0|1] [EDOPro폴더]");
            var path = Path.GetFullPath(args[1]);
            var side = -1;
            if (args.Length >= 3 && int.TryParse(args[2], out var s) && (s == 0 || s == 1)) side = s;

            // 카드명 조회용 cdb (없어도 파싱은 계속)
            var edopro = args.Length >= 4 ? Path.GetFullPath(args[3]) : AppSettings.Load().EdoproPath;
            if (!string.IsNullOrWhiteSpace(edopro) && Directory.Exists(edopro))
            {
                var windbot = Path.Combine(edopro, "WindBot");
                if (!Directory.Exists(windbot)) windbot = edopro;
                var cands = CardDatabase.FindCandidates(windbot);
                if (cands.Count > 0) CardDatabase.Instance.OpenMany(cands);
            }

            ReplayFile replay;
            try { replay = ReplayParser.Parse(path); }
            catch (ReplayFormatException ex)
            {
                Console.Error.WriteLine("REPLAY FAIL " + ex.Message);
                return 2;
            }

            Console.WriteLine("FILE " + path);
            Console.WriteLine("flags=0x" + replay.Flags.ToString("X") + " extended=" + replay.ExtendedHeader +
                              " duelFlags=0x" + replay.DuelFlags.ToString("X") + " singleMode=" + replay.IsSingleMode);
            Console.WriteLine("compressed=" + replay.Compressed + " decompressed=" + replay.DecompressedBytes +
                              "B compressedSize=" + replay.CompressedBytes + "B");
            Console.WriteLine("players=" + replay.PlayerSummary);
            Console.WriteLine("packets=" + replay.PacketCount + " turns=" + replay.TurnCount +
                              " streamOffset=" + replay.StreamOffset + " total=" + new FileInfo(path).Length +
                              "B remaining=" + replay.TrailingBytes + "B");
            Console.WriteLine("cdb=" + CardDatabase.Instance.Paths.Count);

            // 메시지 종류 분포 (메시지 ID 표 검증용)
            var hist = new SortedDictionary<int, int>();
            foreach (var p in replay.Packets)
            {
                hist.TryGetValue(p.Message, out var c);
                hist[p.Message] = c + 1;
            }
            Console.WriteLine("histogram:");
            foreach (var kv in hist)
                Console.WriteLine("  " + kv.Key.ToString("X2") + " " + ReplayMsg.Name((byte)kv.Key).PadRight(24) + kv.Value);

            if (side < 0) side = ReplayRouteExtractor.GuessMySide(replay);
            for (var i = 0; i < replay.PlayerNames.Length; i++)
                Console.WriteLine("side " + i + " = " + replay.PlayerNames[i] + (i == side ? "   <= 내 쪽" : ""));

            var extraction = ReplayRouteExtractor.Extract(replay, side);
            Console.WriteLine("myTurns=" + extraction.MyTurnCount + " ignoredTurns(3턴째 이후)=" + extraction.IgnoredTurnCount);
            foreach (var a in extraction.Actions)
                Console.WriteLine("  " + a.Turn + "턴 [" + a.TrackLabel + "] " + a.Card + " " +
                                  (a.CardName.Length > 0 ? a.CardName : "(이름없음)") + " → " + a.Action +
                                  " (" + a.ActionLabel + ")" + (a.Note.Length > 0 ? "  # " + a.Note : ""));

            Console.WriteLine("SUMMARY " + extraction.Summary);

            // 단계 모델 → 코드 생성 왕복 확인 (규칙 JSON 없이도 검증 가능)
            var first = ReplayRouteExtractor.ToRouteSteps(extraction.OfTrack("first"));
            var second = ReplayRouteExtractor.ToRouteSteps(extraction.OfTrack("second"));
            var profile = new AiProfile { Engine = "ReplayProbe" };
            var setFirst = new RouteSet { Name = "리플레이", IsDefault = true };
            foreach (var st in first) setFirst.Steps.Add(st);
            profile.Routes.Add(setFirst);
            if (second.Count > 0)
            {
                var setSecond = new RouteSet { Name = "리플레이", IsDefault = true };
                foreach (var st in second) setSecond.Steps.Add(st);
                profile.RoutesSecond.Add(setSecond);
            }
            var src = RuleCodeGen.Generate(profile);
            Console.WriteLine("codegen=OK routes=" + profile.Routes.Count + " routesSecond=" + profile.RoutesSecond.Count +
                              " firstSteps=" + first.Count + " secondSteps=" + second.Count +
                              " bytes=" + src.Length +
                              " hasSelectFirst=" + src.Contains("SelectRouteFirst") +
                              " hasFirstStep0=" + src.Contains("RouteFirst0Step0_R1") +
                              " hasSecondStep0=" + src.Contains("RouteSecond0Step0_R1"));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.Message);
            return 3;
        }
    }

    /// <summary>
    /// 루트 스키마 왕복 검사 (화면 없음).
    /// 구형 단일 루트(route/routeSecond) JSON 을 읽어 routes/routesSecond 로 이관되는지,
    /// 저장 → 재읽기에서 벌 수가 유지되는지 콘솔로 확인한다.
    /// </summary>
    private static int RunRouteTest(string[] args)
    {
        try
        {
            if (args.Length < 2) return UsageError("--routetest <rules.json> [<out.json>]");
            var path = Path.GetFullPath(args[1]);
            if (!File.Exists(path)) { Console.Error.WriteLine("파일 없음: " + path); return 2; }
            var text = File.ReadAllText(path);
            if (!ProfileJsonGuard.IsEditorProfile(text, out var guardErr))
            {
                Console.Error.WriteLine("RULES FORMAT ERROR: " + guardErr + " (" + path + ")");
                return 5;
            }
            // P2-6: 기본 출력 경로는 D: 우선(D:\rea-out\_probe), 없으면 Temp
            var outPath = args.Length >= 3
                ? Path.GetFullPath(args[2])
                : Path.Combine(DefaultProbeDir(), "route-roundtrip.json");

            var p = JsonSerializer.Deserialize<AiProfile>(text, WindBotProject.JsonOpts);
            if (p == null) { Console.Error.WriteLine("JSON 파싱 실패: " + path); return 2; }

            Console.WriteLine("FILE " + path);
            Console.WriteLine("before: legacyRoute=" + (p.Route == null ? "null" : p.Route.Count.ToString()) +
                              " legacyRouteSecond=" + (p.RouteSecond == null ? "null" : p.RouteSecond.Count.ToString()) +
                              " routes=" + p.Routes.Count + " routesSecond=" + p.RoutesSecond.Count +
                              " choices=" + (p.Choices == null ? 0 : p.Choices.Count) + " choiceConds=" + ChoiceCondTotal(p) +
                              " sameNameAliases=" + p.SameNameAliases);

            RuleMigration.Normalize(p);
            Console.WriteLine("after:  routes=" + ProfileSummary(p.Routes) + " routesSecond=" + ProfileSummary(p.RoutesSecond));
            Console.WriteLine("legacyCleared=" + (p.Route == null && p.RouteSecond == null));

            File.WriteAllText(outPath, JsonSerializer.Serialize(p, WindBotProject.JsonOpts), new System.Text.UTF8Encoding(false));
            var saved = File.ReadAllText(outPath);
            Console.WriteLine("saved=" + outPath + " bytes=" + saved.Length +
                              " hasLegacyKey=" + (saved.Contains("\"route\":") || saved.Contains("\"routeSecond\":")));

            var back = JsonSerializer.Deserialize<AiProfile>(File.ReadAllText(outPath), WindBotProject.JsonOpts);
            if (back == null) { Console.Error.WriteLine("재읽기 실패: " + outPath); return 3; }
            RuleMigration.Normalize(back);
            Console.WriteLine("reload: routes=" + ProfileSummary(back.Routes) + " routesSecond=" + ProfileSummary(back.RoutesSecond) +
                              " choices=" + (back.Choices == null ? 0 : back.Choices.Count) + " choiceConds=" + ChoiceCondTotal(back) +
                              " sameNameAliases=" + back.SameNameAliases + " hasKey=" + saved.Contains("\"sameNameAliases\":"));

            var ok = back.Routes.Count == p.Routes.Count
                     && back.RoutesSecond.Count == p.RoutesSecond.Count
                     && back.Routes.Sum(s => s.Steps.Count) == p.Routes.Sum(s => s.Steps.Count)
                     && back.RoutesSecond.Sum(s => s.Steps.Count) == p.RoutesSecond.Sum(s => s.Steps.Count)
                     && ChoiceCondTotal(back) == ChoiceCondTotal(p)
                     && back.SameNameAliases == p.SameNameAliases
                     && back.Routes.Zip(p.Routes).All(z => z.First.IsDefault == z.Second.IsDefault
                                                          && z.First.Conditions.Count == z.Second.Conditions.Count);

            Console.WriteLine(ok ? "ROUTETEST OK" : "ROUTETEST FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.Message);
            return 4;
        }
    }

    private static string ProfileSummary(IEnumerable<RouteSet>? sets) =>
        "[" + string.Join(" | ", (sets ?? Enumerable.Empty<RouteSet>())
            .Select(s => (string.IsNullOrWhiteSpace(s.Name) ? "(무명)" : s.Name)
                         + (s.IsDefault ? "*" : "") + " c" + s.Conditions.Count + " s" + s.Steps.Count)) + "]";

    /// <summary>② 선택 규칙의 조건 총 개수 (JSON 왕복 검사용 — B-6)</summary>
    private static int ChoiceCondTotal(AiProfile? p) =>
        (p?.Choices ?? new List<ChoiceRule>()).Sum(c => (c == null || c.Conditions == null) ? 0 : c.Conditions.Count);

    /// <summary>
    /// P2-6 (2026-12-22): 덱 저장/재읽기 왕복 검사 — **라이브 WindBot\Decks 를 오염시키지 않도록**
    /// 임시 폴더(D:\rea-out\_probe\decktest\run-…, D: 없으면 %TEMP%)에서 수행하고 종료 시 삭제한다.
    /// </summary>
    private static int RunDeckTest(string[] args)
    {
        var baseDir = Path.Combine(DefaultProbeDir(), "decktest");
        var tempRoot = Path.Combine(baseDir, "run-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        try
        {
            Directory.CreateDirectory(tempRoot);
            Console.WriteLine("TEMP " + tempRoot + "  (라이브 Decks 폴더 사용 안 함)");
            var project = new WindBotProject(tempRoot);
            const string name = "ZZEditorTest";
            project.WriteDeck(name, "#created by test\n#main\n11111111\n11111111\n\n#extra\n22222222\n\n!side\n33333333\n33333333\n");
            var back = project.ReadDeck(name);
            var ok1 = back.Contains("11111111") && back.Contains("22222222") && back.Contains("33333333");
            Console.WriteLine("write/read: " + (ok1 ? "PASS" : "FAIL") + "  (" + project.DeckPath(name) + ")");

            project.WriteDeck(name, back.Replace("11111111", "87654321"));
            var back2 = project.ReadDeck(name);
            var ok2 = back2.Contains("87654321") && !back2.Contains("11111111");
            Console.WriteLine("update: " + (ok2 ? "PASS" : "FAIL"));

            var listed = project.ListDecks().Contains("AI_" + name + ".ydk");
            Console.WriteLine("listed: " + (listed ? "PASS" : "FAIL") + "  count=" + project.ListDecks().Length);

            var counts = WindBotProject.CountDeck(back2);
            var ok3 = counts.main == 2 && counts.extra == 1 && counts.side == 2;
            Console.WriteLine($"counts: main={counts.main} extra={counts.extra} side={counts.side}  (기대 2/1/2) " + (ok3 ? "PASS" : "FAIL"));

            File.Delete(project.DeckPath(name));
            Console.WriteLine("cleanup: " + (File.Exists(project.DeckPath(name)) ? "FAIL" : "PASS"));
            return ok1 && ok2 && listed && ok3 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.Message);
            return 2;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }

    /// <summary>P2-6: 임시/프로브 출력 기본 폴더 — D: 우선(D:\rea-out\_probe), 없으면 Temp.</summary>
    private static string DefaultProbeDir()
    {
        try
        {
            if (Directory.Exists("D:\\"))
            {
                var dir = @"D:\rea-out\_probe";
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
        catch { }
        return Path.GetTempPath();
    }

    /// <summary>CDB 0개 경고 — 같은 이름 카드 별칭(sameNameAliases)이 조용히 축소되는 것을 막기 위해 명시적으로 경고한다.</summary>
    private static void WarnIfNoCdb(int cdbCount)
    {
        if (cdbCount > 0) return;
        Console.WriteLine("WARN CDB 0개 — cards.cdb 를 찾지 못했습니다. 같은 이름 카드 별칭(sameNameAliases)이 자기 자신만으로 축소됩니다. --cdb-root <cdb폴더|파일> 로 지정하세요.");
    }

    private static int RunDbScan(string windBotRoot)
    {
        var candidates = CardDatabase.FindCandidates(windBotRoot);
        Console.WriteLine("candidates=" + candidates.Count);
        foreach (var c in candidates) Console.WriteLine("  " + c);

        if (!CardDatabase.Instance.OpenMany(candidates))
        {
            Console.Error.WriteLine("DB 열기 실패");
            return 1;
        }
        Console.WriteLine("opened=" + CardDatabase.Instance.Paths.Count);
        var rows = CardDatabase.Instance.Search("푸른 눈", 5);
        foreach (var r in rows) Console.WriteLine($"  hit {r.Id} {r.Name} [{r.Source}]");
            // B-28: 에라타 전 카드 숨김/표시 확인
            var preHidden = CardDatabase.Instance.Search("Pre-Errata", 500);
            CardDatabase.ShowPreErrata = true;
            var preShown = CardDatabase.Instance.Search("Pre-Errata", 500);
            CardDatabase.ShowPreErrata = false;
            Console.WriteLine("B-28 pre-errata hidden=" + preHidden.Count + " shown=" + preShown.Count +
                              " isPreName=" + CardDatabase.IsPreErrataName("Firewall Dragon (Pre-Errata)") +
                              " normalName=" + CardDatabase.IsPreErrataName("Firewall Dragon"));
        Console.WriteLine("name(89631139)=" + CardDatabase.Instance.NameOf(89631139));
        Console.WriteLine("idOf(푸른 눈의 백룡)=" + CardDatabase.Instance.FindIdByName("푸른 눈의 백룡"));
        // B-12: 같은 이름 카드(대체 일러/재록) 그룹
        var ogre = CardDatabase.Instance.AliasesOf(59438930);
        Console.WriteLine("aliases(59438930)=" + string.Join(", ", ogre.Select(x => x.ToString()).ToArray()) +
                          "  name=" + CardDatabase.Instance.NameOf(59438930) +
                          "  groups=" + CardDatabase.Instance.AliasGroupCount);
        CardDatabase.Instance.Close();
        return 0;
    }

    /// <summary>
    /// 프리릴리즈 → 정규 카드 ID 검사 (화면 없음 · 파일 쓰기 없음 — <c>--convert</c> 도 미리보기만).
    /// 사용: --prerelease &lt;EDOPro폴더|rules.json|*.ydk&gt; [--convert] [--edopro &lt;폴더&gt;] [--limit N]
    /// </summary>
    private static int RunPreRelease(string[] args)
    {
        try
        {
            string? target = null, edoproOpt = null, deckOpt = null;
            var convert = false;
            var limit = 20;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--convert", StringComparison.OrdinalIgnoreCase)) { convert = true; continue; }
                if (string.Equals(a, "--edopro", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { edoproOpt = args[++i]; continue; }
                if (string.Equals(a, "--limit", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { int.TryParse(args[++i], out limit); continue; }
                if (string.Equals(a, "--deck", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { deckOpt = args[++i]; continue; }
                target ??= a;
            }
            if (string.IsNullOrWhiteSpace(target))
            {
                Console.Error.WriteLine("사용: --prerelease <EDOPro폴더|rules.json|*.ydk> [--convert] [--edopro <폴더>] [--deck <*.ydk>] [--limit N]");
                return 2;
            }

            var path = Path.GetFullPath(target);
            var edopro = ResolveEdopro(edoproOpt, path);
            if (string.IsNullOrWhiteSpace(edopro))
            {
                Console.Error.WriteLine("EDOPro 폴더를 찾지 못했습니다 — --edopro <폴더> 로 지정하세요.");
                return 3;
            }

            Console.WriteLine("EDOPRO " + edopro);
            var catalog = PreReleaseCatalog.Instance;
            if (!catalog.ScanNow(edopro!))
            {
                Console.Error.WriteLine("스캔 실패: " + PreReleaseCatalog.RepositoriesOf(edopro!));
                return 4;
            }
            var repos = PreReleaseCatalog.RepositoriesOf(edopro!);
            Console.WriteLine("REPOS " + repos);
            Console.WriteLine("FILES pre=" + catalog.PreFileCount + " official=" + catalog.OfficialFileCount +
                              " translation=" + catalog.TranslationFileCount);
            Console.WriteLine("CARDS preRows=" + catalog.PreRowCount + " preIds=" + catalog.PreCardCount +
                              " convertible=" + catalog.ConvertibleCount +
                              " cache=" + (catalog.FromCache ? "hit" : "miss") + " " + catalog.ScanMs + "ms");
            Console.WriteLine("CACHEFILE " + PreReleaseCatalog.CachePath);

            // 카드 이름 조회용 cdb (읽기 전용)
            var windbot = Path.Combine(edopro!, "WindBot");
            var cdb = EnsureCardDatabase(Directory.Exists(windbot) ? windbot : edopro!);
            Console.WriteLine("CDB " + cdb);

            // 1) 폴더만 준 대상 → 통계 + 매핑 샘플
            if (Directory.Exists(path))
            {
                var maps = catalog.Mappings();
                Console.WriteLine("MAPPINGS " + maps.Count + "쌍 (앞 " + Math.Min(limit, maps.Count) + "개)");
                foreach (var kv in maps.Take(limit))
                    Console.WriteLine("  " + kv.Key + " → " + string.Join(", ", kv.Value.Select(v => v.ToString()).ToArray()) +
                                      "   (" + NameOfCard(kv.Key) + ")");
                Console.WriteLine("SUMMARY pre=" + catalog.PreCardCount + " convertible=" + catalog.ConvertibleCount);
                return 0;
            }

            if (!File.Exists(path)) { Console.Error.WriteLine("파일 없음: " + path); return 5; }

            // 2) 덱(.ydk) 검사
            if (path.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase))
            {
                var text = File.ReadAllText(path);
                var ids = PreReleaseConverter.DeckIds(text);
                Console.WriteLine("DECK " + Path.GetFileName(path) + " ids=" + ids.Count +
                                  " counts=" + FormatCounts(text));
                var nameMap = PreReleaseConverter.OrphanNameMap(text);
                var deckNames = PreReleaseConverter.DeckNames(text);
                PrintOrphanMap(nameMap, deckNames);
                return CheckIds(ids, catalog, convert, path, text, null, nameMap, deckNames);
            }

            // 3) 규칙 프로필(.json) 검사 (+ 같은 엔진의 덱)
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                var profile = JsonSerializer.Deserialize<AiProfile>(File.ReadAllText(path), WindBotProject.JsonOpts);
                if (profile == null) { Console.Error.WriteLine("JSON 파싱 실패: " + path); return 6; }
                RuleMigration.Normalize(profile);

                var deckPath = !string.IsNullOrWhiteSpace(deckOpt) ? deckOpt : FindDeckFor(edopro!, profile.Engine);
                var deckText = deckPath != null && File.Exists(deckPath) ? File.ReadAllText(deckPath) : null;
                Console.WriteLine("PROFILE " + Path.GetFileName(path) + " engine=" + profile.Engine +
                                  " actions=" + profile.Actions.Count + " choices=" + profile.Choices.Count +
                                  " forbids=" + profile.Forbids.Count + " triggers=" + (profile.Triggers.Count + profile.OppTriggers.Count) +
                                  " routes=" + profile.Routes.Count + "/" + profile.RoutesSecond.Count);
                Console.WriteLine("DECKFILE " + (deckText == null ? "(없음)" : deckPath!));
                var nameMap = PreReleaseConverter.OrphanNameMap(deckText);
                var deckNames = PreReleaseConverter.DeckNames(deckText);
                PrintOrphanMap(nameMap, deckNames);
                var ids = PreReleaseConverter.CollectIds(profile);
                if (deckText != null) ids.AddRange(PreReleaseConverter.DeckIds(deckText));
                var distinct = ids.Distinct().OrderBy(x => x).ToList();
                return CheckIds(distinct, catalog, convert, path, deckText, profile, nameMap, deckNames);
            }

            Console.Error.WriteLine("지원하지 않는 대상: " + path + " (EDOPro 폴더 / rules.json / *.ydk)");
            return 7;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex);
            return 8;
        }
    }

    /// <summary>--prerelease 대상 경로에서 EDOPro 폴더를 추정한다 (D:\edopro\WindBot\Executors\_src\x.json 등).</summary>
    private static string? ResolveEdopro(string? explicitPath, string target)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && Directory.Exists(explicitPath)) return Path.GetFullPath(explicitPath);
        if (Directory.Exists(target) && Directory.Exists(Path.Combine(target, "repositories"))) return target;

        var p = target;
        for (var i = 0; i < 6 && !string.IsNullOrEmpty(p); i++)
        {
            if (Directory.Exists(Path.Combine(p, "repositories"))) return p;
            p = Path.GetDirectoryName(p) ?? "";
        }
        var saved = AppSettings.Load().EdoproPath;
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved)) return saved;
        return null;
    }

    private static string? FindDeckFor(string edopro, string engine)
    {
        if (string.IsNullOrWhiteSpace(engine)) return null;
        var decks = Path.Combine(edopro, "WindBot", "Decks");
        var path = Path.Combine(decks, "AI_" + engine + ".ydk");
        return File.Exists(path) ? path : null;
    }

    private static string FormatCounts(string deckText)
    {
        var (m, x, s) = WindBotProject.CountDeck(deckText);
        return m + "/" + x + "/" + s;
    }

    private static string NameOfCard(int id)
    {
        var name = PreReleaseCatalog.Instance.NameOf(id);
        if (name.Length > 0) return name;
        return CardDatabase.Instance.NameOf(id);
    }

    /// <summary>2026-11-29: 9자리 orphan ID 의 이름 매칭 결과 출력</summary>
    private static void PrintOrphanMap(IReadOnlyDictionary<int, int> map, IReadOnlyDictionary<int, string>? names)
    {
        if (map.Count == 0) return;
        Console.WriteLine("ORPHAN " + map.Count + "종 (덱 주석 이름 → 정규 ID)");
        foreach (var kv in map.OrderBy(k => k.Key))
        {
            var nm = names != null && names.TryGetValue(kv.Key, out var s) ? s : NameOfCard(kv.Key);
            Console.WriteLine("  " + kv.Key + " → " + kv.Value + "   (" + nm + ")");
        }
    }

    /// <summary>ID 목록의 프리릴리즈 여부를 출력하고 요약한다. --convert 면 변환 미리보기(파일 쓰기 없음).</summary>
    private static int CheckIds(List<int> ids, PreReleaseCatalog catalog, bool convert,
                                string target, string? deckText, AiProfile? profile,
                                IReadOnlyDictionary<int, int>? nameMap = null,
                                IReadOnlyDictionary<int, string>? names = null)
    {
        var lookup = PreReleaseConverter.Compose(catalog.OfficialId, nameMap);
        Console.WriteLine("CHECK ids=" + ids.Count);
        var pre = new List<int>();
        var convertible = new List<int>();
        foreach (var id in ids)
        {
            var state = catalog.StateOf(id);
            if (state == ReleaseState.PreRelease || state == ReleaseState.PreReleaseConvertible)
            {
                pre.Add(id);
                if (state == ReleaseState.PreReleaseConvertible) convertible.Add(id);
            }
            else if (state == ReleaseState.Unknown && nameMap != null && nameMap.ContainsKey(id))
            {
                // 덱 주석 이름으로 정규 카드를 찾은 9자리 orphan ID
                pre.Add(id);
                convertible.Add(id);
                Console.WriteLine("  " + id + "  이름 매칭 → " + lookup(id) + "  (" + (names != null && names.TryGetValue(id, out var nn) ? nn : NameOfCard(id)) + ")");
                continue;
            }
            if (state == ReleaseState.Official && ids.Count > 60) continue;   // 목록이 길면 정규는 요약만
            Console.WriteLine("  " + id + "  " + catalog.Describe(id));
        }

        Console.WriteLine("PRE " + pre.Count + " (변환 가능 " + convertible.Count + ")");
        foreach (var id in convertible)
            Console.WriteLine("  변환가능 " + id + " → " + lookup(id) + "   (" + (names != null && names.TryGetValue(id, out var sn) ? sn : NameOfCard(id)) + ")");

        if (convert)
        {
            Console.WriteLine("PREVIEW (파일 쓰기 없음)");
            if (profile != null)
            {
                var plan = PreReleaseConverter.Build(profile, deckText);
                foreach (var c in plan.Changes) Console.WriteLine("  " + c.Display);
                Console.WriteLine("SUMMARY " + plan.Summary + " · 총 " + plan.Changes.Count + "건");
            }
            else if (deckText != null)
            {
                var changes = new List<PreIdChange>();
                PreReleaseConverter.ConvertDeck(deckText, lookup, changes, nameMap == null ? null : new HashSet<int>(nameMap.Keys));
                foreach (var c in changes) Console.WriteLine("  " + c.Display);
                Console.WriteLine("SUMMARY 덱 " + changes.Count + "장");
            }
            else Console.WriteLine("  (변환 대상 없음)");
        }

        Console.WriteLine("TARGET " + Path.GetFileName(target) + " ids=" + ids.Count +
                          " pre=" + pre.Count + " convertible=" + convertible.Count);
        return 0;
    }

    /// <summary>
    /// 2026-11-01: `--effectdesc &lt;카드ID&gt; [EDOPro폴더]` — 카드의 효과번호(desc)와 설명 문자열(strN)을 출력.
    /// 효과번호는 `(카드ID &lt;&lt; 20) | n` 이라 사람이 읽기 어려워서, cdb `texts.strN` 을 함께 보여준다.
    /// </summary>
    private static int RunEffectDesc(string[] args)
    {
        if (args.Length < 2) return UsageError("--effectdesc <카드ID> [EDOPro폴더]");
        int cardId;
        if (!int.TryParse(args[1], out cardId) || cardId <= 0)
        {
            Console.Error.WriteLine("카드ID 가 올바르지 않습니다: " + args[1]);
            return 2;
        }

        var root = args.Length >= 3 ? Path.GetFullPath(args[2]) : @"D:\edopro";
        var cdbs = new List<string>();
        if (Directory.Exists(Path.Combine(root, "expansions")))
            cdbs.AddRange(Directory.GetFiles(Path.Combine(root, "expansions"), "*.cdb"));
        var repo = Path.Combine(root, "repositories");
        if (Directory.Exists(repo))
            cdbs.AddRange(Directory.GetFiles(repo, "*.cdb", SearchOption.AllDirectories));
        if (cdbs.Count == 0) { Console.Error.WriteLine("cdb 를 찾지 못했습니다: " + root); return 1; }

        if (!CardDatabase.Instance.OpenMany(cdbs)) { Console.Error.WriteLine("DB 열기 실패"); return 1; }
        var info = CardDatabase.Instance.Info(cardId);
        if (info == null) { Console.Error.WriteLine("카드를 찾지 못했습니다: " + cardId); return 3; }

        Console.WriteLine(info.Id + " " + info.Name);
        Console.WriteLine("  desc = " + OneLineText(info.Desc));
        var any = false;
        for (var n = 0; n < 16; n++)
        {
            var text = CardDatabase.Instance.EffectText(cardId, n);
            if (string.IsNullOrWhiteSpace(text)) continue;
            any = true;
            var value = ((long)cardId << 20) | (long)n;
            Console.WriteLine("  #" + n + " = " + value + "  ·  " + OneLineText(text));
        }
        if (!any) Console.WriteLine("  (strN 없음 — aux.Stringid 설명이 없는 카드)");
        return 0;
    }

    private static string OneLineText(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = s.Replace("\r", " ").Replace("\n", " ");
        while (t.IndexOf("  ", StringComparison.Ordinal) >= 0) t = t.Replace("  ", " ");
        return t.Trim();
    }

    /// <summary>
    /// 2026-11-02: `--check &lt;rules.json&gt; [EDOPro폴더]` — 생성 코드를 **csc v4.0 으로 컴파일 검증만** 한다(파일 쓰기 없음).
    /// </summary>
    private static int RunCheck(string[] args)
    {
        try
        {
            string? pathArg = null, rootArg = null, cdbRootArg = null;
            var allowUnsafe = false;
            var target = BuildTarget.Legacy;
            string? iceygoExe = null, outDir = null;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--allow-android-unsafe", StringComparison.OrdinalIgnoreCase)) { allowUnsafe = true; continue; }
                if (string.Equals(a, "--cdb-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { cdbRootArg = args[++i]; continue; }
                if (TryParseTargetFlag(args, ref i, ref target, ref iceygoExe, ref outDir)) continue;
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --check 옵션: " + a);
                    return 2;
                }
                if (pathArg == null) pathArg = a;
                else if (rootArg == null) rootArg = a;
                else { Console.Error.WriteLine("인자가 너무 많습니다: " + a); return 2; }
            }
            if (string.IsNullOrWhiteSpace(pathArg)) return UsageError("--check <rules.json> [<EDOPro폴더>] [--cdb-root <폴더|cdb>] [--allow-android-unsafe]");
            var path = Path.GetFullPath(pathArg);
            if (!File.Exists(path)) { Console.Error.WriteLine("파일 없음: " + path); return 2; }

            // P1-2: ProfileLoader(ProfileJsonGuard + 역직렬화 + 마이그레이션 + 기본 유효성) — 분석 덤프/비규칙 JSON 차단 (exit 5)
            if (!ProfileLoader.Read(path, out var p, out var guardErr) || p == null)
            {
                Console.Error.WriteLine("RULES FORMAT ERROR: " + guardErr + " (" + path + ")");
                return 5;
            }

            var root = !string.IsNullOrWhiteSpace(rootArg) ? Path.GetFullPath(rootArg!) : (AppSettings.Load().EdoproPath ?? "");
            var windbot = Path.Combine(root, "WindBot");
            if (!Directory.Exists(windbot) && Directory.Exists(root) && File.Exists(Path.Combine(root, "WindBot.exe"))) windbot = root;
            if (!Directory.Exists(windbot) && target == BuildTarget.Iceygo)
            {
                // R16: 포터블/클린 환경 — 전용 런타임(iceygo exe 폴더)을 프로젝트 루트로 사용한다 (EDOPro WindBot 폴더 불필요)
                var iceExe = PluginBuilder.ResolveIceygoExe(null, iceygoExe);
                if (!string.IsNullOrWhiteSpace(iceExe) && File.Exists(iceExe))
                {
                    var d = Path.GetDirectoryName(Path.GetFullPath(iceExe!));
                    if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d)) windbot = d!;
                }
                else if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
                {
                    windbot = root;   // 프로젝트 루트를 그대로 cwd/루트로 (검증기는 ExecutorBase.dll 을 보지 않는다)
                }
            }
            if (!Directory.Exists(windbot)) { Console.Error.WriteLine("WindBot 폴더 없음: " + windbot); return 2; }
            var project = new WindBotProject(windbot) { Target = target };

            var cdbCount = EnsureCardDatabase(project.Target == BuildTarget.Legacy ? windbot : null, cdbRootArg);
            WarnIfNoCdb(cdbCount);
            Console.WriteLine("CDB " + cdbCount + " aliases=" + CardDatabase.Instance.AliasGroupCount +
                              (LastCdbSource != null ? " source=" + LastCdbSource.Label : ""));

            var cls = RuleCodeGen.ClassName(p.Engine);
            var src = RuleCodeGen.Generate(p, target);
            foreach (var w in RuleCodeGen.Warnings) Console.WriteLine("WARN " + w);
            Console.WriteLine("engine=" + p.Engine + " cls=" + cls + " lines=" + src.Split('\n').Length +
                              " actions=" + p.Actions.Count + " choices=" + p.Choices.Count + " forbids=" + p.Forbids.Count);
            if (target == BuildTarget.Iceygo) Console.WriteLine("target=iceygo");

            var r = CSharp5Verifier.Verify(project, src, cls, target, iceygoExe);
            foreach (var d in r.Items) Console.Error.WriteLine("  " + d);
            var warn = CSharp5Verifier.ScanForbiddenApis(src);
            foreach (var w in warn) Console.WriteLine("  [android] " + w);
            var androidOk = warn.Count == 0 || !p.AndroidSafeCheck || allowUnsafe;
            if (!androidOk) Console.Error.WriteLine("  → 안드로이드에서 죽는 API 입니다(게이트). --allow-android-unsafe 로 무시할 수 있습니다.");
            Console.WriteLine(r.Ok ? "CHECK OK (C#5)" : ("CHECK FAIL " + r.Items.Count));
            if (!r.Ok) return 3;
            return androidOk ? 0 : 4;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("CHECK ERROR " + ex.GetType().Name + ": " + ex.Message);
            return 9;
        }
    }

    /// <summary>
    /// 2026-11-02: `--scaffold &lt;executor.cs&gt; [out.json] [전역CardId소스]`
    /// WindBot 실행기를 우리 규칙 JSON 으로 변환한다(AddExecutor → 행동, 커스텀 handler → RawBody, 나머지 → RawMembers).
    /// </summary>
    private static int RunScaffold(string[] args)
    {
        try
        {
            if (args.Length < 2) return UsageError("--scaffold <executor.cs> [out.json] [전역CardId소스]");
            var src = Path.GetFullPath(args[1]);
            if (!File.Exists(src)) { Console.Error.WriteLine("파일 없음: " + src); return 2; }
            var outPath = args.Length >= 3 ? Path.GetFullPath(args[2]) : Path.ChangeExtension(src, ".rules.json");
            var gids = args.Length >= 4 ? args[3] : @"D:\rea-out\gh\IceYGO__windbot\Game\AI\DefaultExecutor.cs";

            var r = ExecutorScaffolder.Scaffold(src, gids);
            foreach (var line in r.Log) Console.WriteLine("  " + line);
            if (!r.Ok || r.Profile == null) { Console.Error.WriteLine("SCAFFOLD FAIL"); return 3; }

            var json = JsonSerializer.Serialize(r.Profile, WindBotProject.JsonOpts);
            File.WriteAllText(outPath, json, new System.Text.UTF8Encoding(false));
            Console.WriteLine("OK " + outPath);

            var csOut = Path.ChangeExtension(outPath, ".cs");
            var code = RuleCodeGen.Generate(r.Profile);
            File.WriteAllText(csOut, code, new System.Text.UTF8Encoding(false));
            foreach (var w in RuleCodeGen.Warnings) Console.WriteLine("  warn: " + w);
            Console.WriteLine("GEN " + csOut + "  (" + code.Split('\n').Length + "줄)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("SCAFFOLD ERROR " + ex.GetType().Name + ": " + ex.Message);
            return 9;
        }
    }

    private static int RunDbInfo(string path)
    {
        try
        {
            if (!CardDatabase.Instance.OpenMany(new[] { path }))
            {
                Console.Error.WriteLine("DB 열기 실패: " + path);
                return 1;
            }
            var rows = CardDatabase.Instance.Search("", 5);
            Console.WriteLine("DB: " + path);
            Console.WriteLine("rows(sample)=" + rows.Count);
            foreach (var r in rows)
                Console.WriteLine("  " + r.Id + "  " + r.Name + "  ATK " + r.Atk);
            var sample = CardDatabase.Instance.Info(89631139);
            if (sample != null)
                Console.WriteLine("89631139 -> " + sample.Name + " | " + (sample.Desc.Length > 60 ? sample.Desc.Substring(0, 60) + "..." : sample.Desc));
            CardDatabase.Instance.Close();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.Message);
            return 2;
        }
    }

    private static int RunGenSource(string[] args)
    {
        try
        {
            var target = BuildTarget.Legacy;
            string? iceygoExe = null, outDir = null, cdbRootArg = null;
            var pos = new List<string>();
            for (var i = 1; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--cdb-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { cdbRootArg = args[++i]; continue; }
                if (TryParseTargetFlag(args, ref i, ref target, ref iceygoExe, ref outDir)) continue;
                if (args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --gen 옵션: " + args[i]);
                    return 2;
                }
                pos.Add(args[i]);
            }
            if (pos.Count < 2) return UsageError("--gen <profile.json> <out.cs> [<windbotFolder>] [--target legacy|iceygo] [--cdb-root <폴더|cdb>]");
            var profilePath = Path.GetFullPath(pos[0]);
            var outPath = Path.GetFullPath(pos[1]);
            if (!File.Exists(profilePath)) { Console.Error.WriteLine("파일 없음: " + profilePath); return 2; }
            // P1-2: ProfileLoader — 형식 검사 + 역직렬화 + 정규화 통합
            if (!ProfileLoader.Read(profilePath, out var profile, out var guardErr) || profile == null)
            {
                Console.Error.WriteLine("RULES FORMAT ERROR: " + guardErr + " (" + profilePath + ")");
                return 5;
            }
            // B-12: --gen 도 별칭을 해석한다 (EDOPro 경로는 3번째 인자 → 없으면 저장된 설정/번들 CDB)
            var cdb = EnsureCardDatabase(pos.Count >= 3 ? Path.GetFullPath(pos[2]) : null, cdbRootArg);
            WarnIfNoCdb(cdb);
            var src = RuleCodeGen.Generate(profile, target);
            foreach (var w in RuleCodeGen.Warnings) Console.WriteLine("WARN " + w);
            Console.WriteLine("CDB " + cdb + " aliases=" + CardDatabase.Instance.AliasGroupCount +
                              (LastCdbSource != null ? " source=" + LastCdbSource.Label : ""));
            if (target == BuildTarget.Iceygo) Console.WriteLine("target=iceygo");
            var dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, src, new System.Text.UTF8Encoding(false));
            Console.WriteLine("OK " + outPath);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.Message);
            return 3;
        }
    }

    /// <summary>
    /// 헤드리스 코드젠이 같은 이름 카드 별칭(B-12)을 해석할 수 있도록 카드 DB 를 연다 (읽기 전용).
    /// 이미 열려 있으면 그대로 쓴다. 반환값 = 열린 cdb 수 (0 = 못 열었음 → 별칭은 자기 자신만).
    /// </summary>
    /// <summary>마지막으로 해석한 CDB 출처 (진단용 — run/gen 출력에 사용).</summary>
    private static RuntimeLocator.CdbSource? LastCdbSource { get; set; }

    private static int EnsureCardDatabase(string? windBotRoot, string? cdbRoot = null)
    {
        if (CardDatabase.Instance.IsOpen) return CardDatabase.Instance.Paths.Count;
        try
        {
            // R16 CDB 해석 정본: ① CLI --cdb-root ② 번들(cdb\*.cdb, runtime\windbot-iceygo\cards.cdb)
            // ③ 기존 EDOPro 설치본(repositories\**\*.cdb, expansions\*.cdb) ④ 안전 폴백(0개)
            var src = RuntimeLocator.ResolveCdbSources(windBotRoot, cdbRoot);
            LastCdbSource = src;
            if (!src.IsOpen) return 0;
            CardDatabase.Instance.OpenMany(src.Files);
            return CardDatabase.Instance.Paths.Count;
        }
        catch { return 0; }
    }

    private static int RunExport(string[] args)
    {
        try
        {
            var target = BuildTarget.Legacy;
            string? iceygoExe = null, outDir = null;
            var pos = new List<string>();
            for (var i = 1; i < args.Length; i++)
            {
                if (TryParseTargetFlag(args, ref i, ref target, ref iceygoExe, ref outDir)) continue;
                if (args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --export 옵션: " + args[i]);
                    return 2;
                }
                pos.Add(args[i]);
            }
            if (pos.Count < 2) return UsageError("--export <봇이름> <out.zip> [<windbotFolder>] [--target legacy|iceygo]");
            var botName = pos[0];
            var outZip = Path.GetFullPath(pos[1]);
            var root = pos.Count >= 3 ? Path.GetFullPath(pos[2]) : Path.GetFullPath(".");
            var portable = target == BuildTarget.Iceygo;
            if (portable && pos.Count < 3)
            {
                var rt = RuntimeLocator.ResolveIceygoRuntimeDir(iceygoExe);
                if (!string.IsNullOrWhiteSpace(rt) && Directory.Exists(rt)) root = rt!;
            }
            var project = new WindBotProject(root) { Target = target };
            if (!Directory.Exists(root)) { Console.Error.WriteLine("폴더 없음: " + root); return 2; }

            List<BotEntry> bots;
            if (File.Exists(project.BotsJson))
            {
                try { bots = project.LoadBots(); }
                catch { bots = new List<BotEntry>(); }
            }
            else bots = new List<BotEntry>();

            var bot = bots.FirstOrDefault(b => string.Equals(b.Name, botName, StringComparison.OrdinalIgnoreCase))
                      ?? bots.FirstOrDefault(b => string.Equals(b.Deck, botName, StringComparison.OrdinalIgnoreCase));
            if (bot == null && portable)
            {
                // 포터블 런타임에는 bots.json 이 없다 — 봇 이름 = 엔진/덱 이름으로 직접 내보낸다
                var engineName = SideboardRulesService.DeckShortName(botName);
                bot = new BotEntry { Name = botName, Deck = engineName, Difficulty = 3, MasterRules = new List<int> { 5 } };
            }
            if (bot == null) { Console.Error.WriteLine("봇을 찾지 못했습니다: " + botName); return 2; }

            var stale = BotPackageExporter.StaleWarning(project, bot);
            if (stale.Length > 0) Console.WriteLine("WARN " + stale);

            var res = portable
                ? BotPackageExporter.ExportPortable(project, bot, outZip)
                : BotPackageExporter.Export(project, bot, outZip);
            if (!res.Ok) { Console.Error.WriteLine("FAILED " + res.Error); return 1; }
            Console.WriteLine("OK " + res.ZipPath + (portable ? " (mode=iceygo-portable)" : " (mode=legacy)"));
            foreach (var f in res.Files) Console.WriteLine("  " + f);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.Message);
            return 3;
        }
    }

    // ================= R16 신규 CLI: --runtime-check / --bundle-verify =================

    private static int RunRuntimeCheck(string[] args)
    {
        try
        {
            string? iceExe = null;
            var json = false;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase)) { json = true; continue; }
                if (string.Equals(a, "--iceygo-exe", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { iceExe = args[++i]; continue; }
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --runtime-check 옵션: " + a);
                    return 2;
                }
            }
            var res = RuntimeCheckService.RuntimeCheck(iceExe);
            if (json)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = res.Ok,
                    runtimeDir = res.RuntimeDir,
                    exePath = res.ExePath,
                    failCount = res.FailCount,
                    warnCount = res.WarnCount,
                    items = res.Items.Select(x => new { name = x.Name, status = x.Status, detail = x.Detail }).ToArray()
                }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
            else
            {
                Console.WriteLine("RUNTIME-CHECK " + res.ExitLabel + " dir=" + res.RuntimeDir);
                foreach (var it in res.Items)
                    Console.WriteLine("  [" + it.Status.ToUpperInvariant() + "] " + it.Name + " — " + it.Detail);
            }
            return res.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("RUNTIME-CHECK ERROR " + ex.Message);
            return 2;
        }
    }

    private static int RunRoundTrip(string[] args)
    {
        try
        {
            if (args.Length < 3) return UsageError("--roundtrip <rules.json> <out.json>");
            var input = Path.GetFullPath(args[1]);
            var output = Path.GetFullPath(args[2]);
            if (!File.Exists(input)) { Console.Error.WriteLine("파일 없음: " + input); return 2; }
            if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("입력과 출력 경로가 같습니다 — 실서비스 파일 보호를 위해 거부합니다");
                return 2;
            }
            var w = CreateMainWindow(headless: true);
            if (!w.LoadProfileFile(input)) { Console.Error.WriteLine("ROUNDTRIP LOAD_FAILED " + input); return 1; }
            if (!w.SaveProfileToPath(output, out var err)) { Console.Error.WriteLine("ROUNDTRIP SAVE_FAILED " + err); return 1; }
            Console.WriteLine("ROUNDTRIP OK " + input + " -> " + output);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ROUNDTRIP ERROR " + ex.Message);
            return 3;
        }
    }

    private static int RunBundleVerify(string[] args)
    {
        try
        {
            string? target = null;
            var json = false;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase)) { json = true; continue; }
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --bundle-verify 옵션: " + a);
                    return 2;
                }
                target ??= a;
            }
            if (string.IsNullOrWhiteSpace(target)) return UsageError("--bundle-verify <dist폴더|zip> [--json]");
            var res = RuntimeCheckService.BundleVerify(target);

            if (json)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = res.Ok,
                    target = res.Target,
                    problems = res.Problems.ToArray(),
                    info = res.Info.ToArray()
                }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
            else
            {
                Console.WriteLine("BUNDLE-VERIFY " + (res.Ok ? "OK" : "FAIL " + res.Problems.Count) + " " + res.Target);
                foreach (var i0 in res.Info) Console.WriteLine("  info: " + i0);
                foreach (var p in res.Problems) Console.WriteLine("  PROBLEM: " + p);
            }
            return res.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("BUNDLE-VERIFY ERROR " + ex.Message);
            return 2;
        }
    }

    /// <summary>
    /// R17: `--rebuild-runtime-manifest &lt;runtimeDir&gt;` — 런타임 폴더의 모든 파일(manifest.json 제외)로
    /// manifest.json 을 다시 만든다. 금지 패턴(.bak*/.pdb/.log/.build.json/.cs …)은 건너뛰고 경고하며 exit 1.
    /// </summary>
    private static int RunRebuildRuntimeManifest(string[] args)
    {
        try
        {
            string? dirArg = null;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --rebuild-runtime-manifest 옵션: " + a);
                    return 2;
                }
                if (dirArg != null) { Console.Error.WriteLine("인자가 너무 많습니다: " + a); return 2; }
                dirArg = a;
            }
            if (string.IsNullOrWhiteSpace(dirArg))
            {
                dirArg = RuntimeLocator.ResolveIceygoRuntimeDir();
                if (string.IsNullOrWhiteSpace(dirArg)) return UsageError("--rebuild-runtime-manifest <runtimeDir>");
            }
            var runtimeDir = Path.GetFullPath(dirArg!);
            if (!Directory.Exists(runtimeDir)) { Console.Error.WriteLine("런타임 폴더 없음: " + runtimeDir); return 2; }
            var root = runtimeDir.TrimEnd('\\', '/');
            var rels = new List<string>();
            var skipped = new List<string>();
            foreach (var f in Directory.GetFiles(runtimeDir, "*", SearchOption.AllDirectories))
            {
                var rel = f.Substring(root.Length + 1).Replace('\\', '/');
                if (string.Equals(rel, "manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
                if (RuntimeCheckService.IsForbiddenBundlePath(rel, out var why))
                {
                    skipped.Add(rel + " (" + why + ")");
                    continue;
                }
                rels.Add(rel);
            }
            rels.Sort(StringComparer.OrdinalIgnoreCase);
            var manifest = RuntimeCheckService.BuildManifest(runtimeDir, rels);
            RuntimeCheckService.WriteManifest(runtimeDir, manifest);
            Console.WriteLine("REBUILD-RUNTIME-MANIFEST " + (skipped.Count == 0 ? "OK" : "WARN") + " dir=" + runtimeDir);
            Console.WriteLine("  files=" + manifest.Files.Count + " builtAt=" + manifest.BuiltAt + " skippedForbidden=" + skipped.Count);
            foreach (var s in skipped) Console.WriteLine("  SKIPPED(forbidden): " + s);
            return skipped.Count == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("REBUILD-RUNTIME-MANIFEST ERROR " + ex.Message);
            return 2;
        }
    }

    private static int RunHeadlessBuild(string[] args)
    {
        try
        {
            string? profileArg = null, rootArg = null, cdbRootArg = null;
            var skipPreverify = false;
            var allowUnsafe = false;
            var target = BuildTarget.Legacy;
            string? iceygoExe = null, outDir = null;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--skip-preverify", StringComparison.OrdinalIgnoreCase)) { skipPreverify = true; continue; }
                if (string.Equals(a, "--allow-android-unsafe", StringComparison.OrdinalIgnoreCase)) { allowUnsafe = true; continue; }
                if (string.Equals(a, "--cdb-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { cdbRootArg = args[++i]; continue; }
                if (TryParseTargetFlag(args, ref i, ref target, ref iceygoExe, ref outDir)) continue;
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --build 옵션: " + a);
                    return 2;
                }
                if (profileArg == null) profileArg = a;
                else if (rootArg == null) rootArg = a;
                else { Console.Error.WriteLine("인자가 너무 많습니다: " + a); return 2; }
            }
            if (string.IsNullOrWhiteSpace(profileArg))
                return UsageError("--build <profile.json> [<windbotFolder>] [--cdb-root <폴더|cdb>] [--skip-preverify] [--allow-android-unsafe]");

            var profilePath = Path.GetFullPath(profileArg);
            if (!File.Exists(profilePath)) { Console.Error.WriteLine("파일 없음: " + profilePath); return 2; }

            // P1-2: ProfileLoader(ProfileJsonGuard 포함) — 분석 덤프/비규칙 JSON 을 빈 프로필로 빌드하는 사고 방지 (exit 5)
            if (!ProfileLoader.Read(profilePath, out var profile, out var guardErr) || profile == null)
            {
                Console.Error.WriteLine("RULES FORMAT ERROR: " + guardErr + " (" + profilePath + ")");
                return 5;
            }

            string root = !string.IsNullOrWhiteSpace(rootArg)
                ? Path.GetFullPath(rootArg!)
                : (Path.GetDirectoryName(profilePath) ?? ".");
            if (target == BuildTarget.Iceygo && string.IsNullOrWhiteSpace(rootArg))
            {
                // R16: 포터블 런타임(iceygo exe 폴더)이 있으면 그 폴더를 프로젝트 루트로 기본 사용
                var rt = RuntimeLocator.ResolveIceygoRuntimeDir(iceygoExe);
                if (!string.IsNullOrWhiteSpace(rt) && Directory.Exists(rt)) root = rt!;
            }
            var project = new WindBotProject(root) { Target = target };

            // B-12: 같은 이름 카드 별칭을 해석하려면 cdb 가 필요하다 (읽기 전용) + P1-3 --cdb-root
            var cdb = EnsureCardDatabase(project.Target == BuildTarget.Legacy ? project.Root : null, cdbRootArg);
            WarnIfNoCdb(cdb);
            var source = RuleCodeGen.Generate(profile, target);
            foreach (var w in RuleCodeGen.Warnings) Console.WriteLine("WARN " + w);
            Console.WriteLine("CDB " + cdb + " aliases=" + CardDatabase.Instance.AliasGroupCount +
                              (LastCdbSource != null ? " source=" + LastCdbSource.Label : ""));
            if (target == BuildTarget.Iceygo) Console.WriteLine("target=iceygo");
            var cls = RuleCodeGen.ClassName(profile.Engine);

            // P1-3: --build 사전검증 (UI [생성+컴파일] 의 PreBuildVerify 와 같은 게이트)
            if (!skipPreverify)
            {
                Console.WriteLine("PREVERIFY C#5 ...");
                var vr = CSharp5Verifier.Verify(project, source, cls, target, iceygoExe);
                if (!vr.Ok)
                {
                    foreach (var d in vr.Items) Console.Error.WriteLine("  " + d);
                    Console.Error.WriteLine("PREVERIFY FAIL " + vr.Items.Count + "건 (C#5)");
                    return 3;
                }
                var warn = CSharp5Verifier.ScanForbiddenApis(source);
                foreach (var w in warn) Console.WriteLine("  [android] " + w);
                var androidOk = warn.Count == 0 || !profile.AndroidSafeCheck || allowUnsafe;
                if (!androidOk)
                {
                    Console.Error.WriteLine("PREVERIFY FAIL — 안드로이드에서 죽는 API 입니다(게이트). --allow-android-unsafe 로 무시할 수 있습니다.");
                    return 4;
                }
                Console.WriteLine("PREVERIFY OK");
            }
            else Console.WriteLine("PREVERIFY SKIPPED (--skip-preverify)");

            var res = PluginBuilder.BuildFromSource(project, cls, source, null, target, iceygoExe, outDir);
            if (res.Ok)
            {
                Console.WriteLine("OK " + res.OutputPath);
                Console.WriteLine("SOURCE " + res.SourcePath);
                return 0;
            }
            Console.Error.WriteLine("FAILED");
            Console.Error.WriteLine(res.Log);
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.Message);
            return 3;
        }
    }

    /// <summary>
    /// P1-12: `--analyze-deck &lt;ydk&gt; [&lt;edoproDir&gt;] [--out &lt;json&gt;] [--cdb-root &lt;폴더|cdb&gt;]`
    /// .ydk 정적 분석 결과(카드 메타 + Lua 사실)를 JSON 으로 출력한다.
    /// </summary>
    private static int RunAnalyzeDeck(string[] args)
    {
        try
        {
            string? ydkArg = null, edoproArg = null, outArg = null, cdbRootArg = null;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { outArg = args[++i]; continue; }
                if (string.Equals(a, "--edopro", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { edoproArg = args[++i]; continue; }
                if (string.Equals(a, "--cdb-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { cdbRootArg = args[++i]; continue; }
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --analyze-deck 옵션: " + a);
                    return 2;
                }
                if (ydkArg == null) ydkArg = a;
                else if (edoproArg == null) edoproArg = a;
                else { Console.Error.WriteLine("인자가 너무 많습니다: " + a); return 2; }
            }
            if (string.IsNullOrWhiteSpace(ydkArg))
                return UsageError("--analyze-deck <ydk> [<edoproDir>] [--out <json>] [--cdb-root <폴더|cdb>]");
            var ydkPath = Path.GetFullPath(ydkArg);
            if (!File.Exists(ydkPath)) { Console.Error.WriteLine("덱 파일 없음: " + ydkPath); return 2; }

            var edopro = ResolveEdopro(edoproArg, ydkPath);
            var result = DeckAnalyzer.Analyze(ydkPath, edopro, cdbRootArg);
            var json = DeckAnalyzer.ToJson(result, indented: true);
            if (!string.IsNullOrWhiteSpace(outArg))
            {
                var outPath = Path.GetFullPath(outArg);
                var dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outPath, json, new System.Text.UTF8Encoding(false));
                foreach (var w in result.Warnings) Console.Error.WriteLine("WARN " + w);
                Console.WriteLine("OUT " + outPath);
                Console.WriteLine("SUMMARY " + result.Summary);
            }
            else
            {
                Console.WriteLine(json);
                foreach (var w in result.Warnings) Console.Error.WriteLine("WARN " + w);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ANALYZE-DECK ERROR " + ex.GetType().Name + ": " + ex.Message);
            return 3;
        }
    }

    /// <summary>
    /// P1-12: `--validate &lt;rules.json&gt; [--json] [--strict]` — 규칙 논리 오류 정적 검증.
    /// 종료 코드: 0 통과 · 1 오류(또는 --strict 시 경고 포함) · 5 ProfileJsonGuard 형식 오류.
    /// </summary>
    private static int RunValidate(string[] args)
    {
        try
        {
            string? pathArg = null;
            var jsonOut = false;
            var strict = false;
            var target = BuildTarget.Legacy;
            string? iceygoExe = null, outDir = null;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase)) { jsonOut = true; continue; }
                if (string.Equals(a, "--strict", StringComparison.OrdinalIgnoreCase)) { strict = true; continue; }
                if (TryParseTargetFlag(args, ref i, ref target, ref iceygoExe, ref outDir)) continue;
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --validate 옵션: " + a);
                    return 2;
                }
                if (pathArg == null) pathArg = a;
                else { Console.Error.WriteLine("인자가 너무 많습니다: " + a); return 2; }
            }
            if (string.IsNullOrWhiteSpace(pathArg)) return UsageError("--validate <rules.json> [--json] [--strict]");
            var path = Path.GetFullPath(pathArg);
            if (!File.Exists(path)) { Console.Error.WriteLine("파일 없음: " + path); return 2; }

            var text = File.ReadAllText(path);
            var report = RuleValidator.ValidateJson(text, out var parseErr, path, target);
            if (report == null)
            {
                Console.Error.WriteLine("RULES FORMAT ERROR: " + parseErr + " (" + path + ")");
                return 5;
            }
            if (jsonOut) Console.WriteLine(RuleValidator.ToJson(report, indented: true));
            else Console.Write(RuleValidator.ToText(report));
            var ok = strict ? report.OkStrict : report.Ok;
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("VALIDATE ERROR " + ex.GetType().Name + ": " + ex.Message);
            return 3;
        }
    }

    /// <summary>
    /// P1-11: `--deploy-nas &lt;rules.json&gt; [--dry-run] [--apply] [--windbot &lt;폴더&gt;] [--key &lt;ssh키&gt;] [--json]`
    /// 기본은 dry-run(계획·로컬 해시만). 실제 업로드는 --apply 를 명시해야 한다.
    /// </summary>
    private static int RunDeployNas(string[] args)
    {
        try
        {
            string? rulesArg = null, windbotArg = null, keyArg = null;
            var apply = false;
            var dryRunFlag = false;
            var jsonOut = false;
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--apply", StringComparison.OrdinalIgnoreCase)) { apply = true; continue; }
                if (string.Equals(a, "--dry-run", StringComparison.OrdinalIgnoreCase)) { dryRunFlag = true; continue; }
                if (string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase)) { jsonOut = true; continue; }
                if (string.Equals(a, "--windbot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { windbotArg = args[++i]; continue; }
                if (string.Equals(a, "--key", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { keyArg = args[++i]; continue; }
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("알 수 없는 --deploy-nas 옵션: " + a);
                    return 2;
                }
                if (rulesArg == null) rulesArg = a;
                else { Console.Error.WriteLine("인자가 너무 많습니다: " + a); return 2; }
            }
            if (string.IsNullOrWhiteSpace(rulesArg))
                return UsageError("--deploy-nas <rules.json> [--dry-run] [--apply] [--windbot <폴더>] [--key <ssh키>]");
            if (dryRunFlag) apply = false;   // --dry-run 이 항상 우선

            var res = NasDeployer.Deploy(rulesArg, apply, windbotArg, keyArg);
            if (jsonOut)
            {
                var opts = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                };
                Console.WriteLine(JsonSerializer.Serialize(res, opts));
            }
            else Console.Write(NasDeployer.Format(res));
            return res.Ok ? 0 : 4;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("DEPLOY-NAS ERROR " + ex.GetType().Name + ": " + ex.Message);
            return 3;
        }
    }
}










