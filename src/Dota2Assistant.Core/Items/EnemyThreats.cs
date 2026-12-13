namespace Dota2Assistant.Core.Items;

/// <summary>What an enemy hero brings that certain items answer.</summary>
public enum Threat
{
    Invisible,      // goes invisible: needs detection
    MagicBurst,     // heavy magic damage
    Disables,       // long stuns/hexes
    Silences,
    Healing,        // strong healing or regeneration
    Evasion,
    Illusions,      // illusions or summons
    PhysicalBurst,  // right-click carries that kill fast
    Mobility,       // blinks/escapes away
    Passives,       // key passive abilities (Break counters them)
    Buffs,          // strong dispellable buffs
}

/// <summary>
/// Hand-maintained list of what each hero brings. Keys are the GSI/OpenDota names without
/// "npc_dota_hero_". Not exhaustive: heroes not listed simply add no threats.
/// </summary>
public static class EnemyThreats
{
    public static readonly IReadOnlyDictionary<string, Threat[]> ByHero = new Dictionary<string, Threat[]>
    {
        ["abaddon"] = [Threat.Healing, Threat.Buffs],
        ["alchemist"] = [Threat.Healing, Threat.PhysicalBurst],
        ["antimage"] = [Threat.Mobility, Threat.Illusions],
        ["bane"] = [Threat.Disables],
        ["beastmaster"] = [Threat.Disables, Threat.Illusions],
        ["bounty_hunter"] = [Threat.Invisible],
        ["brewmaster"] = [Threat.Evasion, Threat.Disables],
        ["bristleback"] = [Threat.Passives],
        ["broodmother"] = [Threat.Illusions, Threat.Invisible],
        ["chaos_knight"] = [Threat.Illusions, Threat.PhysicalBurst, Threat.Disables],
        ["chen"] = [Threat.Illusions, Threat.Healing],
        ["clinkz"] = [Threat.Invisible, Threat.PhysicalBurst],
        ["dazzle"] = [Threat.Healing, Threat.Buffs],
        ["death_prophet"] = [Threat.Silences, Threat.MagicBurst],
        ["doom_bringer"] = [Threat.Disables, Threat.Silences],
        ["drow_ranger"] = [Threat.Silences, Threat.PhysicalBurst],
        ["earthshaker"] = [Threat.Disables, Threat.MagicBurst],
        ["ember_spirit"] = [Threat.Mobility, Threat.MagicBurst],
        ["enigma"] = [Threat.Disables, Threat.Illusions],
        ["faceless_void"] = [Threat.Disables, Threat.PhysicalBurst, Threat.Passives],
        ["furion"] = [Threat.Illusions, Threat.Mobility],
        ["huskar"] = [Threat.Healing, Threat.MagicBurst],
        ["invoker"] = [Threat.MagicBurst, Threat.Disables, Threat.Invisible],
        ["juggernaut"] = [Threat.PhysicalBurst, Threat.Healing],
        ["legion_commander"] = [Threat.Disables, Threat.PhysicalBurst],
        ["leshrac"] = [Threat.MagicBurst],
        ["life_stealer"] = [Threat.Healing, Threat.PhysicalBurst, Threat.Buffs],
        ["lina"] = [Threat.MagicBurst, Threat.Disables],
        ["lion"] = [Threat.MagicBurst, Threat.Disables],
        ["lycan"] = [Threat.Illusions, Threat.PhysicalBurst],
        ["magnataur"] = [Threat.Disables],
        ["medusa"] = [Threat.PhysicalBurst],
        ["meepo"] = [Threat.Illusions, Threat.Mobility],
        ["mirana"] = [Threat.Invisible, Threat.Disables],
        ["monkey_king"] = [Threat.PhysicalBurst, Threat.Mobility],
        ["morphling"] = [Threat.Healing, Threat.Mobility],
        ["naga_siren"] = [Threat.Illusions, Threat.Disables],
        ["necrolyte"] = [Threat.Healing, Threat.MagicBurst],
        ["night_stalker"] = [Threat.Silences, Threat.PhysicalBurst],
        ["nyx_assassin"] = [Threat.Invisible, Threat.MagicBurst, Threat.Disables],
        ["ogre_magi"] = [Threat.Buffs, Threat.Disables],
        ["omniknight"] = [Threat.Healing, Threat.Buffs],
        ["oracle"] = [Threat.Healing, Threat.Buffs],
        ["phantom_assassin"] = [Threat.PhysicalBurst, Threat.Evasion, Threat.Passives],
        ["phantom_lancer"] = [Threat.Illusions, Threat.Mobility],
        ["puck"] = [Threat.Mobility, Threat.MagicBurst, Threat.Silences],
        ["pugna"] = [Threat.MagicBurst],
        ["queenofpain"] = [Threat.Mobility, Threat.MagicBurst],
        ["riki"] = [Threat.Invisible, Threat.Silences],
        ["shadow_shaman"] = [Threat.Disables],
        ["silencer"] = [Threat.Silences],
        ["skywrath_mage"] = [Threat.MagicBurst, Threat.Silences],
        ["slark"] = [Threat.Mobility, Threat.Healing, Threat.Passives],
        ["spectre"] = [Threat.Illusions, Threat.Passives],
        ["storm_spirit"] = [Threat.Mobility, Threat.MagicBurst],
        ["sven"] = [Threat.PhysicalBurst, Threat.Disables],
        ["templar_assassin"] = [Threat.PhysicalBurst, Threat.Invisible],
        ["terrorblade"] = [Threat.Illusions, Threat.PhysicalBurst],
        ["tidehunter"] = [Threat.Disables],
        ["tinker"] = [Threat.MagicBurst, Threat.Mobility],
        ["treant"] = [Threat.Invisible, Threat.Healing],
        ["troll_warlord"] = [Threat.PhysicalBurst, Threat.Buffs],
        ["ursa"] = [Threat.PhysicalBurst, Threat.Buffs],
        ["void_spirit"] = [Threat.Mobility, Threat.MagicBurst],
        ["warlock"] = [Threat.Healing, Threat.Disables],
        ["weaver"] = [Threat.Invisible, Threat.Mobility],
        ["witch_doctor"] = [Threat.MagicBurst, Threat.Disables],
        ["zuus"] = [Threat.MagicBurst],
    };

    public static IReadOnlyList<Threat> For(string heroName) =>
        ByHero.GetValueOrDefault(heroName.Replace("npc_dota_hero_", "")) ?? [];
}
