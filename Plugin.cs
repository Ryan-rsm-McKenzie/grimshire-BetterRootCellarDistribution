using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace BetterRootCellarDistribution;

internal static class InventorySlotExt
{
    public static int CaloricItemValue(this Inventory.Slot self) => self.itemReference.CaloricValue;

    public static int CaloricStackValue(this Inventory.Slot self) => self.CaloricItemValue() * self.GetStackAmount();

    public static bool IsPerishable(this Inventory.Slot self) => self.itemReference.decayRate != 0;

    public static bool IsNonPerishable(this Inventory.Slot self) => !self.IsPerishable();

    public static float DaysToPerish(this Inventory.Slot self) => self.spoilageAverageAmount / self.itemReference.decayRate;
}

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static new ManualLogSource Logger;

    private void Awake()
    {
        Logger = base.Logger;
        Logger.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} is loaded!");

        var assembly = Assembly.GetExecutingAssembly();
        Harmony harmony = new(MyPluginInfo.PLUGIN_GUID);
        harmony.PatchAll(assembly);
    }
}

internal class FoodComp : IComparer<Inventory.Slot>
{
    public int Compare(Inventory.Slot l, Inventory.Slot r)
    {
        return (l.IsNonPerishable(), r.IsNonPerishable()) switch
        {
            (true, true) => 0,
            (true, false) => 1,
            (false, true) => -1,
            (false, false) => l.DaysToPerish().CompareTo(r.DaysToPerish()),
        };
    }
}

[HarmonyPatch(typeof(RootCellarManager))]
[HarmonyPatch(nameof(RootCellarManager.UpdateFood))]
[HarmonyPriority(Priority.Last)]
public static class UpdateFoodPatch
{
    public static bool Prefix(RootCellarManager __instance)
    {
        var cellar = __instance.GetInv();
        var food = cellar
            .Items
            .Where((x) => x.itemReference is not null && x.GetStackAmount() > 0)
            .OrderBy((x) => x, new FoodComp());

        Queue<Inventory.Slot> omnivore = new();
        Queue<Inventory.Slot> carnivore = new();
        Queue<Inventory.Slot> herbivore = new();
        foreach (var item in food)
        {
            if (item.itemReference.HasFlag(ItemFlags.proteinFoodSource | ItemFlags.vegetarianFoodSource))
            {
                omnivore.Enqueue(item);
            }
            else if (item.itemReference.HasFlag(ItemFlags.proteinFoodSource))
            {
                carnivore.Enqueue(item);
            }
            else if (item.itemReference.HasFlag(ItemFlags.vegetarianFoodSource))
            {
                herbivore.Enqueue(item);
            }
        }

        var consumed = __instance.ConsumedLastNightIvn;
        int hunger = RootCellarManager.GetDailyConsumptionRate() / 2;
        int calories(Queue<Inventory.Slot> q) => q.Sum((x) => x.CaloricStackValue());
        var (first, last) = calories(carnivore) <= calories(herbivore) ? (carnivore, herbivore) : (herbivore, carnivore);
        void eat(Queue<Inventory.Slot> specific)
        {
            int eaten = 0;
            while (eaten < hunger && (specific.Count > 0 || omnivore.Count > 0))
            {
                var category = (specific.Count > 0, omnivore.Count > 0) switch
                {
                    (true, true) => specific.Peek().DaysToPerish() <= omnivore.Peek().DaysToPerish() ? specific : omnivore,
                    (true, _) => specific,
                    _ => omnivore
                };
                var eating = category.Peek();
                int itemsNeeded = (int)Math.Ceiling((hunger - eaten) / (double)eating.CaloricItemValue());
                int itemsConsumed = Math.Max(Math.Min(itemsNeeded, eating.GetStackAmount()), 1);
                if (itemsConsumed == eating.GetStackAmount())
                {
                    category.Dequeue();
                }
                var item = eating.itemReference;
                eaten += item.CaloricValue * itemsConsumed;
                cellar.RemoveItemAmount(item, itemsConsumed);
                consumed.AddItem(item, 1, itemsConsumed);
            }
        }
        eat(first);
        eat(last);

        PersistentInventoryManager.UpdateInvSpoilage(cellar, isRootCellar: true);
        return false;
    }
}
