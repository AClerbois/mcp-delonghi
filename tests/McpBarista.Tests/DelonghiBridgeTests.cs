using McpBarista;
using Xunit;

namespace McpBarista.Tests;

public class DelonghiBridgeTests
{
    [Fact]
    public void BeverageKeyMap_covers_entire_barista_menu()
    {
        foreach (var beverage in BaristaMachine.Menu)
        {
            Assert.True(
                DelonghiBridge.BeverageKeyMap.ContainsKey(beverage.Id),
                $"Mapping De'Longhi manquant pour la boisson « {beverage.Id} » " +
                "(ajoutez une entrée, éventuellement null, dans DelonghiBridge.BeverageKeyMap).");
        }
    }
}
