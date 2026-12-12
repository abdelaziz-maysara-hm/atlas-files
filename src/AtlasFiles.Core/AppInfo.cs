namespace AtlasFiles.Core;

public static class AppInfo
{
    public const string Name = "Atlas Files";
    public const string Version = "1.0.0";
    public const string Site = "netsecatlas.com";
    public const string Batch = "Batch 3 of the NetSec Atlas Top 100";

    public static string VersionLine => $"{Name} {Version} — {Site}";
}
