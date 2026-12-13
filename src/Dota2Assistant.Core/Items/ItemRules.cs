namespace Dota2Assistant.Core.Items;

/// <summary>
/// An item that answers a threat. <paramref name="Weight"/> is how strong an answer it is (0..1);
/// <paramref name="AnyHero"/> marks items that make sense on almost any hero, so they are not
/// penalised when the hero rarely buys them.
/// </summary>
public sealed record ItemAnswer(string ItemKey, double Weight, bool AnyHero = false);

/// <summary>Which items answer which threat. Item keys are OpenDota keys (no "item_" prefix).</summary>
public static class ItemRules
{
    public static readonly IReadOnlyDictionary<Threat, ItemAnswer[]> Answers = new Dictionary<Threat, ItemAnswer[]>
    {
        [Threat.Invisible] =
        [
            new("dust", 1.0, AnyHero: true),
            new("ward_sentry", 0.9, AnyHero: true),
            new("gem", 0.7, AnyHero: true),
        ],
        [Threat.MagicBurst] =
        [
            new("black_king_bar", 1.0, AnyHero: true),
            new("pipe", 0.8),
            new("glimmer_cape", 0.8),
            new("eternal_shroud", 0.7),
        ],
        [Threat.Disables] =
        [
            new("black_king_bar", 1.0, AnyHero: true),
            new("lotus_orb", 0.6),
            new("aeon_disk", 0.5),
            new("sphere", 0.5),
        ],
        [Threat.Silences] =
        [
            new("manta", 0.8),
            new("cyclone", 0.7),
            new("lotus_orb", 0.6),
            new("black_king_bar", 0.6, AnyHero: true),
        ],
        [Threat.Healing] =
        [
            new("spirit_vessel", 1.0),
            new("shivas_guard", 0.6),
            new("skadi", 0.6),
        ],
        [Threat.Evasion] =
        [
            new("monkey_king_bar", 1.0),
            new("bloodthorn", 0.7),
        ],
        [Threat.Illusions] =
        [
            new("bfury", 0.8),
            new("mjollnir", 0.8),
            new("shivas_guard", 0.6),
            new("radiance", 0.6),
            new("crimson_guard", 0.5),
        ],
        [Threat.PhysicalBurst] =
        [
            new("ghost", 0.8, AnyHero: true),
            new("heavens_halberd", 0.7),
            new("blade_mail", 0.6),
            new("shivas_guard", 0.6),
            new("crimson_guard", 0.6),
            new("assault", 0.5),
        ],
        [Threat.Mobility] =
        [
            new("orchid", 0.8),
            new("sheepstick", 0.8),
            new("abyssal_blade", 0.7),
            new("gungir", 0.7),
        ],
        [Threat.Passives] =
        [
            new("silver_edge", 1.0),
        ],
        [Threat.Buffs] =
        [
            new("nullifier", 0.9),
            new("diffusal_blade", 0.6),
        ],
    };

    public static string Describe(Threat t) => t switch
    {
        Threat.Invisible => "invisible",
        Threat.MagicBurst => "magic damage",
        Threat.Disables => "disables",
        Threat.Silences => "silences",
        Threat.Healing => "healing",
        Threat.Evasion => "evasion",
        Threat.Illusions => "illusions/summons",
        Threat.PhysicalBurst => "physical burst",
        Threat.Mobility => "escapes",
        Threat.Passives => "passives",
        Threat.Buffs => "buffs to dispel",
        _ => t.ToString(),
    };
}
