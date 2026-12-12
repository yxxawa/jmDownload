using System.IO;
using System.Net.Http;
using System.Threading.Channels;

namespace DesktopShell.NativeBackend;

public sealed class NativeDownloadManager : IDisposable
{
    private readonly object _lock = new();
    private readonly JmClient _client;
    private readonly ImageRepository _images;
    private readonly ReaderStore? _readerStore;
    private readonly bool _ownsImages;
    private readonly Dictionary<string, CancellationTokenSource> _jobTokens = [];
    private readonly HashSet<string> _dirty = [];
    private readonly Timer _progressTimer;
    private bool _running;
    private string _runId = "";
    private long _sequence;
    private CancellationTokenSource? _downloadCts;
    private Task? _downloadTask;
    private readonly HashSet<string> _runningItemIds = [];
    private List<string> _lastFailedIds = [];
    private List<string> _lastSuccessIds = [];
    private bool _lastStopped;
    private List<DownloadTaskState> _tasks = [];
    private List<DownloadJob> _pendingJobs = [];

    public NativeDownloadManager(JmClient client, Action<DownloadEventDto> eventSink, ImageRepository? images = null, ReaderStore? readerStore = null)
    {
        _client = client; EventSink = eventSink; _readerStore = readerStore; _ownsImages = images is null;
        _images = images ?? new ImageRepository(client, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JMComicDesktop"));
        _progressTimer = new Timer(_ => FlushProgress(), null, 150, 150);
    }

    private Action<DownloadEventDto> EventSink { get; }

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _running;
            }
        }
    }

    public DownloadSnapshot Snapshot()
    {
        lock (_lock)
        {
            return SnapshotUnlocked();
        }
    }

    public void Start(IReadOnlyList<DownloadJob> jobs) => Start(jobs, 1);

    public void Start(IReadOnlyList<DownloadJob> jobs, int albumThreads)
    {
        if (jobs.Count == 0)
        {
            throw new ArgumentException("download job list is empty");
        }

        lock (_lock)
        {
            if (_running)
            {
                throw new InvalidOperationException("download task is already running");
            }

            _downloadCts?.Dispose();
            _downloadCts = new CancellationTokenSource();
            _runningItemIds.Clear();
            _jobTokens.Clear();
            _dirty.Clear();
            _running = true;
            _runId = Guid.NewGuid().ToString("N");
            _lastFailedIds = [];
            _lastSuccessIds = [];
            _lastStopped = false;
            _tasks = jobs.Select(job => new DownloadTaskState
            {
                ItemId = job.ItemId,
                BaseDir = job.Settings.BaseDir,
                Status = "queued",
            }).ToList();
            _pendingJobs = [.. jobs];

            var token = _downloadCts.Token;
            var runId = _runId;
            _downloadTask = Task.Run(() => RunAsync(Math.Clamp(albumThreads, 1, 8), token, runId));
        }
    }

    public DownloadSnapshot RemoveTasks(IReadOnlyList<string> requestedIds)
    {
        if (requestedIds.Count == 0 || requestedIds.Count > 500)
            throw new ArgumentException("请选择 1 至 500 个已结束任务");
        var ids = requestedIds.Select(id => (id ?? "").Trim()).Select(id =>
            id.StartsWith("p", StringComparison.OrdinalIgnoreCase) ? "p" + JmClient.ParseJmId(id) : JmClient.ParseJmId(id)).ToHashSet();
        lock (_lock)
        {
            if (_tasks.Any(task => ids.Contains(task.ItemId) && task.Status is not ("success" or "failed" or "cancelled")))
                throw new ArgumentException("只能移除已完成、失败或取消的任务");
            _tasks.RemoveAll(task => ids.Contains(task.ItemId));
            _lastSuccessIds.RemoveAll(ids.Contains);
            _lastFailedIds.RemoveAll(ids.Contains);
            _dirty.RemoveWhere(ids.Contains);
            Emit("tasks_removed", "INFO", $"已移除 {ids.Count} 个已结束任务", data: new() { ["snapshot"] = SnapshotUnlocked() });
            return SnapshotUnlocked();
        }
    }

    public bool CancelTask(string itemId, string? baseDir = null, string? outputFormat = null)
    {
        lock (_lock)
        {
            if (_jobTokens.TryGetValue(itemId, out var token))
            {
                token.Cancel();
                SetTaskStatusUnlocked(itemId, "stopping", "正在取消当前作品", null);
            }
            else
            {
                var pending = _pendingJobs.Find(j => j.ItemId == itemId);
                if (pending is null) return false;
                _pendingJobs.Remove(pending);
                SetTaskStatusUnlocked(itemId, "cancelled", "已取消", null);
            }
            // Do not delete a directory while a worker writes, or destroy already completed formats.
            // Atomic writes leave reusable completed pages; only transient .tmp files are cleaned up.
            Emit("item_cancel_requested", "WARNING", $"取消作品: {itemId}", itemId, new() { ["snapshot"] = SnapshotUnlocked() });
            return true;
        }
    }

    public bool ReorderTask(string itemId, int direction)
    {
        lock (_lock)
        {
            var pi = _pendingJobs.FindIndex(j => j.ItemId == itemId);
            if (pi < 0)
            {
                return false;
            }

            var newPi = pi + direction;
            if (newPi < 0 || newPi >= _pendingJobs.Count)
            {
                return false;
            }

            (_pendingJobs[pi], _pendingJobs[newPi]) = (_pendingJobs[newPi], _pendingJobs[pi]);

            // Mirror reorder in _tasks (only among queued entries).
            var ti = _tasks.FindIndex(t => t.ItemId == itemId && t.Status == "queued");
            var swapId = _pendingJobs[pi].ItemId; // the item now at pi after swap
            var ti2 = _tasks.FindIndex(t => t.ItemId == swapId && t.Status == "queued");
            if (ti >= 0 && ti2 >= 0)
            {
                (_tasks[ti], _tasks[ti2]) = (_tasks[ti2], _tasks[ti]);
            }

            return true;
        }
    }

    public bool RequestStop()
    {
        DownloadSnapshot snapshot;
        lock (_lock)
        {
            if (!_running || _downloadCts is null)
            {
                return false;
            }

            _downloadCts.Cancel();
            foreach (var rid in _runningItemIds)
                SetTaskStatusUnlocked(rid, "cancelled", "正在中断当前请求", null);

            snapshot = SnapshotUnlocked();
        }

        Emit("stop_requested", "WARNING", "用户已请求停止下载，正在中断当前请求", data: new()
        {
            ["snapshot"] = snapshot,
        });
        return true;
    }

    private async Task RunAsync(int albumThreads, CancellationToken cancellationToken, string runId)
    {
        var failedIds = new List<string>();
        var successIds = new List<string>();
        var stopped = false;
        try
        {
            Emit("started", "INFO", $"开始下载任务，共 {_tasks.Count} 个ID", data: new() { ["snapshot"] = Snapshot() });
            await Task.WhenAll(Enumerable.Range(0, albumThreads).Select(_ => WorkerAsync())).ConfigureAwait(false);
            async Task WorkerAsync()
            {
                while (true)
                {
                    DownloadJob job;
                    CancellationTokenSource jobCts;
                    lock (_lock)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            stopped = true;
                            foreach (var pending in _pendingJobs) SetTaskStatusUnlocked(pending.ItemId, "cancelled", "已取消", null);
                            _pendingJobs.Clear();
                            return;
                        }
                        if (_pendingJobs.Count == 0) return;
                        job = _pendingJobs[0]; _pendingJobs.RemoveAt(0);
                        jobCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        _jobTokens[job.ItemId] = jobCts;
                        _runningItemIds.Add(job.ItemId);
                        SetTaskStatusUnlocked(job.ItemId, "running", "下载中", job.Settings.BaseDir);
                    }
                    try
                    {
                        Emit("item_start", "INFO", $"开始下载: {job.ItemId}", job.ItemId, new() { ["base_dir"] = job.Settings.BaseDir, ["snapshot"] = Snapshot() });
                        var result = await DownloadOneAsync(job, jobCts.Token).ConfigureAwait(false);
                        jobCts.Token.ThrowIfCancellationRequested();
                        lock (_lock)
                        {
                            successIds.Add(job.ItemId); _runningItemIds.Remove(job.ItemId);
                            SetTaskStatusUnlocked(job.ItemId, "success", result.Message, result.BaseDir);
                            _dirty.Remove(job.ItemId);
                            Emit("item_success", "SUCCESS", result.Message, job.ItemId, new() { ["output_path"] = result.OutputPath, ["output_format"] = result.OutputFormat, ["snapshot"] = SnapshotUnlocked() });
                        }
                    }
                    catch (OperationCanceledException) when (jobCts.IsCancellationRequested)
                    {
                        lock (_lock)
                        {
                            stopped |= cancellationToken.IsCancellationRequested;
                            _runningItemIds.Remove(job.ItemId); _dirty.Remove(job.ItemId);
                            SetTaskStatusUnlocked(job.ItemId, "cancelled", "已中断", job.Settings.BaseDir);
                            Emit("item_cancelled", "WARNING", $"下载 {job.ItemId} 已中断", job.ItemId, new() { ["snapshot"] = SnapshotUnlocked() });
                        }
                        // A single-item cancellation continues with the next queued item.
                    }
                    catch (Exception ex)
                    {
                        lock (_lock)
                        {
                            failedIds.Add(job.ItemId); _runningItemIds.Remove(job.ItemId); _dirty.Remove(job.ItemId);
                            SetTaskStatusUnlocked(job.ItemId, "failed", StorageAccess.Describe(ex), job.Settings.BaseDir);
                            Emit("item_failed", "ERROR", $"下载 {job.ItemId} 失败: {StorageAccess.Describe(ex)}", job.ItemId, new() { ["snapshot"] = SnapshotUnlocked() });
                        }
                    }
                    finally { lock (_lock) _jobTokens.Remove(job.ItemId); jobCts.Dispose(); }
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                // Commit business state BEFORE the final event; Task.IsCompleted is not a business state.
                if (_runId == runId)
                {
                    stopped |= cancellationToken.IsCancellationRequested;
                    var retainedIds = _tasks.Select(task => task.ItemId).ToHashSet();
                    _lastFailedIds = failedIds.Where(retainedIds.Contains).ToList();
                    _lastSuccessIds = successIds.Where(retainedIds.Contains).ToList();
                    _lastStopped = stopped;
                    _runningItemIds.Clear(); _dirty.Clear(); _running = false;
                    var message = stopped ? "下载任务已停止" : failedIds.Count > 0 ? $"下载任务结束，失败 {failedIds.Count} 个ID" : "所有ID下载完成";
                    Emit("finished", stopped || failedIds.Count > 0 ? "WARNING" : "SUCCESS", message, data: new()
                    { ["failed_ids"] = failedIds, ["success_ids"] = successIds, ["stopped"] = stopped, ["snapshot"] = SnapshotUnlocked() });
                }
            }
        }
    }

    private async Task<DownloadResult> DownloadOneAsync(DownloadJob job, CancellationToken token)
    {
        var id = job.ItemId;
        var settings = job.Settings;
        var root = settings.BaseDir;
        StorageAccess.RequireWritableDirectory(root, "下载目录");
        var target = await ResolveDownloadTargetAsync(id, token).ConfigureAwait(false);
        var album = target.Album;
        var title = ArtifactTools.SafeFilename(target.Title, target.Id, settings.FilenameLang);
        var mode = settings.OutputFormat == "pdf" ? settings.PdfMode : settings.OutputFormat;
        DownloadResult Result(string path, string message) => new($"{id} {message}：{path}", root, path, settings.OutputFormat);

        if (mode != "images" && DownloadLibrary.ReadExport(root, id, mode, album) is { } existing)
            return Result(existing[0], $"已验证 {existing.Count} 个输出文件");

        var local = DownloadLibrary.FindImages(root, id, album, title, token);
        var stage = Path.Combine(root, ".jmdownload_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            string dir;
            Dictionary<string,List<string>> pages;
            if (local is { Complete: true })
            {
                dir = local.Dir;
                pages = local.Pages;
            }
            else
            {
                string? Archive(string kind)
                {
                    var known = DownloadLibrary.ReadExport(root, id, kind, album);
                    if (known != null) return known[0];
                    // A bare title in a shared folder cannot identify an album. Only
                    // import legacy, unindexed archives from the album's own ID folder.
                    if (!settings.ItemDirectory) return null;
                    var legacy = ArtifactTools.FindExistingArtifact(root, title, kind == "zip" ? ".zip" : ".pdf", id);
                    if (legacy != null) OutputPaths.CheckLink(legacy);
                    return legacy;
                }
                var archive = local != null && mode == "images" ? null : Archive("zip") ?? Archive("merged");
                var stagedImages = Path.Combine(stage, "pages");
                var imported = archive == null ? null : await ImportPagesAsync(archive, stagedImages, album, target, settings, token).ConfigureAwait(false);
                if (imported != null)
                {
                    dir = stagedImages; pages = imported;
                    DownloadLibrary.Mark(dir, id, pages);
                }
                else
                {
                    // Repair only a directory whose manifest matched this item. A
                    // fresh or unowned directory is never modified or adopted.
                    var repair = mode == "images" ? local?.Dir : null;
                    dir = await DownloadImagesAsync(id, album, repair == null ? stage : root,
                        repair == null ? "download" : Path.GetFileName(repair), target.PrefetchedPhotos, settings, token).ConfigureAwait(false);
                    pages = DownloadLibrary.ReadWritten(dir);
                }
                if (mode == "images" && (local == null || dir != local.Dir))
                {
                    token.ThrowIfCancellationRequested();
                    var published = DownloadLibrary.Publish(dir, root, title);
                    pages = pages.ToDictionary(p => p.Key, p => p.Value.Select(f => Path.Combine(published, Path.GetRelativePath(dir, f))).ToList());
                    dir = published;
                }
            }
            token.ThrowIfCancellationRequested();
            if (mode == "images")
            {
                _readerStore?.RegisterLocal(album, pages);
                return Result(dir, "图片下载完成");
            }

            var ordered = album.Chapters.OrderBy(c => c.Sort).SelectMany(c => pages[c.Id]).ToList();
            var exports = new List<(string Temp, string Name, string Ext)>();
            if (mode == "zip")
            {
                var temp = Path.Combine(stage, "out.zip");
                ArtifactTools.MakeZip(dir, temp, ordered);
                exports.Add((temp, title, ".zip"));
            }
            else if (mode == "merged" || (mode == "chapters" && album.Chapters.Count == 1))
            {
                var temp = Path.Combine(stage, "out.pdf");
                ArtifactTools.MakePdfFromImages(ordered, temp);
                exports.Add((temp, title, ".pdf"));
            }
            else if (mode == "chapters")
            {
                foreach (var chapter in album.Chapters.OrderBy(c => c.Sort))
                {
                    token.ThrowIfCancellationRequested();
                    var temp = Path.Combine(stage, $"{exports.Count}.pdf");
                    ArtifactTools.MakePdfFromImages(pages[chapter.Id], temp);
                    exports.Add((temp, title + " - " + ChapterName(chapter, settings), ".pdf"));
                }
            }
            else throw new ArgumentException("不支持的格式: " + mode);

            token.ThrowIfCancellationRequested();
            var outputs = exports.Select(e => DownloadLibrary.Publish(e.Temp, root, e.Name, e.Ext)).ToList();
            DownloadLibrary.RecordExport(root, id, mode, album, outputs);
            return Result(outputs[0], $"已导出 {outputs.Count} 个文件");
        }
        finally { ArtifactTools.DeleteDirectoryIfChild(root, stage); }
    }

    private static string ChapterName(ChapterDto c, DownloadSettings settings) =>
        ArtifactTools.SafeFilename($"{c.Sort:D3} {c.Title}", c.Id, settings.FilenameLang);

    // Only map an archive when every chapter's metadata agrees with the page count.
    // ZIP chapter directories must match the chapter; merged PDFs use ordered pages.
    private async Task<Dictionary<string,List<string>>?> ImportPagesAsync(string archive, string staged, AlbumDetailDto album,
        DownloadTarget target, DownloadSettings settings, CancellationToken token)
    {
        bool zip = Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase);
        var extracted = Path.Combine(Path.GetDirectoryName(staged)!, "extracted");
        try
        {
            if (zip) ArtifactTools.ExtractZipToImages(archive, extracted);
            else ArtifactTools.ExtractPdfImages(archive, extracted);
        }
        catch (InvalidDataException) { return null; }
        catch (InvalidOperationException) { return null; }
        var all = ArtifactTools.EnumerateImages(extracted);
        var pages = new Dictionary<string,List<string>>();
        int offset = 0;
        foreach (var chapter in album.Chapters.OrderBy(c => c.Sort))
        {
            token.ThrowIfCancellationRequested();
            var photo = target.PrefetchedPhotos.GetValueOrDefault(chapter.Id) ??
                await _client.GetPhotoDetailAsync(chapter.Id, album, true, token).ConfigureAwait(false);
            int count = photo.Images.Count;
            var group = zip && album.Chapters.Count > 1
                ? ArtifactTools.EnumerateDirectImages(Path.Combine(extracted, ChapterName(chapter, settings)))
                : all.Skip(offset).Take(count).ToList();
            if (count <= 0 || group.Count != count || group.Any(f => !JmImageDecoder.IsUsableImage(f))) return null;
            pages.Add(chapter.Id, group);
            offset += count;
        }
        if (offset != all.Count) return null;
        // Rebuild the canonical layout from the verified map. In particular a
        // merged PDF extracts flat, but a later ZIP must retain chapter boundaries.
        foreach (var chapter in album.Chapters)
        {
            var dir = album.Chapters.Count == 1 ? staged : Path.Combine(staged, ChapterName(chapter, settings));
            Directory.CreateDirectory(dir);
            var group = pages[chapter.Id];
            for (int i = 0; i < group.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var dest = Path.Combine(dir, $"{i + 1:D5}" + Path.GetExtension(group[i]).ToLowerInvariant());
                File.Move(group[i], dest);
                group[i] = dest;
            }
        }
        return pages;
    }

    private async Task<string> DownloadImagesAsync(
        string itemId, AlbumDetailDto album, string outputRoot, string title,
        IReadOnlyDictionary<string, PhotoDetailDto> prefetchedPhotos, DownloadSettings settings, CancellationToken cancellationToken)
    {
        var albumDir = OutputPaths.Child(outputRoot, title);
        Directory.CreateDirectory(albumDir);
        var channel = Channel.CreateBounded<(PhotoDetailDto Photo, int Index, string Dir, string Title)>(new BoundedChannelOptions(Math.Clamp(settings.ImageThreads * 2, 2, 40)) { FullMode = BoundedChannelFullMode.Wait });
        using var pipeline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = pipeline.Token;
        var localPages = new Dictionary<string, List<string>>();
        int done = 0, total = 0;
        SetProgress(itemId, 0, 0, album.Title, "边解析章节边下载", "album_start");
        Exception? failure = null;
        void RecordFailure(Exception error)
        {
            if (error is not OperationCanceledException || !pipeline.IsCancellationRequested)
                Interlocked.CompareExchange(ref failure, error, null);
            pipeline.Cancel();
        }
        var workers = Enumerable.Range(0, Math.Clamp(settings.ImageThreads, 1, 20)).Select(_ => Consume()).ToArray();
        try
        {
            await Parallel.ForEachAsync(album.Chapters.OrderBy(c => c.Sort), new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(settings.PhotoThreads, 1, 5), CancellationToken = token }, async (chapter, ct) =>
            {
                if (!prefetchedPhotos.TryGetValue(chapter.Id, out var photo)) photo = await _client.GetPhotoDetailAsync(chapter.Id, album, true, ct).ConfigureAwait(false);
                if (photo.Images.Count == 0) throw new IOException("章节图片列表为空: " + chapter.Title);
                Interlocked.Add(ref total, photo.Images.Count);
                var dir = album.Chapters.Count > 1 ? OutputPaths.Child(albumDir, ChapterName(chapter, settings)) : albumDir;
                Directory.CreateDirectory(dir);
                lock (localPages) localPages[chapter.Id] = Enumerable.Range(0, photo.Images.Count).Select(i => Path.Combine(dir, (i + 1).ToString("D5") + ImageRepository.OutputSuffix(photo, i, settings.ImageSuffix))).ToList();
                SetProgress(itemId, Volatile.Read(ref done), Volatile.Read(ref total), chapter.Title, $"已解析章节，开始取图: {chapter.Title}", "photo_start");
                for (int i = 0; i < photo.Images.Count; i++) await channel.Writer.WriteAsync((photo, i, dir, chapter.Title), ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) { RecordFailure(ex); }
        finally { channel.Writer.TryComplete(failure); }
        if (failure is null) SetProgress(itemId, Volatile.Read(ref done), Volatile.Read(ref total), album.Title, "全部章节已解析，继续下载剩余图片", "metadata_ready");
        try { await Task.WhenAll(workers).ConfigureAwait(false); }
        catch (Exception ex) { RecordFailure(ex); if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw(); throw; }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        cancellationToken.ThrowIfCancellationRequested();
        if (done == 0 || done != total) throw new IOException("图片下载不完整");
        DownloadLibrary.Mark(albumDir, itemId, localPages);
        SetProgress(itemId, done, total, album.Title, $"图片下载完成 {done}/{total}", "album_done");
        return albumDir;

        async Task Consume()
        {
            try
            {
                await foreach (var entry in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    await DownloadImageWithFallbackAsync(entry.Photo, entry.Index, entry.Dir, settings, token).ConfigureAwait(false);
                    var progress = Interlocked.Increment(ref done);
                    SetProgress(itemId, progress, Volatile.Read(ref total), entry.Title, $"图片下载进度 {progress}/{Volatile.Read(ref total)}", "image_done");
                }
            }
            catch (Exception ex) { RecordFailure(ex); throw; }
        }
    }
    private async Task DownloadImageWithFallbackAsync(PhotoDetailDto photo, int index, string dir, DownloadSettings settings, CancellationToken token)
    {
        var destination = OutputPaths.Child(dir, (index + 1).ToString("D5") + ImageRepository.OutputSuffix(photo, index, settings.ImageSuffix));
        if (File.Exists(destination) && JmImageDecoder.IsUsableImage(destination)) return;
        var cached = await _images.GetFileAsync(photo, index, settings.ImageSuffix, 2, token).ConfigureAwait(false);
        await _images.CopyToAsync(cached, destination, token).ConfigureAwait(false);
    }
    private void SetProgress(string itemId, int progress, int total, string detail, string message, string stage)
    {
        lock (_lock)
        {
            var task = _tasks.Find(t => t.ItemId == itemId);
            if (task is null || task.Status is not ("running" or "stopping")) return;
            task.Progress = Math.Max(task.Progress, Math.Max(0, progress));
            task.Total = Math.Max(task.Total, Math.Max(0, total)); task.Detail = detail; task.Message = message;
            if (stage == "album_start") task.TotalKnown = false;
            if (stage is "metadata_ready" or "album_done") task.TotalKnown = true;
            _dirty.Add(itemId);
            if (stage != "image_done") FlushProgress();
        }
    }
    private void FlushProgress()
    {
        lock (_lock)
        {
            if (_dirty.Count == 0) return;
            var changed = _tasks.Where(t => _dirty.Contains(t.ItemId)).Select(CloneTask).ToList();
            _dirty.Clear();
            Emit("tasks_delta", "INFO", "下载进度已更新", data: new() { ["changed_tasks"] = changed, ["running"] = _running, ["stopping"] = _running && _downloadCts?.IsCancellationRequested == true });
        }
    }
    private static DownloadTaskState CloneTask(DownloadTaskState t) => new() { ItemId = t.ItemId, Status = t.Status, BaseDir = t.BaseDir, Message = t.Message, Progress = t.Progress, Total = t.Total, TotalKnown = t.TotalKnown, Detail = t.Detail };
    public async Task StopAsync() { RequestStop(); var task = _downloadTask; if (task is not null) try { await task.ConfigureAwait(false); } catch { } }
    public void Dispose() { _progressTimer.Dispose(); _downloadCts?.Cancel(); if (_ownsImages) _images.Dispose(); }

    private void SetTaskStatusUnlocked(string itemId, string status, string message, string? baseDir)
    {
        var task = _tasks.FirstOrDefault(task => task.ItemId == itemId);
        if (task is null)
        {
            return;
        }

        task.Status = status;
        if (status == "running") task.TotalKnown = false;
        if (status == "success") task.TotalKnown = true;
        task.Message = message;
        if (baseDir is not null)
        {
            task.BaseDir = baseDir;
        }
    }

    private DownloadSnapshot SnapshotUnlocked() => new()
    {
        RunId = _runId,
        Running = _running,
        Stopping = _running && _downloadCts?.IsCancellationRequested == true,
        CurrentItemId = _runningItemIds.FirstOrDefault(),
        LastFailedIds = [.. _lastFailedIds],
        LastSuccessIds = [.. _lastSuccessIds],
        LastStopped = _lastStopped,
        Tasks = _tasks
            .Select(task => new DownloadTaskState
            {
                ItemId = task.ItemId,
                Status = task.Status,
                BaseDir = task.BaseDir,
                Message = task.Message,
                Progress = task.Progress,
                Total = task.Total,
                Detail = task.Detail,
                TotalKnown = task.TotalKnown,
            })
            .ToList(),
    };

    private void Emit(
        string type,
        string level,
        string message,
        string? itemId = null,
        Dictionary<string, object?>? data = null)
    {
        lock (_lock)
        {
            data ??= [];
            if (data.ContainsKey("snapshot")) data["snapshot"] = SnapshotUnlocked();
            data["run_id"] = _runId; data["sequence"] = ++_sequence;
            EventSink(new DownloadEventDto { Type = type, Level = level, Message = message, ItemId = itemId, Data = data });
        }
    }

    private sealed record DownloadResult(string Message, string BaseDir, string OutputPath, string OutputFormat);

    private sealed record DownloadTarget(
        string Id,
        string Title,
        AlbumDetailDto Album,
        IReadOnlyDictionary<string, PhotoDetailDto> PrefetchedPhotos);

    private async Task<DownloadTarget> ResolveDownloadTargetAsync(string itemId, CancellationToken cancellationToken)
    {
        if (itemId.StartsWith("p", StringComparison.OrdinalIgnoreCase) && itemId.Length > 1)
        {
            var photoId = itemId[1..];
            var photo = await _client.GetPhotoDetailAsync(photoId, album: null, fetchScramble: true, cancellationToken)
                .ConfigureAwait(false);
            var chapter = new ChapterDto
            {
                Id = photo.Id,
                Title = photo.Title,
                Sort = 1,
            };
            var album = new AlbumDetailDto
            {
                Id = photo.Id,
                Title = photo.Title,
                PageCount = photo.Images.Count,
                Chapters = [chapter],
            };

            return new DownloadTarget(
                itemId,
                photo.Title,
                album,
                new Dictionary<string, PhotoDetailDto> { [photo.Id] = photo });
        }

        var albumDetail = await _client.GetAlbumDetailAsync(itemId, cancellationToken).ConfigureAwait(false);
        return new DownloadTarget(albumDetail.Id, albumDetail.Title, albumDetail, new Dictionary<string, PhotoDetailDto>());
    }
}
