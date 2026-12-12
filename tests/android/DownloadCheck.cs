using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Android.Graphics;
using DesktopShell.NativeBackend;
using Path = System.IO.Path;

namespace JmDownload.Mobile;

// Only compiled into the isolated com.jmd.mobile.check application. No upstream traffic.
internal sealed class DownloadCheck : HttpMessageHandler
{
    // Ten bands, each taller than the 64-row scratch buffer. The first has three extra rows.
    private const int Width = 48, Height = 673;
    private const string TestId = "220981";
    private readonly byte[][] _pages = [MakePage(1), MakePage(2)];

    private static int Pixel(int page, int row, int column) =>
        unchecked((int)0xff000000) | (page << 20) | (row << 6) | column;

    private static byte[] MakePage(int page)
    {
        using var bitmap = Bitmap.CreateBitmap(Width, Height, Bitmap.Config.Argb8888!)!;
        var pixels = new int[Width * Height];
        // Encode the expected final coordinates in each pixel, then store bands in reverse order.
        var rows = Enumerable.Range(0, 70).ToArray();
        var bands = Enumerable.Range(70, Height - 70).Chunk(67).Prepend(rows).Reverse();
        var index = 0;
        foreach (var row in bands.SelectMany(band => band))
            for (var x = 0; x < Width; x++) pixels[index++] = Pixel(page, row, x);
        bitmap.SetPixels(pixels, 0, Width, 0, 0, Width, Height);
        using var stream = new MemoryStream();
        if (!bitmap.Compress(Bitmap.CompressFormat.Png!, 100, stream)) throw new IOException("fixture encoding failed");
        return stream.ToArray();
    }

    private static void VerifyPage(Stream stream, int page)
    {
        using var bitmap = BitmapFactory.DecodeStream(stream);
        if (bitmap is null || bitmap.Width != Width || bitmap.Height != Height) throw new IOException("invalid page size");
        var pixels = new int[Width * Height];
        bitmap.GetPixels(pixels, 0, Width, 0, 0, Width, Height);
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                if (pixels[y * Width + x] != Pixel(page, y, x)) throw new IOException($"wrong pixel on page {page} at ({x},{y})");
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var name = Path.GetFileName(request.RequestUri!.AbsolutePath);
        return Task.FromResult(name is "01.png" or "02.png"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_pages[name == "01.png" ? 0 : 1]) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public static async Task<JmClient> SeedAsync(string dataRoot)
    {
        using var cache = new JmContentCache(dataRoot);
        Task Seed(string key, JsonObject data) => cache.JsonAsync(key, TimeSpan.FromDays(1), _ => Task.FromResult(data), default);
        await Seed($"/album?id={TestId}", new() { ["id"] = TestId, ["name"] = "离线校验", ["series"] = new JsonArray() });
        await Seed($"/chapter?id={TestId}", new() { ["id"] = TestId, ["images"] = new JsonArray("01.png", "02.png") });
        await Seed($"scramble|{TestId}", new() { ["value"] = "220980" });
        return new JmClient(dataRoot, new HttpClient(new DownloadCheck()), refreshDomains: false);
    }

    public static async Task VerifyAsync(NativeBackendServer server)
    {
        try
        {
            using var http = new HttpClient { BaseAddress = server.BaseUri, Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
            var config = await http.GetFromJsonAsync<AppConfigDto>("api/config") ?? throw new IOException("missing config");
            var root = BackendHost.DefaultDownloadDirectory;
            if (config.BaseDir != root || config.DefaultBaseDir != root) throw new IOException("invalid Android default");
            using var denied = await http.PostAsJsonAsync("api/download", new { ids = new[] { TestId }, base_dir = "/system/bin/check" });
            if (denied.StatusCode != HttpStatusCode.Forbidden || server.Downloads.Running) throw new IOException("preflight failed");
            if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.Q &&
                ArtifactTools.ConvertChineseScript("測試", true) != "测试") throw new IOException("ICU conversion failed");
            var output = Path.Combine(root, Guid.NewGuid().ToString("N"));
            foreach (var format in new[] { "images", "zip", "pdf" })
            {
                using var response = await http.PostAsJsonAsync("api/download", new { ids = new[] { TestId }, base_dir = output, output_format = format });
                response.EnsureSuccessStatusCode();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                while (server.Downloads.Running) await Task.Delay(50, timeout.Token);
                var task = server.Downloads.Tasks.Single();
                if (task.Status != "success") throw new IOException(task.Message);
                var dir = Path.Combine(output, TestId);
                if (format == "images")
                {
                    var files = Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories).Order().ToArray();
                    if (files.Length != 2) throw new IOException("missing pages");
                    for (var i = 0; i < files.Length; i++)
                    {
                        using var stream = File.OpenRead(files[i]);
                        VerifyPage(stream, i + 1);
                    }
                }
                if (format == "zip")
                {
                    using var zip = ZipFile.OpenRead(Directory.GetFiles(dir, "*.zip").Single());
                    if (zip.Entries.Count != 2) throw new IOException("invalid ZIP");
                    var page = 1;
                    foreach (var entry in zip.Entries.OrderBy(entry => entry.FullName))
                    {
                        using var stream = entry.Open();
                        VerifyPage(stream, page++);
                    }
                }
                if (format == "pdf" && !File.ReadAllBytes(Directory.GetFiles(dir, "*.pdf").Single()).AsSpan().StartsWith("%PDF-"u8))
                    throw new IOException("invalid PDF");
            }
            AppLog.Info("ANDROID_CHECK PASS: preflight, two pages, ZIP (pixel-verified), PDF");
        }
        catch (Exception error) { AppLog.Error("ANDROID_CHECK FAIL: " + error); }
    }
}
