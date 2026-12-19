namespace zResourcePrecacher7MC.Discord;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using zResourcePrecacher7MC.Config;
using zResourcePrecacher7MC.Reporting;

public sealed class DiscordWebhookService : IDiscordWebhookService
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly IPrecacheReporter reporter;
    private readonly ILogger<DiscordWebhookService> logger;

    public DiscordWebhookService(IPrecacheReporter reporter, ILogger<DiscordWebhookService> logger)
    {
        this.reporter = reporter;
        this.logger = logger;
    }

    public async Task DispatchReportAsync(PrecacheReport report, DiscordConfig config, CancellationToken cancellationToken = default)
    {
        if (config.SaveLocalLogFile)
        {
            try
            {
                string? savedPath = this.reporter.SaveReport(report, config.LocalLogDirectory);
                if (savedPath != null)
                {
                    this.logger.LogInformation("Saved local precache report to '{Path}'", savedPath);
                }
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to save local precache report: {Message}", ex.Message);
            }
        }

        if (!config.Enabled || string.IsNullOrWhiteSpace(config.WebhookUrl))
        {
            return;
        }

        try
        {
            int color = ParseColorHex(config.EmbedColorHex, report.FailedCount > 0);
            var statusLabel = report.FailedCount == 0
                ? $"✅ `{report.PassedCount}` pass • ⚠️ `{report.WarningCount}` warn"
                : $"✅ `{report.PassedCount}` pass • ⚠️ `{report.WarningCount}` warn • ❌ `{report.FailedCount}` fail";

            var fields = new List<object>
            {
                new { name = "Map", value = $"`{report.MapName}`", @inline = true },
                new { name = "Packages", value = $"`{report.VpkPackages.Count}` VPK", @inline = true },
                new { name = "Total", value = $"`{report.TotalCount}` items", @inline = true },
                new { name = "Status", value = statusLabel, @inline = false }
            };

            var extSummary = report.Items
                .Where(x => !string.IsNullOrWhiteSpace(x.Extension))
                .GroupBy(x => x.Extension.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Take(15)
                .Select(g => $"`{g.Key}` ({g.Count()})")
                .ToList();

            if (extSummary.Count > 0)
            {
                fields.Add(new { name = "Extensions", value = string.Join(", ", extSummary), @inline = false });
            }

            if (report.VpkPackages.Count > 0)
            {
                var pkgLines = report.VpkPackages
                    .Take(15)
                    .Select(p => $"`{p.PackageName}`: {p.EntryCount} pass");
                string pkgValue = string.Join("\n", pkgLines);
                if (report.VpkPackages.Count > 15)
                {
                    pkgValue += $"\n… +{report.VpkPackages.Count - 15} more";
                }
                fields.Add(new { name = "VPK Packages", value = pkgValue, @inline = false });
            }

            var embed = new Dictionary<string, object?>
            {
                ["title"] = report.FailedCount == 0 ? "✅ Precache Ready" : "⚠️ Precache Completed with Errors",
                ["color"] = color,
                ["timestamp"] = report.Timestamp.ToString("o", CultureInfo.InvariantCulture),
                ["footer"] = new Dictionary<string, string>
                {
                    ["text"] = $"zResourcePrecacher7MC • {report.ElapsedMilliseconds}ms"
                },
                ["fields"] = fields
            };

            var payloadObject = new Dictionary<string, object?>
            {
                ["username"] = string.IsNullOrWhiteSpace(config.BotName) ? "zResourcePrecacher7MC" : config.BotName,
                ["embeds"] = new[] { embed }
            };

            if (!string.IsNullOrWhiteSpace(config.AvatarUrl))
            {
                payloadObject["avatar_url"] = config.AvatarUrl;
            }

            string payloadJson = JsonSerializer.Serialize(payloadObject);
            string safeMapName = string.Join("_", report.MapName.Split(Path.GetInvalidFileNameChars()));
            string fileName = $"precache_{safeMapName}_{report.Timestamp:yyyyMMdd_HHmmss}.html";
            string htmlContent = this.reporter.FormatReportHtml(report);

            using var request = new HttpRequestMessage(HttpMethod.Post, config.WebhookUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("zResourcePrecacher7MC", "1.0.0"));

            if (config.AttachLogFile)
            {
                var multipartContent = new MultipartFormDataContent();

                var jsonContent = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                multipartContent.Add(jsonContent, "payload_json");

                var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(htmlContent));
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "utf-8" };
                multipartContent.Add(fileContent, "files[0]", fileName);

                request.Content = multipartContent;
            }
            else
            {
                request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
            }

            HttpResponseMessage response = await HttpClient.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                this.logger.LogInformation("Successfully dispatched precache report to Discord webhook.");
            }
            else
            {
                string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                this.logger.LogWarning("Discord webhook responded with HTTP {Code}: {Body}", (int)response.StatusCode, responseBody);
            }
        }
        catch (Exception ex)
        {
            this.logger.LogError(ex, "Failed to send precache report to Discord webhook: {Message}", ex.Message);
        }
    }

    public async Task DispatchCdnSyncAsync(CdnSyncReport report, DiscordConfig config, CancellationToken cancellationToken = default)
    {
        if (!config.Enabled || string.IsNullOrWhiteSpace(config.WebhookUrl) || report.Changes.Count == 0)
        {
            return;
        }

        try
        {
            var hasFailure = false;
            var lines = new List<string>(report.Changes.Count);
            foreach (var c in report.Changes)
            {
                if (string.Equals(c.Status, "Failed", StringComparison.OrdinalIgnoreCase))
                {
                    hasFailure = true;
                    lines.Add($"❌ `{c.Name}` (`{c.OldRevision}` → `{c.NewRevision}`)");
                }
                else if (string.Equals(c.Status, "Removed", StringComparison.OrdinalIgnoreCase))
                {
                    lines.Add($"🗑️ `{c.Name}` (rev `{c.OldRevision}` removed)");
                }
                else
                {
                    lines.Add($"⬇️ `{c.Name}` (`{c.OldRevision}` → `{c.NewRevision}`)");
                }
            }

            var description = string.Join("\n", lines);
            if (description.Length > 1800)
            {
                description = description[..1800] + "\n…";
            }

            var embed = new Dictionary<string, object?>
            {
                ["title"] = hasFailure ? "⚠️ CDN VPK Sync (Partial)" : "📦 CDN VPK Synced",
                ["description"] = description,
                ["color"] = ParseColorHex(config.EmbedColorHex, hasFailure),
                ["timestamp"] = report.Timestamp.ToString("o", CultureInfo.InvariantCulture),
                ["footer"] = new Dictionary<string, string>
                {
                    ["text"] = $"zResourcePrecacher7MC • {report.Reason} • {report.TotalPackages} pkgs"
                }
            };

            var payloadObject = new Dictionary<string, object?>
            {
                ["username"] = string.IsNullOrWhiteSpace(config.BotName) ? "zResourcePrecacher7MC" : config.BotName,
                ["embeds"] = new[] { embed }
            };

            if (!string.IsNullOrWhiteSpace(config.AvatarUrl))
            {
                payloadObject["avatar_url"] = config.AvatarUrl;
            }

            var payloadJson = JsonSerializer.Serialize(payloadObject);
            using var request = new HttpRequestMessage(HttpMethod.Post, config.WebhookUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("zResourcePrecacher7MC", "1.0.0"));
            request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

            var response = await HttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                this.logger.LogWarning("Discord CDN sync webhook responded with HTTP {Code}: {Body}", (int)response.StatusCode, body);
            }
        }
        catch (Exception ex)
        {
            this.logger.LogError(ex, "Failed to send CDN sync report to Discord webhook: {Message}", ex.Message);
        }
    }

    private static int ParseColorHex(string hex, bool hasErrors)
    {
        if (hasErrors)
        {
            return 0xE74C3C;
        }

        if (string.IsNullOrWhiteSpace(hex))
        {
            return 0x2ECC71;
        }

        string clean = hex.Trim().TrimStart('#');
        if (int.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int result))
        {
            return result;
        }

        return 0x2ECC71;
    }
}
