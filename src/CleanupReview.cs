using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class CleanupReview
{
    internal readonly Sheet Window;
    internal readonly TextBox InputBox = Input();
    internal readonly CheckBox Consent;
    internal readonly Button Execute;
    internal readonly Button Cancel;
    readonly bool full, outside;
    internal bool Ready => (!full || InputBox.Text == DataCleanup.Phrase) && (!outside || Consent.IsChecked == true);

    internal CleanupReview(Window parent, DataInventory scan, Cleanup mode)
    {
        full = mode == Cleanup.Everything;
        var files = scan.For(mode);
        var backups = files.Where(x => x.Kind == DataKind.Backup).OrderByDescending(x => x.Outside).ToArray();
        outside = backups.Any(f => f.Outside);
        bool includeBackups = full || mode == Cleanup.Backups;
        Window = new Sheet(parent, DataManager.Title(mode), 632);
        var body = Window.Body;
        var warning = GridOf("30 *");
        warning.Put(Icon("alert", 19, Rose).At(HorizontalAlignment.Left, VerticalAlignment.Top));
        var title = full ? "백업까지 삭제하면 앱에서 복원할 수 없습니다." : "아래 항목을 확인한 후 진행하세요.";
        var description = mode switch
        {
            Cleanup.History => $"{scan.History:N0}편의 재생수, 마지막 재생일, 이어볼 위치와 숨김 상태가 초기화되며 지난 재생 대기열도 지웁니다. 별점, 북마크와 이전 백업은 유지됩니다.",
            Cleanup.Images => "썸네일과 내려받은 표지·사진을 지웁니다. 직접 등록한 배우 사진은 유지됩니다. 썸네일은 다시 생성되며 온라인 이미지는 다시 받아야 합니다.",
            Cleanup.Unused => "연결되지 않은 이미지와 앱에서 만든 자막 사본, 중단된 작업의 임시 파일을 지웁니다. 영상에 연결된 자막과 사진은 남습니다.",
            Cleanup.Catalog => $"작품 정보 {scan.Online:N0}건과 받은 프로필 {scan.Profiles:N0}건, 자동 장르 태그, 온라인 이미지와 출연작 캐시, 관심 배우·찜 {scan.Watches:N0}건과 신작 기록을 지웁니다. 직접 입력한 정보와 기존 백업은 유지됩니다.",
            Cleanup.Backups => "목록에 표시된 모아플레이 백업을 휴지통을 거치지 않고 지웁니다. 현재 라이브러리와 설정은 남습니다.",
            Cleanup.Library => $"영상 {scan.Movies:N0}편의 등록 정보와 이력, 별점, 북마크, 배우 정보, 이미지, 등록 폴더, 작품 묶음과 목록 {scan.Playlists:N0}개, 관심 배우·찜 {scan.Watches:N0}건을 지웁니다. 개인 번역 사전 등 앱 설정, 자막 사본과 백업은 남습니다.",
            _ => "영상 목록, 기록, 북마크, 배우, 태그, 설정, 앱이 만든 자막과 확인한 백업을 휴지통을 거치지 않고 지웁니다. 새 백업을 만들지 않습니다."
        };
        var info = Col(Txt(title, 15, full ? Rose : White, true, true));
        info.Put(Txt(description, 13.5, Soft, false, true).Space(0, 7)).LineHeight = 20;
        warning.Put(info, 1);
        body.Put(Box(warning, full ? "#291E25" : Surface, 9, full ? "#55323F" : Line, 14));
        if (files.Length > 0)
        {
            var breakdown = Col();
            foreach (var group in files.GroupBy(f => Label(f.Kind)).OrderBy(g => g.Key))
            {
                var row = breakdown.Put(GridOf("* 80 110").Space(0, 4, 0, 4));
                row.Put(Txt(group.Key, 13.5, Soft));
                row.Put(Txt($"{group.Count():N0}개", 13, Soft).At(HorizontalAlignment.Right), 1);
                row.Put(Txt(DataInventory.Size(group.Sum(f => f.Bytes)), 13, White, true).At(HorizontalAlignment.Right), 2);
            }
            breakdown.Put(Rule().Space(0, 7, 0, 8));
            var sum = breakdown.Put(GridOf("* a"));
            sum.Put(Txt($"삭제 대상 파일 {files.Length:N0}개", 14, White, true));
            sum.Put(Txt(DataInventory.Size(files.Sum(f => f.Bytes)), 14, White, true), 1);
            body.Put(breakdown.Space(4, 11, 4, 0));
        }
        if (full || mode == Cleanup.Library)
            body.Put(Txt($"등록 영상 {scan.Movies:N0}편   ·   시청 기록 {scan.History:N0}편   ·   북마크 {scan.Markers:N0}개",
                13, Soft, false, true).Space(4, 10));
        if (full)
            body.Put(Txt("앱 데이터 위치  ·  " + scan.Root, 12.5, Dim, false, true).Space(4, 6));
        if (full && scan.OtherFiles != 0)
            body.Put(Txt($"앱에서 만든 것으로 확인되지 않은 파일·폴더 {scan.OtherFiles:N0}개는 건너뜁니다.",
                12.5, Soft, false, true).Space(4, 6));
        body.Put(Row(Icon("check", 16, Green).Space(0, 0, 7), Txt("원본 영상과 외부 자막은 삭제하지 않습니다.", 13.5, Green, true)).Space(3, 13));
        if (includeBackups)
        {
            body.Put(Txt($"함께 삭제할 백업 {backups.Length:N0}개", 14, White, true).Space(3, 16, 0, 6));
            if (backups.Length != 0)
            {
                var list = Col();
                foreach (var backup in backups)
                {
                    var file = list.Put(GridOf("62 * a").Space(0, 3, 0, 3));
                    string kind = backup.Outside ? "외부" : backup.PathName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                        ? "임시" : BackupFile.Automatic.IsMatch(Path.GetFileName(backup.PathName)) ? "자동" : "앱 폴더";
                    file.Put(Txt(kind, 12, backup.Outside ? Amber : Soft, true).At(HorizontalAlignment.Left, VerticalAlignment.Top));
                    file.Put(Txt(backup.PathName, 12.5, White, false, true), 1);
                    file.Put(Txt(DataInventory.Size(backup.Bytes), 12, Soft).Space(8), 2);
                }
                var filesScroll = Scroll(list);
                filesScroll.MaxHeight = 126;
                body.Put(Box(filesScroll, Bg, 7, Line, 10));
            }
            body.Put(Txt("목록에 없는 백업은 남습니다. 추가하려면 취소 후 ‘다른 백업 ZIP 선택’을 누르세요.",
                12.5, Soft, false, true).Space(3, 7)).LineHeight = 18;
            if (scan.Issues.Count + scan.Missing.Count > 0)
            {
                body.Put(Txt("삭제할 수 없는 항목", 13, Amber, true).Space(3, 10));
                var notes = Scroll(Txt(DataManager.Exceptions(scan), 12.5, Soft, false, true));
                notes.MaxHeight = 82;
                body.Put(notes.Space(3, 5));
            }
        }
        Consent = Check($"위에 표시된 외부 백업 {scan.Outside:N0}개도 삭제합니다.", false);
        if (outside) body.Put(Consent.Space(3, 13));
        if (full)
        {
            var label = $"계속하려면 ‘{DataCleanup.Phrase}’ 네 글자를 입력하세요.";
            body.Put(Field(label, InputBox.Placeholder("확인 문구 입력")).Space(3, 17, 3));
            AutomationProperties.SetName(InputBox, label);
            InputBox.TextChanged += (_, _) => Sync();
        }
        Cancel = Window.Option("취소");
        Cancel.IsCancel = true;
        var accept = full ? "삭제 후 다시 시작" : mode switch
        {
            Cleanup.Library => "라이브러리 초기화", Cleanup.Images or Cleanup.Unused => "정리하기", _ => "삭제하기"
        };
        Execute = Window.Option(accept, () => { if (Ready) Window.Finish(); }, false, "danger");
        Consent.Checked += (_, _) => Sync();
        Consent.Unchecked += (_, _) => Sync();
        Sync();
    }

    void Sync() => Execute.IsEnabled = Ready;
    static string Label(DataKind kind) => kind switch
    {
        DataKind.Library => "라이브러리와 설정",
        DataKind.FilmCache => "출연작 캐시",
        DataKind.Cover or DataKind.Thumb => "표지, 배우 사진과 썸네일",
        DataKind.Caption => "앱에서 만든 자막",
        DataKind.Backup => "백업 파일",
        _ => "임시 파일과 오류 기록"
    };
}
