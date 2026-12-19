namespace zResourcePrecacher7MC.Reporting;

using System;
using System.Collections.Generic;
using System.Linq;

public enum PrecacheItemStatus
{
    Pass,
    Warn,
    Fail
}

public sealed class PrecacheReportItem
{
    public string Path { get; }
    public PrecacheItemStatus Status { get; }
    public string? Reason { get; }
    public string PackageName { get; }
    public string Extension { get; }
    public long SizeBytes { get; }

    public PrecacheReportItem(
        string path,
        PrecacheItemStatus status,
        string? reason = null,
        string packageName = "Config",
        string extension = "",
        long sizeBytes = 0)
    {
        this.Path = path;
        this.Status = status;
        this.Reason = reason;
        this.PackageName = string.IsNullOrWhiteSpace(packageName) ? "Config" : packageName;
        this.Extension = extension;
        this.SizeBytes = sizeBytes;
    }
}

public sealed class PrecacheVpkSummary
{
    public string PackageName { get; set; } = string.Empty;
    public int EntryCount { get; set; }
    public int TotalEntries { get; set; }
}

public sealed class PrecacheReport
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public string ServerHostname { get; set; } = "CS2 Server";
    public string MapName { get; set; } = "unknown";
    public long ElapsedMilliseconds { get; set; }
    public List<PrecacheVpkSummary> VpkPackages { get; } = new();
    public List<PrecacheReportItem> Items { get; } = new();

    public int PassedCount => this.Items.Count(x => x.Status == PrecacheItemStatus.Pass);
    public int WarningCount => this.Items.Count(x => x.Status == PrecacheItemStatus.Warn);
    public int FailedCount => this.Items.Count(x => x.Status == PrecacheItemStatus.Fail);
    public int TotalCount => this.Items.Count;
}
