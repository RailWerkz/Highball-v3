using System.Runtime.InteropServices;

namespace Highball.World;

/// Where the painted tiles' ground cells (TileEdits.Pack) are in the GPU's buffer of them (TerrainCover, cover.glsl): only the squares of
/// a tile (Side cells, 128 m) that have anything in them are held, a slot of the buffer each, and a tile has a slot more for its table:
/// which slot each of its squares is in (counting from 1; 0: nothing there), rows north to south. Track crosses a tile in a strip, so
/// most of one's squares are empty.
///
/// It says what's to be copied where (Data, Writes) and how much room there has to be (Capacity); the copying's TerrainCover's.
/// Slots given back are used again; the room's cut down (Compact) once most of it's empty.
public sealed class PaintSquares
{
    /// Cells a side of a square, squares a side of a tile, and a slot's words and bytes.
    public const int Side = 64, Across = TileEdits.GroundCells / Side, SlotWords = Side * Side * TileEdits.Words;
    public const long SlotBytes = SlotWords * 4L;

    private const int Least = 64, RowWords = Side * TileEdits.Words, TileRowWords = TileEdits.GroundCells * TileEdits.Words;

    private sealed class Held
    {
        public int Table;
        public readonly uint[] Squares = new uint[Across * Across];
    }

    private readonly Dictionary<Tile, Held> _tiles = [];
    private readonly Stack<int> _free = new();
    private int _round;

    /// How many slots the buffer has to have, and how many are taken.
    public int Capacity { get; private set; }
    public int Used { get; private set; }

    /// What's to be copied up: from a word of Data, to a word of the buffer, so many words.
    public readonly record struct Write(int From, long To, int Count);
    public List<uint> Data { get; } = [];
    public List<Write> Writes { get; } = [];

    /// The copies made: nothing more waiting.
    public void Written()
    {
        Data.Clear();
        Writes.Clear();
    }

    /// A tile's cells with only its squares that have anything in them: which those are, and their cells one after another.
    public sealed record Packed(int[] Squares, uint[] Words);

    /// A whole tile's cells (TileEdits.Pack's) sorted into squares.
    public static Packed Sort(ReadOnlySpan<uint> cells)
    {
        var squares = new List<int>();
        for (var square = 0; square < Across * Across; square++)
            for (var row = 0; row < Side; row++)
                if (Any(cells.Slice(Row(square, row), RowWords)))
                {
                    squares.Add(square);
                    break;
                }

        var words = new uint[squares.Count * SlotWords];
        for (var k = 0; k < squares.Count; k++)
            for (var row = 0; row < Side; row++)
                cells.Slice(Row(squares[k], row), RowWords).CopyTo(words.AsSpan(k * SlotWords + row * RowWords));
        return new Packed([.. squares], words);
    }

    /// Where a square's row starts in a whole tile's cells.
    private static int Row(int square, int row) => (square / Across * Side + row) * TileRowWords + square % Across * RowWords;

    /// Whether any cell has any paint, vegetation or shaping (which materials there are none of says nothing).
    private static bool Any(ReadOnlySpan<uint> cells)
    {
        for (var k = 0; k < cells.Length; k += TileEdits.Words)
            if ((cells[k] | cells[k + 2]) != 0)
                return true;
        return false;
    }

    /// Which slot a tile's table is in (counting from 1; 0: the tile's not held).
    public uint TableOf(Tile tile) => _tiles.TryGetValue(tile, out var held) ? (uint)held.Table + 1 : 0;

    /// A tile not held yet taken in, sorted.
    public void Put(Tile tile, Packed packed)
    {
        var held = new Held { Table = Take() };
        for (var k = 0; k < packed.Squares.Length; k++)
        {
            var slot = Take();
            held.Squares[packed.Squares[k]] = (uint)slot + 1;
            Copy(packed.Words.AsSpan(k * SlotWords, SlotWords), slot);
        }

        _tiles[tile] = held;
        Copy(held.Squares, held.Table);
    }

    /// A held tile's rows from z0 on as they are now (cells: whole rows of the tile). A square that had nothing in it gets a slot once
    /// something is, the rest of it empty.
    public void PutRows(Tile tile, int z0, ReadOnlySpan<uint> cells)
    {
        var (held, last, gained) = (_tiles[tile], z0 + cells.Length / TileRowWords - 1, false);
        for (var down = z0 / Side; down <= last / Side; down++)
        {
            var (from, to) = (Math.Max(z0, down * Side), Math.Min(last, down * Side + Side - 1));
            for (var across = 0; across < Across; across++)
            {
                var square = down * Across + across;
                var had = held.Squares[square];
                if (had == 0)
                {
                    var any = false;
                    for (var z = from; z <= to && !any; z++)
                        any = Any(cells.Slice((z - z0) * TileRowWords + across * RowWords, RowWords));
                    if (!any)
                        continue;
                    held.Squares[square] = (uint)Take() + 1;
                    gained = true;
                }

                var (slot, start) = ((int)held.Squares[square] - 1, Data.Count);
                var (first, end) = had == 0 ? (down * Side, down * Side + Side - 1) : (from, to);
                CollectionsMarshal.SetCount(Data, start + (end - first + 1) * RowWords);
                var into = CollectionsMarshal.AsSpan(Data)[start..];
                into.Clear();
                for (var z = from; z <= to; z++)
                    cells.Slice((z - z0) * TileRowWords + across * RowWords, RowWords).CopyTo(into[((z - first) * RowWords)..]);
                Writes.Add(new Write(start, slot * (long)SlotWords + (first - down * Side) * RowWords, into.Length));
            }
        }

        if (gained)
            Copy(held.Squares, held.Table);
    }

    /// A tile let go: what gives its slots back, to be run once the frames reading them are done.
    public Action Drop(Tile tile)
    {
        _tiles.Remove(tile, out var held);
        int[] slots = [held!.Table, .. held.Squares.Where(s => s != 0).Select(s => (int)s - 1)];
        Used -= slots.Length;
        var round = _round;
        return () =>
        {
            // (Not after the slots have been numbered again: they weren't among those kept.)
            if (round != _round)
                return;
            foreach (var slot in slots)
                _free.Push(slot);
        };
    }

    /// Whether there's far more room than what's held needs.
    public bool Roomy => Capacity > Least * 4 && Used < Capacity / 3;

    /// The room cut to what's held and a quarter more: every slot kept moved to a place in a new buffer (From in the old, To in the
    /// new), and the tables written again. Before anything else is put or copied this frame.
    public List<(int From, int To)> Compact()
    {
        var moves = new List<(int, int)>();
        foreach (var held in _tiles.Values)
        {
            held.Table = moves.Count;
            moves.Add((-1, held.Table));
            for (var k = 0; k < held.Squares.Length; k++)
                if (held.Squares[k] is > 0 and var slot)
                {
                    held.Squares[k] = (uint)moves.Count + 1;
                    moves.Add(((int)slot - 1, moves.Count));
                }

            Copy(held.Squares, held.Table);
        }

        _round++;
        _free.Clear();
        Capacity = Math.Max(Least, Used + Used / 4);
        for (var slot = Capacity - 1; slot >= Used; slot--)
            _free.Push(slot);
        moves.RemoveAll(m => m.Item1 < 0);
        return moves;
    }

    private int Take()
    {
        if (_free.Count == 0)
        {
            var more = Math.Max(Least, Capacity + Capacity / 2);
            for (var slot = more - 1; slot >= Capacity; slot--)
                _free.Push(slot);
            Capacity = more;
        }

        Used++;
        return _free.Pop();
    }

    private void Copy(ReadOnlySpan<uint> words, int slot)
    {
        Writes.Add(new Write(Data.Count, slot * (long)SlotWords, words.Length));
        Data.AddRange(words);
    }
}
