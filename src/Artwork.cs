using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace MoaPlay;

internal static class Artwork
{
    public const int MaxBytes = 12 * 1024 * 1024;
    public static bool IsKey(string? k) => k != null && Regex.IsMatch(k, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    public static string PathFor(string? key) => IsKey(key) ? Path.Combine(Paths.Jackets, key + ".jpg") : "";
    public static bool Allowed(Uri url)
    {
        if (!url.IsAbsoluteUri || url.Scheme != "https" || url.UserInfo != "" || !url.IsDefaultPort || url.Fragment != "" ||
            url.IdnHost is not ("awsimgsrc.dmm.co.jp" or "pics.dmm.co.jp" or "p.dmm.co.jp" or "pics.dmm.com"))
            return false;
        var path = Uri.UnescapeDataString(url.AbsolutePath);
        if (Regex.IsMatch(path, @"(?:now[_-]?printing|no[_-]?(?:image|photo)|spacer|placeholder|comingsoon|dummy)", RegexOptions.IgnoreCase))
            return false;
        return Regex.IsMatch(path, @"\.(?:jpe?g|png)$", RegexOptions.IgnoreCase);
    }
    public static string Save(byte[] bytes, string? expected = null, bool avatar = false, bool validateOnly = false)
    {
        if (bytes.Length < (avatar ? 500 : 1500) || bytes.Length > MaxBytes)
            throw new InvalidDataException("표지 크기를 확인할 수 없습니다.");
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (expected != null && expected != hash)
            throw new InvalidDataException("표지 데이터가 손상되었습니다.");
        using var stream = new MemoryStream(bytes, false);
        BitmapDecoder codec;
        if (bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff)
            codec = new JpegBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
        else if (bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71)
            codec = new PngBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
        else
            throw new InvalidDataException("지원하지 않는 표지 형식입니다.");
        var image = codec.Frames[0];
        int w = image.PixelWidth, h = image.PixelHeight;
        if (w < (avatar ? 48 : 180) || h < (avatar ? 48 : 140) || w > 9000 || h > 9000 || (long)w * h > 36_000_000 || w > h * 4 || h > w * 4)
            throw new InvalidDataException("정상 표지 크기가 아닙니다.");
        // Force decoding, so non-images or broken responses cannot displace a good cached cover.
        var probe = new BitmapImage();
        stream.Position = 0;
        probe.BeginInit();
        probe.StreamSource = stream;
        probe.CacheOption = BitmapCacheOption.OnLoad;
        probe.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        probe.DecodePixelWidth = 300;
        probe.EndInit();
        probe.Freeze();
        if (validateOnly)
            return hash;
        string dest = PathFor(hash);
        if (File.Exists(dest))
        {
            using var file = File.OpenRead(dest);
            if (file.Length == bytes.Length && Convert.ToHexStringLower(SHA256.HashData(file)) == hash)
                return hash;
        }
        Directory.CreateDirectory(Paths.Jackets);
        var temp = Path.Combine(Paths.Jackets, Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, dest, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return hash;
    }
    public static BitmapSource? Display(string path, int width = 800)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = width;
            bitmap.StreamSource = f;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }
}
