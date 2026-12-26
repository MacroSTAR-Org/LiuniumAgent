using LiuniumAgent.Core;
using Xunit;

namespace LiuniumAgent.Core.Tests;

public sealed class AgentConfigSecurityTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), $"liunium-agent-core-{Guid.NewGuid():N}");

    public AgentConfigSecurityTests() => Directory.CreateDirectory(_dataRoot);

    public void Dispose()
    {
        try { Directory.Delete(_dataRoot, recursive: true); } catch { }
    }

    [Fact]
    public void Save_NeverWritesPlaintextApiKeyToAgentJson()
    {
        const string secret = "sk-super-secret-value-never-in-json-9999";
        var cfg = new AgentConfig
        {
            DefaultMode = "experts-core",
            Magpie = new MagpieConfig
            {
                Enabled = true,
                BaseUrl = "http://127.0.0.1:9999/v1",
                Model = "test-model",
                ApiKey = secret
            }
        };

        cfg.Save(_dataRoot);

        var agentJson = File.ReadAllText(AgentPaths.ConfigFile(_dataRoot));
        Assert.DoesNotContain(secret, agentJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"api_key\"", agentJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("api_key_env", agentJson, StringComparison.Ordinal);

        var keyFile = AgentPaths.MagpieKeyFile(_dataRoot);
        Assert.True(File.Exists(keyFile));
        Assert.Equal(secret, File.ReadAllText(keyFile).Trim());

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(keyFile);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            var cfgMode = File.GetUnixFileMode(AgentPaths.ConfigFile(_dataRoot));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, cfgMode);
        }

        var reloaded = AgentConfig.Load(_dataRoot);
        Assert.NotNull(reloaded.Magpie);
        Assert.True(reloaded.Magpie!.IsReadyFor(_dataRoot));
        Assert.Equal(secret, reloaded.Magpie.ResolveApiKey(_dataRoot));
    }

    [Fact]
    public void Load_MigratesAndScrubsLegacyPlaintextApiKeyFromAgentJson()
    {
        const string legacySecret = "sk-legacy-plaintext-secret-12345";
        var configPath = AgentPaths.ConfigFile(_dataRoot);
        File.WriteAllText(configPath, $$"""
        {
          "default_mode": "experts-core",
          "magpie": {
            "enabled": true,
            "base_url": "http://127.0.0.1:8080/v1",
            "api_key": "{{legacySecret}}",
            "model": "legacy-model"
          }
        }
        """);

        var loaded = AgentConfig.Load(_dataRoot);

        var scrubbedJson = File.ReadAllText(configPath);
        Assert.DoesNotContain(legacySecret, scrubbedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"api_key\"", scrubbedJson, StringComparison.OrdinalIgnoreCase);

        var keyFile = AgentPaths.MagpieKeyFile(_dataRoot);
        Assert.True(File.Exists(keyFile));
        Assert.Equal(legacySecret, File.ReadAllText(keyFile).Trim());
        Assert.Equal(legacySecret, loaded.Magpie!.ResolveApiKey(_dataRoot));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(keyFile));
        }
    }

    [Fact]
    public void ResolveApiKey_PrioritizesConfiguredEnvVarOverSecretFile()
    {
        var envName = $"LIUNIUM_TEST_KEY_{Guid.NewGuid():N}";
        AgentConfig.SaveMagpieApiKey(_dataRoot, "from-file");
        var cfg = new MagpieConfig
        {
            Enabled = true,
            BaseUrl = "http://127.0.0.1:8080/v1",
            Model = "m",
            ApiKeyEnv = envName
        };

        try
        {
            Assert.Equal("from-file", cfg.ResolveApiKey(_dataRoot));
            Environment.SetEnvironmentVariable(envName, "from-env");
            Assert.Equal("from-env", cfg.ResolveApiKey(_dataRoot));
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
        }
    }

    [Fact]
    public void EnsureHostControlToken_PersistsWith0600Mode()
    {
        var token1 = AgentConfig.EnsureHostControlToken(_dataRoot);
        var token2 = AgentConfig.EnsureHostControlToken(_dataRoot);
        Assert.Equal(token1, token2);
        Assert.True(token1.Length >= 64);

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(AgentPaths.HostTokenFile(_dataRoot));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }
    }

    [Fact]
    public void DefaultMode_IsSolo_AndLegacyWishPlannerModesMigrateToSolo()
    {
        Assert.Equal("solo", new AgentConfig().DefaultMode);

        foreach (var legacy in new[] { "experts-core", "experts-full" })
        {
            var cfgPath = AgentPaths.ConfigFile(_dataRoot);
            File.WriteAllText(cfgPath, $$"""
            {
              "default_mode": "{{legacy}}"
            }
            """);
            var loaded = AgentConfig.Load(_dataRoot);
            Assert.Equal("solo", loaded.DefaultMode);
            var saved = File.ReadAllText(cfgPath);
            Assert.Contains("\"solo\"", saved, StringComparison.Ordinal);
            Assert.DoesNotContain(legacy, saved, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Providers_PersistSecretsIn0600CredentialsDir_AndScrubLegacyPlaintext()
    {
        const string openaiSecret = "sk-openai-multi-provider-secret-1111";
        const string anthropicSecret = "sk-ant-legacy-secret-2222";
        var cfg = new AgentConfig
        {
            Providers =
            [
                new ProviderProfileConfig
                {
                    Id = "openai-main",
                    DisplayName = "OpenAI Main",
                    Driver = "openai",
                    Protocol = "openai-responses",
                    BaseUrl = "https://api.openai.com/v1",
                    Models = ["gpt-5", "gpt-4.1"],
                    DefaultVariant = "high",
                    TimeoutSeconds = 90,
                    Headers = new Dictionary<string, string> { ["X-Custom"] = "1" },
                    ApiKey = openaiSecret
                }
            ]
        };

        cfg.Save(_dataRoot);

        var configPath = AgentPaths.ConfigFile(_dataRoot);
        var json = File.ReadAllText(configPath);
        Assert.DoesNotContain(openaiSecret, json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"api_key\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"credential_ref\": \"openai-main\"", json, StringComparison.Ordinal);

        var credPath = AgentConfig.ProviderSecretPath(_dataRoot, "openai-main");
        Assert.True(File.Exists(credPath));
        Assert.Equal(openaiSecret, File.ReadAllText(credPath).Trim());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(credPath));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(AgentPaths.CredentialsDirectory(_dataRoot)));
        }

        // Now inject a legacy plaintext api_key inside providers[] and verify Load scrubs it into credentials/.
        File.WriteAllText(configPath, $$"""
        {
          "default_mode": "experts-full",
          "providers": [
            {
              "id": "anthropic-backup",
              "display_name": "Anthropic Backup",
              "driver": "anthropic",
              "protocol": "anthropic-messages",
              "api_key": "{{anthropicSecret}}"
            }
          ]
        }
        """);

        var reloaded = AgentConfig.Load(_dataRoot);
        Assert.Equal("solo", reloaded.DefaultMode);
        var scrubbed = File.ReadAllText(configPath);
        Assert.DoesNotContain(anthropicSecret, scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("\"api_key\"", scrubbed, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(anthropicSecret, AgentConfig.ResolveProviderApiKey(_dataRoot, reloaded.Providers[0]));

        var antPath = AgentConfig.ProviderSecretPath(_dataRoot, reloaded.Providers[0].CredentialRef!);
        Assert.True(File.Exists(antPath));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(antPath));
    }
}
