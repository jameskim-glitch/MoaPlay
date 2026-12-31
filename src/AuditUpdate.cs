#if AUDIT
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MoaPlay;

public static partial class UiAudit
{
    public static async void UpdateRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(1); return; }
        int code = 1;
        try
        {
            Paths.Init();
            string root = Directory.CreateDirectory(Path.Combine(outdir, "테스트 설치 " + Guid.NewGuid().ToString("N"))).FullName;
            await UpdateTests(app, root);
            await SharedModelCheck();
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static async Task UpdateTests(App app, string root)
    {
        var server = new AuditUpdateServer();
        using var client = new HttpClient(server);
        var feed = new UpdateFeed(client);
        var token = CancellationToken.None;
        string At(string name) => Path.Combine(root, name);
        void Save(string name, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
            File.WriteAllBytes(At(name), data);
        }
        async Task Reject(Func<Task> fn, string why)
        {
            try { await fn(); }
            catch (Exception e) when (e is InvalidDataException or IOException or HttpRequestException or OperationCanceledException or JsonException)
            {
                Check(true, why);
                return;
            }
            throw new InvalidOperationException("unexpected success: " + why);
        }
        const string exe = "MoaPlay.exe", guide = "Guide/check.png", help = "사용법.html", copy = "Source/MoaPlay-source.zip";
        Save(exe, server.Pack(exe, "unchanged executable"));
        var target = server.Pack(guide, "test changed picture");
        Save(guide, "my old picture"u8.ToArray());
        var text = server.Pack(help, string.Concat(Enumerable.Repeat("바뀐 안내", 450)), true);
        var src = server.Pack(copy, "new source");
        Save(copy, "old source"u8.ToArray());
        Save("Engine/silero.bin", server.Pack("Engine/silero.bin", "same model"));
        var model = server.Pack(UpdatePlan.Model, "optional data");
        var custom = new[] { "Sample/extra.mp4", "outside.srt", "Engine/custom.bin", "backup.zip", "library.sqlite" };
        foreach (var name in custom) Save(name, "keep"u8.ToArray());
        Check(new Preferences().AutoUpdates && JsonSerializer.Deserialize<Preferences>("{}")!.AutoUpdates, "default for new and existing profiles");
        Check(UpdateFeed.AllowedHost(new("https://release-assets.githubusercontent.com/x")) &&
            new[] { "http://github.com/f", "https://other@github.com/a", "https://github.com:8080/x",
                "https://github.com.example.org/", "https://www.example.org/github.com", "file:///C:/f" }
                .All(x => !UpdateFeed.AllowedHost(new(x))), "HTTPS and exact release hosts only");
        var release = await feed.Check(token);
        Check(release.Version > UpdateFeed.Installed && server.Requests == 1, "startup check is metadata only");
        Check(release.Published?.Year == 2026 && release.Notes == server.Body, "date and release notes from one request");
        var wire = JsonSerializer.Serialize(release, UpdatePlan.Json);
        Check(!wire.Contains("notes") && !wire.Contains("published"), "installer never receives release text");
        var savedBody = server.Body;
        server.Body = null;
        Check((await feed.Check(token)).Notes == "", "releases with null body stay installable");
        server.Body = savedBody;
        var notes = ReleaseNotes.Read("## 주요 변경\r\n- **자막**   [가이드](https://example.invalid)\n<!-- 숨김\n내용 -->\n- <b>안내</b>\u202E &amp; `재생`");
        Check(notes.Length == 3 && notes[0].Header && notes[1] is { Bullet: true, Text: "자막 가이드" } &&
            notes[2].Text == "안내 & 재생", "GitHub Markdown rendered as plain text");
        Check(ReleaseNotes.Read(" \n<!-- hidden -->").Length == 0 &&
            ReleaseNotes.Read(string.Concat(Enumerable.Repeat("- 내용\n", 50000))).Length == 121 &&
            ReleaseNotes.Read(new string('x', 16001))[0].Text.Length == 801, "empty and very long notes bounded");
        server.Draft = true;
        await Reject(() => feed.Check(token), "reject drafts");
        server.Draft = false;
        server.Preview = true;
        await Reject(() => feed.Check(token), "reject prereleases");
        server.Preview = false;
        foreach (string tag in new[] { "v2.0.0-alpha", "v2.3", "v1.2.3.4", "v01.2.3", "V2.3.4", "v2.3.4/../" })
        {
            server.OverrideTag = tag;
            await Reject(() => feed.Check(token), "reject noncanonical tags " + tag);
        }
        server.OverrideTag = null;
        Task<UpdatePlan> Plan() => feed.Plan(root, server.Release(), null, token);
        server.BadLink = true;
        await Reject(async () => await feed.Plan(root, await feed.Check(token), null, token), "foreign asset link");
        server.BadLink = false;
        server.OmitManifest = true;
        await Reject(() => Plan(), "no silent full-archive fallback for releases without index");
        server.OmitManifest = false;
        server.WrongDigest = true;
        await Reject(() => Plan(), "index digest mismatch");
        server.WrongDigest = false;
        server.FailHost = true;
        await Reject(() => Plan(), "foreign redirect");
        server.FailHost = false;
        var orig = server.Entries[1];
        foreach (var bad in new[] { "../MoaPlay.exe", "C:/bad", @"\\share\x", "Guide/a.png:alt", @"Guide\ok.png",
            "Sample/my.mp4", "library.sqlite", "Engine/my.srt", "Licenses/con.txt", "Guide/COM1.png", "foo.dll", "Guide/x.png\n" })
        {
            server.Entries[1] = orig with { Path = bad };
            await Reject(() => Plan(), "reject " + bad.Trim());
        }
        foreach (var entry in new[] { orig with { Offset = server.Entries[0].Offset }, orig with { Offset = long.MaxValue },
            orig with { CompressedSize = -1 }, orig with { Sha256 = "00" }, orig with { Method = 99 },
            orig with { Archive = "translation" }, orig with { Path = exe } })
        {
            server.Entries[1] = entry;
            await Reject(() => Plan(), "invalid or overlapping file information");
        }
        server.Entries[1] = orig;
        var result = await Plan();
        Check(result.Changes.Select(c => c.File.Path).SequenceEqual([guide, help, copy]) && result.Unchanged == 2 &&
            result.Transfer == server.Entries.Skip(1).Take(3).Sum(f => f.CompressedSize), "only changed or missing files, absent model skipped");
        Save(UpdatePlan.Model, "older model"u8.ToArray());
        Check((await Plan()).Changes.Any(c => c.File.Path == UpdatePlan.Model), "installed older model included");
        Save(UpdatePlan.Model, model);
        result = await Plan();
        Check(result.Unchanged == 3 && result.Changes.Length == 3, "installed identical model excluded");
        var round = JsonSerializer.Deserialize<UpdatePlan>(JsonSerializer.SerializeToUtf8Bytes(result, UpdatePlan.Json), UpdatePlan.Json)!;
        Check(round.Release.Version == result.Release.Version && round.Changes.SequenceEqual(result.Changes), "pipe handoff preserves all authorized changes");
        async Task<UpdateStage> Stage()
        {
            server.Ranges.Clear();
            var stage = UpdateStage.Create(root, result);
            try
            {
                await feed.Download(stage, null, token);
                await stage.Preflight(token);
                return stage;
            }
            catch { stage.Cleanup(); throw; }
        }
        server.Full = true;
        await Reject(() => Stage(), "full response rejected");
        server.Full = false;
        server.BadRange = true;
        await Reject(() => Stage(), "wrong content range rejected");
        server.BadRange = false;
        server.Corrupt = true;
        await Reject(() => Stage(), "bad member hash rejected");
        server.Corrupt = false;
        Check(!Directory.EnumerateDirectories(root, ".moaplay-update-*").Any(), "failure removes work files");
        var cancelled = UpdateStage.Create(root, result);
        await Reject(() => feed.Download(cancelled, null, new CancellationToken(true)), "cancelled before any network writes");
        cancelled.Cleanup();
        server.Truncate = true;
        var first = await Stage();
        Check(server.Ranges.Count == 4 && server.Ranges[1] == (orig.Offset + orig.CompressedSize / 2, orig.Offset + orig.CompressedSize - 1),
            "partial response resumes at the first missing byte");
        Check(File.ReadAllBytes(first.New(1)).SequenceEqual(text) && File.ReadAllBytes(first.New(0)).SequenceEqual(target),
            "raw and DEFLATE entries decode correctly");
        server.Truncate = false;
        File.AppendAllText(first.New(0), "extra");
        await Reject(() => first.Preflight(token), "re-check staged content before installation");
        first.Cleanup();
        var stale = await Stage();
        Save(copy, "different"u8.ToArray());
        await Reject(() => stale.Preflight(token), "reject changed target after review");
        Save(copy, "old source"u8.ToArray());
        stale.Cleanup();

        bool Original() => File.ReadAllText(At(guide)) == "my old picture" && !File.Exists(At(help)) && File.ReadAllText(At(copy)) == "old source";
        var locked = await Stage();
        using (File.Open(At(copy), FileMode.Open, FileAccess.Read, FileShare.Read))
            await Reject(() => Task.Run(() => locked.Apply(() => true)), "late locked target prevents replacement");
        Check(Original() && !locked.KeepBackups, "rollback restores originals and removes newly added files");
        locked.Cleanup(true);
        var launch = await Stage();
        await Reject(() => Task.Run(() => launch.Apply(() => throw new IOException())), "restart failure");
        Check(Original() && !launch.KeepBackups, "restart failure restores whole installation");
        launch.Cleanup(true);
        var ready = await Stage();
        Check(server.Ranges.SequenceEqual(result.Changes.Select(c => (c.File.Offset, c.File.Offset + c.File.CompressedSize - 1))),
            "network request ranges match the changed files exactly");
        ready.Apply(() => true);
        ready.Cleanup(true);
        Check(File.ReadAllBytes(At(help)).SequenceEqual(text) && File.ReadAllBytes(At(guide)).SequenceEqual(target) &&
            File.ReadAllBytes(At(copy)).SequenceEqual(src) && (await Plan()).Transfer == 0, "installed result needs zero additional bytes");
        Check(custom.All(name => File.ReadAllText(At(name)) == "keep") && !Directory.EnumerateDirectories(root, ".moaplay-update-*").Any(),
            "media, subtitles, custom files, backups, database and clean stage");
        await UpdateScreen(app, root, server, feed);
    }
}
#endif
