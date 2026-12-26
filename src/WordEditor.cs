using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal static class WordEditor
{
    internal static Sheet Create(Shell home, Window owner)
    {
        var db = home.Db;
        var s = new Sheet(owner, "가림말 사전", Math.Min(633, SystemParameters.WorkArea.Width - 46));
        var terms = new Dictionary<string, string>(db.Settings.WordRules);
        s.Body.Put(Txt("제목과 소개에서 바꿀 표현을 추가하세요. 일본어는 번역 전에, 한국어는 표시할 때 적용합니다.", 14, Soft, false, true)).LineHeight = 21;
        s.Body.Put(Txt("기본 예시    치● → 치한       최O술 → 최면술       催○ → 催眠", 13, Green, true, true).Space(0, 13));
        var form = s.Body.Put(GridOf("* 30 * a").Space(0, 16));
        var left = Input("");
        left.MaxLength = 64;
        var right = Input("");
        right.MaxLength = 64;
        form.Put(Field("가려진 말", left.Placeholder("예시  여O길")));
        form.Put(Txt("→", 16, Green, true).At(HorizontalAlignment.Center).Space(0, 20), 1);
        form.Put(Field("바꿀 말", right.Placeholder("여행길")), 2);
        var rows = Col();
        var count = Txt("", 13, Green, true);
        void Draw()
        {
            count.Text = $"내가 등록한 표현   {terms.Count:N0}개";
            rows.Children.Clear();
            foreach (var (from, to) in terms.OrderBy(k => k.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var line = rows.Put(GridOf("* 30 * a a").Space(0, 2, 2, 4));
                line.Put(Txt(from, 14, White, true).Hint(from));
                line.Put(Txt("→", 14, Dim).At(HorizontalAlignment.Center), 1);
                line.Put(Txt(to, 14, Soft).Hint(to), 2);
                line.Put(IconBtn("edit", "수정", () => { left.Text = from; right.Text = to; right.Focus(); right.SelectAll(); }, 29), 3);
                line.Put(IconBtn("x", "이 규칙 삭제", () => { terms.Remove(from); if (Wording.Key(left.Text) == from) { left.Clear(); right.Clear(); } Draw(); }, 29), 4);
            }
            if (terms.Count == 0)
                rows.Put(Txt("추가한 표현이 없습니다. 기본 사전은 자동으로 적용됩니다.", 13, Dim, false, true).Space(0, 6, 0, 8));
        }
        bool Add()
        {
            string key = Wording.Key(left.Text);
            string value = right.Text.Trim();
            try
            {
                var copy = new Dictionary<string, string>(terms) { [key] = value };
                _ = new Wording(copy);
                terms = copy;
                left.Clear();
                right.Clear();
                s.Warn("");
                Draw();
                left.Focus();
                return true;
            }
            catch (Exception e) { s.Warn(e.Message); return false; }
        }
        form.Put(Btn("추가", () => Add(), "active", null, 37).Space(9, 21), 3);
        s.Body.Put(Txt("○ 자리에 ●, ⬤, ⚫ 또는 영문 O를 써도 됩니다. 일본어와 한국어는 각각 같은 언어로 입력하세요. 같은 가림말은 새 표현으로 교체됩니다.", 12.5, Dim, false, true).Space(0, 9)).LineHeight = 19;
        s.Body.Put(Rule().Space(0, 16, 0, 14));
        s.Body.Put(count);
        var scroll = s.Body.Put(Scroll(rows).Space(0, 7));
        scroll.MaxHeight = 210;
        Draw();
        s.Body.Put(Txt("저장하면 기존 영상의 표시와 검색도 바뀝니다. 이미 번역한 일본어는 ‘가림말 다시 번역’으로 반영하세요. 원문과 영상 파일은 그대로 둡니다.", 13, Soft, false, true).Space(0, 13)).LineHeight = 20;
        s.Option("취소");
        s.Option("사전 저장", () =>
        {
            if (home.CatalogJobs.Busy)
            {
                s.Warn("작품 조회나 번역을 마친 후에 저장하세요.");
                return;
            }
            if ((left.Text.Trim() != "" || right.Text.Trim() != "") && !Add())
                return;
            try
            {
                db.SetWording(terms);
                s.Finish();
            }
            catch (Exception e) { s.Warn(e.Message); }
        }, true);
        return s;
    }
}
