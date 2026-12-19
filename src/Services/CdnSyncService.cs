namespace zResourcePrecacher7MC.Services;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SwiftlyS2.Shared;
using zResourcePrecacher7MC.Config;
using zResourcePrecacher7MC.Discord;

public interface ICdnSyncService : IDisposable
{
    void Start();
    void TriggerSync(string reason);
}

public sealed class CdnSyncService : ICdnSyncService
{
    private sealed record CdnPackageEntry(string Name, string Revision, string Url);

    private static readonly JsonDocumentOptions MetaJsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly ISwiftlyCore core;
    private readonly IPrecacheService precacheService;
    private readonly IDiscordWebhookService discordService;
    private readonly IOptionsMonitor<PluginConfig> configMonitor;
    private readonly ILogger<CdnSyncService> logger;
    private readonly HttpClient httpClient;
    private readonly SemaphoreSlim syncLock = new(1, 1);

    private CancellationTokenSource? disposeCts;

    public CdnSyncService(
        ISwiftlyCore core,
        IPrecacheService precacheService,
        IDiscordWebhookService discordService,
        IOptionsMonitor<PluginConfig> configMonitor,
        ILogger<CdnSyncService> logger)
    {
        this.core = core;
        this.precacheService = precacheService;
        this.discordService = discordService;
        this.configMonitor = configMonitor;
        this.logger = logger;

        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        this.httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        this.httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("zResourcePrecacher7MC/3.8.0");
        this.httpClient.DefaultRequestHeaders.Accept.ParseAdd("*/*");
    }

    public void Start()
    {
        this.disposeCts = new CancellationTokenSource();
        this.TriggerSync("startup");
    }

    public void TriggerSync(string reason)
    {
        var config = this.configMonitor.CurrentValue;
        if (!config.CdnSync.Enabled || string.IsNullOrWhiteSpace(config.CdnSync.MetaUrl))
        {
            return;
        }

        var ct = this.disposeCts?.Token ?? CancellationToken.None;
        _ = Task.Run(() => this.SyncInternalAsync(reason, ct), ct);
    }

    private async Task SyncInternalAsync(string reason, CancellationToken ct)
    {
        if (!await this.syncLock.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var config = this.configMonitor.CurrentValue;
            var cdn = config.CdnSync;
            if (!cdn.Enabled || string.IsNullOrWhiteSpace(cdn.MetaUrl))
            {
                return;
            }

            var metaUrl = cdn.MetaUrl.Trim();
            var timeout = TimeSpan.FromSeconds(Math.Clamp(cdn.RequestTimeoutSeconds, 5, 600));
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(timeout);

            using var metaResponse = await this.httpClient.GetAsync(metaUrl, reqCts.Token).ConfigureAwait(false);
            if (!metaResponse.IsSuccessStatusCode)
            {
                this.logger.LogWarning("CDN meta fetch failed ({Reason}): HTTP {StatusCode} from {Url}",
                    reason, (int)metaResponse.StatusCode, metaUrl);
                return;
            }

            var metaJson = await metaResponse.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var packages = ParseMetaPackages(metaJson, metaUrl);
            if (packages.Count == 0)
            {
                this.logger.LogWarning("CDN meta at {Url} contained no valid VPK entries.", metaUrl);
                return;
            }

            var assetsDir = this.ResolveAssetsDirectory(config.AssetsDirectory);
            Directory.CreateDirectory(assetsDir);

            var stateFileName = string.IsNullOrWhiteSpace(cdn.StateFileName) ? "cdn_state.json" : Path.GetFileName(cdn.StateFileName.Trim());
            var statePath = Path.Combine(assetsDir, stateFileName);
            var localState = LoadState(statePath);

            var anyChanged = false;
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changes = new List<CdnSyncPackageChange>();

            foreach (var pkg in packages)
            {
                seenNames.Add(pkg.Name);
                var destPath = Path.Combine(assetsDir, pkg.Name);
                var hasFile = File.Exists(destPath);
                var hasSameRevision = localState.TryGetValue(pkg.Name, out var currentRev) &&
                                      string.Equals(currentRev, pkg.Revision, StringComparison.Ordinal);

                if (hasFile && hasSameRevision)
                {
                    continue;
                }

                this.logger.LogInformation("Downloading VPK '{Name}' (rev: {OldRev} -> {NewRev}) from {Url}...",
                    pkg.Name, currentRev ?? "none", pkg.Revision, pkg.Url);

                var tmpPath = destPath + ".tmp";
                try
                {
                    using var dlCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    dlCts.CancelAfter(timeout);

                    using var fileResp = await this.httpClient.GetAsync(pkg.Url, HttpCompletionOption.ResponseHeadersRead, dlCts.Token).ConfigureAwait(false);
                    if (!fileResp.IsSuccessStatusCode)
                    {
                        this.logger.LogWarning("Failed to download VPK '{Name}': HTTP {StatusCode} ({Url})",
                            pkg.Name, (int)fileResp.StatusCode, pkg.Url);
                        changes.Add(new CdnSyncPackageChange(pkg.Name, currentRev ?? "none", pkg.Revision, "Failed"));
                        continue;
                    }

                    await using (var remoteStream = await fileResp.Content.ReadAsStreamAsync(dlCts.Token).ConfigureAwait(false))
                    await using (var localStream = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        await remoteStream.CopyToAsync(localStream, dlCts.Token).ConfigureAwait(false);
                    }

                    if (File.Exists(destPath))
                    {
                        File.Delete(destPath);
                    }

                    File.Move(tmpPath, destPath, overwrite: false);
                    localState[pkg.Name] = pkg.Revision;
                    anyChanged = true;
                    changes.Add(new CdnSyncPackageChange(pkg.Name, currentRev ?? "none", pkg.Revision, "Updated"));

                    this.logger.LogInformation("Updated VPK '{Name}' to revision {Revision}.", pkg.Name, pkg.Revision);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    this.logger.LogError(ex, "Error downloading VPK '{Name}' from {Url}.", pkg.Name, pkg.Url);
                    changes.Add(new CdnSyncPackageChange(pkg.Name, currentRev ?? "none", pkg.Revision, "Failed"));
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                }
            }

            if (cdn.DeleteRemovedPackages)
            {
                foreach (var oldName in new List<string>(localState.Keys))
                {
                    if (seenNames.Contains(oldName))
                    {
                        continue;
                    }

                    var oldPath = Path.Combine(assetsDir, oldName);
                    try
                    {
                        localState.TryGetValue(oldName, out var oldRev);
                        if (File.Exists(oldPath))
                        {
                            File.Delete(oldPath);
                            this.logger.LogInformation("Removed obsolete CDN VPK '{Name}'.", oldName);
                        }
                        localState.Remove(oldName);
                        anyChanged = true;
                        changes.Add(new CdnSyncPackageChange(oldName, oldRev ?? "?", "-", "Removed"));
                    }
                    catch (Exception ex)
                    {
                        this.logger.LogWarning(ex, "Failed to delete obsolete CDN VPK '{Name}'.", oldName);
                    }
                }
            }

            if (anyChanged)
            {
                SaveState(statePath, localState);
                this.precacheService.MarkPendingReload();
                this.core.Scheduler.NextTick(() =>
                {
                    this.logger.LogInformation("CDN VPK updates applied. Reloading precache resources...");
                    this.precacheService.Reload();
                });
            }
            else if (config.VerboseLog)
            {
                this.logger.LogInformation("CDN VPK check ({Reason}): all {Count} package(s) are up to date.", reason, packages.Count);
            }

            if (changes.Count > 0)
            {
                var report = new CdnSyncReport(reason, metaUrl, packages.Count, changes, DateTimeOffset.UtcNow);
                await this.discordService.DispatchCdnSyncAsync(report, config.Discord, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            this.logger.LogError(ex, "Unexpected error during CDN VPK sync ({Reason}).", reason);
        }
        finally
        {
            this.syncLock.Release();
        }
    }

    private string ResolveAssetsDirectory(string configuredDir)
    {
        if (string.IsNullOrWhiteSpace(configuredDir))
        {
            return Path.Combine(this.core.PluginPath, "Assets");
        }

        return Path.IsPathRooted(configuredDir)
            ? configuredDir
            : Path.Combine(this.core.PluginPath, configuredDir);
    }

    private static List<CdnPackageEntry> ParseMetaPackages(string json, string metaUrl)
    {
        var result = new List<CdnPackageEntry>();
        using var doc = JsonDocument.Parse(json, MetaJsonOptions);
        var root = doc.RootElement;
        var baseUrl = ResolveMetaDirectoryUrl(metaUrl);

        if (root.ValueKind == JsonValueKind.Array)
        {
            ParsePackageArray(root, baseUrl, result);
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyIgnoreCase(root, "packages", out var packagesElem) && packagesElem.ValueKind == JsonValueKind.Array)
            {
                ParsePackageArray(packagesElem, baseUrl, result);
            }
            else if (TryGetPropertyIgnoreCase(root, "files", out var filesElem) && filesElem.ValueKind == JsonValueKind.Array)
            {
                ParsePackageArray(filesElem, baseUrl, result);
            }
            else
            {
                foreach (var prop in root.EnumerateObject())
                {
                    if (!prop.Name.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var safeName = SanitizeFileName(prop.Name);
                    if (safeName is null) continue;

                    if (prop.Value.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                    {
                        var rev = prop.Value.ToString();
                        result.Add(new CdnPackageEntry(safeName, rev, $"{baseUrl}/{safeName}"));
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        var rev = ReadRevision(prop.Value);
                        if (rev is null) continue;
                        var url = ReadStringIgnoreCase(prop.Value, "url") ?? $"{baseUrl}/{safeName}";
                        result.Add(new CdnPackageEntry(safeName, rev, url));
                    }
                }
            }
        }

        return result;
    }

    private static void ParsePackageArray(JsonElement array, string baseUrl, List<CdnPackageEntry> result)
    {
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var rawName = ReadStringIgnoreCase(item, "name") ?? ReadStringIgnoreCase(item, "file");
            var safeName = SanitizeFileName(rawName);
            if (safeName is null) continue;

            if (!safeName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
            {
                safeName += ".vpk";
            }

            var rev = ReadRevision(item);
            if (rev is null) continue;

            var url = ReadStringIgnoreCase(item, "url");
            if (string.IsNullOrWhiteSpace(url))
            {
                url = $"{baseUrl}/{safeName}";
            }

            result.Add(new CdnPackageEntry(safeName, rev, url.Trim()));
        }
    }

    private static string? ReadRevision(JsonElement obj)
    {
        if (TryGetPropertyIgnoreCase(obj, "revision", out var rev) ||
            TryGetPropertyIgnoreCase(obj, "revisions", out rev) ||
            TryGetPropertyIgnoreCase(obj, "rev", out rev))
        {
            if (rev.ValueKind is JsonValueKind.Number or JsonValueKind.String)
            {
                var str = rev.ToString().Trim();
                return string.IsNullOrEmpty(str) ? null : str;
            }
        }

        return null;
    }

    private static string? ReadStringIgnoreCase(JsonElement obj, string name)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string ResolveMetaDirectoryUrl(string metaUrl)
    {
        var idx = metaUrl.LastIndexOf('/');
        return idx > 0 ? metaUrl[..idx] : metaUrl.TrimEnd('/');
    }

    private static string? SanitizeFileName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return null;
        }

        var fileName = Path.GetFileName(rawName.Trim());
        return string.IsNullOrWhiteSpace(fileName) ? null : fileName;
    }

    private static Dictionary<string, string> LoadState(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return parsed is not null
                ? new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveState(string path, Dictionary<string, string> state)
    {
        var tmp = path + ".tmp";
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    public void Dispose()
    {
        this.disposeCts?.Cancel();
        this.disposeCts?.Dispose();
        this.disposeCts = null;

        this.httpClient.Dispose();
        this.syncLock.Dispose();
    }
}
