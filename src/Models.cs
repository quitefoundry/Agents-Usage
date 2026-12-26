using System;
using System.Collections.Generic;

namespace AgentsPlugin
{
    public sealed class LimitWindow
    {
        public string Label { get; set; }
        public string Title { get; set; }
        public double Percent { get; set; }
        public string ResetsAt { get; set; }
        public List<LimitWindow> Scoped { get; set; }

        public LimitWindow()
        {
            Label = "";
            Title = "";
            ResetsAt = "";
            Scoped = new List<LimitWindow>();
        }
    }

    public sealed class BalanceInfo
    {
        public double Remaining { get; set; }
        public double Funded { get; set; }
        public double Spent { get; set; }
        public string Currency { get; set; }
        public bool Estimated { get; set; }

        public BalanceInfo()
        {
            Currency = "USD";
        }
    }

    public sealed class SpendInfo
    {
        public double Amount { get; set; }
        public double Cap { get; set; }
        public string Currency { get; set; }
        public List<double> Days { get; set; }
        public bool Estimated { get; set; }
        public string Through { get; set; }
        public bool Utc { get; set; }

        public SpendInfo()
        {
            Currency = "USD";
            Days = new List<double>();
            Through = "";
        }
    }

    public sealed class DayTokens
    {
        public string Date { get; set; }
        public long MessageCount { get; set; }

        public DayTokens()
        {
            Date = "";
        }
    }

    public sealed class ModelTokenBucket
    {
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheReadInputTokens { get; set; }
        public long CacheCreationInputTokens { get; set; }

        public long Total
        {
            get { return InputTokens + OutputTokens + CacheReadInputTokens + CacheCreationInputTokens; }
        }
    }

    public sealed class AccountEntry
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Email { get; set; }
        public string Plan { get; set; }
        public bool Active { get; set; }
        public bool Primary { get; set; }
        public string HomeDir { get; set; }
        public List<LimitWindow> Limits { get; set; }
        public BalanceInfo Balance { get; set; }
        public SpendInfo Spend { get; set; }
        public bool Stale { get; set; }
        public long FetchedAtMs { get; set; }
        public bool RetryAdvised { get; set; }
        public string UsageStatusText { get; set; }
        public string AuthHelpText { get; set; }

        public AccountEntry()
        {
            Id = "";
            Label = "";
            Email = "";
            Plan = "";
            HomeDir = "";
            Limits = new List<LimitWindow>();
            UsageStatusText = "";
            AuthHelpText = "";
        }
    }

    public sealed class LocalModelInfo
    {
        public string Target { get; set; }
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Runtime { get; set; }
        public double SizeGb { get; set; }
        public int ContextLength { get; set; }
        public bool Running { get; set; }
        public string Endpoint { get; set; }

        public LocalModelInfo()
        {
            Target = "";
            Name = "";
            Vendor = "local";
            Runtime = "ollama";
            Endpoint = "";
        }
    }

    public sealed class ResetCreditsInfo
    {
        public int Count { get; set; }
        public string ExpiresAt { get; set; }

        public ResetCreditsInfo()
        {
            ExpiresAt = "";
        }
    }

    public sealed class AgentRecord
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string IconId { get; set; }
        public string LineId { get; set; }
        public string TierLabel { get; set; }
        public bool Ready { get; set; }
        public string UsageStatusText { get; set; }
        public string AuthHelpText { get; set; }
        public List<LimitWindow> Limits { get; set; }
        public bool LimitsStale { get; set; }
        public long LimitsFetchedAtMs { get; set; }
        public bool RetryAdvised { get; set; }
        public ResetCreditsInfo ResetCredits { get; set; }
        public BalanceInfo Balance { get; set; }
        public SpendInfo Spend { get; set; }
        public AccountEntry Account { get; set; }
        public LocalModelInfo LocalModel { get; set; }

        public bool HasLocalStats { get; set; }
        public bool HasPromptStats { get; set; }
        public string Scope { get; set; } // "" or "account"
        public int SyncDeviceCount { get; set; }
        public long TodayPrompts { get; set; }
        public long TodaySessions { get; set; }
        public long TodayTotalTokens { get; set; }
        public Dictionary<string, long> TodayTokensByModel { get; set; }
        public List<DayTokens> RecentDays { get; set; }
        public long TotalPrompts { get; set; }
        public long TotalSessions { get; set; }
        public long ActiveDays { get; set; }
        public List<string> ActiveDates { get; set; }
        public Dictionary<string, ModelTokenBucket> ModelUsage { get; set; }

        public AgentRecord()
        {
            Id = "";
            Name = "";
            IconId = "";
            LineId = "";
            TierLabel = "";
            UsageStatusText = "";
            AuthHelpText = "";
            Limits = new List<LimitWindow>();
            HasLocalStats = true;
            HasPromptStats = true;
            Scope = "";
            TodayTokensByModel = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            RecentDays = new List<DayTokens>();
            ActiveDates = new List<string>();
            ModelUsage = new Dictionary<string, ModelTokenBucket>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public sealed class ProviderDef
    {
        public string ProviderId { get; set; }
        public string Name { get; set; }
        public string IconId { get; set; }
        public string Group { get; set; }
        public string MoreTarget { get; set; }
        public string SignsInAs { get; set; }
        public string HarnessCmd { get; set; }
        public string KeyProviderId { get; set; }
        public bool SupportsMultiAccount { get; set; }
        public bool IsApiKeyLogin { get; set; }
        public bool IsDeviceOrCliLogin { get; set; }
        public bool NeedsPasteCode { get; set; }
        public string LoginCmdHint { get; set; }
        public string WindowsInstallPs { get; set; }
        public string KeyHelpUrl { get; set; }
        public string EnvVarName { get; set; }

        public ProviderDef()
        {
            ProviderId = "";
            Name = "";
            IconId = "";
            Group = "";
            MoreTarget = "";
            SignsInAs = "";
            HarnessCmd = "";
            KeyProviderId = "";
            LoginCmdHint = "";
            WindowsInstallPs = "";
            KeyHelpUrl = "";
            EnvVarName = "";
        }
    }

    public sealed class StoredCredential
    {
        public string Id { get; set; }
        public string ProviderId { get; set; }
        public string Label { get; set; }
        public string Email { get; set; }
        public string ApiKey { get; set; }
        public string ManagementKey { get; set; }
        public string ExtraJson { get; set; }
        public bool Active { get; set; }
        public long AddedAtMs { get; set; }

        public StoredCredential()
        {
            Id = "";
            ProviderId = "";
            Label = "";
            Email = "";
            ApiKey = "";
            ManagementKey = "";
            ExtraJson = "";
            Active = true;
        }
    }

    public sealed class AppSettings
    {
        public int RefreshIntervalSec { get; set; }
        public string DefaultAgent { get; set; }
        public string DefaultLocalModel { get; set; }
        public bool DemoMode { get; set; }
        public HashSet<string> DisabledProviders { get; set; }
        public List<string> Order { get; set; }
        public int SwitchAlertThreshold { get; set; }
        public string EditorCommand { get; set; }
        public string ActiveTheme { get; set; }
        public bool SyncMode { get; set; }
        public string SyncDir { get; set; }
        public string SyncFileName { get; set; }
        public string SyncDeviceId { get; set; }

        public AppSettings()
        {
            RefreshIntervalSec = 900;
            DefaultAgent = "";
            DefaultLocalModel = "";
            DisabledProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Order = new List<string>();
            SwitchAlertThreshold = 95;
            EditorCommand = "";
            ActiveTheme = "auto";
            SyncDir = "";
            SyncFileName = "";
            SyncDeviceId = "";
        }
    }

    public static class ProviderCatalog
    {
        public static readonly List<ProviderDef> All = new List<ProviderDef>
        {
            new ProviderDef
            {
                ProviderId = "claude", Name = "Claude", Group = "subscription", HarnessCmd = "claude",
                SupportsMultiAccount = true, IsDeviceOrCliLogin = true, LoginCmdHint = "claude auth login",
                WindowsInstallPs = "irm https://claude.ai/install.ps1 | iex",
                EnvVarName = "CLAUDE_CODE_OAUTH_TOKEN"
            },
            new ProviderDef
            {
                ProviderId = "codex", Name = "Codex", Group = "subscription", HarnessCmd = "codex",
                SupportsMultiAccount = true, IsDeviceOrCliLogin = true, LoginCmdHint = "codex login",
                WindowsInstallPs = "if (Get-Command npm -ErrorAction SilentlyContinue) { npm install -g @openai/codex } else { irm https://chatgpt.com/codex/install.ps1 | iex }",
                EnvVarName = "OPENAI_API_KEY"
            },
            new ProviderDef
            {
                ProviderId = "grok", Name = "Grok", Group = "subscription", HarnessCmd = "grok",
                SupportsMultiAccount = true, IsDeviceOrCliLogin = true, LoginCmdHint = "grok login",
                WindowsInstallPs = "if (Get-Command npm -ErrorAction SilentlyContinue) { npm install -g @vibe-kit/grok-cli }",
                EnvVarName = "XAI_API_KEY"
            },
            new ProviderDef
            {
                ProviderId = "agy", Name = "Gemini", Group = "subscription", HarnessCmd = "agy",
                IsDeviceOrCliLogin = true, NeedsPasteCode = true, LoginCmdHint = "agy acp --login",
                WindowsInstallPs = "irm https://antigravity.google/cli/install.ps1 | iex"
            },
            new ProviderDef
            {
                ProviderId = "muse", Name = "Muse", Group = "subscription", HarnessCmd = "muse",
                IsDeviceOrCliLogin = true, LoginCmdHint = "muse login",
                WindowsInstallPs = "if (Get-Command npm -ErrorAction SilentlyContinue) { npm install -g muse-code }"
            },
            new ProviderDef
            {
                ProviderId = "cursor", Name = "Cursor", Group = "subscription", HarnessCmd = "cursor-agent",
                IsDeviceOrCliLogin = true, LoginCmdHint = "cursor-agent login",
                WindowsInstallPs = "irm https://cursor.com/install.ps1 | iex",
                EnvVarName = "CURSOR_AUTH_TOKEN"
            },
            new ProviderDef
            {
                ProviderId = "copilot", Name = "Copilot", Group = "subscription", HarnessCmd = "copilot",
                IsDeviceOrCliLogin = true, LoginCmdHint = "copilot login",
                WindowsInstallPs = "if (Get-Command npm -ErrorAction SilentlyContinue) { npm install -g @github/copilot } elseif (Get-Command winget -ErrorAction SilentlyContinue) { winget install GitHub.Copilot }",
                EnvVarName = "GH_TOKEN"
            },
            new ProviderDef { ProviderId = "more-subscriptions", Name = "More", IconId = "more", Group = "subscription", MoreTarget = "moreSubscriptions" },

            new ProviderDef
            {
                ProviderId = "fireworks", Name = "Fireworks", Group = "provider", HarnessCmd = "opencode",
                KeyProviderId = "fireworks-ai", IsApiKeyLogin = true,
                WindowsInstallPs = "if (Get-Command npm -ErrorAction SilentlyContinue) { npm install -g opencode-ai }",
                KeyHelpUrl = "https://fireworks.ai/account/api-keys", EnvVarName = "FIREWORKS_API_KEY"
            },
            new ProviderDef
            {
                ProviderId = "opencode", Name = "OpenCode", Group = "provider", HarnessCmd = "opencode",
                IsApiKeyLogin = true, IsDeviceOrCliLogin = true, LoginCmdHint = "opencode auth login opencode --method device",
                WindowsInstallPs = "if (Get-Command npm -ErrorAction SilentlyContinue) { npm install -g opencode-ai } elseif (Get-Command winget -ErrorAction SilentlyContinue) { winget install SST.opencode }",
                KeyHelpUrl = "https://opencode.ai/auth", EnvVarName = "OPENCODE_API_KEY"
            },
            new ProviderDef
            {
                ProviderId = "openrouter", Name = "OpenRouter", Group = "provider", HarnessCmd = "opencode",
                KeyProviderId = "openrouter", IsApiKeyLogin = true, SupportsMultiAccount = true,
                WindowsInstallPs = "if (Get-Command npm -ErrorAction SilentlyContinue) { npm install -g opencode-ai }",
                KeyHelpUrl = "https://openrouter.ai/settings/keys", EnvVarName = "OPENROUTER_API_KEY"
            },
            new ProviderDef { ProviderId = "more-providers", Name = "More", IconId = "more", Group = "provider", MoreTarget = "moreProviders" },

            new ProviderDef { ProviderId = "opencode-go", Name = "OpenCode Go", IconId = "opencode", Group = "moreSubscriptions", SignsInAs = "opencode", HarnessCmd = "opencode", IsApiKeyLogin = true, KeyHelpUrl = "https://opencode.ai/auth", EnvVarName = "OPENCODE_GO_API_KEY" },
            new ProviderDef { ProviderId = "minimax", Name = "MiniMax", Group = "moreSubscriptions", HarnessCmd = "opencode", KeyProviderId = "minimax", IsApiKeyLogin = true, KeyHelpUrl = "https://platform.minimax.io", EnvVarName = "MINIMAX_API_KEY" },
            new ProviderDef { ProviderId = "synthetic", Name = "Synthetic", Group = "moreSubscriptions", HarnessCmd = "opencode", KeyProviderId = "synthetic", IsApiKeyLogin = true, KeyHelpUrl = "https://synthetic.new", EnvVarName = "SYNTHETIC_API_KEY" },
            new ProviderDef { ProviderId = "zai", Name = "Z.ai", Group = "moreSubscriptions", HarnessCmd = "opencode", KeyProviderId = "zai", IsApiKeyLogin = true, KeyHelpUrl = "https://z.ai/manage-apikey/apikey-list", EnvVarName = "ZAI_API_KEY" },

            new ProviderDef { ProviderId = "deepseek", Name = "DeepSeek", Group = "moreProviders", HarnessCmd = "opencode", KeyProviderId = "deepseek", IsApiKeyLogin = true, KeyHelpUrl = "https://platform.deepseek.com/api_keys", EnvVarName = "DEEPSEEK_API_KEY" },
            new ProviderDef { ProviderId = "kimi", Name = "Kimi", Group = "moreProviders", HarnessCmd = "kimi", IsApiKeyLogin = true, IsDeviceOrCliLogin = true, LoginCmdHint = "kimi login", WindowsInstallPs = "irm https://code.kimi.com/install.ps1 | iex", KeyHelpUrl = "https://www.kimi.com/code", EnvVarName = "KIMI_API_KEY" },
            new ProviderDef { ProviderId = "ollama", Name = "Ollama Cloud", Group = "moreProviders", HarnessCmd = "opencode", KeyProviderId = "ollama-cloud", IsApiKeyLogin = true, KeyHelpUrl = "https://ollama.com/settings/keys", EnvVarName = "OLLAMA_API_KEY" },

            new ProviderDef { ProviderId = "grokbot", Name = "Grok Bot", Group = "" },
            new ProviderDef { ProviderId = "hermes", Name = "Hermes", Group = "", HarnessCmd = "hermes" },
            new ProviderDef { ProviderId = "devin", Name = "Devin", Group = "", HarnessCmd = "devin" },
            new ProviderDef { ProviderId = "vibe", Name = "Mistral Vibe", Group = "", HarnessCmd = "vibe" },
            new ProviderDef { ProviderId = "qwen", Name = "Qwen Code", Group = "", HarnessCmd = "qwen" },
            new ProviderDef { ProviderId = "kimchi", Name = "Kimchi", Group = "", HarnessCmd = "kimchi" },
            new ProviderDef { ProviderId = "local", Name = "Local", Group = "", HarnessCmd = "opencode" }
        };

        public static ProviderDef Find(string providerId)
        {
            if (string.IsNullOrEmpty(providerId)) return null;
            foreach (var p in All)
            {
                if (string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return null;
        }
    }
}
