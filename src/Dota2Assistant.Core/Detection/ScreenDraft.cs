using Dota2Assistant.Core.Draft;

namespace Dota2Assistant.Core.Detection;

/// <summary>Turns hero bar readings into the saved draft without undoing what the player changes by hand.</summary>
public sealed class ScreenDraft
{
    readonly Lock _lock = new();
    HashSet<int> _applied = [];
    HeroBarReading _sideSeen = HeroBarReading.Empty;

    public HeroBarReading LastReading { get; private set; } = HeroBarReading.Empty;
    public DateTimeOffset? LastReadingAt { get; private set; }

    /// <summary>Forget the last match, so the same heroes are filled in again.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _applied = [];
            _sideSeen = HeroBarReading.Empty;
        }
    }

    /// <param name="myTeam">2 = Radiant (left), 3 = Dire (right), from GSI. Null = use the side seen on screen.</param>
    /// <returns>The new draft, or null when there is nothing new to save.</returns>
    public DraftState? Apply(HeroBarReading reading, DraftState current, int? myTeam, int? myHeroId, DateTimeOffset now)
    {
        lock (_lock)
        {
            LastReadingAt = now;

            // The marks that show my side come and go, so remember them while the same heroes are on the same sides.
            if (reading.MySide is not null)
                _sideSeen = reading;
            else if (reading.Left.Intersect(_sideSeen.Left).Any() && reading.Right.Intersect(_sideSeen.Right).Any())
                reading = reading with { MySide = _sideSeen.MySide };
            LastReading = reading;

            var side = myTeam switch { 2 => BarSide.Left, 3 => BarSide.Right, _ => reading.MySide };
            var seen = reading.Left.Concat(reading.Right).ToHashSet();
            // Saved already: leave it alone, so a correction on the draft page stays.
            if (side is null || seen.Count == 0 || seen.IsSubsetOf(_applied))
                return null;

            var (mine, theirs) = side == BarSide.Left ? (reading.Left, reading.Right) : (reading.Right, reading.Left);
            var enemies = theirs.Select(Id).ToList();
            var allies = mine.Where(id => id != myHeroId).Select(Id).ToList();

            // Not all picked yet, or a portrait we couldn't read: keep the enemies that were already entered.
            if (enemies.Count < 5 && (reading.Layout == BarLayout.Pick || current.Enemies.Intersect(enemies).Any()))
                enemies.AddRange(current.Enemies.Where(e => !enemies.Contains(e) && !mine.Select(Id).Contains(e)).Take(5 - enemies.Count).ToList());

            _applied = seen;
            return current with { Enemies = enemies, Allies = allies, Source = "detected" };
        }
    }

    static string Id(int heroId) => heroId.ToString();
}