using System.Net.Http;

namespace MoaPlay;

internal static partial class ProductIds
{
    // The digital card and the DVD use different padding. Only families with
    // a known canonical pairing may supply a jacket without a catalog record.
    internal static (string Digital, string Dvd)? JacketIds(ProductNumber code)
    {
        if (code.ExactCid != "")
            return (code.ExactCid, code.ExactCid);
        if (!code.Auto || code.Digits.Length > 5 || code.Digits.TrimStart('0').Length > 3)
            return null;
        string? prefix = code.Maker switch
        {
            "nhdtb" or "star" or "stars" or "start" => "1",
            "hunta" => "",
            "mcsr" => "57",
            "mdbk" => "h_1496",
            "aoz" => "h_308",
            "rix" => "118",
            _ => null
        };
        if (prefix == null) return null;
        var stem = prefix + code.Maker;
        var digits = code.Digits.TrimStart('0');
        var digital = stem + digits.PadLeft(5, '0') + code.Suffix;
        var dvd = stem + digits.PadLeft(3, '0') + code.Suffix;
        return Matches(code, digital) && ValidId(dvd) ? (digital, dvd) : null;
    }
}

internal sealed partial class Fanza
{
    async Task<WorkInfo> RecoverJacket(ProductNumber code, CancellationToken token)
    {
        if (ProductIds.JacketIds(code) is not { } ids)
            throw new LookupProblem("일치하는 상품이 없습니다. 품번 또는 상품 링크를 확인하세요.");
        bool interrupted = false;
        foreach (string path in new[] {
            $"digital/video/{ids.Digital}/{ids.Digital}pl.jpg",
            $"mono/movie/adult/{ids.Dvd}/{ids.Dvd}pl.jpg" })
        {
            token.ThrowIfCancellationRequested();
            byte[] data;
            try
            {
                data = await Request(new Uri("https://pics.dmm.co.jp/" + path), null, Artwork.MaxBytes,
                    token, exactImage: true).ConfigureAwait(false);
            }
            catch (LookupProblem e) when (!e.Stop) { continue; }
            catch (InvalidDataException) { continue; }
            catch (HttpRequestException) { interrupted = true; continue; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { interrupted = true; continue; }
            token.ThrowIfCancellationRequested();
            try
            {
                var key = await Task.Run(() => Artwork.Save(data), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var item = new WorkInfo
                {
                    ProductId = ids.Digital, SourceCode = ProductIds.ArchiveCode(code, ids.Digital), ImageKey = key
                };
                item.Validate();
                return item;
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException
                or FormatException or System.Runtime.InteropServices.COMException) { }
        }
        token.ThrowIfCancellationRequested();
        throw new LookupProblem(interrupted ? "표지 서버에 연결하지 못했습니다. 잠시 후 다시 조회하세요." :
            "공개된 작품 정보와 공식 표지를 찾지 못했습니다. 품번을 확인하거나 정보를 붙여넣으세요.", interrupted);
    }
}
