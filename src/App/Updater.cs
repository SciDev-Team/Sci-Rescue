using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace SciRescue.App;

sealed record Release(string Version, bool Newer, string Notes, string? Url, long Size, string? Sha256);

/// <summary>Reads the latest GitHub release, and swaps this exe for the new one when the user asks for it.</summary>
static class Updater
{
    public const string Repository = "https://github.com/SciDev-Team/Sci-Rescue";
    const string Latest = "https://api.github.com/repos/SciDev-Team/Sci-Rescue/releases/latest";
    const string AssetName = "SciRescue.exe";

    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static Version Current => typeof(Updater).Assembly.GetName().Version!;

    static HttpRequestMessage Get(string url, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("SciRescue", Current.ToString(3)));
        request.Headers.Accept.ParseAdd(accept);
        return request;
    }

    public static async Task<Release> Check()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await Http.SendAsync(Get(Latest, "application/vnd.github+json"), limit.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new Refusal("norelease");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new Refusal("ratelimit");
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
            return Read(document.RootElement);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { throw new Refusal("offline"); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new Refusal("failed"); }
    }

    static Release Read(JsonElement release)
    {
        var tag = release.GetProperty("tag_name").GetString()!.TrimStart('v');
        var newer = Version.TryParse(tag, out var version) && version > new Version(Current.ToString(3));
        var notes = release.GetProperty("body").GetString() ?? "";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            var url = asset.GetProperty("browser_download_url").GetString()!;
            if (asset.GetProperty("name").GetString() != AssetName || !url.StartsWith(Repository + "/releases/download/", StringComparison.Ordinal)) continue;
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            return new Release(tag, newer, notes, url, asset.GetProperty("size").GetInt64(), digest?.StartsWith("sha256:") == true ? digest[7..].ToLowerInvariant() : null);
        }
        return new Release(tag, newer, notes, null, 0, null);
    }

    public static async Task Install(Release release, Action<double> progress)
    {
        if (release is not { Newer: true, Url: { } url, Sha256: { } expected }) throw new Refusal("nofile");
        var exe = Environment.ProcessPath!;
        string fresh = exe + ".new", old = exe + ".old";
        try
        {
            await Download(url, fresh, release.Size, expected, progress);
            File.Move(exe, old, true);
            try { File.Move(fresh, exe); }
            catch (IOException) { File.Move(old, exe); throw; }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { File.Delete(fresh); throw new Refusal("download"); }
        catch (UnauthorizedAccessException) { throw new Refusal("readonly"); }
        catch (Exception e) when (e is IOException or Refusal) { File.Delete(fresh); throw; }
        Process.Start(new ProcessStartInfo(exe, ["--after", Environment.ProcessId.ToString()]) { UseShellExecute = false });
    }

    static async Task Download(string url, string path, long size, string expected, Action<double> progress)
    {
        using var stalled = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await Http.SendAsync(Get(url, "application/octet-stream"), HttpCompletionOption.ResponseHeadersRead, stalled.Token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(stalled.Token);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[1 << 17];
            for (int n; (n = await input.ReadAsync(buffer, stalled.Token)) > 0;)
            {
                stalled.CancelAfter(TimeSpan.FromSeconds(30));
                await output.WriteAsync(buffer.AsMemory(0, n), stalled.Token);
                sha.AppendData(buffer, 0, n);
                done += n;
                progress((double)done / size);
            }
        }
        if (done != size || Convert.ToHexStringLower(sha.GetHashAndReset()) != expected) throw new Refusal("corrupt");
    }

    /// <summary>The new exe starts while the old one is still closing, and both use the same data folder.</summary>
    public static void FinishInstall(string[] args)
    {
        if (args is ["--after", var id] && int.TryParse(id, out var pid))
            try { using var before = Process.GetProcessById(pid); before.WaitForExit(15000); }
            catch (ArgumentException) { }
        try { File.Delete(Environment.ProcessPath + ".old"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
