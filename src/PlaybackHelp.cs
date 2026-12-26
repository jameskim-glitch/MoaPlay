using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;
namespace MoaPlay;

public partial class Viewer
{
    internal void PlaybackHelp()
    {
        if (seeking)
            return;
        clickTimer.Stop();
        HideSeekPreview();
        ShowControls();
        bool resume = engine?.Loaded == true && !engine.Paused;
        if (resume)
            engine!.Paused = true;
        try
        {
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
            Keys("B   /   Ctrl+B", "현재 위치 저장  /  북마크와 챕터 열기");
            Keys("Ctrl + ←  /  →", "이전·다음 북마크로 이동. 북마크가 없으면 챕터 이동");
            Keys("R", "반복 시작점 지정 → 끝점 지정 → 해제");
            Keys("Shift+R   /   Shift+B", "반복 해제  /  현재 구간을 북마크로 저장");
            Keys("Ctrl+R", "선택한 자막 또는 현재 대사 한 줄 반복");
            Heading("이동과 재생");
            Keys("Space   /   K", "재생 또는 일시정지");
            Keys("←  /  →   ·   J  /  L", "5초 이동  ·  10초 이동");
            Keys("Shift + ←  /  →", "30초 이동");
            Keys(",   /   .", "이전·다음 프레임으로 이동 후 일시정지");
            Keys("0 ~ 9   /   Ctrl+G", "0~90% 지점 이동  /  시각 입력");
            Keys("Backspace", "직전 위치로 복귀. 다시 누르면 두 위치를 오갑니다.");
            Keys("Home   /   End", "처음 또는 마지막 장면으로 이동");
            Heading("화면과 자막");
            Keys("F   /   F11   ·   Esc", "전체 화면 전환  ·  드래그 취소 또는 돌아가기");
            Keys("[   /   ]   ·   ↑   /   ↓", "재생 속도 조절  ·  볼륨 조절  (M으로 음소거)");
            Keys("V   /   C   /   Ctrl+S", "자막 표시 전환  /  자막 작업실  /  편집 사본 저장");
            Keys("I   /   F1", "작품 정보 열기  /  이 단축키 안내 열기");
            w.Body.Put(Txt("재생바를 오른쪽 클릭하면 그 위치를 바로 저장할 수 있습니다.", 12.5, Dim, false, true).Space(0, 11));
            w.Option("닫기", null, true).IsDefault = true;
            w.ShowDialog();
        }
        finally { if (resume && engine?.Loaded == true) engine.Paused = false; }
    }
}
