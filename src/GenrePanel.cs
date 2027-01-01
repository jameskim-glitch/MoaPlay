using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class WorkDialog
{
    public string Tag { get; private set; } = "";
    void ShowTags(WorkInfo? info, bool trial, bool busy)
    {
        var record = item;
        if (trial && info != null)
        {
            record = item.Copy();
            if (info.JacketOnly && record.Online?.ProductId != info.ProductId) record.DropInfo();
            record.SetInfo(info, true);
        }
        var groups = record.LinkedTags();
        var automatic = groups.Where(g => g.Genres.Count > 0).ToArray();
        var manual = groups.Where(g => g.Genres.Count == 0).ToArray();
        bool clickable = owner == home && !trial;
        void Chips(IEnumerable<TagGroup> tags, bool online)
        {
            var row = view.Put(new WrapPanel().Space(0, 6));
            foreach (var tag in tags)
            {
                string[] aliases = tag.Genres.Select(g => g.Original).Distinct().ToArray();
                string label = jp && online ? string.Join(" · ", aliases) : tag.Name;
                var text = Txt("#" + label, 13, online ? Green : Soft, true);
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                var chip = Btn(text, clickable ? () => { Tag = tag.Name; Sheet.Close(); }
                : null, online ? "active" : "chip", null, 29);
                chip.Padding = new(10, 2, 10, 3);
                chip.MaxWidth = 310;
                chip.Cursor = clickable ? Cursors.Hand : Cursors.Arrow;
                var lines = new List<string> { tag.Name };
                if (online)
                    lines.Add("FANZA   ·   " + string.Join(", ", aliases));
                if (tag.Local.Count != 0)
                    lines.Add("직접 등록한 태그   ·   " + string.Join(", ", tag.Local));
                if (clickable)
                    lines.Add("이 태그가 있는 영상 보기");
                chip.Hint(string.Join("\n", lines));
                row.Put(chip.Space(0, 0, 6, 6));
            }
        }
        bool showOnline = info != null && !info.JacketOnly && (info.Genres.Length > 0 || home.Db.Settings.GenreTags);
        if (showOnline)
        {
            var header = view.Put(GridOf("a a * a a"));
            header.Put(Txt("FANZA 장르", 14.5, White, true));
            if (automatic.Length > 0)
                header.Put(Txt($"{automatic.Length}개", 12.5, Green, true).Space(8), 1);
            var hidden = info!.Genres.Count(g => record.HiddenGenres.Contains(g.Key));
            if (!trial && !busy && hidden > 0)
                header.Put(Btn($"숨긴 장르 {hidden}개 복원", RestoreGenres, "ghost", null, 30), 3);
            if (!trial && !busy && info.Genres.Length > 0)
            {
                var edit = header.Put(ActionBtn("edit", "번역 수정", EditGenres, "ghost", 30), 4);
                edit.Padding = new(6, 0, 7, 0);
                edit.FontSize = 12.5;
                edit.Hint("이 작품의 장르 번역을 바꾸면 같은 장르가 있는 모든 영상에 적용됩니다.");
            }
            if (automatic.Length > 0)
                Chips(automatic, true);
            if (info.Genres.Length == 0)
                view.Put(Txt("저장된 장르가 없습니다. FANZA 조회에서 ‘장르 태그만 보완’을 선택할 수 있습니다.", 13, Soft, false, true).Space(0, 6));
            var untranslated = info.Genres.Where(g => !record.HiddenGenres.Contains(g.Key) && g.Waiting(record.GenreNames)).Select(g => g.Original).Distinct().ToArray();
            if (untranslated.Length > 0)
                view.Put(Txt("번역 대기   ·   " + string.Join("  ·  ", untranslated), 12.5, Amber, false, true).Space(0, 5));
            if (!trial && automatic.Length == 0 && hidden > 0)
                view.Put(Txt("이 영상에서 장르 태그를 숨겼습니다.", 13, Dim).Space(0, 6));
        }
        if (manual.Length != 0)
        {
            view.Put(Txt("내 태그", 13.5, Soft, true).Space(0, showOnline ? 7 : 0));
            Chips(manual, false);
        }
        if (showOnline || manual.Length != 0)
            view.Put(Rule().Space(0, 11, 0, 13));
    }
    internal void RestoreGenres()
    {
        try
        {
            home.Db.ModifyInfo(item, m => m.HiddenGenres = []);
            Render();
        }
        catch (Exception e) { Sheet.Warn(e.Message); }
    }
    void EditGenres()
    {
        if (item.Online == null)
            return;
        var form = TermEditor(item.Online);
        if (form.ShowForm() == true)
            Render();
    }
    internal Sheet TermEditor(WorkInfo work)
    {
        var form = new Sheet(Sheet, "장르 번역 수정", 680);
        var terms = home.Db.Settings.GenreNames;
        var fields = new Dictionary<string, TextBox>(StringComparer.Ordinal);
        form.Body.Put(Txt("같은 일본어 장르가 있는 모든 영상과 앞으로 추가할 영상에 적용됩니다. 비워 두면 기본 번역을 사용합니다.", 13.5, Soft, false, true).Space(0, 2, 0, 16));
        var labels = form.Body.Put(GridOf("1.1* 1* 1.25*"));
        labels.Put(Txt("일본어 원명", 13, Soft, true));
        labels.Put(Txt("기본 번역", 13, Soft, true), 1);
        labels.Put(Txt("사용할 태그", 13, Green, true), 2);
        foreach (var genre in work.Genres.DistinctBy(g => g.Original))
        {
            string original = genre.Original;
            string normal = genre.Korean != "" ? genre.Korean : "번역 대기";
            var row = form.Body.Put(GridOf("1.1* 1* 1.25*").Space(0, 9));
            row.Put(Txt(original, 13.5, White, false, true).Space(0, 0, 10));
            row.Put(Txt(normal, 13.5, Soft, false, true).Space(0, 0, 10), 1);
            var input = fields[original] = Input(terms.GetValueOrDefault(original) ?? "", 35);
            input.MaxLength = 64;
            row.Put(input.Placeholder(genre.Korean != "" ? "기본 번역 사용" : "직접 입력"), 2);
            System.Windows.Automation.AutomationProperties.SetName(input, original + " 장르 번역");
        }
        form.Option("기본값으로", () => { foreach (var field in fields.Values) field.Clear(); }, false, "ghost");
        form.Option("취소");
        form.Option("저장", () =>
        {
            var changes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (original, input) in fields)
            {
                var value = input.Text.Trim().TrimStart('#').Trim();
                if (value != "" && !GenreTerms.ValidText(value, 64))
                {
                    form.Warn("한 칸에 태그 하나씩 입력하세요. 쉼표와 줄바꿈은 사용할 수 없습니다.");
                    input.Focus();
                    return;
                }
                changes[original] = value;
            }
            try
            {
                home.Db.UpdateTerms(changes);
                form.Finish();
            }
            catch (Exception e) { form.Warn(e.Message); }
        }, true);
        return form;
    }
}

