using Knightfall.ScaleSet.Aws.Controller.Configuration;
using Knightfall.ScaleSet.Aws.Core.Configuration;
using Xunit;

namespace Knightfall.ScaleSet.Aws.Core.Tests;

public sealed class FargateRuntimeEvidenceTests
{
    private const string Evidence = """
        {"profiles":{"linux-shell":{
          "taskRoleId":"AROAEXAMPLETASK000001","executionRoleId":"AROAEXAMPLEEXEC000001",
          "image":"approved","entryPoint":[],"command":[]
        }}}
        """;

    [Theory]
    [InlineData("active", "FARGATE-SHELL-BOOTSTRAP", "AROAEXAMPLEHOST000001")]
    [InlineData("draining", "fargate-shell-execution", "AROAEXAMPLEHOST000001")]
    [InlineData("active", "controller", "AROAEXAMPLETASK000001")]
    [InlineData("draining", "controller", "AROAEXAMPLEEXEC000001")]
    public void RejectsKnownControllerRolesBeforePreflight(string state, string name, string roleId)
    {
        var configuration = RuntimeConfigurationLoader.Load(ConfigurationFixtures.EditRuntime(
            ConfigurationFixtures.Fargate, ConfigurationEdit.Set("/spec/profiles/0/state", state)));
        var error = Assert.Throws<ArgumentException>(() => FargateRuntimeEvidence.Load(configuration, Evidence, name, roleId));
        Assert.DoesNotContain(name, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(roleId, error.Message, StringComparison.Ordinal);
        Assert.NotNull(FargateRuntimeEvidence.Load(configuration, Evidence, "separate", "AROAEXAMPLEHOST000001")
            .ForProfile("linux-shell"));
    }
}
