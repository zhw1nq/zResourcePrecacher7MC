namespace zResourcePrecacher7MC.Reporting;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;

public sealed class PrecacheReporter : IPrecacheReporter
{
    private readonly ISwiftlyCore core;
    private readonly ILogger<PrecacheReporter> logger;

    public PrecacheReporter(ISwiftlyCore core, ILogger<PrecacheReporter> logger)
    {
        this.core = core;
        this.logger = logger;
    }

    public string FormatReportHtml(PrecacheReport report)
    {
        var sb = new StringBuilder(report.Items.Count * 160 + 2048);

        sb.Append("""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8">
            <title>Precache Report</title>
            <style>
            body{background:#1e1e1e;color:#d4d4d4;font:13px Consolas,monospace;padding:16px;margin:0}
            .meta{background:#252526;border:1px solid #3c3c3c;border-radius:6px;padding:12px 16px;margin-bottom:14px}
            .meta h1{margin:0 0 8px 0;font-size:16px;color:#4fc1ff}
            .meta-grid{display:flex;flex-wrap:wrap;gap:8px 20px}
            .meta-item span{color:#9cdcfe}
            .filters{margin:12px 0;display:flex;gap:8px;flex-wrap:wrap;align-items:center}
            .btn{background:#2d2d30;color:#d4d4d4;border:1px solid #3c3c3c;border-radius:4px;padding:4px 10px;cursor:pointer;font:12px Consolas,monospace}
            .btn:hover{background:#3e3e42}
            .btn.active{border-color:#4fc1ff;color:#4fc1ff}
            .exts{margin-top:8px;color:#808080;font-size:12px}
            .exts span{display:inline-block;background:#2d2d30;border:1px solid #3c3c3c;border-radius:3px;padding:1px 6px;margin:2px 4px 2px 0;color:#d4d4d4}
            details{margin-left:18px}
            summary{cursor:pointer;padding:1px 0}
            .v{color:#4fc1ff;font-weight:bold;margin-top:6px}
            .f{margin-left:36px;padding:1px 0;white-space:nowrap}
            .s{color:#808080;margin-left:8px}
            .r{color:#808080;margin-left:8px;font-style:italic}
            .badge{display:inline-block;font-size:11px;font-weight:bold;padding:0 5px;border-radius:3px;margin-right:6px;min-width:34px;text-align:center}
            .pass{background:#1b4332;color:#4ec9b0;border:1px solid #2ecc71}
            .warn{background:#4a3f15;color:#dcdcaa;border:1px solid #f1c40f}
            .fail{background:#4b1d1d;color:#f44747;border:1px solid #e74c3c}
            .c-pass{color:#4ec9b0}
            .c-warn{color:#dcdcaa}
            .c-fail{color:#f44747}
            .hidden{display:none}
            </style>
            </head>
            <body>
            """);

        int passed = report.PassedCount;
        int warned = report.WarningCount;
        int failed = report.FailedCount;
        int total = report.TotalCount;

        sb.Append("<div class=\"meta\">");
        sb.Append("<h1>zResourcePrecacher7MC - Precache Tree Report</h1>");
        sb.Append("<div class=\"meta-grid\">");
        sb.Append($"<div class=\"meta-item\"><span>Map:</span> {WebUtility.HtmlEncode(report.MapName)}</div>");
        sb.Append($"<div class=\"meta-item\"><span>Server:</span> {WebUtility.HtmlEncode(report.ServerHostname)}</div>");
        sb.Append($"<div class=\"meta-item\"><span>Time:</span> {report.Timestamp:yyyy-MM-dd HH:mm:ss} UTC</div>");
        sb.Append($"<div class=\"meta-item\"><span>Elapsed:</span> {report.ElapsedMilliseconds} ms</div>");
        sb.Append($"<div class=\"meta-item\"><span>Packages:</span> {report.VpkPackages.Count}</div>");
        sb.Append($"<div class=\"meta-item\"><span>Total:</span> {total}</div>");
        sb.Append($"<div class=\"meta-item\"><span class=\"c-pass\">PASS: {passed}</span></div>");
        sb.Append($"<div class=\"meta-item\"><span class=\"c-warn\">WARN: {warned}</span></div>");
        sb.Append($"<div class=\"meta-item\"><span class=\"c-fail\">FAIL: {failed}</span></div>");
        sb.Append("</div>");

        var extGroups = report.Items
            .Where(x => !string.IsNullOrWhiteSpace(x.Extension))
            .GroupBy(x => x.Extension.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (extGroups.Count > 0)
        {
            sb.Append("<div class=\"exts\">Extensions: ");
            foreach (var g in extGroups)
            {
                sb.Append($"<span>.{WebUtility.HtmlEncode(g.Key)} ({g.Count()})</span>");
            }
            sb.Append("</div>");
        }

        sb.Append("</div>");

        sb.Append("<div class=\"filters\">");
        sb.Append($"<button class=\"btn active\" onclick=\"flt('all',this)\">All ({total})</button>");
        sb.Append($"<button class=\"btn\" onclick=\"flt('pass',this)\">PASS ({passed})</button>");
        sb.Append($"<button class=\"btn\" onclick=\"flt('warn',this)\">WARN ({warned})</button>");
        sb.Append($"<button class=\"btn\" onclick=\"flt('fail',this)\">FAIL ({failed})</button>");
        sb.Append("</div>");

        var packageGroups = report.Items
            .GroupBy(x => x.PackageName, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => string.Equals(g.Key, "Config", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in packageGroups)
        {
            var tree = new TreeNode(string.Empty);
            int gPass = 0;
            int gWarn = 0;
            int gFail = 0;
            int gCount = 0;

            foreach (var item in group)
            {
                switch (item.Status)
                {
                    case PrecacheItemStatus.Pass: gPass++; break;
                    case PrecacheItemStatus.Warn: gWarn++; break;
                    case PrecacheItemStatus.Fail: gFail++; break;
                }

                string[] parts = item.Path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0)
                {
                    continue;
                }

                var cur = tree;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    if (!cur.Dirs.TryGetValue(parts[i], out var next))
                    {
                        cur.Dirs[parts[i]] = next = new TreeNode(parts[i]);
                    }
                    cur = next;
                }

                cur.Files.Add((parts[^1], item));
                gCount++;
            }

            string summaryStats = $"<span class=\"c-pass\">{gPass} pass</span>";
            if (gWarn > 0)
            {
                summaryStats += $", <span class=\"c-warn\">{gWarn} warn</span>";
            }
            if (gFail > 0)
            {
                summaryStats += $", <span class=\"c-fail\">{gFail} fail</span>";
            }

            sb.Append($"<details open><summary class=\"v\">{WebUtility.HtmlEncode(group.Key)} ({gCount} files — {summaryStats})</summary>");
            RenderNode(tree, sb);
            sb.Append("</details>");
        }

        sb.Append("""
            <script>
            function flt(st,btn){
              document.querySelectorAll('.btn').forEach(b=>b.classList.remove('active'));
              btn.classList.add('active');
              document.querySelectorAll('.f').forEach(el=>{
                el.classList.toggle('hidden', st!=='all' && el.dataset.status!==st);
              });
            }
            </script>
            </body>
            </html>
            """);

        return sb.ToString();
    }

    public string? SaveReport(PrecacheReport report, string relativeDirectory)
    {
        try
        {
            string baseDir = string.IsNullOrWhiteSpace(this.core.PluginPath)
                ? AppContext.BaseDirectory
                : this.core.PluginPath;

            string targetDir = Path.Combine(baseDir, relativeDirectory);
            if (!Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            string safeMapName = string.Join("_", report.MapName.Split(Path.GetInvalidFileNameChars()));
            string fileName = $"precache_{safeMapName}_{report.Timestamp:yyyyMMdd_HHmmss}.html";
            string fullPath = Path.Combine(targetDir, fileName);

            string content = this.FormatReportHtml(report);
            File.WriteAllText(fullPath, content, new UTF8Encoding(false));

            return fullPath;
        }
        catch (Exception ex)
        {
            this.logger.LogError(ex, "Failed to save local precache report: {Message}", ex.Message);
            return null;
        }
    }

    private static void RenderNode(TreeNode node, StringBuilder sb)
    {
        foreach (var dir in node.Dirs.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append($"<details><summary>📁 {WebUtility.HtmlEncode(dir.Name)}</summary>");
            RenderNode(dir, sb);
            sb.Append("</details>");
        }

        foreach (var (name, item) in node.Files.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            (string statusClass, string statusLabel) = item.Status switch
            {
                PrecacheItemStatus.Pass => ("pass", "PASS"),
                PrecacheItemStatus.Warn => ("warn", "WARN"),
                _ => ("fail", "FAIL")
            };

            string sizeHtml = item.SizeBytes > 0
                ? $"<span class=\"s\">{item.SizeBytes:N0} B</span>"
                : string.Empty;

            string reasonHtml = !string.IsNullOrEmpty(item.Reason)
                ? $"<span class=\"r\">({WebUtility.HtmlEncode(item.Reason)})</span>"
                : string.Empty;

            sb.Append($"<div class=\"f\" data-status=\"{statusClass}\"><span class=\"badge {statusClass}\">{statusLabel}</span>📄 {WebUtility.HtmlEncode(name)}{sizeHtml}{reasonHtml}</div>");
        }
    }

    private sealed class TreeNode
    {
        public string Name { get; }
        public Dictionary<string, TreeNode> Dirs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Name, PrecacheReportItem Item)> Files { get; } = new();

        public TreeNode(string name)
        {
            this.Name = name;
        }
    }
}
