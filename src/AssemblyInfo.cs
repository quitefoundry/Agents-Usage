using System;
using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("Agents Usage")]
[assembly: AssemblyDescription("Lightweight native Windows 11 taskbar tray app for AI coding agent usage, limits, balances, and local models.")]
[assembly: AssemblyCompany("quitefoundry")]
[assembly: AssemblyProduct("Agents Usage")]
[assembly: AssemblyCopyright("Copyright (c) 2026 quitefoundry")]
[assembly: ComVisible(false)]
[assembly: AssemblyVersion("1.0.3.0")]
[assembly: AssemblyFileVersion("1.0.3.0")]

namespace AgentsPlugin
{
    public static class AppInfo
    {
        public const string Name = "Agents Usage";
        public const string Version = "1.0.3";
        public const string VersionTag = "v1.0.3";
        public const string RepoOwner = "quitefoundry";
        public const string RepoName = "agents-usage";
        public const string ReleasesUrl = "https://github.com/quitefoundry/agents-usage/releases";
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/quitefoundry/agents-usage/releases/latest";
        public const string UserAgent = "quitefoundry-agents-usage-win11/" + Version;
    }
}
