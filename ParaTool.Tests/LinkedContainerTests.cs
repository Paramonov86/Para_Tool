using ParaTool.Core.Artifacts;
using ParaTool.Core.Parsing;
using Xunit;

namespace ParaTool.Tests;

/// <summary>
/// A spell that names a linked container in SpellContainerID shows only inside that container,
/// so granting the spell alone leaves it invisible on the character.
/// </summary>
public class LinkedContainerTests
{
    private const string Stats = """
        new entry "Shout_Linked_Box"
        type "SpellData"
        data "SpellType" "Shout"
        data "SpellFlags" "IsLinkedSpellContainer;Temporary"

        new entry "Target_Linked_Child"
        type "SpellData"
        data "SpellType" "Target"
        data "SpellContainerID" "Shout_Linked_Box"

        new entry "Shout_Plain_Box"
        type "SpellData"
        data "SpellType" "Shout"
        data "ContainerSpells" "Target_Plain_Child"

        new entry "Target_Plain_Child"
        type "SpellData"
        data "SpellType" "Target"
        data "SpellContainerID" "Shout_Plain_Box"
        """;

    private static string BoostsFor(string spells)
    {
        var resolver = new StatsResolver();
        resolver.AddEntries(StatsParser.Parse(Stats));
        var art = new ArtifactDefinition { StatId = "TEST_Ring", StatType = "Armor", UsingBase = "ARM_Ring_A", LootPool = "Rings" };
        art.SpellsOnEquip = spells;
        var text = ArtifactCompiler.Compile(art, resolver: resolver).StatsText;
        return StatsParser.Parse(text).Last(e => e.Name == "TEST_Ring").Data["Boosts"];
    }

    [Fact]
    public void ChildOfLinkedContainer_GrantsTheContainerToo()
    {
        var boosts = BoostsFor("Target_Linked_Child");
        Assert.Contains("UnlockSpell(Target_Linked_Child)", boosts);
        Assert.Contains("UnlockSpell(Shout_Linked_Box)", boosts);
    }

    [Fact]
    public void ContainerListedTwice_IsGrantedOnce()
    {
        var boosts = BoostsFor("Target_Linked_Child;Shout_Linked_Box");
        Assert.Equal(1, boosts.Split("UnlockSpell(Shout_Linked_Box)").Length - 1);
    }

    [Fact]
    public void ChildOfPlainContainer_GrantsNothingExtra()
    {
        Assert.DoesNotContain("Shout_Plain_Box", BoostsFor("Target_Plain_Child"));
    }
}
