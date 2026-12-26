using System.Collections.Concurrent;
using Microsoft.Web.WebView2.Core;
using SciRescue.Engine;
using SciRescue.Engine.IO;
using SciRescue.Engine.Recovery;

namespace SciRescue.App;

/// <summary>Answers the page's requests: its own files, thumbnails, and the content of found files as if they were on a web server.</summary>
sealed class Media(CoreWebView2Environment environment, Bridge bridge)
{
    const int LargestPart = 2 << 20;

    const string Policy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; font-src 'self'; img-src 'self' data: blob:; media-src 'self'; connect-src 'self'";

    static readonly Dictionary<string, string> Types = new()
    {
        ["html"] = "text/html; charset=utf-8", ["js"] = "text/javascript; charset=utf-8", ["css"] = "text/css; charset=utf-8", ["svg"] = "image/svg+xml", ["woff2"] = "font/woff2",
        ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["png"] = "image/png", ["gif"] = "image/gif", ["webp"] = "image/webp", ["bmp"] = "image/bmp", ["avif"] = "image/avif", ["ico"] = "image/x-icon",
        ["mp4"] = "video/mp4", ["m4v"] = "video/mp4", ["mov"] = "video/mp4", ["3gp"] = "video/3gpp", ["webm"] = "video/webm", ["mkv"] = "video/x-matroska",
        ["mp3"] = "audio/mpeg", ["m4a"] = "audio/mp4", ["wav"] = "audio/wav", ["flac"] = "audio/flac", ["ogg"] = "audio/ogg", ["opus"] = "audio/ogg", ["aac"] = "audio/aac"
    };

    readonly SemaphoreSlim _slots = new(3);
    readonly ConcurrentDictionary<(Source, int, int), byte[]?> _thumbs = [];

    public async void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs a)
    {
        var path = new Uri(a.Request.Uri).AbsolutePath.Trim('/');
        if (!path.StartsWith("thumb/") && !path.StartsWith("file/")) { a.Response = Page(path); return; }
        var range = a.Request.Headers.Contains("Range") ? a.Request.Headers.GetHeader("Range") : null;
        var part = path.Split('/');
        var wait = a.GetDeferral();
        try
        {
            if (part.Length < 2 || !int.TryParse(part[1], out var id) || bridge.Find(id) is not { } f || bridge.Reader is not { } source) { a.Response = Empty(404); return; }
            if (part[0] == "thumb")
            {
                var size = part.Length > 2 && int.TryParse(part[2], out var s) ? Math.Clamp(s, 64, 1600) : 256;
                var image = await Thumb(source, f, size);
                a.Response = image is null ? Empty(404) : Answer(200, image, "image/jpeg", "Cache-Control: max-age=600");
            }
            else a.Response = await Part(source, f, range);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { a.Response = Empty(503); }
        finally { wait.Complete(); }
    }

    CoreWebView2WebResourceResponse Page(string path)
    {
        if (path.Length == 0) path = "index.html";
        using var file = typeof(Media).Assembly.GetManifestResourceStream("ui/" + path.Replace('/', '\\'));
        if (file is null) return Empty(404);
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return Answer(200, data, Types.GetValueOrDefault(path[(path.LastIndexOf('.') + 1)..], "application/octet-stream"), "Content-Security-Policy: " + Policy);
    }

    CoreWebView2WebResourceResponse Empty(int code) => environment.CreateWebResourceResponse(null, code, "None", "");

    CoreWebView2WebResourceResponse Answer(int code, byte[] data, string type, params string[] headers) =>
        environment.CreateWebResourceResponse(new MemoryStream(data), code, code == 206 ? "Partial Content" : "OK",
            string.Join("\r\n", [$"Content-Type: {type}", "X-Content-Type-Options: nosniff", $"Content-Length: {data.Length}", .. headers]));

    async Task<CoreWebView2WebResourceResponse> Part(Source source, FoundFile f, string? range)
    {
        var type = Types.GetValueOrDefault(f.Ext, "application/octet-stream");
        if (type.StartsWith("text/")) type = "text/plain";
        long from = 0, to = f.Size - 1;
        if (range?.StartsWith("bytes=") == true)
        {
            var ends = range[6..].Split(',')[0].Split('-');
            if (ends[0].Length == 0 && long.TryParse(ends[1], out var tail)) from = Math.Max(0, f.Size - tail);
            else if (long.TryParse(ends[0], out from) && ends.Length > 1 && long.TryParse(ends[1], out var stop)) to = Math.Min(stop, f.Size - 1);
            if (from > to || from < 0) return Empty(416);
            to = Math.Min(to, from + LargestPart - 1);
        }
        else if (f.Size > 96 << 20) return Empty(413);
        var data = await Task.Run(() =>
        {
            var d = new byte[to - from + 1];
            Content.Read(source, f, from, d, ReadOptions.DontWait);
            return d;
        });
        return range is null ? Answer(200, data, type, "Accept-Ranges: bytes") : Answer(206, data, type, "Accept-Ranges: bytes", $"Content-Range: bytes {from}-{to}/{f.Size}");
    }

    async Task<byte[]?> Thumb(Source source, FoundFile f, int size)
    {
        var key = (source, f.Id, size);
        if (_thumbs.TryGetValue(key, out var ready)) return ready;
        await _slots.WaitAsync();
        try
        {
            var image = await Task.Run(() => Thumbnails.Make(new ContentStream(source, f), f.Ext, size));
            if (_thumbs.Count > 3000) _thumbs.Clear();
            if (image is not null || !bridge.Busy) _thumbs[key] = image;
            return image;
        }
        finally { _slots.Release(); }
    }
}
