using NumVec2 = System.Numerics.Vector2;

namespace POE2Radar.Core.Game;

/// <summary>
/// Remembers the explosives the player placed and follows the detonation along them. The client only lists
/// explosives near the player and removes each one when it blows up (live 2026-12-29), so an absence counts
/// only at close range; everything earlier in the same chain must then have blown up as well.
/// </summary>
public sealed class ExpeditionTrail
{
    /// <summary>One placed explosive. <paramref name="Parent"/> indexes the previous link, -1 = the detonator.</summary>
    public readonly record struct Point(uint Id, NumVec2 Grid, int Parent, bool Exploded);

    // Explosives came and went at 130-170 cells as the player moved, so stay well inside that.
    public const float SureRange = 100f;
    private const int MissesNeeded = 2;

    private sealed class Entry { public NumVec2 Grid; public int Misses; public bool Exploded; }
    private readonly SortedDictionary<uint, Entry> _entries = new();   // ids ascend in placement order

    public void Reset() => _entries.Clear();

    /// <param name="pickedUp">The explosive counter shows one was taken back, so a nearby absence is not an explosion.</param>
    public IReadOnlyList<Point> Update(bool pickedUp, NumVec2 detonator, float range, NumVec2 player,
        IEnumerable<(uint Id, NumVec2 Grid)> visible)
    {
        var seen = new HashSet<uint>();
        foreach (var (id, grid) in visible)
        {
            seen.Add(id);
            if (!_entries.TryGetValue(id, out var entry)) _entries[id] = entry = new Entry();
            entry.Grid = grid;
            entry.Misses = 0;
        }
        List<uint>? removed = null;
        foreach (var (id, entry) in _entries)
        {
            if (seen.Contains(id) || entry.Exploded || NumVec2.Distance(entry.Grid, player) > SureRange) continue;
            if (++entry.Misses < MissesNeeded) continue;
            if (pickedUp) (removed ??= new()).Add(id);
            else entry.Exploded = true;
        }
        if (removed != null) foreach (var id in removed) _entries.Remove(id);

        var ids = _entries.Keys.ToArray();
        var entries = _entries.Values.ToArray();
        var parents = new int[ids.Length];
        for (var i = 0; i < ids.Length; i++) parents[i] = FindParent(entries, i, detonator, range * 1.1f);
        for (var i = ids.Length - 1; i >= 0; i--)   // parents always precede their children
            if (entries[i].Exploded && parents[i] >= 0) entries[parents[i]].Exploded = true;

        var points = new Point[ids.Length];
        for (var i = 0; i < ids.Length; i++) points[i] = new Point(ids[i], entries[i].Grid, parents[i], entries[i].Exploded);
        return points;
    }

    // Normally the previous explosive; when that is out of reach a new branch started, so take the nearest link.
    private static int FindParent(Entry[] entries, int index, NumVec2 detonator, float reach)
    {
        var grid = entries[index].Grid;
        if (index > 0 && NumVec2.Distance(entries[index - 1].Grid, grid) <= reach) return index - 1;
        var best = -1;
        var bestDistance = NumVec2.DistanceSquared(detonator, grid);
        for (var i = 0; i < index; i++)
        {
            var distance = NumVec2.DistanceSquared(entries[i].Grid, grid);
            if (distance < bestDistance) { best = i; bestDistance = distance; }
        }
        return best;
    }
}
