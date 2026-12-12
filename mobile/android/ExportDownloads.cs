using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Widget;
using DesktopShell.NativeBackend;
using Uri = Android.Net.Uri;

namespace JmDownload.Mobile;

// A user-picked tree needs no all-files permission. Never expose Android/data to a file manager.
internal static class ExportDownloads
{
    public static async Task CopyAsync(Context context, string source, Uri tree)
    {
        void Notify(string text) => new Handler(Looper.MainLooper!).Post(() =>
            Toast.MakeText(context, text, ToastLength.Long)?.Show());
        try
        {
            Notify("正在导出，请保持应用运行…");
            var count = await Task.Run(() =>
            {
                var resolver = context.ContentResolver!;
                var parent = DocumentsContract.BuildDocumentUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree))!;
                var root = BackendHost.DefaultDownloadDirectory;
                if (source != root) OutputPaths.Child(root, Path.GetRelativePath(root, source));
                return CopyDirectory(resolver, source, parent);
            }).ConfigureAwait(false);
            Notify(count == 0 ? "没有可导出的文件" : $"已导出 {count} 个文件，应用内原件已保留");
        }
        catch (Exception error)
        {
            AppLog.Error("导出失败：" + error.Message);
            Notify("导出未完成，请检查可用空间和目标文件夹权限。应用内原件已保留。");
        }
    }

    private static int CopyDirectory(ContentResolver resolver, string source, Uri parent)
    {
        OutputPaths.CheckLink(source);
        var destination = DocumentsContract.CreateDocument(resolver, parent,
            DocumentsContract.Document.MimeTypeDir!, Path.GetFileName(source)) ?? throw new IOException("无法创建文件夹");
        var count = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(source))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith('.')) continue; // indexes and in-progress staging directories
            OutputPaths.CheckLink(path);
            if (Directory.Exists(path))
            {
                count += CopyDirectory(resolver, path, destination);
                continue;
            }
            var mime = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".webp" => "image/webp",
                ".gif" => "image/gif", ".bmp" => "image/bmp", ".pdf" => "application/pdf",
                ".zip" => "application/zip", _ => null
            };
            if (mime is null) continue;
            using var input = File.OpenRead(path);
            var document = DocumentsContract.CreateDocument(resolver, destination, mime, name)
                ?? throw new IOException("无法创建导出文件");
            try
            {
                using var output = resolver.OpenOutputStream(document) ?? throw new IOException("无法写入导出文件");
                input.CopyTo(output);
                count++;
            }
            catch
            {
                try { DocumentsContract.DeleteDocument(resolver, document); } catch { }
                throw;
            }
        }
        return count;
    }
}
