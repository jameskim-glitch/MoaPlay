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
        - 품번 뒤에 FHD 같은 화질 표시가 붙어도 품번을 찾습니다. 상품 번호에 필요한 접두사와 영문 끝글자도 확인합니다.
        - FANZA에 재출시판만 있으면 같은 품번으로 다시 찾습니다. 후보가 여러 개면 작품 정보에서 직접 선택하세요.
        - 상세 정보를 받지 못하면 품번이 일치하는 DMM 공식 표지를 확인합니다. ‘공식 표지만 받음’ 필터로 모아 볼 수 있습니다.
        - FANZA 조회에서 ‘미조회·실패·표지만 다시 찾기’를 선택하면 보완이 필요한 영상만 다시 조회합니다.
        - 작품 정보의 ‘정보 붙여넣기’로 품번이 맞는 빈 항목만 채우세요. 저장 전 미리보기와 최근 변경 내역에서 실행 취소를 지원합니다.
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
