using Stopwatch = System.Diagnostics.Stopwatch;
using Microsoft.Data.Sqlite;
using VibeBooks.Core;
using VibeBooks.Metadata;
using VibeBooks.Storage;

var folder = Path.Combine(Path.GetTempPath(), $"VibeBooks-check-{Guid.NewGuid():N}");
try
{
    var db = Path.Combine(folder, "test.db");
    var catalog = new SqliteCatalog(db);
    using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db }.ToString()))
    {
        connection.Open();
        using var version = connection.CreateCommand();
        version.CommandText = "SELECT sqlite_version()";
        var actual = Version.Parse((string)version.ExecuteScalar()!);
        Check(actual >= new Version(3, 50, 2), "updated native SQLite");
        Console.WriteLine($"SQLite {actual}");
    }
    var file = new BookFile(Guid.NewGuid(), "/test/book.fb2");
    var book = new Book { Title = "  Ёлки зимой  ", Authors = "Иван Петров", Isbn = "978-5-00000-000-1", Notes = "Заметка", Files = [file], CoverPath = "/test/cover.jpg", Genres = "Роман; Классика", Pages = 416 };
    catalog.Save(book);
    catalog = new SqliteCatalog(db);
    Check(catalog.Get(book.Id) is { Title: "Ёлки зимой", Notes: "Заметка", CoverPath: "/test/cover.jpg" } result && result.Files.Single() == file, "round trip");
    Check(catalog.Search("елки петров").Single().Id == book.Id, "case-insensitive Cyrillic and Ё");
    Check(catalog.Search("9785000000001").Single().Id == book.Id, "ISBN lookup");
    Check(catalog.Search("978‑5‑00000‑000‑1").Single().Id == book.Id, "ISBN with nonbreaking hyphens");
    Check(catalog.Search("").Single() is { CoverPath: "/test/cover.jpg", Genres: "Роман; Классика", Pages: 416 }, "list projection includes physical page count");
    Check(catalog.GetGenreFields().Single() == book.Genres && catalog.Count() == 1, "catalog genres and count");
    Check(catalog.GetStatistics() == new CatalogStatistics(1, 1, 1, 0, 0), "catalog statistics");
    Check(catalog.Search("' OR 1=1 --").Count == 0, "literal search");

    catalog.Save(book with { Title = "Новое название", Status = ReadingStatus.Reading, Pages = null });
    Check(catalog.Search("елки").Count == 0 && catalog.Search("новое", ReadingStatus.Reading).Single() is { Pages: null } edited && edited.Id == book.Id, "update and filter, missing page count stays unset");
    Check(catalog.Get(book.Id)!.Files.Single().Id == file.Id, "stable file ID");
    Check(catalog.GetStatistics() == new CatalogStatistics(1, 1, 0, 1, 0), "statistics after update");
    Check(catalog.AddSources(book.Id, [" Литрес ", "ЛИТРЕС"]) && catalog.AddSources(book.Id, ["Другой магазин", "литрес"]), "merge sources after repeat import");
    Check(catalog.Get(book.Id) is { Title: "Новое название" } sourced && sourced.Sources.SequenceEqual(["Литрес", "Другой магазин"]), "sources are distinct and preserve existing metadata");
    Check(!catalog.AddSources(Guid.NewGuid(), ["Литрес"]), "unknown source book");
    var second = new Book { Title = "Вторая книга" };
    catalog.Save(second);
    Check(catalog.Search("", withFiles: true).Single().Id == book.Id, "file filter excludes books without attachments");
    Check(catalog.Search("новое", ReadingStatus.Reading, withFiles: true).Single().Id == book.Id
        && catalog.Search("вторая", withFiles: true).Count == 0
        && catalog.Search("", ReadingStatus.Planned, withFiles: true).Count == 0, "file filter combines with search and status");
    catalog.Save(catalog.Get(book.Id)! with { Files = [] });
    Check(catalog.Search("", withFiles: true).Count == 0, "file filter reflects removed attachments");
    var audioFolder = Directory.CreateDirectory(Path.Combine(folder, "Аудиоглавы")).FullName;
    var track = Path.Combine(audioFolder, "01.mp3");
    File.WriteAllText(track, "fixture");
    var folderAttachment = new BookFile(Guid.NewGuid(), audioFolder + Path.DirectorySeparatorChar) { IsFolder = true };
    var audioAttachment = new BookFile(Guid.NewGuid(), track);
    catalog.Save(second with { Files = [folderAttachment] });
    Check(catalog.Search("", withFiles: true).Single().Id == second.Id && catalog.GetStatistics().WithFiles == 1,
        "folder-only audiobook is included in attachment filter and statistics");
    catalog.Save(second with { Files = [folderAttachment, audioAttachment] });
    var savedAudio = catalog.Get(second.Id)!.Files;
    Check(savedAudio.SequenceEqual([folderAttachment, audioAttachment]) && savedAudio[0].Name == "Аудиоглавы" && !savedAudio[1].IsFolder,
        "audiobook folder and file round trip with distinct types");
    var backup = Path.Combine(folder, "copy.db");
    catalog.Backup(backup);
    catalog.DeleteMany([book.Id, second.Id, book.Id]);
    Check(Directory.Exists(audioFolder) && File.Exists(track), "deleting an audiobook leaves its folder and files on disk");
    var snapshot = new SqliteCatalog(backup);
    Check(snapshot.Count() == 2 && snapshot.Get(book.Id)!.Sources.SequenceEqual(["Литрес", "Другой магазин"]), "backup is independent and includes sources");
    try { catalog.Backup(db); throw new Exception("Backup overwrote live database"); }
    catch (IOException) { }
    Check(catalog.Get(book.Id) is null && catalog.Search("").Count == 0, "delete");
    Check(catalog.GetStatistics() == new CatalogStatistics(0, 0, 0, 0, 0), "empty statistics");

    var newerEntry = new Book { Title = "После резервной копии" };
    catalog.Save(newerEntry);
    var brokenBackup = Path.Combine(folder, "broken.db");
    File.WriteAllText(brokenBackup, "not SQLite");
    var unrelatedBackup = Path.Combine(folder, "unrelated.db");
    using (var unrelated = new SqliteConnection($"Data Source={unrelatedBackup};Pooling=False"))
    {
        unrelated.Open();
        using var command = unrelated.CreateCommand();
        command.CommandText = "CREATE TABLE unrelated (id INTEGER); PRAGMA user_version=1";
        command.ExecuteNonQuery();
    }
    foreach (var invalidBackup in new[] { brokenBackup, unrelatedBackup, db })
    {
        try { catalog.RestoreBackup(invalidBackup); throw new Exception("Invalid backup accepted"); }
        catch (InvalidDataException) { }
        Check(catalog.Search("").Single().Id == newerEntry.Id, "invalid restore leaves live catalog intact");
    }
    Check(catalog.RestoreBackup(backup) == 2 && catalog.Count() == 2 && catalog.Get(newerEntry.Id) is null &&
        catalog.Get(second.Id)!.Files.SequenceEqual(savedAudio) && catalog.Get(book.Id)!.Status == ReadingStatus.Reading &&
        catalog.Search("9785000000001").Single().Id == book.Id, "restore replaces books and restores attachments, statuses and search");
    catalog.DeleteMany([book.Id, second.Id]);

    var sourceRoot = Path.Combine(folder, "old-portable");
    var destinationRoot = Path.Combine(folder, "new-portable");
    var portable = new SqliteCatalog(Path.Combine(sourceRoot, "catalog.db"), sourceRoot);
    var portableBook = new Book { Title = "Переносимая книга", CoverPath = Path.Combine(sourceRoot, "covers", "cover.jpg"), Files = [audioAttachment] };
    portable.Save(portableBook);
    var portableBackup = Path.Combine(folder, "portable.db");
    portable.Backup(portableBackup);
    var destination = new SqliteCatalog(Path.Combine(destinationRoot, "catalog.db"), destinationRoot);
    Check(destination.RestoreBackup(portableBackup) == 1 && destination.Get(portableBook.Id) is { } restored &&
        restored.CoverPath == Path.Combine(destinationRoot, "covers", "cover.jpg") && restored.Files.Single() == audioAttachment,
        "restore rebases internal paths and leaves external paths intact");
    Check(destination.GetActivity().Select(e => e.Kind).SequenceEqual([ActivityKind.Restored, ActivityKind.AttachmentAdded, ActivityKind.Added]),
        "history travels with the backup and restore adds exactly one event");

    var historyDb = Path.Combine(folder, "history.db");
    var history = new SqliteCatalog(historyDb);
    history.Save(portableBook);
    using (var old = new SqliteConnection($"Data Source={historyDb};Pooling=False"))
    {
        old.Open();
        using var command = old.CreateCommand();
        command.CommandText = "DROP TABLE activity; PRAGMA user_version=1";
        command.ExecuteNonQuery();
    }
    var oldCopy = Path.Combine(folder, "old-copy.db");
    SqliteCatalog.CopyDatabase(historyDb, oldCopy);
    history = new SqliteCatalog(historyDb);
    Check(history.Count() == 1 && history.GetActivity().Count == 0, "v1 migration preserves books and does not invent history");
    history.Save(portableBook with { Status = ReadingStatus.Finished, Files = [] });
    history.Save(history.Get(portableBook.Id)!);
    Check(history.GetActivity().Select(e => e.Kind).SequenceEqual([ActivityKind.AttachmentRemoved, ActivityKind.StatusChanged]) &&
        history.GetActivity(ActivityKind.StatusChanged).Single().Status == ReadingStatus.Finished,
        "activity records status and attachment changes without no-op edits");
    var newest = history.GetActivity(limit: 1).Single();
    Check(history.GetActivity(before: newest.Id).Count == 1, "activity paging does not repeat events");
    history.DeleteMany([portableBook.Id, portableBook.Id]);
    Check(history.GetActivity(ActivityKind.Deleted).Single().Title == portableBook.Title, "deletion retains title in the history");
    Check(history.GetHistory(new(ActivityKind.StatusChanged)).Single().CanOpenCard == false, "old events cannot open a deleted card");
    Check(history.RestoreBackup(oldCopy) == 1 && history.GetActivity().Count == 4, "old backups preserve current history");
    Check(history.GetHistory(new(ActivityKind.StatusChanged)).Single().CanOpenCard, "restoring a book re-enables its historical card links");

    var modern = new SqliteCatalog(Path.Combine(folder, "modern.db"));
    var missingFile = new BookFile(Guid.NewGuid(), Path.Combine(folder, "missing.epub"));
    var reading = new Book { Title = "С полками", Shelves = [" Отпуск ", "Перечитать", "отпуск"], Files = [missingFile] };
    modern.Save(reading);
    modern.Save(modern.Get(reading.Id)! with { Status = ReadingStatus.Finished });
    Check(modern.GetShelves().Count == 2 && modern.Search("").Single().Shelves.SequenceEqual(["Отпуск", "Перечитать"]), "shelves normalize separately from status");
    var fixedPath = Path.Combine(folder, "moved.epub");
    File.WriteAllText(fixedPath, "unchanged");
    var attachment = modern.GetAttachments().Single();
    try
    {
        modern.RepairAttachments([new(attachment, fixedPath), new(attachment with { BookId = Guid.NewGuid() }, fixedPath)]);
        throw new Exception("A stale batch should fail");
    }
    catch (InvalidOperationException) { }
    Check(modern.GetAttachments().Single().File == missingFile && modern.GetActivity(ActivityKind.AttachmentRelinked).Count == 0,
        "a failed batch rolls back paths and history together");
    Check(modern.RepairAttachments([new(attachment, fixedPath)]) == 1 &&
          modern.Get(reading.Id)!.Files.Single() == missingFile with { Path = fixedPath } && File.ReadAllText(fixedPath) == "unchanged",
          "relink preserves attachment identity and leaves target intact");
    Check(modern.GetActivity(ActivityKind.AttachmentRelinked).Single().Detail == "moved.epub", "relink has a dedicated event");
    modern.ImportLitRes([new("901", "Импорт A", "Автор", "Электронная книга") { Status = ReadingStatus.Finished },
                         new("902", "Импорт B", "Автор", "Электронная книга")]);
    var group = modern.GetHistory(new(ActivityKind.Imported)).Single();
    Check(group.Kind == ActivityKind.ImportBatch && group.BatchId.HasValue && modern.GetHistory(new(Batch: group.BatchId)).Count == 3 &&
          modern.GetHistory(new()).Count(e => e.BatchId.HasValue) == 1, "mass import collapses in the feed and retains the details");
    var start = DateTimeOffset.UtcNow.AddDays(-1);
    var end = start.AddDays(2);
    Check(modern.GetHistorySummary(start, end) == new HistorySummary(1, 3, 1) &&
          modern.GetHistory(new(From: start, Until: end, Metric: HistoryMetric.Finished)).Single().BookId == reading.Id &&
          modern.GetHistorySummary(end, end.AddDays(1)) == new HistorySummary(0, 0, 0), "period counts exclude imported finished statuses");
    var modernBackup = Path.Combine(folder, "modern-copy.db");
    modern.Backup(modernBackup);
    Check(destination.RestoreBackup(modernBackup) == 3 && destination.Get(reading.Id)!.Shelves.Count == 2 &&
          destination.GetHistory(new(ActivityKind.Imported)).Single().BatchId == group.BatchId, "new backups preserve shelves and grouped history");
    var beforeV3 = Path.Combine(folder, "before-v3.db");
    history.Backup(beforeV3);
    using (var old = new SqliteConnection($"Data Source={beforeV3};Pooling=False"))
    {
        old.Open();
        using var command = old.CreateCommand();
        command.CommandText = "DROP INDEX activity_batch_id; DROP INDEX activity_date; ALTER TABLE activity DROP COLUMN batch_id; PRAGMA user_version=2";
        command.ExecuteNonQuery();
    }
    Check(destination.RestoreBackup(beforeV3) == 1 && destination.GetActivity().Count == 5, "v2 backups preserve the existing history");
    Check(new SqliteCatalog(beforeV3).GetActivity().Count == 4, "v2 migration preserves existing events");

    var fb2Path = Path.Combine(folder, "local.fb2");
    File.WriteAllText(fb2Path, """
        <FictionBook xmlns:l="http://www.w3.org/1999/xlink">
          <description><title-info><book-title>Местная книга</book-title><author><first-name>Анна</first-name><last-name>Иванова</last-name></author>
            <lang>ru</lang><coverpage><image l:href="#cover"/></coverpage></title-info></description>
          <binary id="cover">AQID</binary>
        </FictionBook>
        """);
    Check(LocalBookMetadata.Read(fb2Path) is { Book: { Title: "Местная книга", Authors: "Анна Иванова" }, Cover: [1, 2, 3] }, "FB2 metadata and cover");
    var epubPath = Path.Combine(folder, "local.epub");
    using (var stream = File.Create(epubPath))
    using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
    {
        void WriteEntry(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        WriteEntry("META-INF/container.xml", "<container><rootfiles><rootfile full-path='OPS/main.opf'/></rootfiles></container>");
        WriteEntry("OPS/main.opf", "<package xmlns:dc='http://purl.org/dc/elements/1.1/'><metadata><dc:title>Мой EPUB</dc:title><dc:creator>Автор EPUB</dc:creator></metadata><manifest><item properties='cover-image' href='../Images/my%20cover.jpg'/></manifest></package>");
        WriteEntry("Images/my cover.jpg", "abc");
    }
    Check(LocalBookMetadata.Read(epubPath) is { Book: { Title: "Мой EPUB", Authors: "Автор EPUB" }, Cover: [97, 98, 99] }, "EPUB metadata and relative cover");
    File.WriteAllText(fb2Path, "<!DOCTYPE FictionBook SYSTEM 'file:///unavailable'><FictionBook />");
    Check(LocalBookMetadata.Read(fb2Path) is { Book.Title: "local", Cover: null }, "invalid metadata falls back to the file name");

    using var http = new HttpClient(new BookApi());
    var metadata = new OpenLibrarySource(http);
    var edition = (await metadata.SearchAsync(MetadataField.Isbn, "978-5-00000-000-1", default)).Single();
    Check(edition is { Title: "Издание", Publisher: "Издатель", Year: 2001, Isbn: "9785000000001" }, "metadata edition");
    var work = (await metadata.SearchAsync(MetadataField.Title, "Книга & автор", default)).Single();
    Check(work is { Title: "Книга", Authors: "Автор", Isbn: "", Year: null }, "metadata work");

    var purchases = LitResPage.ParseCards("""
        [
          {"Url":"https://www.litres.ru/book/ivan-petrov/elki-123/?ref=purchases","Id":"123","Title":" Ёлки зимой ","Authors":"ИВАН  ПЕТРОВ"},
          {"Url":"https://www.litres.ru/book/ivan-petrov/elki-123/","Title":"Ёлки зимой"},
          {"Url":"https://litres.ru/audiobook/ivan-petrov/elki-456/","Id":"456","Title":"Ёлки зимой","Authors":"Иван Петров"},
          {"Url":"https://litres.ru.example.org/book/x-789/","Title":"Не Литрес"},
          {"Url":"https://www.litres.ru/book/x-789/","Id":"12","Title":"Несовпадающий ID"}
        ]
        """);
    Check(purchases.Count == 2 && purchases[0].Id == "123" && purchases[1].Format == "Аудиокнига", "LitRes validates cards and deduplicates IDs");
    Check(new[] { LitResPage.PurchasesUrl, LitResPage.ReadingUrl, LitResPage.FinishedUrl }.All(url => LitResPage.IsCollectable(new Uri(url)))
        && !LitResPage.IsCollectable(new Uri("https://www.litres.ru/my-books/")), "LitRes extraction is limited to supported shelves");
    const string shelfCards = """[{"Url":"https://www.litres.ru/book/ivan-petrov/elki-123/","Title":"Ёлки зимой","Authors":"Иван Петров"}]""";
    var readingCard = LitResPage.ParseCards(shelfCards, new Uri(LitResPage.ReadingUrl)).Single();
    var finishedCard = LitResPage.ParseCards(shelfCards, new Uri(LitResPage.FinishedUrl)).Single();
    Check(readingCard.Status == ReadingStatus.Reading && finishedCard.Status == ReadingStatus.Finished && purchases[0].Status is null
        && LitResPage.MergeCard(LitResPage.MergeCard(readingCard, finishedCard), purchases[0]).Status == ReadingStatus.Finished
        && LitResPage.MergeCard(finishedCard, readingCard).Status == ReadingStatus.Finished, "LitRes statuses merge independently of shelf order");
    var local = new Book { Title = "елки зимой", Authors = "Иван Петров", Notes = "Моя заметка", Rating = 5, Files = [file], Sources = ["Другой магазин"] };
    catalog.Save(local);
    Check(catalog.ImportLitRes(purchases) == new LitResImportResult(1, 1, 0, 0), "LitRes links a local entry and adds audio separately");
    Check(catalog.Get(local.Id) is { LitResId: "123", Notes: "Моя заметка", Rating: 5 } imported && imported.Files.Single() == file
        && imported.LitResUrl == "https://www.litres.ru/book/ivan-petrov/elki-123/"
        && imported.Sources.SequenceEqual(["Другой магазин", "Литрес"]), "LitRes saves clean page links and preserves local data");
    catalog.Save(catalog.Get(local.Id)! with { Title = "Моё название" });
    Check(catalog.ImportLitRes(purchases) == new LitResImportResult(0, 0, 2, 0) && catalog.Count() == 2, "LitRes refresh uses stable IDs after local edits");
    catalog.Save(catalog.Get(local.Id)! with { LitResUrl = null });
    var urlUpdate = catalog.ImportLitRes([purchases[0]]);
    Check(urlUpdate.CatalogChanged && urlUpdate.UpdatedLinks == 1 && catalog.Get(local.Id)?.LitResUrl == purchases[0].PageUrl,
        "LitRes backfills a link without duplicating a book");
    Check(LitResPage.GetBookUrl("https://example.org/book/a/book-123/", "123") is null
        && LitResPage.GetBookUrl(purchases[0].PageUrl, "456") is null, "LitRes rejects unrelated URLs");
    var withCover = purchases[0] with { CoverPath = "/test/litres-cover.jpg" };
    var coverUpdate = catalog.ImportLitRes([withCover]);
    Check(coverUpdate.UpdatedCoversOnly == 1 && coverUpdate.SavedCovers.SequenceEqual([withCover.CoverPath])
        && catalog.Get(local.Id)?.CoverPath == withCover.CoverPath, "LitRes reimport fills missing cover");
    Check(catalog.ImportLitRes([withCover with { CoverPath = "/test/replacement.jpg" }]).Unchanged == 1
        && catalog.Get(local.Id)?.CoverPath == withCover.CoverPath, "LitRes preserves an installed cover");
    var enriched = purchases[0] with { Description = "Аннотация", Isbn = "9785000000124", Publisher = "Издатель", Year = 2024, Pages = 100 };
    Check(catalog.ImportLitRes([enriched]) is { UpdatedMetadata: 1, CatalogChanged: true }
        && catalog.Search(enriched.Isbn).Single().Id == local.Id
        && catalog.Get(local.Id) is { Description: "Аннотация", Publisher: "Издатель", Year: 2024, Pages: 100, Notes: "Моя заметка" }, "LitRes backfills metadata and updates ISBN index");
    Check(catalog.ImportLitRes([enriched with { Description = "Другая аннотация", Pages = 10 }]).Unchanged == 1
        && catalog.Get(local.Id) is { Description: "Аннотация", Pages: 100 }, "LitRes does not overwrite existing metadata");
    Check(catalog.ImportLitRes([readingCard]).Unchanged == 1 && catalog.Get(local.Id)!.Status == ReadingStatus.Planned,
        "LitRes preserves existing status by default");
    Check(catalog.ImportLitRes([finishedCard with { UpdateExistingStatus = true }]) is { UpdatedStatuses: 1, CatalogChanged: true }
        && catalog.Search("", ReadingStatus.Finished).Single().Id == local.Id, "LitRes updates existing status and status filter with consent");
    Check(catalog.ImportLitRes([purchases[0] with { UpdateExistingStatus = true }]).Unchanged == 1
        && catalog.Get(local.Id)!.Status == ReadingStatus.Finished, "Unknown LitRes status never resets a local status");
    Check(catalog.ImportLitRes([readingCard with { Id = "789", Title = "Новая книга с полки", PageUrl = null }]).Added == 1
        && catalog.Search("", ReadingStatus.Reading).Single().Title == "Новая книга с полки", "New LitRes books get shelf status");
    var ambiguous = new Book { Title = "Общее название", Authors = "Один автор" };
    catalog.Save(ambiguous);
    catalog.Save(ambiguous with { Id = Guid.NewGuid() });
    Check(catalog.ImportLitRes([new("987", ambiguous.Title, ambiguous.Authors, "Электронная книга")]) == new LitResImportResult(0, 0, 0, 1), "LitRes leaves ambiguous matches untouched");
    catalog.DeleteMany(catalog.Search("").Select(b => b.Id).ToArray());

    using var linkHttp = new HttpClient(new LitResPages());
    var links = await new LitResLinkLookup(linkHttp).ReadAsync("""
        https://litres.ru/book/a/book-123/?tracking=remove#fragment
        https://www.litres.ru/book/a/book-123/
        https://www.litres.ru/audiobook/a/audio-456/
        https://litres.ru.example.org/book/a/book-111/
        https://www.litres.ru/book/a/redirect-789/
        """, default);
    Check(links.Books.SequenceEqual([new("123", "Книга", "Первый, Второй", "Электронная книга") { PageUrl = "https://www.litres.ru/book/a/book-123/",
        Description = "Абзац & текст\nДалее", Isbn = "9785000000124", Publisher = "Издатель", Year = 2024, Tags = "Magic", SeriesNumber = "2", WrittenDate = "10.03.1999", AgeRating = "0+", Genres = "Fantasy, Drama", Translators = "Tom", Series = "Cycle", Language = "ru", Pages = 100 },
        new("456", "Аудио", "Автор", "Аудиокнига") { PageUrl = "https://www.litres.ru/audiobook/a/audio-456/" }]), "LitRes link metadata and deduplication");
    Check(links.InvalidLines.SequenceEqual([4]) && links.FailedLines.SequenceEqual([5]), "LitRes reports bad links and rejects external redirects");

    Check(catalog.ImportLitRes([links.Books[0] with { Genres = "", Tags = "", SeriesNumber = "" }]).Added == 1, "LitRes adds new edition");
    var editionId = catalog.Search("").Single().Id;
    Check(catalog.Get(editionId) is { Translators: "Tom", Series: "Cycle", WrittenDate: "10.03.1999", AgeRating: "0+" }, "LitRes saves edition details");
    Check(catalog.ImportLitRes([links.Books[0]]).UpdatedMetadata == 1 &&
        catalog.Get(editionId) is { Genres: "Fantasy, Drama", Tags: "Magic", SeriesNumber: "2" }, "LitRes enriches missing fields");
    catalog.ImportLitRes([links.Books[0] with { Genres = "Other" }]);
    Check(catalog.Get(editionId)?.Genres == "Fantasy, Drama", "LitRes preserves local genres");
    catalog.Delete(editionId);
    var liveIndex = Array.IndexOf(args, "--litres-url");
    if (liveIndex >= 0 && liveIndex + 1 < args.Length)
    {
        var live = await new LitResLinkLookup().ReadAsync(args[liveIndex + 1], default);
        Check(live.Books.Count == 1, "live public LitRes metadata");
        Check(live.Books[0] is { Description.Length: > 0, PageUrl: not null }, "live annotation and link");
        Check(await LitResCoverSource.DownloadAsync(live.Books[0]) is { Length: > 0 }, "live public LitRes cover");
        Console.WriteLine($"Tags: {live.Books[0].Tags}; age: {live.Books[0].AgeRating}; written: {live.Books[0].WrittenDate}; order: {live.Books[0].SeriesNumber}");
        Console.WriteLine($"Genres: {live.Books[0].Genres}; series: {live.Books[0].Series}; translators: {live.Books[0].Translators}; language: {live.Books[0].Language}");
        Console.WriteLine($"LitRes: {live.Books[0].Title} — {live.Books[0].Authors}");
    }

    if (args.Contains("--large"))
    {
        for (int i = 0; i < 10_000; i++)
            catalog.Save(new Book { Title = $"Книга {i:D5}", Authors = $"Автор {i % 120}", Status = (ReadingStatus)(i % 3) });
        var watch = Stopwatch.StartNew();
        Check(catalog.Search("").Count == 10_000, "full list");
        Console.WriteLine($"List 10,000 books: {watch.Elapsed.TotalMilliseconds:F1} ms");
        watch.Restart();
        Check(catalog.Search("книга 07563").Count == 1, "large search");
        Console.WriteLine($"Search 10,000 books: {watch.Elapsed.TotalMilliseconds:F1} ms");
        watch.Restart();
        Check(catalog.GetStatistics() == new CatalogStatistics(10_000, 0, 3334, 3333, 3333), "large statistics");
        Console.WriteLine($"Statistics 10,000 books: {watch.Elapsed.TotalMilliseconds:F1} ms");
    }
    Console.WriteLine("Catalog checks passed.");
}
finally
{
    SqliteConnection.ClearAllPools();
    if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
}

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception($"Check failed: {name}");
}

sealed class BookApi : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var body = uri.AbsolutePath switch
        {
            "/isbn/9785000000001.json" => """{"title":"Издание","publishers":["Издатель"],"publish_date":"February 1, 2001"}""",
            "/search.json" when uri.Query.Contains("%26") => """{"docs":[{"title":"Книга","author_name":["Автор"]},{},null,3]}""",
            _ => throw new InvalidOperationException($"Unexpected request: {uri}")
        };
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}

sealed class LitResPages : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "www.litres.ru" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new InvalidOperationException($"Unexpected request: {uri}");
        var response = uri.AbsolutePath switch
        {
            "/book/a/book-123/" => Ok("""
                <script type="application/ld+json">{"@type":"Product","name":"Книга","author":[{"name":"Первый"},{"name":"Второй"}]}</script>
                <script>self.__next_f.push([1,"{\"id\":456,\"title\":\"Related\",\"genres\":[\"Wrong\"]}\n{\"id\":123,\"title\":\"Test\",\"genres\":[{\"name\":\"Fantasy\"},\"Drama\",\"fantasy\"],"])</script>
                <script>self.__next_f.push([1,"\"series\":[{\"name\":\"Cycle\",\"art_order\":2}],\"min_age\":0,\"date_written_at\":\"1999-03-10\",\"tags\":[{\"name\":\"Magic\"},\"magic\"],\"language_code\":\"ru\",\"persons\":[{\"role\":\"translator\",\"full_name\":\"Tom\"},{\"role\":\"reader\",\"full_name\":\"Bob\"}]}"])</script>
                <script type="application/ld+json">{"@type":"Book","name":"Книга","description":"<p>Абзац &amp; текст</p><p>Далее</p>","isbn":"9785000000124","publisher":{"name":"Издатель"},"datePublished":"2024-02-12","numberOfPages":100}</script>
                """),
            "/audiobook/a/audio-456/" => Ok("""<script type='application/ld+json'>{"@type":"Product","name":"Аудио","author":{"name":"Автор"}}</script>"""),
            "/book/a/redirect-789/" => new HttpResponseMessage(System.Net.HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://example.org/book/a/book-789/") } },
            _ => throw new InvalidOperationException($"Unexpected request: {uri}")
        };
        return Task.FromResult(response);
    }

    private static HttpResponseMessage Ok(string body) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };
}
