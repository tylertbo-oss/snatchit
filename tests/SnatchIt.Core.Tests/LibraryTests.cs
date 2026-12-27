using SnatchIt.Core.Library;
using SnatchIt.Core.Settings;

namespace SnatchIt.Core.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly string _dir = Tools.TempDir();
    private readonly CaptureLibrary _lib;

    public LibraryTests() { _lib = new CaptureLibrary(Path.Combine(_dir, "library.db")); }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }

    private long Add(string name, CaptureKind kind = CaptureKind.Image, string? ocr = null, string? app = null, DateTime? created = null, long size = 1000, params string[] tags)
    {
        var id = _lib.Add(new CaptureItem
        {
            Kind = kind, FilePath = Path.Combine(_dir, name), Title = Path.GetFileNameWithoutExtension(name), OcrText = ocr,
            SourceApp = app, CreatedUtc = created ?? DateTime.UtcNow, FileSize = size,
        });
        if (tags.Length > 0) _lib.SetTags(id, tags);
        return id;
    }

    private static DateTime Now => new(2026, 12, 17, 12, 0, 0, DateTimeKind.Local);

    [Fact]
    public void Adding_a_file_the_folder_scan_already_indexed_updates_that_row()
    {
        var path = Path.Combine(_dir, "shot.png");
        var scanned = new CaptureItem { FilePath = path, Title = "shot", CreatedUtc = DateTime.UtcNow };
        Assert.True(_lib.TryInsert(scanned));
        _lib.SetTags(scanned.Id, new[] { "keep" });
        _lib.SetFavorite(scanned.Id, true);

        var id = _lib.Add(new CaptureItem { FilePath = path, Title = "From the app", CreatedUtc = DateTime.UtcNow });

        Assert.Equal(scanned.Id, id);
        var item = Assert.Single(_lib.All());
        Assert.Equal("From the app", item.Title);
        Assert.True(item.Favorite);
        Assert.Equal("keep", Assert.Single(item.Tags));
        Assert.False(_lib.TryInsert(new CaptureItem { FilePath = path.ToUpperInvariant(), CreatedUtc = DateTime.UtcNow }));
    }

    [Fact]
    public void Search_finds_ocr_text_file_names_tags_and_prefixes()
    {
        var vpn = Add("VPN error.png", ocr: "Connection failed: the remote server returned error 809", app: "rasphone", tags: new[] { "network", "#VPN" });
        var intune = Add("Intune enrollment.png", ocr: "Enroll your device in Microsoft Intune", app: "CompanyPortal", tags: new[] { "intune" });
        var video = Add("Teams call.mp4", CaptureKind.Video, app: "ms-teams");

        Assert.Equal(vpn, Assert.Single(_lib.Search(SearchQuery.Parse("809"))).Id);
        Assert.Equal(vpn, Assert.Single(_lib.Search(SearchQuery.Parse("remot serv"))).Id); // prefix match
        Assert.Equal(intune, Assert.Single(_lib.Search(SearchQuery.Parse("enrollment"))).Id); // file name
        Assert.Equal(vpn, Assert.Single(_lib.Search(SearchQuery.Parse("tag:vpn"))).Id); // '#' stripped, case-insensitive
        Assert.Equal(video, Assert.Single(_lib.Search(SearchQuery.Parse("type:video"))).Id);
        Assert.Equal(intune, Assert.Single(_lib.Search(SearchQuery.Parse("app:company"))).Id);
        Assert.Equal(vpn, Assert.Single(_lib.Search(SearchQuery.Parse("\"remote server\""))).Id);
        Assert.Empty(_lib.Search(SearchQuery.Parse("\"server remote\"")));
        Assert.Equal(2, _lib.Search(SearchQuery.Parse("-intune")).Count);
        Assert.Equal(vpn, Assert.Single(_lib.Search(SearchQuery.Parse("error -intune"))).Id);
        Assert.Empty(_lib.Search(SearchQuery.Parse("o'brien \"unterminated")));
        Assert.Equal(3, _lib.Search(SearchQuery.Parse("")).Count);
    }

    [Fact]
    public void Search_ranks_by_relevance_and_respects_ocr_updates()
    {
        var a = Add("misc.png", ocr: "printer");
        var b = Add("printer printer.png", ocr: "printer queue printer jam");
        Assert.Equal(b, _lib.Search(SearchQuery.Parse("printer"), LibrarySort.Relevance)[0].Id);
        _lib.SetOcrText(a, "scanner");
        Assert.Equal(b, Assert.Single(_lib.Search(SearchQuery.Parse("printer"))).Id);
        Assert.Equal(a, Assert.Single(_lib.Search(SearchQuery.Parse("scanner"))).Id);
        _lib.Delete(b);
        Assert.Empty(_lib.Search(SearchQuery.Parse("printer")));
    }

    [Fact]
    public void Date_and_favorite_filters()
    {
        var today = Add("today.png", created: Now.ToUniversalTime());
        var old = Add("old.png", created: new DateTime(2025, 3, 4, 10, 0, 0, DateTimeKind.Local).ToUniversalTime());
        _lib.SetFavorite(old, true);
        Assert.Equal(today, Assert.Single(_lib.Search(SearchQuery.Parse("on:today", Now))).Id);
        Assert.Equal(old, Assert.Single(_lib.Search(SearchQuery.Parse("before:2026-01-01", Now))).Id);
        Assert.Equal(old, Assert.Single(_lib.Search(SearchQuery.Parse("date:2025-03", Now))).Id);
        Assert.Equal(today, Assert.Single(_lib.Search(SearchQuery.Parse("after:2026-12-01", Now))).Id);
        Assert.Equal(old, Assert.Single(_lib.Search(SearchQuery.Parse("is:fav", Now))).Id);
        Assert.True(_lib.Get(old)!.Favorite);
    }

    [Fact]
    public void Tags_collections_and_stats()
    {
        var a = Add("a.png", size: 100, tags: new[] { "sop", "network" });
        var b = Add("b.gif", CaptureKind.Gif, size: 200, tags: new[] { "sop" });
        Assert.Equal(new[] { ("network", 1), ("sop", 2) }, _lib.AllTags().ToArray());
        _lib.SetTags(a, new[] { "SOP", " sop ", "" });
        Assert.Equal(new[] { "sop" }, _lib.Get(a)!.Tags); // tags are case-insensitive; the first spelling is kept

        var col = _lib.CreateCollection("Onboarding");
        _lib.AddToCollection(col, b);
        _lib.AddToCollection(col, b);
        Assert.Equal(1, Assert.Single(_lib.Collections()).ItemCount);
        Assert.Equal(b, Assert.Single(_lib.Search(SearchQuery.Parse("in:onboarding"))).Id);
        Assert.Contains(b, _lib.CaptureIdsInAnyCollection());
        Assert.Equal(new[] { col }, _lib.CollectionIdsFor(b));
        _lib.RenameCollection(col, "New hires");
        Assert.Equal("New hires", _lib.Collections()[0].Name);
        _lib.Delete(b);
        Assert.Equal(0, _lib.Collections()[0].ItemCount);

        var stats = _lib.Stats();
        Assert.Equal(1, stats.Count); Assert.Equal(100, stats.TotalBytes); Assert.Equal(1, stats.Images);
    }

    [Fact]
    public void Database_survives_reopen()
    {
        var id = Add("keep.png", ocr: "persisted text", tags: new[] { "x" });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var again = new CaptureLibrary(Path.Combine(_dir, "library.db"));
        Assert.Equal(id, Assert.Single(again.Search(SearchQuery.Parse("persisted"))).Id);
    }

    [Fact]
    public void Cleanup_removes_old_then_largest_unprotected_items()
    {
        var now = DateTime.UtcNow;
        var items = new List<CaptureItem>
        {
            new() { Id = 1, CreatedUtc = now.AddDays(-200), FileSize = 10 },                       // too old
            new() { Id = 2, CreatedUtc = now.AddDays(-200), FileSize = 10, Favorite = true },       // protected
            new() { Id = 3, CreatedUtc = now.AddDays(-200), FileSize = 10, Tags = { "keep" } },     // protected
            new() { Id = 4, CreatedUtc = now.AddDays(-200), FileSize = 10 },                        // in a collection
            new() { Id = 5, CreatedUtc = now.AddDays(-10), FileSize = 600_000_000 },
            new() { Id = 6, CreatedUtc = now.AddDays(-5), FileSize = 600_000_000 },
        };
        var policy = new CleanupSettings { Enabled = true, MaxAgeDays = 90, MaxLibrarySizeGb = 1 };
        var plan = CleanupPlanner.Plan(items, policy, now, new HashSet<long> { 4 });
        Assert.Equal(new long[] { 1, 5 }, plan.ToDelete.Select(i => i.Id).OrderBy(x => x));
        Assert.True(plan.BytesRemaining <= 1L << 30);
        Assert.Empty(CleanupPlanner.Plan(items, new CleanupSettings { Enabled = false }, now).ToDelete);
        Assert.Equal("1.5 GB", CleanupPlanner.FormatBytes(1610612736));
    }

    [Fact]
    public void Reconciler_adds_new_files_and_drops_missing_ones()
    {
        var store = Path.Combine(_dir, "store");
        Directory.CreateDirectory(Path.Combine(store, "2026-12"));
        Directory.CreateDirectory(Path.Combine(store, ".thumbs"));
        Directory.CreateDirectory(Path.Combine(store, "guide_images"));
        File.WriteAllBytes(Path.Combine(store, "2026-12", "shot.png"), PngCodecSample());
        File.WriteAllText(Path.Combine(store, "2026-12", "clip.mp4"), "x");
        File.WriteAllText(Path.Combine(store, ".thumbs", "t.png"), "x");
        File.WriteAllText(Path.Combine(store, "guide_images", "step-01.png"), "x");
        File.WriteAllText(Path.Combine(store, "notes.txt"), "x");
        Add("missing.png");

        var r = LibraryReconciler.Reconcile(_lib, store);
        Assert.Equal(2, r.Added); Assert.Equal(1, r.Removed);
        var shot = Assert.Single(r.NewItems, i => i.Kind == CaptureKind.Image);
        Assert.Equal((5, 4), (shot.Width, shot.Height));
        Assert.Single(r.NewItems, i => i.Kind == CaptureKind.Video);
        foreach (var i in r.NewItems) _lib.Add(i);
        Assert.Equal(0, LibraryReconciler.Reconcile(_lib, store).Added);
    }

    private static byte[] PngCodecSample() => Imaging.PngCodec.Encode(new Imaging.PixelBuffer(5, 4));

    [Fact]
    public void Query_parser_builds_safe_fts_expressions()
    {
        var q = SearchQuery.Parse("Error \"exact words\" -draft tag:vpn type:gif is:fav", Now);
        Assert.Equal(new[] { "Error" }, q.Terms);
        Assert.Equal(new[] { "exact words" }, q.Phrases);
        Assert.Equal(new[] { "draft" }, q.ExcludedTerms);
        Assert.Equal(new[] { "vpn" }, q.Tags);
        Assert.Equal(new[] { CaptureKind.Gif }, q.Kinds);
        Assert.True(q.FavoritesOnly);
        var fts = q.ToFtsMatch()!;
        Assert.Contains("\"error\"*", fts.ToLowerInvariant());
        Assert.Contains("\"exact words\"", fts);
        Assert.Contains("NOT", fts);
        Assert.DoesNotContain("'", SearchQuery.Parse("it's \"a\"\"b\"").ToFtsMatch() ?? "");
    }
}
