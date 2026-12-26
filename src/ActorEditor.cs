using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class ActorPanel
{
    internal Sheet Editor()
    {
        var current = Person;
        var saved = current.Primary.Edit;
        var s = new Sheet(Sheet, "배우 프로필 편집", Math.Min(605, SystemParameters.WorkArea.Width - 48));
        s.Body.Put(Txt("직접 입력한 내용은 이 PC에 저장하며 FANZA를 다시 조회해도 유지합니다.", 13.5, Soft, false, true));
        var lead = s.Body.Put(GridOf("140 *").Space(0, 18));
        var visual = lead.Put(Col().Space(0, 0, 15, 0).At(HorizontalAlignment.Stretch, VerticalAlignment.Top));
        var form = lead.Put(Col().At(HorizontalAlignment.Stretch, VerticalAlignment.Top), 1);
        var name = Input(saved.Name);
        name.MaxLength = 96;
        form.Put(Field("대표 이름", name.Placeholder(current.Primary.Best?.Display ?? current.Name)));
        var aliases = Input(string.Join(", ", saved.Aliases));
        aliases.MaxLength = 12000;
        form.Put(Field("검색할 다른 이름", aliases.Placeholder("이름, 옛 활동명, 영문 이름")).Space(0, 14));
        form.Put(Txt("쉼표로 구분합니다. 이미 다른 이름으로 등록된 배우는 ‘활동명 묶기’에서 연결하세요.", 12.5, Soft, false, true).Space(0, 7));
        var photo = visual.Put(GridOf());
        string key = saved.Photo;
        byte[]? pending = null;
        string selectedPath = "";
        bool enabled = db.Settings.CatalogPhotos;
        void Choose()
        {
            var select = new OpenFileDialog { Title = "배우 사진 선택", Filter = "JPEG 또는 PNG|*.jpg;*.jpeg;*.png", CheckFileExists = true };
            if (select.ShowDialog(s) != true)
                return;
            try
            {
                using var stream = File.OpenRead(select.FileName);
                if (stream.Length is < 500 or > Artwork.MaxBytes)
                    throw new InvalidDataException();
                byte[] bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                key = Artwork.Save(bytes, avatar: true, validateOnly: true);
                selectedPath = select.FileName;
                pending = bytes;
                s.Warn("");
                Draw();
            }
            catch (Exception) { s.Warn("사진을 불러오지 못했습니다. 가로·세로 48픽셀 이상, 12MB 이하인 JPEG 또는 PNG를 선택하세요."); }
        }
        Button revert = null!;
        var choose = visual.Put(Btn("사진 선택", Choose, "active", null, 31).Space(0, 7));
        choose.IsEnabled = enabled;
        revert = visual.Put(Btn("내 사진 해제", () => { key = ""; pending = null; selectedPath = ""; Draw(); }, "ghost", null, 28).Space(0, 3));
        revert.FontSize = 12.5;
        void Draw()
        {
            photo.Children.Clear();
            var natural = current.Primary.Best?.Portrait ?? "";
            if (!File.Exists(natural))
                natural = current.Members.Skip(1).Select(m => m.Picture).FirstOrDefault(File.Exists) ?? "";
            photo.Put(Photo(s, pending != null ? selectedPath : key == "" ? natural : Artwork.PathFor(key), 131, enabled));
            revert.ShowIf(key != "" && enabled);
        }
        Draw();
        if (!enabled)
            s.Body.Put(Txt("사진을 등록하려면 FANZA 조회 설정에서 배우 사진 표시를 켜세요.", 12.5, Amber, false, true).Space(0, 9));
        var details = s.Body.Put(GridOf("1* 1.35*").Space(0, 16));
        var birth = Input(saved.Birthday);
        birth.MaxLength = 10;
        var origin = Input(saved.Origin);
        origin.MaxLength = 100;
        details.Put(Field("생년월일", birth.Placeholder("YYYY-MM-DD")).Space(0, 0, 7));
        details.Put(Field("출신지", origin.Placeholder("선택 사항")).Space(7), 1);
        var bio = Input(saved.Bio, 92);
        bio.AcceptsReturn = true;
        bio.TextWrapping = TextWrapping.Wrap;
        bio.VerticalContentAlignment = VerticalAlignment.Top;
        bio.Padding = new Thickness(11, 8, 11, 8);
        bio.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        bio.MaxLength = 4000;
        s.Body.Put(Field("소개와 메모", bio.Placeholder("이 배우에 대해 기억해 둘 내용")).Space(0, 14));
        if (current.Members.Length > 1)
            s.Body.Put(Txt("지금 선택한 대표 활동명에 저장합니다. 다른 활동명에 등록한 프로필도 분리 후 유지됩니다.", 12.5, Soft, false, true).Space(0, 9));
        s.Option("취소");
        s.Option("저장", () =>
        {
            try
            {
                string label = name.Text.Trim();
                var names = Times.Names(aliases.Text);
                if (!PersonEdit.NameOk(label) || names.Length > 128 || !names.All(PersonEdit.NameOk))
                {
                    s.Warn("대표 이름은 한 개만 입력하고, 다른 이름은 각각 96자 이내로 적어 주세요.");
                    return;
                }
                string date = birth.Text.Trim().Replace('.', '-').Replace('/', '-');
                if (date.Length == 8 && date.All(char.IsAsciiDigit))
                    date = date[..4] + "-" + date.Substring(4, 2) + "-" + date[6..];
                if (!PersonEdit.BirthValid(date))
                {
                    s.Warn("생년월일을 1990-01-01 형식으로 확인하세요.");
                    return;
                }
                if (date != "" && current.Members.Skip(1).Any(m => m.Edit.Birthday != "" && m.Edit.Birthday != date))
                {
                    s.Warn("연결된 활동명의 생년월일과 다릅니다. 먼저 연결을 확인하세요.");
                    return;
                }
                db.ActorsIndex.Require(current);
                if (pending != null)
                    Artwork.Save(pending, key, avatar: true);
                db.EditPerson(current, new()
                {
                    Name = label,
                    BrowseId = saved.BrowseId,
                    Aliases = names,
                    Photo = key,
                    Birthday = date,
                    Origin = origin.Text.Trim(),
                    Bio = bio.Text.Trim()
                });
                s.Finish();
            }
            catch (Exception e) { s.Warn(e.Message); }
        }, true);
        return s;
    }
}

