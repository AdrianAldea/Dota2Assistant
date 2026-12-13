using Dota2Assistant.Core.Gsi;

namespace Dota2Assistant.Core.State;

public static class GameStateDiff
{
    /// <summary>Returns the events that happened between <paramref name="previous"/> and <paramref name="current"/>.</summary>
    public static IReadOnlyList<GameEvent> Compare(GameState? previous, GameState current)
    {
        var events = new List<GameEvent>();

        var oldPhase = previous?.Map?.GameState;
        var newPhase = current.Map?.GameState;
        if (!string.IsNullOrEmpty(newPhase) && newPhase != oldPhase)
            events.Add(new MatchPhaseChanged(oldPhase, newPhase));

        var newHero = current.Hero?.Name;
        if (!string.IsNullOrEmpty(newHero) && newHero != previous?.Hero?.Name)
            events.Add(new HeroPicked(newHero));

        var oldLevel = previous?.Hero?.Level ?? 0;
        var newLevel = current.Hero?.Level ?? 0;
        if (newLevel > oldLevel && oldLevel > 0)
            events.Add(new HeroLeveledUp(newLevel));

        events.AddRange(CompareItems(previous?.Items, current.Items));
        return events;
    }

    // Compares by item name across the whole inventory, so moving an item between
    // slots does not count as losing and re-buying it.
    private static IEnumerable<GameEvent> CompareItems(
        Dictionary<string, ItemState>? previous, Dictionary<string, ItemState>? current)
    {
        if (current is null)
            yield break;

        var oldItems = Owned(previous);
        var newItems = Owned(current);

        foreach (var (slot, name) in newItems)
        {
            if (!RemoveOne(oldItems, name))
                yield return new ItemAcquired(slot, name);
        }

        // Whatever is left in oldItems no longer exists in the new inventory.
        foreach (var (slot, name) in oldItems)
            yield return new ItemLost(slot, name);
    }

    private static List<(string Slot, string Name)> Owned(Dictionary<string, ItemState>? items) =>
        items is null
            ? []
            : items.Where(kv => !kv.Value.IsEmpty)
                   .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                   .Select(kv => (kv.Key, kv.Value.Name!))
                   .ToList();

    private static bool RemoveOne(List<(string Slot, string Name)> items, string name)
    {
        var index = items.FindIndex(i => i.Name == name);
        if (index < 0) return false;
        items.RemoveAt(index);
        return true;
    }
}
