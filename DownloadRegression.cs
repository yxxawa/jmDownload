using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopShell.NativeBackend;

namespace DesktopShell;

internal static class DownloadRegression
{
    static readonly string Root = Path.Combine(Path.GetTempPath(), "jm-offline-fixtures-" + Guid.NewGuid().ToString("N"));
    static string D(string sub) => Directory.CreateDirectory(Path.Combine(Root, sub)).FullName;
    sealed class Fixtures(byte[] bytes) : HttpMessageHandler
    {
        public int Calls;
        public bool FailSecond;
        public bool PauseSecond;
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private async Task<HttpResponseMessage> Pause(CancellationToken token)
        {
            Waiting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("fixture did not cancel");
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (!req.RequestUri!.AbsolutePath.EndsWith(".png")) throw new HttpRequestException("No network: missing offline fixture");
            if (PauseSecond && req.RequestUri.AbsolutePath.EndsWith("/02.png")) return Pause(token);
            if (FailSecond && req.RequestUri.AbsolutePath.EndsWith("/02.png")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }
    static int ZipPages(string path) { using var zip = ZipFile.OpenRead(path); return zip.Entries.Count; }
    static void WriteZip(string path, byte[] png)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        for (int i = 1; i <= 2; i++) { using var stream = zip.CreateEntry($"{i:D5}.png").Open(); stream.Write(png); }
    }
    static void Result(string test, bool passed, string facts)
    {
        Console.WriteLine($"{test}: {(passed ? "PASS" : "FAIL")} | {facts}");
        if (!passed) throw new InvalidOperationException(test + ": " + facts);
    }
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length > 0 && args[0] == "--ui-origin-fixture")
        {
            var app = Path.GetFullPath(args[1]);
            using var fakeHttp = new HttpClient(new Fixtures([]));
            using var local = new JmClient(app, fakeHttp, false);
            await using var server = new NativeBackendServer(app, local, projectRoot: args[2]);
            await server.StartAsync(); Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { origin = server.BaseUri.ToString(), token = server.Token })); Console.Out.Flush();
            Console.ReadLine(); return 0;
        }
        Console.WriteLine("FIXTURE=" + Root);
        var pngStream = new MemoryStream(); var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr24, null, new byte[] { 33, 66, 99 }, 3)));
        enc.Save(pngStream); var png = pngStream.ToArray();
        var root = D("app"); using var seed = new JmContentCache(root);
        async Task Seed(string k, JsonObject data) => await seed.JsonAsync(k, TimeSpan.FromDays(1), _ => Task.FromResult(data), default);
        async Task Album(string id, string title, params string[] chapters)
        {
            var s = new JsonArray(); for (int i = 0; i < chapters.Length; i++) s.Add(new JsonObject { ["id"] = chapters[i], ["sort"] = i + 1, ["name"] = "chapter" + (i + 1) });
            await Seed("/album?id=" + id, new JsonObject { ["id"] = id, ["name"] = title, ["series"] = s });
            foreach (var c in chapters.DefaultIfEmpty(id))
            {
                await Seed("/chapter?id=" + c, new JsonObject { ["id"] = c, ["name"] = title, ["images"] = new JsonArray("01.png", "02.png") });
                await Seed("scramble|" + c, new JsonObject { ["value"] = "220980" });
            }
        }
        var handler = new Fixtures(png); using var http = new HttpClient(handler);
        using var client = new JmClient(root, http, false); using var images = new ImageRepository(client, root); var store = new ReaderStore(root);
        string output = ""; using var manager = new NativeDownloadManager(client, e => { if (e.Type == "item_success") output = e.Data["output_path"]?.ToString() ?? ""; }, images, store);
        async Task<string> Run(string id, string dir, string format, string mode = "merged")
        {
            output = "";
            manager.Start([new DownloadJob { ItemId = id, Settings = new DownloadSettings { BaseDir = dir, OutputFormat = format, PdfMode = mode, ItemDirectory = Path.GetFileName(dir) == id, ImageThreads = 1, PhotoThreads = 1 } }]);
            var timeout = DateTime.UtcNow.AddSeconds(15);
            while (manager.IsRunning && DateTime.UtcNow < timeout) await Task.Delay(5);
            if (manager.IsRunning) throw new TimeoutException(id);
            return manager.Snapshot().Tasks.Single().Status;
        }
        await Album("101", "Alpha"); await Album("102", "Beta");
        var shared = D("shared"); var status = await Run("101", shared, "images"); if (status != "success") throw new Exception("baseline: " + manager.Snapshot().Tasks.Single().Message);
        var pre = handler.Calls; status = await Run("102", shared, "images");
        Result("cross-album", status == "success" && Path.GetFileName(output) == "Beta" && handler.Calls > pre && Directory.Exists(Path.Combine(shared, "Beta")) && store.Get("101")?.Local == true && store.Get("102")?.Local == true, $"requested=Beta status={status} output={Path.GetFileName(output)} additional_http={handler.Calls - pre}");
        var missing = Path.Combine(shared, "Alpha", "00002.png"); File.Move(missing, Path.Combine(Root, "held-page.png")); status = await Run("101", shared, "images");
        Result("incomplete-marker", status == "success" && File.Exists(missing) && JmImageDecoder.IsUsableImage(missing), $"expected=2 pages_after_retry={ArtifactTools.EnumerateImages(Path.Combine(shared, "Alpha")).Count} status={status}");
        await Album("103", "Gamma"); var data = D("103"); WriteZip(Path.Combine(data, "Gamma.zip"), png);
        var beforeConvert = handler.Calls; var note = Path.Combine(Directory.CreateDirectory(Path.Combine(data, "Gamma")).FullName, "notes.txt"); File.WriteAllText(note, "local user note"); status = await Run("103", data, "images");
        Result("nonimage-deletion", status == "success" && File.ReadAllText(note) == "local user note" && handler.Calls == beforeConvert && ArtifactTools.EnumerateImages(output).Count == 2, $"note_before=true note_after={File.Exists(note)} status={status} pages={ArtifactTools.EnumerateImages(output).Count}");
        Result("conversion-shelf", status == "success" && File.Exists(Path.Combine(output, ".jm-complete.json")) && store.Get("103")?.Local == true && store.Get("103")!.LocalPages["103"].All(File.Exists), $"status={status} marker={File.Exists(Path.Combine(output, ".jm-complete.json"))} shelf_local={store.Get("103")?.Local ?? false}");
        await Album("104", "Delta"); var partial = D("104"); WriteZip(Path.Combine(partial, "Delta.zip"), png);
        var unfinished = Directory.CreateDirectory(Path.Combine(partial, "Delta")).FullName; File.WriteAllBytes(Path.Combine(unfinished, "00001.png"), png); status = await Run("104", partial, "images");
        Result("partial-conversion", status == "success" && ArtifactTools.EnumerateImages(output).Count == 2 && handler.Calls == beforeConvert, $"archive_pages=2 extracted_pages={ArtifactTools.EnumerateImages(output).Count} status={status}");
        await Album("105", "Empty"); var empty = D("105"); File.WriteAllBytes(Path.Combine(empty, "Empty.zip"), []); status = await Run("105", empty, "zip");
        Result("empty-archive", status == "success" && ZipPages(output) == 2, $"status={status} size={new FileInfo(output).Length}");
        await Album("106", "Broken"); var broken = D("106"); File.WriteAllText(Path.Combine(broken, "Broken.zip"), "interrupted archive"); status = await Run("106", broken, "pdf");
        var t = Directory.GetDirectories(broken, ".jmdownload_*").Length; Result("leaked-temp", status == "success" && t == 0 && new FileInfo(output).Length > 0, $"status={status} temp_dirs_after={t}");
        await Album("108", "Interrupted"); var interrupted = D("interrupted"); handler.FailSecond = true;
        var i1 = await Run("108", interrupted, "zip"); var i2 = await Run("108", interrupted, "zip"); handler.FailSecond = false;
        var abandoned = Directory.GetDirectories(interrupted, ".jmdownload_*"); var count = abandoned.Sum(dir => ArtifactTools.EnumerateImages(dir).Count);
        Result("leaked-temp (download retries)", i1 == "failed" && i2 == "failed" && abandoned.Length == 0 && count == 0, $"attempts=2 statuses={i1},{i2} residual_dirs={abandoned.Length} residual_pages={count}");
        await Album("107", "Multi", "1071", "1072"); var multi = D("pdfmode"); var s1 = await Run("107", multi, "pdf"); status = await Run("107", multi, "pdf", "chapters");
        var files = Directory.GetFiles(multi, "*.pdf"); Result("pdf-mode", s1 == "success" && status == "success" && files.Length == 3 && Path.GetFileName(output) != "Multi.pdf" && files.All(f => new FileInfo(f).Length > 0), $"chapters=2 first_mode=merged second_mode=chapters second_status={status} outputs={string.Join(",", files.Select(Path.GetFileName))}");
        status = await Run("107", multi, "pdf", "chapters");
        Result("reuse chapter set", status == "success" && Directory.GetFiles(multi, "*.pdf").Length == 3, "no duplicate exports");
        foreach (var pdf in files)
        {
            var extracted = D("verify-" + Path.GetFileNameWithoutExtension(pdf));
            ArtifactTools.ExtractPdfImages(pdf, extracted);
            int expected = Path.GetFileName(pdf) == "Multi.pdf" ? 4 : 2;
            Result("PDF page count", ArtifactTools.EnumerateImages(extracted).Count == expected, Path.GetFileName(pdf));
        }

        // Two legitimate works can have the exact same display name in one output folder.
        await Album("201", "Same title"); await Album("202", "Same title");
        var collisions = D("collisions"); await Run("201", collisions, "images"); var firstDir = output;
        await Run("202", collisions, "images"); var secondDir = output;
        var again = await Run("201", collisions, "images");
        Result("same-title ownership", again == "success" && firstDir != secondDir && output == firstDir &&
          store.Get("202")!.LocalPages["202"].All(f => Path.GetDirectoryName(f) == secondDir), "distinct outputs, deterministic reuse");

        var badArchive = D("preserve"); var safeZip = Path.Combine(badArchive, "pages.zip"); WriteZip(safeZip, png);
        var oldPage = Path.Combine(badArchive, "00001.png"); File.WriteAllText(oldPage, "keep");
        bool refused = false;
        try { ArtifactTools.ExtractZipToImages(safeZip, badArchive); } catch (IOException) { refused = true; }
        Result("ZIP no clobber", refused && File.ReadAllText(oldPage) == "keep", "existing destination unchanged");
        bool rejected = false;
        try { OutputPaths.Child(shared, "chapter//page.png"); } catch (InvalidDataException) { rejected = true; }
        Result("ZIP component validation", rejected, "ambiguous component rejected");
        await Album("301", "Cancelled");
        var cancelDir = D("cancelled");
        handler.PauseSecond = true;
        var running = Run("301", cancelDir, "zip");
        await handler.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        manager.RequestStop();
        var cancelled = await running;
        Result("cancel cleanup", cancelled == "cancelled" && Directory.GetFileSystemEntries(cancelDir).Length == 0,
            "no partial ZIP or staging directory left behind");
        var origin = new Uri("http://127.0.0.1:49201/");
        Result("native origin policy", WebViewBridge.IsAppPage(origin, origin + "index.html") &&
            !WebViewBridge.IsAppPage(origin, "http://127.0.0.1:49202/") && !WebViewBridge.IsAppPage(origin, origin + "api/session"), "only this shell is trusted");
        Result("safe ZIP destination", OutputPaths.Child(shared, "chapter/page.png") == Path.Combine(shared, "chapter", "page.png"), "regular subdirectory");
        return 0;
    }
}
