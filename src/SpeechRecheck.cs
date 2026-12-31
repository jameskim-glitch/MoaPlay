namespace MoaPlay;

internal sealed record SpeechRecheck(SpeechSpot[] Spots, SpeechChange[] Choices)
{
    sealed class PartProgress(Action<double> send) : IProgress<double>
    {
        public void Report(double value) => send(value);
    }

    internal static async Task<SpeechRecheck> Analyze(SpeechJob job, Cue[] source, double delay, bool large,
        IProgress<double> progress, CancellationToken ct,
        Func<SpeechJob, IProgress<SpeechStatus>, CancellationToken, Task<List<Cue>>> invoke,
        CaptionGate? gate = null, int selected = -1)
    {
        if (large && !CaptionModels.Large.Installed)
            throw new InvalidDataException("Whisper large-v3를 받거나 turbo 정밀을 선택하세요.");
        List<string> tracks = [];
        var info = await Media.Probe(job.FilePath, ct, tracks);
        int audio = Speech.SelectAudio(job, tracks);
        double end = info.Duration > 0 ? info.Duration : source.Last().End + delay;
        if (job.Length > 0) end = Math.Min(end, job.Offset + job.Length);
        if (end <= job.Offset) throw new InvalidDataException("인식할 영상 범위가 비어 있습니다.");
        List<SpeechSpot> spots;
        if (selected >= 0)
        {
            var row = source[selected];
            spots = [new(selected, row.Start, row.End, "직접 지정", false)];
        }
        else
        {
            var spans = await AudioSync.Detect(job.FilePath, [(job.Offset, end - job.Offset)], audio,
                new PartProgress(v => progress.Report(.18 * v)), ct, gate);
            spots = SpeechRepair.Inspect(source, spans, job.Language, delay);
        }
        var groups = SpeechRepair.Groups(spots);
        List<SpeechChange> result = [];
        for (int n = 0; n < groups.Count; n++)
        {
            var group = groups[n];
            ct.ThrowIfCancellationRequested();
            if (gate != null) await gate.Continue(ct);
            double start = Math.Max(job.Offset, group[0].Start + delay - 2);
            double stop = Math.Min(end, group.Max(t => t.End) + delay + 2);
            if (stop - start < .25) continue;
            var segment = job with
            {
                Offset = start, Length = stop - start, Audio = audio, TranslateLines = null,
                Recognition = large ? RecognitionMode.Large : RecognitionMode.Detailed,
                Enhance = true, Detect = false, Resume = null, AudioResume = null, Plan = null
            };
            int index = n;
            var step = new Progress<SpeechStatus>(s => progress.Report(.18 + .82 * (index + s.Percent / 100d) / groups.Count));
            try
            {
                var lines = await invoke(segment, step, ct);
                result.AddRange(SpeechRepair.Propose(source, group, lines, job.Language, delay));
            }
            catch (InvalidDataException ex) when (ex.Message.StartsWith("대사를 찾지", StringComparison.Ordinal)) { }
        }
        progress.Report(1);
        return new([.. spots], [.. result]);
    }

    internal ReviewLine[] Unresolved(RepairResult result)
    {
        var issues = new List<ReviewLine>();
        foreach (var spot in Spots)
        {
            if (spot.Index < 0 && result.Details.Any(d => d.Previous == "" &&
                result.Source[d.Index].Start < spot.End && result.Source[d.Index].End > spot.Start)) continue;
            int index = spot.Index < 0
                ? Array.FindIndex(result.Source, c => c.Start >= spot.Start)
                : Array.IndexOf(result.OldRows, spot.Index);
            if (index < 0) index = result.Source.Length - 1;
            if (index < 0 || spot.Index >= 0 && result.Details.Any(t => t.Index == index)) continue;
            issues.Add(new(index, ReviewIssue.None, Times.Clock(spot.Start) + "  " + spot.Reason));
        }
        return [.. issues.DistinctBy(i => i.Index)];
    }
}
