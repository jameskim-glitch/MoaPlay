using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class WorkDialog
{
    void ShowCandidates()
    {
        foreach (var choice in choices)
        {
            var row = GridOf("* a");
            var text = row.Put(Col().Space(0, 0, 12, 0));
            text.Put(Txt(choice.RawTitle != "" ? choice.RawTitle : choice.ProductId, 14, White, true, true));
            var details = new[] { choice.ProductId, choice.Maker, choice.Released, string.Join(", ", choice.Cast.Take(5).Select(c => c.Display)) };
            text.Put(Txt(string.Join("   ·   ", details.Where(v => v != "")), 12.5, Soft, false, true).Space(0, 6));
            row.Put(Btn("이 상품 조회", () =>
            {
                if (request != null) return;
                InputCode.Text = "cid=" + choice.ProductId;
                _ = Lookup();
            }, "active", null, 34), 1);
            view.Put(Box(row, Card, 8, Line, 13).Space(0, 0, 0, 8));
        }
    }

    internal Sheet PasteSheet(ProductNumber number)
    {
        var modal = new Sheet(Sheet, "작품 정보 붙여넣기", Math.Min(640, Sheet.Width));
        modal.Body.Put(Txt(number.Text + "   ·   빈 항목만 채우기", 16, White, true));
        modal.Body.Put(Txt("품번과 함께 제목, 출시일, 출연, 제작사, 소개를 붙여넣으세요. 링크는 열지 않으며 내용은 이 PC에서만 처리합니다.", 13, Soft, false, true).Space(0, 7));
        var input = Input("", 161);
        input.AcceptsReturn = true;
        input.TextWrapping = TextWrapping.Wrap;
        input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        input.VerticalContentAlignment = VerticalAlignment.Top;
        input.Padding = new(10);
        modal.Body.Put(input.Placeholder($"품번: {number.Text}\n제목: …\n출연: …\n제작사: …").Space(0, 15));
        modal.Body.Put(Rule().Space(0, 17, 0, 13));
        var heading = modal.Body.Put(Txt("저장할 정보", 14, Green, true));
        var result = modal.Body.Put(Txt("", 13.5, Soft, false, true).Space(0, 8));
        result.LineHeight = 22;
        result.Text = "입력 후 미리보기를 누르세요. 기존 정보는 그대로 둡니다.";
        CatalogFill? pending = null;
        string[] fields = [];
        Button apply = null!;
        modal.Option("취소");
        modal.Option("미리보기", () =>
        {
            pending = null;
            modal.Warn("");
            try
            {
                var parsed = CatalogFill.Parse(input.Text, number);
                fields = parsed.Fill(item.Copy());
                result.Text = fields.Length == 0 ? "채울 수 있는 빈 항목이 없습니다." : string.Join("\n", fields);
                if (fields.Length > 0) pending = parsed;
            }
            catch (Exception error) { result.Text = ""; modal.Warn(error.Message); }
            heading.Text = $"저장할 정보   ·   {(pending == null ? 0 : fields.Length)}개";
            apply.IsEnabled = pending != null;
        }, false, "active");
        apply = modal.Option("빈 항목 저장", () =>
        {
            if (pending == null) return;
            try
            {
                if (home.CatalogJobs.Includes(item) || !fields.SequenceEqual(pending.Fill(item.Copy())))
                    throw new InvalidOperationException("작품 정보가 바뀌었습니다. 미리보기를 다시 확인하세요.");
                home.Db.FillCatalog([(item, null, pending)]);
                modal.Finish();
            }
            catch (Exception e) { modal.Warn(e.Message); }
        }, true);
        apply.IsEnabled = false;
        input.TextChanged += (_, _) =>
        {
            pending = null;
            apply.IsEnabled = false;
            heading.Text = "저장할 정보";
            result.Text = "미리보기로 추가할 항목을 확인하세요.";
            modal.Warn("");
        };
        modal.Loaded += (_, _) => input.Focus();
        return modal;
    }
    void PasteInfo()
    {
        if (request != null || home.CatalogJobs.Includes(item)) return;
        if (ProductIds.For(item) is not { } number)
        {
            Sheet.Warn("먼저 ‘직접 편집’에서 품번을 지정하세요.");
            return;
        }
        if (PasteSheet(number).ShowForm() == true)
        {
            choices = [];
            Render();
            Message("비어 있던 작품 정보를 저장했습니다. 최근 변경 내역에서 되돌릴 수 있습니다.", Green);
        }
    }
}
