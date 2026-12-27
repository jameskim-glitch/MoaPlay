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
        - 카드나 목록에서 여러 영상을 선택해 자동 자막과 한국어 번역을 한 번에 실행할 수 있습니다.
        - 기존 SRT·VTT 자막만 번역할 수 있습니다. 원본 영상과 기존 자막은 그대로 유지됩니다.
        - 자막 작업 목록에서 진행률을 보고 일시정지하거나 실패한 작업을 다시 시도하세요. 다음 실행 때 남은 작업을 이어갈 수 있습니다.
        - 재생 창과 라이브러리를 따로 최소화하고 전환할 수 있습니다. 영상을 보면서 목록 검색과 자막 작업을 계속하세요.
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
