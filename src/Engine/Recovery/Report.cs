using System.Globalization;
using System.Net;
using System.Text;

namespace SciRescue.Engine.Recovery;

public static class Report
{
    public static string Write(Recoverer job, string source)
    {
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture);
        var path = Path.Combine(job.Destination, $"Sci Rescue report {stamp}.html");
        List<Saved> log;
        lock (job.Log) log = [.. job.Log];
        File.WriteAllText(path, Html(log, source, stamp), new UTF8Encoding(false));
        File.WriteAllText(Path.ChangeExtension(path, ".csv"), Csv(log), new UTF8Encoding(true));
        return path;
    }

    static string Csv(List<Saved> log)
    {
        var b = new StringBuilder("Result,Path,Size,Missing bytes,Modified,SHA-256,Error\r\n");
        foreach (var s in log)
            b.AppendJoin(',', new[] { s.Outcome.ToString(), s.Path, s.File.Size.ToString(), s.MissingBytes.ToString(), s.File.Modified?.ToString("s") ?? "", s.Hash, s.Error ?? "" }.Select(Cell)).Append("\r\n");
        return b.ToString();
    }

    /// <summary>Recovered names are untrusted, and a spreadsheet would run one that starts like a formula.</summary>
    static string Cell(string v)
    {
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0])) v = "'" + v;
        return v.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
    }

    static string Html(List<Saved> log, string source, string stamp)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var b = new StringBuilder();
        b.Append($$"""
            <!doctype html><html lang="en"><meta charset="utf-8"><title>Sci Rescue report</title>
            <style>
            body{font:15px/1.5 "Segoe UI",sans-serif;margin:40px auto;max-width:1100px;padding:0 24px;color:#0b1826;background:#f4f8fb}
            h1{font-size:28px;margin:0 0 4px}dl{display:flex;flex-wrap:wrap;gap:8px 40px;margin:24px 0}dt{color:#4b6076}dd{margin:0;font-size:20px;font-weight:600}
            table{border-collapse:collapse;width:100%;font-size:13px}th,td{text-align:left;padding:7px 10px;border-bottom:1px solid #d3dfe9;vertical-align:top;overflow-wrap:anywhere}
            th{color:#4b6076;font-weight:600}.gap{color:#a34a00}.fail{color:#b3261e}code{font-size:11px;color:#4b6076}
            </style><h1>Sci Rescue report</h1><p>{{E(source)}}, {{E(stamp)}}</p>
            <dl><div><dt>Saved</dt><dd>{{log.Count(s => s.Outcome == Outcome.Saved)}}</dd></div><div><dt>Saved with gaps</dt><dd>{{log.Count(s => s.Outcome == Outcome.SavedWithGaps)}}</dd></div><div><dt>Failed</dt><dd>{{log.Count(s => s.Outcome == Outcome.Failed)}}</dd></div></dl>
            <table><tr><th>File</th><th>Size</th><th>Result</th><th>SHA-256</th></tr>
            """);
        foreach (var s in log.Take(20000))
        {
            var (css, text) = s.Outcome switch
            {
                Outcome.Saved => ("", "Saved"), Outcome.SavedWithGaps => ("gap", $"{s.MissingBytes:N0} bytes could not be read"), _ => ("fail", s.Error ?? "Failed")
            };
            b.Append($"<tr><td>{E(s.Path)}</td><td>{s.File.Size:N0}</td><td class=\"{css}\">{E(text)}</td><td><code>{s.Hash}</code></td></tr>\n");
        }
        if (log.Count > 20000) b.Append($"<tr><td colspan=4>{log.Count - 20000:N0} more rows are in the CSV file.</td></tr>");
        return b.Append("</table><p>SciDev, scidev.dev</p></html>").ToString();
    }
}
