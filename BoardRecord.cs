internal readonly record struct Move(int X, int Y);

internal sealed class BoardRecord
{
    public List<Move> Moves { get; } = [];
    public int Cursor { get; private set; }
    public int StoneAt(int x, int y)
    {
        for (var i = 0; i < Cursor; i++)
            if (Moves[i] == new Move(x, y)) return i % 2 + 1;
        return 0;
    }
    public bool Place(int x, int y)
    {
        // Review is read-only; return to the latest position to continue playing.
        if (Cursor != Moves.Count || x < 0 || x >= 15 || y < 0 || y >= 15 || StoneAt(x, y) != 0) return false;
        Moves.Add(new(x, y));
        Cursor++;
        return true;
    }
    public void Seek(int cursor) => Cursor = Math.Clamp(cursor, 0, Moves.Count);
    public void Append(Move move) { Moves.Add(move); Cursor = Moves.Count; }
    public void Clear() { Moves.Clear(); Cursor = 0; }
    public void Demo()
    {
        Clear();
        foreach (var move in new Move[] { new(7,7), new(8,7), new(8,6), new(6,8), new(6,7), new(7,6), new(9,5), new(7,8), new(5,7), new(8,8), new(9,7), new(10,7) })
            Place(move.X, move.Y);
    }
    public static void Check()
    {
        var r = new BoardRecord();
        void Require(bool ok) { if (!ok) throw new Exception("Board record check failed."); }
        Require(!r.Place(-1, 0) && !r.Place(15, 0));
        Require(r.Place(7, 7) && !r.Place(7, 7) && r.Place(8, 7));
        Require(r.StoneAt(7, 7) == 1 && r.StoneAt(8, 7) == 2);
        r.Seek(1);
        Require(r.StoneAt(8, 7) == 0 && !r.Place(9, 7) && r.Moves.Count == 2);
        r.Seek(999); Require(r.Cursor == 2 && r.Place(9, 7));
        r.Seek(-5); Require(r.Cursor == 0);
        r.Clear(); Require(r.Moves.Count == 0 && r.Cursor == 0);
        r.Demo(); Require(r.Cursor == 12);
    }
}
