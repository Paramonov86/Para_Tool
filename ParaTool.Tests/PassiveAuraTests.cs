using Xunit;
using ParaTool.Core.Artifacts;

namespace ParaTool.Tests;

public class PassiveAuraTests
{
    private static string? Radius(string statusId) => statusId switch
    {
        "AURA_OF_PROTECTION" => "3",
        _ => null
    };

    [Fact]
    public void Passive_ApplyingAuraStatus_ReportsRadius()
    {
        Assert.Equal("3", PassiveAura.FindRadius("ApplyStatus(AURA_OF_PROTECTION,100,-1)", Radius));
    }

    [Fact]
    public void Passive_ApplyingPlainStatus_IsNotAnAura()
    {
        Assert.Null(PassiveAura.FindRadius("ApplyStatus(BLESSED,100,-1)", Radius));
        Assert.Null(PassiveAura.FindRadius("", Radius));
    }

    [Fact]
    public void Passive_WithSeveralFunctors_FindsTheAuraOne()
    {
        Assert.Equal("3", PassiveAura.FindRadius(
            "IF(Enemy()):ApplyStatus(BLESSED,100,1);ApplyStatus(AURA_OF_PROTECTION,100,-1)", Radius));
    }
}
