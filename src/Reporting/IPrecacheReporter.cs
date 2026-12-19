namespace zResourcePrecacher7MC.Reporting;

public interface IPrecacheReporter
{
    string FormatReportHtml(PrecacheReport report);
    string? SaveReport(PrecacheReport report, string relativeDirectory);
}
