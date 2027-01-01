using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>
    /// R17: 에디터 내 <c>Executors\_src\*.rules.json</c> 원클릭 열람/전환 UX.
    /// <para>현재 런타임(포터블 iceygo 또는 레거시 EDOPro WindBot)의 <c>_src</c> 폴더만 스캔한다.
    /// 파일 저장은 기존 [규칙 저장] 경로(ProfilePath)를 그대로 재사용한다.</para>
    /// </summary>
    public partial class MainWindow
    {
        private bool _suppressProfilePicker;
        private readonly List<string> _r17MetricList = new();

        /// <summary>--uicheck r17 보고용 핵심 수치.</summary>
        public string R17Metrics => string.Join(" ", _r17MetricList);

        internal void AddR17Metric(string s) { if (!string.IsNullOrEmpty(s)) _r17MetricList.Add(s); }

        /// <summary>
        /// 현재 <c>_project.ExecutorsDir\_src\*.rules.json</c> 목록 (이름 오름차순).
        /// <c>.bak*</c> 포함 파일과 하위 폴더는 제외한다.
        /// </summary>
        internal List<ProfileEntry> ListProfileJsonFiles()
        {
            var list = new List<ProfileEntry>();
            if (_project == null) return list;
            string srcDir;
            try { srcDir = Path.Combine(_project.ExecutorsDir, "_src"); } catch { return list; }
            if (!Directory.Exists(srcDir)) return list;

            string[] files;
            try { files = Directory.GetFiles(srcDir, "*.rules.json", SearchOption.TopDirectoryOnly); }
            catch { return list; }

            foreach (var path in files)
            {
                var name = Path.GetFileName(path) ?? "";
                if (name.Length == 0) continue;
                if (name.IndexOf(".bak", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (!name.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase)) continue;
                FileInfo fi;
                try { fi = new FileInfo(path); } catch { continue; }
                var display = name.Substring(0, name.Length - ".rules.json".Length);
                var origin = _project.IsPortable ? "포터블 번들 사본 (저장 시 이 사본이 갱신됩니다)" : "현재 런타임 _src";
                list.Add(new ProfileEntry
                {
                    DisplayName = display,
                    FullPath = path,
                    FileName = name,
                    SizeBytes = fi.Length,
                    LastWrite = fi.LastWriteTime,
                    ToolTipText = name + Environment.NewLine +
                                  fi.Length.ToString("N0") + " B · " + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine +
                                  path + Environment.NewLine + "(" + origin + ")"
                });
            }
            list.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>
        /// <c>CmbProjectProfiles</c> 목록을 다시 채운다. 현재 엔진과 같은 이름의 파일이 있으면 선택 표시만 맞춘다
        /// (재진입 가드 <c>_suppressProfilePicker</c> 로 로드 이벤트를 일으키지 않는다).
        /// </summary>
        internal void RefreshProjectProfiles()
        {
            if (CmbProjectProfiles == null) return;
            var prev = _suppressProfilePicker;
            _suppressProfilePicker = true;
            try
            {
                var list = ListProfileJsonFiles();
                CmbProjectProfiles.ItemsSource = list;
                var curSource = _profile?.Engine ?? "";
                if (string.IsNullOrWhiteSpace(curSource) && TxtEngineName != null) curSource = TxtEngineName.Text ?? "";
                var cur = RuleCodeGen.ClassName(curSource);
                ProfileEntry? match = null;
                if (cur.Length > 0)
                    match = list.FirstOrDefault(e => string.Equals(e.DisplayName, cur, StringComparison.OrdinalIgnoreCase));
                CmbProjectProfiles.SelectedItem = match;
            }
            finally { _suppressProfilePicker = prev; }
        }

        private void OnRefreshProjectProfiles(object sender, RoutedEventArgs e)
        {
            RefreshProjectProfiles();
            var count = CmbProjectProfiles?.Items.Count ?? 0;
            Status("프로필 목록 새로고침: " + count + "개 (_src\\*.rules.json)");
        }

        private void OnProjectProfileSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressProfilePicker) return;
            if (!ReferenceEquals(sender, CmbProjectProfiles)) return;
            if (CmbProjectProfiles?.SelectedItem is ProfileEntry entry)
                ApplySelectedProfileEntry(entry);
        }

        /// <summary>
        /// 피커에서 고른 프로필을 기존 <see cref="LoadProfileFile"/> 로 연다.
        /// 미저장 변경이 있으면 <see cref="ConfirmUnsavedBeforeSwitch"/> 로 확인한다(헤드리스는 통과).
        /// </summary>
        internal bool ApplySelectedProfileEntry(ProfileEntry? entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.FullPath)) return false;
            if (!ConfirmUnsavedBeforeSwitch("다른 프로필 열기")) return false;
            if (!LoadProfileFile(entry.FullPath))
            {
                Status("프로필 열기 실패: " + entry.FileName);
                return false;
            }

            var eng = (_profile?.Engine ?? "").Trim();
            if (eng.Length == 0) eng = entry.DisplayName;
            if (_profile != null) _profile.Engine = eng;
            var prevSuppressDirty = _suppressDirty;
            _suppressDirty = true;
            try { if (TxtEngineName != null) TxtEngineName.Text = eng; }
            finally { _suppressDirty = prevSuppressDirty; }
            ClearDirty();

            var prevPicker = _suppressProfilePicker;
            _suppressProfilePicker = true;
            try
            {
                if (CmbProjectProfiles != null)
                {
                    var list = CmbProjectProfiles.ItemsSource as IEnumerable<ProfileEntry>;
                    CmbProjectProfiles.SelectedItem = list?.FirstOrDefault(x =>
                        string.Equals(x.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase)) ?? entry;
                }
            }
            finally { _suppressProfilePicker = prevPicker; }

            UpdateProfilePath();
            Status("프로필 열기: " + entry.DisplayName + " — 행동 " + _actions.Count + " / 선택 " + _choices.Count + " / 금지 " + _forbids.Count);
            return true;
        }
    }
}
