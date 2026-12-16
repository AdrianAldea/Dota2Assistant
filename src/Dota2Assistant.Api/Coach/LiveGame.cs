using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Api.Coach;

/// <summary>
/// Turns the live game into the inputs the features share, so the Items tab, the overlay, the tips and the coach's
/// answers all look at the same game the same way. Before this, each endpoint built its own item request.
/// </summary>
public static class LiveGame
{
    /// <summary>Items you have, as GSI names (item_blink), from every slot including the stash.</summary>
    public static List<string> OwnedItems(GameState? state) =>
        state?.Items?.Values.Where(i => !i.IsEmpty).Select(i => i.Name!).ToList() ?? [];

    /// <summary>
    /// Item suggestions request for the live game: your hero, gold, clock and items from Dota, the enemies from the
    /// saved draft and the enemy items seen on screen. Null when Dota hasn't reported a hero yet.
    /// </summary>
    /// <param name="goldStep">
    /// Gold is rounded down to this step. Gold changes every second; a coarser value lets a cached answer be reused.
    /// </param>
    public static ItemRequest? ItemRequest(GameState? state, DraftState draft, EnemyItemLog enemyItems, int goldStep = 1, int top = 6)
    {
        if (string.IsNullOrEmpty(state?.Hero?.Name)) return null;
        var step = Math.Max(1, goldStep);
        return new ItemRequest
        {
            Hero = state.Hero.Name,
            Gold = (state.Player?.Gold ?? 0) / step * step,
            GameTime = state.Map?.ClockTime ?? 0,
            OwnedItems = OwnedItems(state),
            Enemies = draft.Enemies,
            EnemyItems = enemyItems.ForSuggester(),
            Top = top,
        };
    }

    /// <summary>
    /// Your ultimate with Dota's description, e.g. "Duel: Legion Commander and the target enemy hero are forced to
    /// attack each other...". Taken from the abilities Dota reports (marked ultimate), else from the hero data.
    /// Null when the abilities haven't been downloaded.
    /// </summary>
    public static string? Ultimate(GameState? state, DotaDataRepository data)
    {
        var fromGame = state?.Abilities?.Values.FirstOrDefault(a => a.Ultimate == true)?.Name;
        var ability = (fromGame is null ? null : data.FindAbility(fromGame))
                      ?? (data.FindHero(state?.Hero?.Name ?? "") is { } hero ? data.GetAbilities(hero).FirstOrDefault(a => a.IsUltimate) : null);
        if (ability is null) return null;
        return ability.Description.Length > 0 ? $"{ability.Name}: {ability.Description}" : ability.Name;
    }
}
