using System;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Cli
{
    /// <summary>
    /// R20 항목 11: --help / --version 콘솔 출력 전담 클래스.
    /// OnStartup 에서 GUI 창을 띄우지 않고 Console 에만 출력한 뒤 exit 0 으로 종료한다.
    /// </summary>
    internal static class HelpCli
    {
        public static string AppVersion()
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

        public static void PrintVersion()
        {
            var version = AppVersion();
            var schema = new AiProfile().SchemaVersion;
            Console.WriteLine("WindBotAIEditor " + version + " (rules schema v" + schema + ")");
            Console.WriteLine("version=" + version + " schema=" + schema + " schemaVersion=" + schema);
        }

        public static void PrintHelp()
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
            Console.WriteLine("  --gen-diff <rules.json> [<rules.json> ...] [--golden <golden.cs>] [--baseline-dir <dir>]");
            Console.WriteLine("             [--target legacy|iceygo|both] [--cdb-root <폴더|cdb>] [--json]");
            Console.WriteLine("      현재 --gen 결과를 골든 .cs 와 바이트/줄 단위 비교 — 일치 시 GEN-DIFF OK (0 diffs) exit 0,");
            Console.WriteLine("      불일치 시 첫 diff 줄 번호·요약 출력 후 exit 1. --golden/--baseline-dir 생략 시");
            Console.WriteLine("      <rules.json> 옆의 <stem>.cs 와 비교(없으면 SHA-256 해시 테이블만 출력).");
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
            Console.WriteLine("  --target legacy|iceygo   빌드 대상 런타임 (기본 legacy) — --gen/--gen-diff/--check/--build/--validate/--export");
            Console.WriteLine("  --iceygo-exe <path>      --target iceygo 의 WindBot.exe 직접 참조 경로 (또는 WINDBOT_ICEYGO_EXE)");
            Console.WriteLine("  --out-dir <dir>          출력 디렉토리 (iceygo 기본: <iceygo exe 폴더>\\Executors · legacy 도 격리 빌드에 사용 가능)");
            Console.WriteLine("  --cdb-root <폴더|cdb>    읽기 전용 CDB 경로 우선순위 최상위 (--check/--build/--gen/--gen-diff/--analyze-deck)");
            Console.WriteLine("  --golden <golden.cs>     --gen-diff 비교 기준 골든 파일 (단일 rules.json 전용)");
            Console.WriteLine("  --baseline-dir <dir>     --gen-diff 기준 폴더 — <stem>_<target>.cs 우선, 없으면 <stem>.cs");
            Console.WriteLine("  --json                   --runtime-check / --bundle-verify / --gen-diff 출력을 JSON 으로");
            Console.WriteLine("  --help, -h       이 도움말");
            Console.WriteLine("  --version, -v    앱 버전/스키마 버전");
            Console.WriteLine();
            Console.WriteLine("종료 코드: 0 성공 · 1 검증 실패 · 2 사용법/인자 오류 · 3 컴파일/생성 실패 · 4 Android 금지 API · 5 JSON 형식 오류(ProfileJsonGuard)");
        }
    }
}
