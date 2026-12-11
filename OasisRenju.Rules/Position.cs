namespace OasisRenju.Rules;

public readonly record struct Move([property: System.Text.Json.Serialization.JsonRequired] int X, [property: System.Text.Json.Serialization.JsonRequired] int Y)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPass => X == -1 && Y == -1;
    public static Move Pass => new(-1, -1);
}
public readonly record struct Verdict(bool Legal, bool Wins, string Reason);

/// <summary>15x15 Renju, fixed colours, centre-first simplified opening. Not Taraguchi-10.</summary>
public sealed class Position
{
    private static readonly (int X, int Y)[] Directions = [(1,0), (0,1), (1,1), (1,-1)];
    private readonly byte[] cells = new byte[225];
    public List<Move> Moves { get; } = [];
    public int Turn => Moves.Count % 2 + 1;
    public string? Result { get; private set; }
    private int passes;
    public int At(int x, int y) => Inside(x, y) ? cells[y * 15 + x] : -1;
    private static bool Inside(int x, int y) => x >= 0 && x < 15 && y >= 0 && y < 15;

    public Verdict Examine(Move move)
    {
        if (Result is not null) return new(false, false, "対局は終了しています");
        if (move.IsPass) return new(Moves.Count >= 3, false, Moves.Count >= 3 ? "" : "最初の3手はパスできません");
        if (!Inside(move.X, move.Y)) return new(false, false, "盤の外には置けません");
        if (At(move.X, move.Y) != 0) return new(false, false, "すでに石があります");
        if (Moves.Count == 0 && move != new Move(7, 7)) return new(false, false, "黒の初手は中央 H8 です");
        return ExamineStone(move.X, move.Y, Turn, new Dictionary<string, Verdict>());
    }

    public Verdict Play(Move move)
    {
        var verdict = Examine(move);
        if (!verdict.Legal) return verdict;
        int colour = Turn;
        if (move.IsPass) passes++;
        else { cells[move.Y * 15 + move.X] = (byte)colour; passes = 0; }
        Moves.Add(move);
        if (verdict.Wins) Result = colour == 1 ? "black-win" : "white-win";
        else if (passes == 2 || cells.All(c => c != 0)) Result = "draw";
        return verdict;
    }

    public Position Copy()
    {
        var copy = new Position { Result = Result, passes = passes };
        cells.CopyTo(copy.cells, 0);
        copy.Moves.AddRange(Moves);
        return copy;
    }

    public static Position FromMoves(IEnumerable<Move> moves)
    {
        var p = new Position();
        foreach (var move in moves)
        {
            var v = p.Play(move);
            if (!v.Legal) throw new FormatException($"Invalid move {p.Moves.Count + 1}: {v.Reason}");
        }
        return p;
    }

    private int Run(int x, int y, int dx, int dy, int colour)
    {
        int count = 1;
        foreach (int sign in new[] { -1, 1 })
            for (int n = 1; At(x + dx * n * sign, y + dy * n * sign) == colour; n++) count++;
        return count;
    }

    private Verdict ExamineStone(int x, int y, int colour, Dictionary<string, Verdict> memo)
    {
        string key = Convert.ToBase64String(cells) + $"/{x}/{y}";
        if (colour == 1 && memo.TryGetValue(key, out var cached)) return cached;
        cells[y * 15 + x] = (byte)colour;
        Verdict result;
        try
        {
            var lengths = Directions.Select(d => Run(x, y, d.X, d.Y, colour)).ToArray();
            // RIF 9.2: an exact five takes precedence over black's simultaneous forbidden shapes.
            if (lengths.Any(n => colour == 1 ? n == 5 : n >= 5)) result = new(true, true, "");
            else if (colour == 2) result = new(true, false, "");
            else if (lengths.Any(n => n >= 6)) result = new(false, false, "黒の長連です");
            else if (Fours(x, y).Count >= 2) result = new(false, false, "黒の四々です");
            else if (Threes(x, y, memo) >= 2) result = new(false, false, "黒の三々です");
            else result = new(true, false, "");
        }
        finally { cells[y * 15 + x] = 0; }
        if (colour == 1) memo[key] = result;
        return result;
    }

    // Identity is the four occupied points, not its completion points: an open four counts once.
    private HashSet<string> Fours(int x, int y)
    {
        var result = new HashSet<string>();
        foreach (var (dx, dy) in Directions)
        for (int start = -4; start <= 0; start++)
        {
            var stones = new List<int>(); var empty = new List<Move>();
            for (int i = start; i < start + 5; i++)
            {
                int px = x + i * dx, py = y + i * dy;
                if (At(px, py) == 1) stones.Add(py * 15 + px);
                else if (At(px, py) == 0) empty.Add(new(px, py));
            }
            if (stones.Count != 4 || empty.Count != 1) continue;
            var e = empty[0]; cells[e.Y * 15 + e.X] = 1;
            bool five = Run(e.X, e.Y, dx, dy, 1) == 5;
            cells[e.Y * 15 + e.X] = 0;
            if (five) result.Add(string.Join(",", stones.Order()));
        }
        return result;
    }

    private int Threes(int x, int y, Dictionary<string, Verdict> memo)
    {
        var result = new HashSet<string>();
        foreach (var (dx, dy) in Directions)
        for (int offset = -3; offset <= 3; offset++)
        {
            int ex = x + offset * dx, ey = y + offset * dy;
            if (At(ex, ey) != 0) continue;
            var identities = new HashSet<string>();
            cells[ey * 15 + ex] = 1;
            try
            {
                // A three must extend to a straight four containing the original move.
                for (int start = -3; start <= 0; start++)
                {
                    var points = Enumerable.Range(start, 4).Select(i => new Move(x + i * dx, y + i * dy)).ToArray();
                    if (!points.Contains(new(ex, ey)) || points.Any(p => At(p.X, p.Y) != 1)) continue;
                    int ax = x + (start - 1) * dx, ay = y + (start - 1) * dy;
                    int bx = x + (start + 4) * dx, by = y + (start + 4) * dy;
                    if (At(ax, ay) != 0 || At(bx, by) != 0) continue;
                    // Both ends must actually complete an exact five, not an overline.
                    if (At(ax - dx, ay - dy) == 1 || At(bx + dx, by + dy) == 1) continue;
                    identities.Add(string.Join(",", points.Where(p => p != new Move(ex, ey)).Select(p => p.Y * 15 + p.X).Order()));
                }
            }
            finally { cells[ey * 15 + ex] = 0; }
            if (identities.Count == 0) continue;
            // RIF 9.3: recursively reject extensions that themselves create forbidden double threes.
            // Each recursive call adds a stone; the recursion is finite and has no heuristic cutoff.
            var extension = ExamineStone(ex, ey, 1, memo);
            if (!extension.Legal || extension.Wins) continue;
            result.UnionWith(identities);
            if (result.Count >= 2) return result.Count;
        }
        return result.Count;
    }

    public Move PickLegalMove(Random random)
    {
        if (Result is not null) throw new InvalidOperationException("Game is over.");
        if (Moves.Count == 0) return new(7, 7);
        var candidates = Enumerable.Range(0, 225).Where(i => cells[i] == 0).ToList();
        random.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(candidates));
        // Play near existing stones for a compact board; strength is deliberately minimal.
        var near = candidates.Where(i => Moves.Any(m => !m.IsPass && Math.Abs(m.X - i % 15) <= 2 && Math.Abs(m.Y - i / 15) <= 2)).ToHashSet();
        foreach (int i in candidates.Where(near.Contains).Concat(candidates.Where(i => !near.Contains(i))))
        {
            var move = new Move(i % 15, i / 15);
            if (Examine(move).Legal) return move;
        }
        return Move.Pass;
    }
}
