using System.Net;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal static class ReleaseNotes
{
    // Kept with the executable so the installed version can be read offline.
    internal const string Current = """
        - 스마트 재생목록에서 작품 단위로 재생하면 화질별 버전은 한 번만 나오고, 섞어도 분할 영상은 순서대로 이어집니다. 추천과 통계도 작품별로 모았습니다.
        - 북마크마다 배우와 태그를 붙이고 한꺼번에 편집할 수 있습니다. 영상과 장면의 별점을 따로 걸러 보고, 장면 재생수나 저장 순으로 정렬하세요.
        - 카드 가운데를 누르면 평소대로 재생하고 아래 탐색 띠에서만 위치를 지정합니다. 재생바에서 Ctrl과 휠로 확대하고 휠로 시점을 미리 보세요.
        - 분할 영상을 재생바 하나로 탐색하고 T로 다른 편의 챕터와 북마크까지 볼 수 있습니다. F9로 같은 작품의 다른 버전으로 전환하세요.
        - 마우스 옆 버튼이나 Alt와 좌우 방향키로 이전 목록과 다음 목록을 오갈 수 있습니다. 자주 쓰는 검색은 스마트 재생목록에 저장해 상단에 고정하세요.
        - 자동 분류에서 태그와 배우, 컬렉션을 추가할 조건과 예외를 정하세요. 기존 영상은 미리보기에서 달라질 내용을 확인한 뒤 적용할 수 있습니다.
        - 폴더 변경 감지가 바뀐 위치부터 확인하고, 재생 중에는 작업량을 줄입니다. 보관함 점검에서 파일 연결과 자막, 작품 정보가 필요한 영상을 모아 보세요.
        - 등록 병합 전 백업과 분리, 배우와 태그 병합 미리보기를 지원합니다. 백업과 비교해 선택한 영상의 별점, 북마크, 시청 기록 등만 복원할 수 있습니다.
        """;
    internal sealed record Line(string Text, bool Header = false, bool Bullet = false);
    static readonly Regex Hidden = new(@"<!--[\s\S]*?-->|<[^<>\n]+>|[\p{Cc}\p{Cf}-[\n]]", RegexOptions.NonBacktracking);
    static readonly Regex Links = new(@"!?\[([^\]\n]*)\]\([^\)\n]*\)", RegexOptions.NonBacktracking);
    static readonly Regex Markers = new(@"\*\*|__|~~|`+", RegexOptions.NonBacktracking);
    static readonly Regex Spaces = new(@"\s+", RegexOptions.NonBacktracking);
    internal static Line[] Read(string body)
    {
        // Treat remote Markdown as bounded, inert text. No browser or external resources.
        const int chars = 16000, lines = 120;
        bool trimmed = body.Length > chars;
        if (trimmed) body = body[..(char.IsHighSurrogate(body[chars - 1]) ? chars - 1 : chars)];
        body = WebUtility.HtmlDecode(body).ReplaceLineEndings("\n").Replace('\t', ' ');
        var result = new List<Line>();
        foreach (string raw in Hidden.Replace(body, "").Split('\n'))
        {
            string line = raw.Trim().TrimStart('>').TrimStart();
            if (line.Length == 0 || line is "---" or "***" or "___" || line.StartsWith("```")) continue;
            if (result.Count >= lines) { trimmed = true; break; }
            bool header = line[0] == '#';
            bool bullet = line.Length > 1 && line[0] is '-' or '+' or '*' or '•' && line[1] == ' ';
            if (header) line = line.TrimStart('#').Trim();
            if (bullet) line = line[2..];
            line = Spaces.Replace(Markers.Replace(Links.Replace(line, "$1"), ""), " ").Trim();
            if (line.Length == 0) continue;
            if (line.Length > 800)
            {
                line = line[..(char.IsHighSurrogate(line[799]) ? 799 : 800)] + "…";
                trimmed = true;
            }
            result.Add(new(line, header, bullet));
        }
        if (trimmed) result.Add(new("긴 안내는 GitHub 릴리스에서 이어서 볼 수 있습니다."));
        return [.. result];
    }

    static StackPanel List(IEnumerable<Line> lines)
    {
        var list = Col();
        foreach (var entry in lines)
        {
            if (entry.Header)
            {
                list.Put(Txt(entry.Text, 15, Green, true, true).Space(0, 12, 0, 3));
                continue;
            }
            var row = list.Put(GridOf(entry.Bullet ? "16 *" : "*").Space(0, 7));
            if (entry.Bullet) row.Put(Txt("•", 14, Green).At(HorizontalAlignment.Left, VerticalAlignment.Top));
            var text = row.Put(Txt(entry.Text, 14, White, false, true), entry.Bullet ? 1 : 0);
            text.LineHeight = 22;
        }
        return list;
    }

    internal static void Preview(Sheet owner, StackPanel host, UpdateRelease? upcoming)
    {
        host.Children.Clear();
        string title = $"{upcoming?.Version ?? UpdateFeed.Installed}에서 달라진 점";
        var header = host.Put(GridOf("* a").Space(0, 18, 0, 0));
        header.Put(Txt(title, 17, White, true));
        if (upcoming?.Published is { } date)
            header.Put(Txt($"{date.LocalDateTime:yyyy. MM. dd.} 공개", 12, Soft), 1);
        var lines = Read(upcoming?.Notes ?? Current);
        var items = lines.SkipWhile(l => l.Header).TakeWhile(l => !l.Header).Take(4).ToArray();
        if (items.Length == 0) items = lines.Take(2).ToArray();
        if (items.Length == 0)
            host.Put(Txt("이 버전에는 등록된 변경 내역이 없습니다.", 14, Soft, false, true).Space(0, 9));
        else
        {
            static Line Short(Line l) => l.Text.Length <= 104 ? l :
                l with { Text = l.Text[..(char.IsHighSurrogate(l.Text[103]) ? 103 : 104)] + "…" };
            host.Put(List(items.Select(Short)));
            if (items.Length != lines.Length || items.Any(l => l.Text.Length > 104))
                host.Put(Btn("변경 내역 전체 보기", () => Show(owner, upcoming), "active", null, 32)
                    .At(HorizontalAlignment.Left).Space(0, 11));
        }
    }

    internal static void Show(Window owner, UpdateRelease? release = null)
    {
        var sheet = new Sheet(owner, $"{release?.Version ?? UpdateFeed.Installed} 변경 내역", 568);
        sheet.Body.Put(Txt(release == null ? "현재 설치된 버전" : "새 버전 안내", 13, Soft));
        sheet.Body.Put(List(Read(release?.Notes ?? Current)));
        sheet.Option("닫기");
        sheet.ShowForm();
    }
}
