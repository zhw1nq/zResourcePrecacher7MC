namespace zResourcePrecacher7MC.Services;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using zResourcePrecacher7MC.Config;
using zResourcePrecacher7MC.Discord;
using zResourcePrecacher7MC.Reporting;
using zResourcePrecacher7MC.Vpk;

public sealed class PrecacheService : IPrecacheService
{
    private static readonly Regex ChunkVpkRegex = new(@"_\d{3}\.vpk$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ISwiftlyCore core;
    private readonly IVpkArchiveReader vpkReader;
    private readonly IDiscordWebhookService discordService;
    private readonly IOptionsMonitor<PluginConfig> configMonitor;
    private readonly ILogger<PrecacheService> logger;

    private readonly object syncLock = new();
    private readonly List<PreparedEntry> preparedResources = new();
    private readonly List<PrecacheVpkSummary> vpkSummaries = new();
    private readonly List<PrecacheReportItem> skippedReportItems = new();
    private volatile bool reloadPending;

    public int PreparedResourceCount
    {
        get
        {
            lock (this.syncLock)
            {
                return this.preparedResources.Count;
            }
        }
    }

    public int ScannedPackageCount
    {
        get
        {
            lock (this.syncLock)
            {
                return this.vpkSummaries.Count;
            }
        }
    }

    public string CurrentMapName { get; private set; } = "unknown";

    public PrecacheService(
        ISwiftlyCore core,
        IVpkArchiveReader vpkReader,
        IDiscordWebhookService discordService,
        IOptionsMonitor<PluginConfig> configMonitor,
        ILogger<PrecacheService> logger)
    {
        this.core = core;
        this.vpkReader = vpkReader;
        this.discordService = discordService;
        this.configMonitor = configMonitor;
        this.logger = logger;
    }

    public void SetCurrentMap(string mapName)
    {
        if (!string.IsNullOrWhiteSpace(mapName))
        {
            this.CurrentMapName = mapName;
        }
    }

    public void MarkPendingReload()
    {
        this.reloadPending = true;
    }

    public void Reload()
    {
        this.reloadPending = false;
        PluginConfig config = this.configMonitor.CurrentValue;
        var uniqueSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newResources = new List<PreparedEntry>();
        var newVpks = new List<PrecacheVpkSummary>();
        var newSkippedItems = new List<PrecacheReportItem>();

        string pluginBase = string.IsNullOrWhiteSpace(this.core.PluginPath)
            ? AppContext.BaseDirectory
            : this.core.PluginPath;

        string assetsDir = Path.Combine(pluginBase, config.AssetsDirectory);

        if (config.ScanAssetsDirectory)
        {
            if (!Directory.Exists(assetsDir))
            {
                try
                {
                    Directory.CreateDirectory(assetsDir);
                    this.logger.LogInformation("Created Assets directory at: '{Path}'", assetsDir);
                }
                catch (Exception ex)
                {
                    this.logger.LogError(ex, "Failed to create Assets directory: {Message}", ex.Message);
                }
            }

            if (Directory.Exists(assetsDir))
            {
                foreach (string vpkPath in Directory.EnumerateFiles(assetsDir, "*.vpk", SearchOption.AllDirectories))
                {
                    if (ChunkVpkRegex.IsMatch(vpkPath))
                    {
                        continue;
                    }

                    string packageName = Path.GetRelativePath(assetsDir, vpkPath).Replace('\\', '/');
                    IReadOnlyList<VpkResourceEntry> entries = this.vpkReader.ReadResourceEntries(vpkPath);
                    int addedFromThisVpk = 0;

                    foreach (VpkResourceEntry entry in entries)
                    {
                        string normalized = NormalizePath(entry.Path);
                        if (string.IsNullOrEmpty(normalized))
                        {
                            continue;
                        }

                        if (uniqueSet.Add(normalized))
                        {
                            newResources.Add(new PreparedEntry(normalized, packageName, entry.Extension, entry.SizeBytes));
                            addedFromThisVpk++;
                        }
                        else
                        {
                            newSkippedItems.Add(new PrecacheReportItem(
                                normalized,
                                PrecacheItemStatus.Warn,
                                "Duplicate resource skipped",
                                packageName,
                                entry.Extension,
                                entry.SizeBytes));
                        }
                    }

                    newVpks.Add(new PrecacheVpkSummary
                    {
                        PackageName = packageName,
                        EntryCount = addedFromThisVpk,
                        TotalEntries = entries.Count
                    });

                    this.logger.LogInformation(
                        "Indexed VPK '{PackageName}' with {Count} unique resource entries ({Total} total).",
                        packageName,
                        addedFromThisVpk,
                        entries.Count);
                }
            }
        }

        if (config.Resources.Count > 0)
        {
            foreach (string rawPath in config.Resources)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                string normalized = NormalizePath(rawPath);
                string ext = Path.GetExtension(normalized).TrimStart('.');

                if (uniqueSet.Add(normalized))
                {
                    newResources.Add(new PreparedEntry(normalized, "Config", ext, 0));
                }
                else
                {
                    newSkippedItems.Add(new PrecacheReportItem(
                        normalized,
                        PrecacheItemStatus.Warn,
                        "Duplicate resource in configuration skipped",
                        "Config",
                        ext,
                        0));
                }
            }
        }

        lock (this.syncLock)
        {
            this.preparedResources.Clear();
            this.preparedResources.AddRange(newResources);

            this.vpkSummaries.Clear();
            this.vpkSummaries.AddRange(newVpks);

            this.skippedReportItems.Clear();
            this.skippedReportItems.AddRange(newSkippedItems);
        }

        this.logger.LogInformation(
            "Prepared {Total} resources across {VpkCount} VPK package(s) and configuration.",
            newResources.Count,
            newVpks.Count);
    }

    public void ExecutePrecache(IOnPrecacheResourceEvent @event)
    {
        PluginConfig config = this.configMonitor.CurrentValue;
        if (this.reloadPending || (config.ScanAssetsDirectory && this.ScannedPackageCount == 0 && this.HasAnyVpkInAssets(config.AssetsDirectory)))
        {
            this.Reload();
        }

        var stopwatch = Stopwatch.StartNew();

        List<PreparedEntry> resourcesToPrecache;
        List<PrecacheVpkSummary> vpks;
        List<PrecacheReportItem> reportItems;

        lock (this.syncLock)
        {
            resourcesToPrecache = new List<PreparedEntry>(this.preparedResources);
            vpks = new List<PrecacheVpkSummary>(this.vpkSummaries);
            reportItems = new List<PrecacheReportItem>(this.skippedReportItems.Count + this.preparedResources.Count);
            reportItems.AddRange(this.skippedReportItems);
        }

        int precachedCount = 0;
        int failedCount = 0;

        for (int i = 0; i < resourcesToPrecache.Count; i++)
        {
            PreparedEntry entry = resourcesToPrecache[i];
            try
            {
                @event.AddItem(entry.Path);
                precachedCount++;
                reportItems.Add(new PrecacheReportItem(
                    entry.Path,
                    PrecacheItemStatus.Pass,
                    null,
                    entry.PackageName,
                    entry.Extension,
                    entry.SizeBytes));

                if (config.Log && config.VerboseLog)
                {
                    this.logger.LogInformation("Precaching \"{Resource}\" [{Index}/{Total}]", entry.Path, i + 1, resourcesToPrecache.Count);
                }
            }
            catch (Exception ex)
            {
                failedCount++;
                reportItems.Add(new PrecacheReportItem(
                    entry.Path,
                    PrecacheItemStatus.Fail,
                    ex.Message,
                    entry.PackageName,
                    entry.Extension,
                    entry.SizeBytes));
                this.logger.LogError(ex, "Failed to precache \"{Resource}\": {Message}", entry.Path, ex.Message);
            }
        }

        stopwatch.Stop();

        string hostname = this.core.ConVar.FindAsString("hostname")?.ValueAsString ?? "Counter-Strike 2 Server";
        string activeMap = !string.IsNullOrWhiteSpace(this.CurrentMapName) && this.CurrentMapName != "unknown"
            ? this.CurrentMapName
            : (this.core.Engine.GlobalVars.MapName.ToString() ?? "unknown");

        if (config.Log)
        {
            this.logger.LogInformation(
                "Precached {Count} resources ({Failed} failed) in {Elapsed}ms for map '{Map}'.",
                precachedCount,
                failedCount,
                stopwatch.ElapsedMilliseconds,
                activeMap);
        }

        var report = new PrecacheReport
        {
            Timestamp = DateTimeOffset.UtcNow,
            ServerHostname = hostname,
            MapName = activeMap,
            ElapsedMilliseconds = stopwatch.ElapsedMilliseconds
        };

        report.VpkPackages.AddRange(vpks);
        report.Items.AddRange(reportItems);

        if (config.Discord.Enabled || config.Discord.SaveLocalLogFile)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await this.discordService.DispatchReportAsync(report, config.Discord);
                }
                catch (Exception ex)
                {
                    this.logger.LogError(ex, "Background Discord dispatch error: {Message}", ex.Message);
                }
            });
        }
    }

    private bool HasAnyVpkInAssets(string assetsDirectory)
    {
        try
        {
            string pluginBase = string.IsNullOrWhiteSpace(this.core.PluginPath)
                ? AppContext.BaseDirectory
                : this.core.PluginPath;
            string assetsDir = Path.Combine(pluginBase, assetsDirectory);
            if (!Directory.Exists(assetsDir))
            {
                return false;
            }

            foreach (string vpkPath in Directory.EnumerateFiles(assetsDir, "*.vpk", SearchOption.AllDirectories))
            {
                if (!ChunkVpkRegex.IsMatch(vpkPath))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static string NormalizePath(string path)
    {
        string normalized = path.Replace('\\', '/').Trim().TrimStart('/');
        if (normalized.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^2];
        }

        return normalized;
    }

    private sealed record PreparedEntry(string Path, string PackageName, string Extension, long SizeBytes);
}
