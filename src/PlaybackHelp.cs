using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;
namespace MoaPlay;

public partial class Viewer
{
    Sheet? shortcutGuide;
    internal void PlaybackHelp()
    {
        if (seeking)
            return;
        clickTimer.Stop();
        HideSeekPreview();
        ShowControls();
        if (shortcutGuide != null)
        {
            shortcutGuide.BringBack();
            return;
        }
        var w = new Sheet(this, "재생 단축키", 570);
        void Heading(string text) => w.Body.Put(Txt(text, 13, Green, true).Space(0, 10, 0, 5));
        void Keys(string key, string text)
        {
            var row = w.Body.Put(GridOf("166 *").Space(0, 3, 0, 3));
            var tag = row.Put(Box(Txt(key, 12.5, White, true).At(HorizontalAlignment.Center), "#283240", 5).Space(0, 0, 14));
            tag.Padding = new(6, 4, 6, 4);
            row.Put(Txt(text, 13, Soft, false, true), 1);
        }
        Heading("장면과 구간");
        Keys("T", "장면 한눈에 보기와 구간 확대");
        Keys("B   /   Ctrl+B", "현재 위치 저장  /  북마크와 챕터 열기");
        Keys("Ctrl + ←  /  →", "이전·다음 북마크로 이동. 북마크가 없으면 챕터 이동");
        Keys("R", "반복 시작점 지정 → 끝점 지정 → 해제");
        Keys("Shift+R   /   Shift+B", "반복 해제  /  현재 구간을 북마크로 저장");
        Keys("Ctrl+R", "선택한 자막 또는 현재 대사 한 줄 반복");
        Heading("이동과 재생");
        Keys("Q", "재생 대기열 열기 / 접기");
        Keys("Space   /   K", "재생 또는 일시정지");
        Keys("←  /  →   ·   J  /  L", "5초 이동  ·  10초 이동");
        Keys("Shift + ←  /  →", "30초 이동");
        Keys(",   /   .", "이전·다음 프레임으로 이동 후 일시정지");
        Keys("0 ~ 9   /   Ctrl+G", "0~90% 지점 이동  /  시각 입력");
        Keys("Alt + ← / →", "탐색한 위치를 여러 단계 뒤로 또는 앞으로 이동");
        Keys("재생바 휠", "1초씩 미리보기 · Shift는 0.1초 · 클릭으로 이동");
        Keys("Ctrl + 휠", "포인터 중심으로 재생바 확대·축소 · 가운데 클릭으로 전체 보기");
        Keys("F9", "같은 작품의 다른 버전으로 현재 시각에서 전환");
        Keys("Backspace", "직전 위치로 복귀. 다시 누르면 두 위치를 오갑니다.");
        Keys("Home   /   End", "처음 또는 마지막 장면으로 이동");
        Keys("Ctrl+PageUp / Down", "스마트 재생목록의 이전 영상 / 다음 영상");
        Heading("재생 중 번역 검수");
        Keys("Alt+Q   /   Alt+W", "현재 줄 표시  /  다른 모델로 해당 줄만 재번역");
        Keys("Alt+E   /   Alt+R", "번역 후보 비교  /  원문과 번역 이중 자막");
        Keys("Ctrl+Z   /   Ctrl+Y", "검수 창에서 선택 실행 취소  /  다시 실행");
        Heading("화면과 자막");
        Keys("F7   /   F8", "화면·자막 설정  /  항상 위에 작은 화면");
        Keys("휠  ·  드래그  ·  Ctrl+0", "확대  /  이동  /  배율과 위치 초기화");
        Keys("Shift+휠", "음량 조절");
        Keys("Ctrl+Shift+H", "재생을 멈추고 모든 모아플레이 창 숨기기 / 복귀");
        Keys("F   /   F11   ·   Esc", "전체 화면 전환  ·  드래그 취소 또는 돌아가기");
        Keys("[   /   ]   ·   ↑   /   ↓", "재생 속도 조절  ·  볼륨 조절  (M으로 음소거)");
        Keys("V   /   C   /   Ctrl+S", "자막 표시 전환  /  자막 작업실  /  편집 사본 저장");
        Keys("Ctrl+F   /   Ctrl+N", "대사 검색  /  음량 자동 평준화 전환");
        Keys("I   /   F1", "작품 정보 열기  /  이 단축키 안내 열기");
        w.Body.Put(Txt("재생바를 오른쪽 클릭하면 그 위치를 바로 저장할 수 있습니다.", 12.5, Dim, false, true).Space(0, 11));
        w.Option("닫기", null, true).IsDefault = true;
        shortcutGuide = w;
        w.Closed += (_, _) => shortcutGuide = null;
        w.Show();
    }
}
