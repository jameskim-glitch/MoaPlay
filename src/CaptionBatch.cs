using System.ComponentModel;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MoaPlay;

internal sealed record BatchOptions(string Language, bool Cpu, bool Detect, int Audio, RecognitionMode Recognition,
    TranslationMode Translation, bool Korean, bool TranslateOnly, bool SkipExisting, int ContextRadius = 2, PassPlan? Plan = null)
{
    internal bool Valid => Speech.Languages.Contains(Language) && Enum.IsDefined(Recognition)
        && CaptionModels.Modes.Contains(Translation) && ContextRadius is >= 0 and <= 2
        && (Plan == null || Plan.Valid(Translation, Language, Korean, TranslateOnly))
        && Audio is >= -1 and <= 255 && (!TranslateOnly || Korean) && (!Korean || CaptionModels.Supports(Translation, Language));
    internal SpeechJob Job(string path) => new(path, Language, Cpu, Detect: Detect, Audio: Audio,
        Recognition: Recognition, Translation: Translation, ContextRadius: ContextRadius)
    { Plan = Plan };
    internal string LanguageName => Speech.LanguageLabels[Array.IndexOf(Speech.Languages, Language)];
    internal string Description => LanguageName + (TranslateOnly ? " 자막 → 한국어" : Korean ? " 음성 → 원문 + 한국어" : " 음성 → 원문") +
        (Korean ? " · " + CaptionModels.Name(Translation) : "") + (Plan?.Second != null ? " + 부분 재번역" : "");
}

// Keep unfinished work in this library, never in a portable backup. A resumed
// job resolves both film and source against the current library before reading.
internal sealed record PrimaryCopy(string Path, string Signature, string Pair);
internal sealed record CaptionRequest(string Key, string PathName, long Size, long Stamp, BatchOptions Options,
    string? Source = null, bool ResumeTranslation = false, double Offset = 0, double Length = 0,
    string? BeforeRepair = null, RepairLine[]? Repairs = null, ReviewLine[]? SpeechWarnings = null, PrimaryCopy? Primary = null)
{
    internal static CaptionRequest For(Movie m, BatchOptions options)
    {
        var active = m.Tracks.FirstOrDefault(t => t.File == m.Subtitle);
        var source = options.TranslateOnly ? active?.SourceFile ?? m.Subtitle : null;
        // Folder scans prefer Korean for playback. For a translation request
        // resolve its original, even when both .ko and .ja sidecars are present.
        if (options.TranslateOnly && (string.IsNullOrEmpty(source) || TrackLanguage(source) == "ko" ||
            Path.GetExtension(source).ToLowerInvariant() is not (".srt" or ".vtt")))
        {
            var match = m.Tracks.LastOrDefault(t => string.IsNullOrEmpty(t.SourceFile) &&
                Path.GetExtension(t.File).ToLowerInvariant() is ".srt" or ".vtt" &&
                (TrackLanguage(t.File) == options.Language || t.Label.StartsWith(options.LanguageName + " 원문", StringComparison.Ordinal)) &&
                !t.Label.Contains("일부"));
            if (match != null) source = match.File;
        }
        return new(m.Key, m.FilePath, m.Size, m.Stamp, options, source);
    }

    static string TrackLanguage(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        if (Path.GetExtension(name).ToLowerInvariant() is ".sdh" or ".forced")
            name = Path.GetFileNameWithoutExtension(name);
        return Path.GetExtension(name).TrimStart('.').ToLowerInvariant().Split('-', '_')[0] switch
        {
            "ko" or "kr" or "kor" or "korean" or "한글" or "한국어" => "ko",
            "ja" or "jpn" or "jp" or "japanese" or "일본어" or "日本語" => "ja",
            "zh" or "zho" or "chi" or "cn" => "zh",
            "en" or "eng" or "english" => "en",
            _ => ""
        };
    }

    internal bool Matches(Movie m) => !m.NeedsFileCheck && m.DetachedFrom == null && Key == m.Key && PathName == m.FilePath &&
        (Options.TranslateOnly || (Size <= 0 || m.Size <= 0 || Size == m.Size) && (Stamp <= 0 || m.Stamp <= 0 || Stamp == m.Stamp));
    internal static bool HasSource(Movie m, string path) => path == m.Subtitle ||
        m.Tracks.Any(t => t.File == path || t.SourceFile == path);
    internal bool AlreadyDone(IEnumerable<SubtitleTrack> tracks)
    {
        if (!Options.SkipExisting || ResumeTranslation) return false;
        string original = Options.Language == "auto" ? "원어 자막" : Options.LanguageName + " 원문";
        foreach (var track in tracks)
        {
            if (track.Label.Contains("일부") || track.Label.Contains("원문 잔여")) continue;
            if (Options.Korean)
            {
                if (!track.Label.StartsWith("한국어 번역", StringComparison.Ordinal) ||
                    Options.TranslateOnly && !string.Equals(Source, track.SourceFile, StringComparison.OrdinalIgnoreCase)) continue;
            }
            else if (!track.Label.StartsWith(original, StringComparison.Ordinal)) continue;
            try
            {
                if (File.Exists(track.File) && Subs.Read(track.File).Count > 0) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // A broken or inaccessible old copy must not suppress new work.
            }
        }
        return false;
    }

    internal Cue[] ReadOriginal(Movie m)
    {
        if (string.IsNullOrEmpty(Source) || !HasSource(m, Source) || !File.Exists(Source))
            throw new IOException("연결된 원문 자막이 없습니다. SRT 또는 VTT를 선택해 주세요.");
        if (Path.GetExtension(Source).ToLowerInvariant() is not (".srt" or ".vtt"))
            throw new InvalidDataException("SRT 또는 VTT 자막만 번역할 수 있습니다.");
        var lines = Subs.Read(Source);
        if (lines.Count == 0) throw new InvalidDataException("원문 자막에 읽을 수 있는 대사가 없습니다.");
        if (!lines.Any(c => CaptionTranslation.Needs(CaptionTranslation.Clean(c.Text))))
            throw new InvalidDataException("번역할 외국어 대사를 찾지 못했습니다.");
        return [.. lines];
    }
}

internal enum CaptionState { Waiting, Running, Saved, Review, Skipped, Failed, Stopped }
internal sealed class CaptionTicket(CaptionRequest request, string title) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    internal CaptionRequest Request { get; set; } = request;
    internal CaptionReport Outcome { get; set; } = new(Guid.NewGuid().ToString("N"), DateTime.UtcNow, request, title);
    internal bool Published { get; set; }
    internal double Duration { get; set; }
    internal bool Partial { get; set; }
    internal string Key => Request.Key;
    internal CaptionState State { get; private set; } = CaptionState.Waiting;
    public string Title { get; } = title;
    public string PathName => Request.PathName;
    public string Detail { get; private set; } = request.Primary != null ? "최초 번역 저장됨 · 부분 번역 계속" :
        request.ResumeTranslation ? "저장한 원문부터 번역 계속" : request.Options.Description;
    public string Status => State switch
    {
        CaptionState.Running => "진행 중",
        CaptionState.Saved => Outcome.Reviewed ? "검수 완료" : "완료",
        CaptionState.Review => "검수 대기",
        CaptionState.Failed => "실패",
        CaptionState.Skipped => "건너뜀",
        CaptionState.Stopped => "중지",
        _ => "대기"
    };
    public string Color => State switch
    {
        CaptionState.Running or CaptionState.Saved => Ui.Green,
        CaptionState.Review => Ui.Amber,
        CaptionState.Failed => Ui.Rose,
        _ => Ui.Soft
    };
    internal void Set(CaptionState state, string text)
    {
        State = state;
        Detail = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

public sealed partial class Library
{
    internal IEnumerable<CaptionRequest> PendingCaptions()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT k,doc FROM preferences WHERE k GLOB 'batch:*' ORDER BY rowid";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            CaptionRequest? row;
            try { row = JsonSerializer.Deserialize<CaptionRequest>(reader.GetString(1)); }
            catch (JsonException) { continue; }
            if (row is { Options.Valid: true, Offset: >= 0 and < 3600000, Length: >= 0 and < 3600000 } &&
                Guid.TryParseExact(row.Key, "N", out _) &&
                reader.GetString(0) == "batch:" + row.Key && FindMovie(row.Key) != null)
                yield return row;
        }
    }

    internal void QueueCaptions(IEnumerable<CaptionRequest> requests, bool retry = false)
    {
        using var tx = db.BeginTransaction();
        foreach (var request in requests)
        {
            if (!retry) DropProgress(request.Key, tx);
            SaveRequest(request.Key, request, tx);
        }
        tx.Commit();
    }

    internal void ClearCaptionQueue() => Run("DELETE FROM preferences WHERE k GLOB 'batch:*'");
    internal void SaveRequest(string key, CaptionRequest? request, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$k", "batch:" + key);
        if (request == null) cmd.CommandText = "DELETE FROM preferences WHERE k=$k";
        else
        {
            cmd.CommandText = "INSERT INTO preferences(k,doc) VALUES($k,$d) ON CONFLICT(k) DO UPDATE SET doc=excluded.doc";
            cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(request));
        }
        cmd.ExecuteNonQuery();
    }

    // Link the new track and advance the checkpoint in the same SQLite commit.
    // A failed save cannot change the in-memory selection or its playback offset.
    internal void CommitCaption(Movie movie, string label, string file, string? original, bool apply, CaptionTicket? ticket, CaptionRequest? next,
        bool preserveDelay = false, SubtitleTrack? modelTrack = null, CaptionReport? report = null, SubtitleTrack? priorOriginal = null,
        Action<SqliteTransaction>? finishReview = null)
    {
        var copy = movie.Copy();
        copy.Tracks = [.. movie.Tracks];
        if (priorOriginal != null) copy.Attach(priorOriginal.Label, priorOriginal.File);
        if (modelTrack != null) copy.Attach(modelTrack.Label, modelTrack.File, modelTrack.SourceFile);
        copy.Attach(label, file, original);
        if (modelTrack != null)
        {
            string pair = Guid.NewGuid().ToString("N");
            copy.Tracks[^2] = copy.Tracks[^2] with { GlossaryPair = pair };
            copy.Tracks[^1] = copy.Tracks[^1] with { GlossaryPair = pair };
        }
        if (preserveDelay) copy.SubDelay = movie.SubDelay;
        if (!apply)
        {
            copy.Subtitle = movie.Subtitle;
            copy.SubHidden = movie.SubHidden;
            copy.SubDelay = movie.SubDelay;
        }
        using var tx = db.BeginTransaction();
        Save(copy, tx);
        if (report != null) SaveReport(report, tx);
        finishReview?.Invoke(tx);
        if (ticket != null)
        {
            SaveRequest(ticket.Key, next, tx);
            DropProgress(ticket.Key, tx);
        }
        tx.Commit();
        movie.Tracks = copy.Tracks;
        movie.Subtitle = copy.Subtitle;
        movie.SubDelay = copy.SubDelay;
        movie.SubHidden = copy.SubHidden;
        if (ticket != null && next != null) ticket.Request = next;
        if (ticket != null && report != null) ticket.Published = true;
    }
}
