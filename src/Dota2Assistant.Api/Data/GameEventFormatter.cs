using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Data;

/// <summary>Describes game events with real hero and item names once the data is loaded.</summary>
public sealed class GameEventFormatter(DotaDataRepository data)
{
    public string Describe(GameEvent e) => e switch
    {
        HeroPicked p => $"Hero picked: {HeroName(p.HeroName)}",
        ItemAcquired a => $"Item acquired: {ItemName(a.ItemName)} ({a.Slot})",
        ItemLost l => $"Item gone: {ItemName(l.ItemName)} ({l.Slot})",
        _ => e.Describe(),
    };

    private string HeroName(string gsiName) => data.FindHero(gsiName)?.LocalizedName ?? gsiName;

    private string ItemName(string gsiName) => data.FindItem(gsiName)?.DisplayName ?? gsiName;
}
