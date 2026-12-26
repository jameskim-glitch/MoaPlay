using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MoaPlay;

// Store both the source taxonomy and the Korean term. A user correction is layered on at display time.
public sealed record GenreTag(string Id, string Original, string Korean)
{
    [JsonIgnore] public string Key => Id == "" ? "jp:" + Original : "id:" + Id;
    internal string Display(IReadOnlyDictionary<string, string>? user) => user?.GetValueOrDefault(Original) ?? Korean;
    internal bool Waiting(IReadOnlyDictionary<string, string>? user) => Display(user).Length == 0;
    internal bool Valid() => Id != null && Regex.IsMatch(Id, @"\A[0-9A-Za-z_-]{0,32}\z") &&
        GenreTerms.ValidText(Original, 100) && Korean != null && (Korean.Length == 0 || GenreTerms.ValidText(Korean, 64));
}

internal static class GenreTerms
{
    internal static bool ValidText(string? s, int cap) => !string.IsNullOrWhiteSpace(s) && s.Length <= cap &&
        s.Trim() == s && s.Any(char.IsLetterOrDigit) && !s.StartsWith('#') && !s.Any(char.IsControl) && s.IndexOfAny([',', '，', '、', ';', '<', '>']) < 0;
    internal static string Key(string s) => Times.Normal(s.Trim().TrimStart('#')).Replace('・', '·');
    internal static readonly IEqualityComparer<string> TagEquality = EqualityComparer<string>.Create(
        (a, b) => ReferenceEquals(a, b) || a != null && b != null && Key(a) == Key(b), s => StringComparer.Ordinal.GetHashCode(Key(s)));
    static string KeyJa(string text) => text.Normalize(NormalizationForm.FormKC).Replace(" ", "").Replace('·', '・');
    static readonly Dictionary<string, string> standard = Build();
    static Dictionary<string, string> Build()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in Terms.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !ValidText(pair[1], 64))
                throw new InvalidDataException("장르 번역표의 형식이 올바르지 않습니다.");
            foreach (var original in pair[0].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var key = KeyJa(original);
                if (d.TryGetValue(key, out string? old) && old != pair[1])
                    throw new InvalidDataException("장르 번역표에 중복 항목이 있습니다.");
                d[key] = pair[1];
            }
        }
        return d;
    }
    public static GenreTag? FromSource(string id, string original)
    {
        var s = Fanza.Clean(original, 101).Normalize(NormalizationForm.FormKC).Trim().TrimStart('#').Trim();
        s = Regex.Replace(s, @"[,;、]+", "・");
        if (!ValidText(s, 100) || s is "-" or "----" or "未公開" or "該当なし" or "その他なし" || !s.Any(char.IsLetterOrDigit) || s.Contains("://"))
            return null;
        string code = Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,32}\z") ? id : "";
        bool lookup = standard.TryGetValue(KeyJa(s), out var ko);
        if (!lookup && !WorkInfo.Japanese(s) && s.Length <= 64)
            ko = s;
        return new(code, s, ko ?? "");
    }
    public static string MachineLabel(string text, string original)
    {
        string ko = Fanza.Clean(text, 130).Normalize(NormalizationForm.FormKC).Trim().Trim('#', ' ', '"', '“', '”', '\'', '「', '」', '。', '.');
        ko = Regex.Replace(ko, @"[,、;・]+", "·");
        ko = Regex.Replace(ko, @"\s*·\s*", "·");
        if (!ValidText(ko, 64) || ko.Length > Math.Max(22, original.Length * 4 + 6) ||
            !Regex.IsMatch(ko, @"[가-힣]") || WorkInfo.Japanese(ko) || ko.Contains("://") ||
            Regex.IsMatch(ko, @"^(번역|장르|한국어)\s*[:：]|(.{2,10})\2{3,}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(80)))
            return "";
        return ko;
    }
    // One label per FANZA genre. Alternate spellings of the same category share a Korean name.
    // Technical designations and proper names keep their familiar abbreviations.
    const string Terms = """
    ドラマ=드라마
    ドキュメンタリー|ドキュメント=다큐멘터리
    アクション=액션
    映画|劇場版=영화
    恋愛|ラブストーリー|恋愛ドラマ=로맨스
    純愛=순애
    ロマンス=로맨스
    コメディ|コメディー|お笑い=코미디
    ラブコメ|ラブコメディ=로맨틱 코미디
    ミステリー|ミステリ=미스터리
    サスペンス=서스펜스
    ホラー=공포
    スリラー=스릴러
    ファンタジー=판타지
    バラエティ|バラエティー=예능
    インタビュー=인터뷰
    旅行|旅=여행
    温泉|温泉旅行=온천
    鉄道|電車=기차
    海|海辺=바다
    風景|景色=풍경
    自然=자연
    推理=추리
    歴史|時代劇=시대극
    戦争=전쟁
    冒険|アドベンチャー=모험
    海外ドラマ=해외 드라마
    韓流|韓流ドラマ=한류 드라마
    スペシャル=스페셜
    ワンカット=원테이크
    ノーカット=무편집
    ショートドラマ=숏 드라마
    青春=청춘
    日常|日常系=일상
    スポーツ=스포츠
    イメージビデオ|イメージ=이미지 영상
    音楽=음악
    コンサート|ライブ=라이브
    ダンス=댄스
    アニメ|アニメーション=애니메이션
    ゲーム=게임
    漫画|コミック=만화
    原作あり|原作=원작 있음
    実写化=실사화
    企画|企画物=기획물
    シリーズ=시리즈
    セット商品=세트 상품
    オリジナル作品=오리지널 작품
    限定配信=한정 공개
    リマスター|リマスター版=리마스터
    再編集=재편집
    完全収録=전체 수록
    期間限定=기간 한정
    特典付き|特典映像付き=특전 포함
    メイキング=메이킹
    デビュー作品|デビュー作|デビュー=데뷔작
    引退作品|引退作=은퇴작
    復帰作品|復帰作=복귀작
    新人|新人女優=신인
    初作品|初出演=첫 출연
    単体作品|単体女優|単体=단독 출연
    共演|共演作品=공동 출연
    豪華共演=합동 출연
    複数女優=다수 출연
    総集編・ベスト|総集編|ベスト・総集編|ベスト盤=총집편
    オムニバス=옴니버스
    全編撮りおろし|撮り下ろし|撮りおろし=신규 촬영
    4時間以上作品|4時間以上=4시간 이상
    8時間以上作品|8時間以上=8시간 이상
    長時間作品=장편
    短編|ショート=단편
    完全版=완전판
    特別編=특별편
    未公開映像=미공개 영상
    独占配信|独占|独占動画=독점 공개
    配信限定|動画配信限定=온라인 한정
    先行配信|先行独占配信=선공개
    FANZA独占|FANZA独占配信=FANZA 독점
    FANZA限定=FANZA 한정
    ハイビジョン|HD画質|HD=고화질(HD)
    フルハイビジョン|フルHD|FHD=풀HD
    高画質=고화질
    4K|4K作品|4K画質=4K
    8K|8K作品|8K画質=8K
    VR|VR専用|VR動画|VR作品=VR
    高画質VR=고화질 VR
    ハイクオリティVR=고화질 VR
    8KVR|8K VR=8K VR
    3D映像=3D
    スマートフォン専用|スマホ専用=모바일 전용
    縦型動画|縦動画=세로 영상
    主観|主観映像|主観視点=1인칭 시점
    自撮り=셀프 촬영
    盗撮=몰래카메라
    素人|素人系=아마추어
    ナンパ=헌팅
    逆ナンパ|逆ナン=역헌팅
    露出=노출
    野外・露出|野外=야외
    屋外=야외
    デート=데이트
    カップル=커플
    恋人|彼氏・彼女=연인
    彼女=여자친구
    同棲=동거
    結婚=결혼
    夫婦=부부
    新婚=신혼
    人妻・主婦|人妻|主婦=유부녀·주부
    不倫・浮気|不倫|浮気=불륜·바람
    寝取り・寝取られ・NTR|寝取られ・NTR|寝取られ|NTR=네토라레(NTR)
    年上=연상
    年下=연하
    年の差|年齢差=나이 차이
    友達|友人=친구
    同級生=동창
    同窓会=동창회
    同僚=직장 동료
    上司=상사
    部下=부하 직원
    幼なじみ|幼馴染=소꿉친구
    姉妹=자매
    美少女=미소녀
    美女|美人=미인
    お姉さん|おねえさん=누나
    美熟女=미시
    熟女=중년 여성
    熟女・人妻=중년 여성·유부녀
    ギャル=갸루
    清楚系|清楚=청순
    お嬢様=아가씨
    癒し系=힐링
    アイドル=아이돌
    アイドル・芸能人=아이돌·연예인
    芸能人=연예인
    グラビアアイドル=그라비아 아이돌
    モデル=모델
    女優=여배우
    女子アナ|アナウンサー=아나운서
    女教師|教師=교사
    女医=여의사
    看護師|ナース・看護婦|看護婦|ナース=간호사
    秘書=비서
    OL=직장 여성
    OL・秘書=직장 여성·비서
    キャビンアテンダント|スチュワーデス=승무원
    メイド=메이드
    ウェイトレス=여성 종업원
    エステティシャン=피부 관리사
    エステ=에스테틱
    エステ・マッサージ=에스테틱·마사지
    マッサージ=마사지
    マネージャー=매니저
    コスプレ|コスチューム=코스프레
    制服=제복
    スーツ=정장
    着物・浴衣=기모노·유카타
    着物=기모노
    浴衣=유카타
    水着=수영복
    競泳・スクール水着|競泳水着・スクール水着=경기용·학교 수영복
    競泳水着=경기용 수영복
    ビキニ=비키니
    下着|ランジェリー=속옷
    パンスト|ストッキング=스타킹
    ハイヒール=하이힐
    ニーハイ=니삭스
    メガネ|眼鏡=안경
    マスク=마스크
    黒髪=흑발
    金髪=금발
    ショートカット|ショートヘア=숏컷
    ロングヘア|ロングヘアー=긴 머리
    スレンダー|スリム=슬림
    長身|高身長=장신
    小柄|低身長=단신
    ぽっちゃり=통통한 체형
    日焼け|日焼け跡=태닝
    美脚=각선미
    美尻=힙 라인
    巨乳=거유
    爆乳=폭유
    貧乳|微乳=빈유
    美乳=미유
    汗だく=땀
    キス・接吻|接吻|キス=키스
    淫乱・ハード系|ハード系=하드코어
    フェチ=페티시
    フェラ|フェラチオ=펠라치오
    中出し=질내사정
    潮吹き=시오후키
    レズ|レズビアン=레즈비언
    女子大生=여대생
    会社・オフィス|オフィス=사무실
    病院=병원
    ホテル=호텔
    自宅=집
    お風呂・シャワー|風呂・シャワー=목욕·샤워
    プール=수영장
    海外|海外作品=해외
    VR対応=VR 지원
    日本語吹替=일본어 더빙
    4K対応=4K 지원
    二次元=2D
    3DCG=3D CG
    外国人=외국인
    日本人=일본인
    韓国人=한국인
    中国人=중국인
    アジア|アジア系=아시아
    洋画=서양 영화
    字幕付き|字幕=자막 포함
    日本語字幕=일본어 자막
    韓国語字幕=한국어 자막
    """;
}

