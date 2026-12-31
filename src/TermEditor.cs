using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class TermEditor
{
    readonly Library db;
    readonly string movieKey, actorKey;
    internal readonly Sheet View;
    internal readonly TextBox Source = Input(""), Preferred = Input(""), Existing = Input(""), Query = Input("", 32);
    internal readonly CheckBox Auto;
    readonly List<TranslationTerm> terms;
    readonly TextBlock count = Txt("", 13, Soft, true);
    readonly StackPanel rows = Col();
    readonly Button add;
    TranslationTerm? editing;
    int limit = 30;

    internal TermEditor(Window owner, Library db, string movie = "", string actor = "", Correction? suggestion = null)
    {
        this.db = db;
        movieKey = movie;
        actorKey = actor;
        terms = movie != "" ? db.Local<List<TranslationTerm>>("film-terms", movie) ?? new() :
            actor != "" ? db.Local<List<TranslationTerm>>("actor-terms", "", actor) ?? new() : [.. db.Settings.TranslationTerms];
        View = new(owner, movie != "" ? "이 영상의 번역 사전" : actor != "" ? "배우별 번역 사전" : "개인 번역 사전", Math.Min(730, SystemParameters.WorkArea.Width - 30));
        var body = View.Body;
        body.Put(Head("이름과 말투를 내 취향에 맞게", 18));
        body.Put(Txt("원문 한 줄이 일치하면 선호 표현을 제안합니다. 문장 안의 단어를 바꾸려면 기존 번역도 입력하세요.",
            13.5, Soft, false, true).Space(0, 8)).LineHeight = 21;
        foreach (var box in new[] { Source, Preferred, Existing }) box.MaxLength = 100;
        var input = body.Put(GridOf("* * * a").Space(0, 14));
        input.Put(Field("원문", Source.Placeholder("例   先輩")));
        input.Put(Field("선호하는 한국어", Preferred.Placeholder("선배")).Space(9), 1);
        input.Put(Field("기존 번역  ·  선택", Existing.Placeholder("선배님")).Space(9), 2);
        add = input.Put(Btn("추가", () => Add(), "active", null, 37).Space(9, 21), 3);
        var note = body.Put(GridOf("* a").Space(0, 7));
        note.Put(Txt("예를 들어 ‘ちょっと待って’ 한 줄을 ‘잠깐만’으로 지정할 수 있습니다.", 12.5, Dim, false, true));
        note.Put(Btn("입력 비우기", () => Edit(null), "ghost", null, 29), 1).Padding = new(7, 2, 7, 2);
        body.Put(Rule().Space(0, 11, 0, 12));
        var title = body.Put(GridOf("* 230"));
        title.Put(count);
        title.Put(Query.Placeholder("원문 또는 한국어 검색"), 1);
        Query.TextChanged += (_, _) => { limit = 30; Draw(); };
        var list = body.Put(Scroll(rows).Space(0, 8, 0, 10));
        list.MaxHeight = 210;
        Auto = body.Put(Check("자동·일괄 번역 시 사전 적용본을 함께 저장하고 선택", db.Settings.MakeGlossaryCopy).Space(0, 5));
        body.Put(Txt("적용 가능한 줄이 있을 때만 사본을 추가합니다. 모델 번역도 남겨 두며 ‘번역 검수’에서 한 줄씩 되돌릴 수 있습니다.",
            13, Soft, false, true).Space(0, 8)).LineHeight = 20;
        if (movie != "" || actor != "") Auto.ShowIf(false);
        if (suggestion != null)
        {
            Edit(terms.FirstOrDefault(t => t.Source == suggestion.Source));
            Source.Text = suggestion.Source;
            Preferred.Text = suggestion.Preferred;
        }
        View.Option("취소");
        View.Option("사전 저장", Save, true);
        Draw();
    }

    void Edit(TranslationTerm? term)
    {
        editing = term;
        Source.Text = term?.Source ?? "";
        Preferred.Text = term?.Preferred ?? "";
        Existing.Text = term?.Existing ?? "";
        add.Content = term == null ? "추가" : "수정";
        View.Warn("");
        Source.Focus();
    }

    bool Add()
    {
        var value = new TranslationTerm(Source.Text.Trim(), Preferred.Text.Trim(), Existing.Text.Trim());
        var next = new List<TranslationTerm>(terms);
        if (editing == null) next.Add(value);
        else next[next.IndexOf(editing)] = value;
        try { _ = new TranslationTerms(next); }
        catch (Exception ex) { View.Warn(ex.Message); return false; }
        terms.Clear();
        terms.AddRange(next);
        Query.Clear();
        Edit(null);
        Draw();
        return true;
    }

    void Draw()
    {
        string query = Query.Text.Trim();
        var result = terms.Where(t => t.Source.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            t.Preferred.Contains(query, StringComparison.OrdinalIgnoreCase) || t.Existing.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Reverse().ToArray();
        count.Text = $"등록한 표현   {terms.Count:N0}개" + (query != "" ? $"    ·    검색 {result.Length:N0}개" : "");
        rows.Children.Clear();
        foreach (var t in result.Take(limit))
        {
            var row = rows.Put(GridOf("* 27 * * a a").Space(0, 2, 0, 3));
            row.Put(Txt(t.Source, 14, White, true).Hint(t.Source));
            row.Put(Txt("→", 15, Dim), 1);
            row.Put(Txt(t.Preferred, 14, Green).Hint(t.Preferred), 2);
            row.Put(Txt(t.Existing == "" ? "한 줄 일치" : "기존  " + t.Existing, 12.5, Soft).Hint(t.Existing), 3);
            row.Put(IconBtn("edit", "표현 수정", () => Edit(t), 30), 4);
            row.Put(IconBtn("x", "표현 삭제", () => { terms.Remove(t); if (t == editing) Edit(null); Draw(); }, 30), 5);
        }
        if (limit < result.Length) rows.Put(Btn("더 보기", () => { limit += 30; Draw(); }, "chip", null, 31));
        if (result.Length == 0)
            rows.Put(Txt(query == "" ? "첫 표현을 등록해 보세요." : "일치하는 표현이 없습니다.", 14, Dim).Space(0, 9, 0, 14));
    }

    void Save()
    {
        if ((Source.Text.Trim() + Preferred.Text.Trim() + Existing.Text.Trim()).Length > 0 && !Add()) return;
        var p = db.Settings;
        var old = (p.TranslationTerms, p.MakeGlossaryCopy);
        try
        {
            if (movieKey.Length > 0 || actorKey.Length > 0)
            {
                if (movieKey != "" && db.FindMovie(movieKey) == null) throw new InvalidDataException("영상이 목록에서 사라졌습니다.");
                string area = movieKey != "" ? "film-terms" : "actor-terms";
                if (terms.Count == 0) db.DeleteLocal(area, movieKey, actorKey);
                else db.PutLocal(area, terms, movieKey, actorKey);
                View.Finish();
                return;
            }
            p.TranslationTerms = [.. terms];
            p.MakeGlossaryCopy = Auto.IsChecked == true;
            db.SaveSettings();
            View.Finish();
        }
        catch (Exception ex)
        {
            (p.TranslationTerms, p.MakeGlossaryCopy) = old;
            View.Warn(ex.Message);
        }
    }
}
