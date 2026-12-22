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
}
