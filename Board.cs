namespace SpireRoamer;

public enum Kind { Battle, Elite, Chest, Shop, Rest, Gate, Empty, Event, Start }

public sealed class Board
{
    public const int Center = 60;
    public readonly Kind[] Rooms = new Kind[121];
    public readonly HashSet<int> Hidden = [];
    public readonly Dictionary<int, int> Links = [];
    public List<int> Path { get; private set; } = [];
    public int Position => Path.LastOrDefault(Center);
    public int Left { get; private set; } = 23;
    public bool Rescued { get; private set; }
    public static int Zone(int i)
    {
        int x = i % 11 - 5, y = i / 11 - 5;
        return x * y == 0 || Math.Abs(x * y) == 1 ? -1 : (x > 0 ? 1 : 0) + (y > 0 ? 2 : 0);
    }
    public static bool Outer(int i) => Math.Max(Math.Abs(i % 11 - 5), Math.Abs(i / 11 - 5)) > 2;
    public static IEnumerable<int> Near(int i)
    {
        if (i >= 11) yield return i - 11;
        if (i < 110) yield return i + 11;
        if (i % 11 != 0) yield return i - 1;
        if (i % 11 != 10) yield return i + 1;
    }
    public bool Hard { get; }
    public bool Danger => Hard && Left <= 10;
    Board? knowledge;

    public Board(string seed, int act = 1, bool hard = false)
    {
        Hard = hard;
        int hash = 17;
        foreach (char c in seed) hash = unchecked(hash * 31 + c);
        var random = new Random(hash);
        int[] Shuffle(IEnumerable<int> items)
        {
            var a = items.ToArray();
            random.Shuffle(a);
            return a;
        }
        int[] zones = [0, 1, 2, 3];
        var all = Enumerable.Range(0, 121);
        var free = zones.Select(q => Shuffle(all.Where(i => Zone(i) == q)).ToList()).ToArray();
        int Put(int q, Kind k, Func<int, bool>? filter = null)
        {
            int i = free[q].First(filter ?? (_ => true));
            free[q].Remove(i);
            Rooms[i] = k;
            return i;
        }
        var gates = Shuffle(zones.Select(q => Put(q, Kind.Gate, i => Math.Abs(i % 11 - 5) + Math.Abs(i / 11 - 5) >= 7)));
        for (int j = 0; j < 4; j++) Links[gates[j]] = gates[j ^ 1];
        int Draw(params int[] weights)
        {
            int roll = random.Next(weights.Sum());
            for (int j = 0; ; j++) if ((roll -= weights[j]) < 0) return j;
        }
        int elites = 5 + (act switch
        {
            1 => Draw(3,27,50,19,1),
            2 => Draw(2,23,50,23,2),
            _ => Draw(1,19,50,27,3)
        });
        int chests = 2 + (act switch
        {
            1 => Draw(1,19,53,25,2),
            2 => Draw(3,44,106,44,3),
            _ => Draw(2,25,53,19,1)
        });
        int shops = 1 + Draw(2,20,56,20,2);
        int rests = 3 + Draw(3,19,53,25);
        int battles = 25 + Draw(2,4,7,11,16,20,16,11,7,4,2);
        int hiddenElite = Draw(elites == 9 ? 0 : 15,70,elites == 5 ? 0 : 15);
        int hiddenChest = Draw(20,60,20);
        int hiddenShop = Draw(20,shops > 1 ? 70 : 0,shops > 2 ? 10 : 0);
        int hiddenRest = Draw(15,70,15);

        int[] elite = [1,1,1,1], camp = new int[4], chest = new int[4], shop = new int[4];
        int[] count = [1,1,1,1];
        foreach (int q in Shuffle(zones).Take(elites - hiddenElite - 4)) { elite[q]++; count[q]++; }
        for (int n = 0; n < rests - hiddenRest; n++)
        {
            bool pair = !hard && n < elites - hiddenElite;
            int q = Shuffle(zones).Where(q => camp[q] < (pair ? elite[q] : 2)).MinBy(q => count[q]);
            camp[q]++; count[q]++;
        }
        bool Separate(int i, Kind kind) => !Near(i).Any(a => Rooms[a] == kind);
        foreach (int q in zones)
        {
            bool Site(int i) => free[q].Contains(i) && Separate(i, Kind.Rest);
            for (int j = 0; j < elite[q]; j++)
            {
                bool pair = !hard && j < camp[q];
                int e = Put(q, Kind.Elite, i => Outer(i) && Separate(i, Kind.Elite) && (!pair || Near(i).Any(Site)));
                if (pair) Put(q, Kind.Rest, i => Near(e).Contains(i) && Site(i));
            }
            for (int j = hard ? 0 : elite[q]; j < camp[q]; j++) Put(q, Kind.Rest, Site);
        }
        void Public(Kind kind, int total, int[] used, int limit)
        {
            for (int j = 0; j < total; j++)
            {
                int q = Shuffle(zones).First(q => used[q] < limit && count[q] < count.Min() + 3);
                bool checkDiagonals = kind == Kind.Shop || hard;
                Put(q, kind, i => (kind != Kind.Chest || Outer(i)) && Separate(i, kind) &&
                    (!checkDiagonals || !Near(i).SelectMany(Near).Any(a => Rooms[a] == kind && Math.Abs(a % 11 - i % 11) == 1)));
                used[q]++; count[q]++;
            }
        }
        Public(Kind.Chest, chests - hiddenChest, chest, 3);
        Public(Kind.Shop, shops - hiddenShop, shop, 2);
        void Hide(Kind kind, int total, int[] used, int limit)
        {
            for (int j = 0; j < total; j++)
            {
                if (hard && random.Next(10) >= (kind is Kind.Elite or Kind.Shop ? 6 : 4)) continue;
                int q = Shuffle(zones).First(q => used[q] < limit);
                Hidden.Add(Put(q, kind, kind is Kind.Elite or Kind.Chest ? Outer : null));
                used[q]++;
            }
        }
        Hide(Kind.Elite, hiddenElite, elite, 3);
        Hide(Kind.Chest, hiddenChest, chest, 3);
        Hide(Kind.Shop, hiddenShop, shop, 2);
        Hide(Kind.Rest, hiddenRest, camp, 3);
        Rooms[Center] = Kind.Start;
        var pool = Shuffle(all.Where(i => Rooms[i] == Kind.Battle && !Near(Center).Contains(i)));
        for (int n = battles - 4; n < pool.Length; n++) Rooms[pool[n]] = n < 55 - 4 ? Kind.Event : Kind.Empty;
    }

    public bool Visible(int i) => i == Center || Path.Contains(i) ||
        (!Hidden.Contains(i) && Rooms[i] is >= Kind.Elite and <= Kind.Gate) ||
        Near(i).Any(a => a == Center || Path.Contains(a));

    // Reconstruct explored sight from the actual path, including after reload.
    public bool Scouted(int i) => Rooms[i] == Kind.Battle && InSight(i);
    public bool InSight(int i) =>
        (Distance(Center, i) <= 2 || Path.Any(a => Distance(a, i) <= 2));

    static int Distance(int a, int b) => Math.Abs(a % 11 - b % 11) + Math.Abs(a / 11 - b / 11);

    public int Cost(int i) => Hard && Rooms[i] == Kind.Chest && (knowledge == null || knowledge.Visible(i)) ? 2 : 1;
    internal bool IsRescue(int i) => Near(Center).Contains(i) && !Near(Position).Contains(i) && Cost(i) == 1;

    public Dictionary<int, int> Choices() => Choices(Left);

    Dictionary<int, int> Choices(int budget)
    {
        Dictionary<int, int> moves = [];
        if (budget <= 0) return moves;
        foreach (int i in Near(Position)) if (i != Center && !Path.Contains(i) && Cost(i) <= budget) moves[i] = Cost(i);
        if (budget >= 2 && Links.TryGetValue(Position, out int dest) && !Path.Contains(dest)) moves[dest] = 2;
        if (moves.Count == 0 && !Rescued && budget >= 2)
            foreach (int i in Near(Center)) if (!Path.Contains(i)) moves[i] = 2;
        return moves;
    }
    public HashSet<int> Flights()
    {
        // Backtrack for free along the explored route, then take one new edge.
        if (Left <= 0 || Path.Count == 0) return [];
        var found = new HashSet<int>(Near(Center));
        foreach (int cell in Path) found.UnionWith(Near(cell));
        found.Remove(Center);
        found.ExceptWith(Path);
        found.ExceptWith(Choices().Keys);
        if (Hard && Left == 1) found.RemoveWhere(i => Cost(i) > Left);
        return found;
    }

    internal Board Draft()
    {
        var draft = Copy();
        draft.knowledge = this;
        return draft;
    }

    public Board Copy()
    {
        var b = (Board)MemberwiseClone();
        b.Path = [.. Path];
        return b;
    }

    public const int Fare = 42;
    public int GoldExit => Left > 0 && Links.TryGetValue(Position, out int exit) && !Path.Contains(exit) ? exit : -1;

    public void Move(int i, bool fly = false, bool pay = false)
    {
        if (pay && (i < 0 || GoldExit != i)) throw new InvalidOperationException("Invalid paid gate");
        int cost = pay ? 0 : fly && Flights().Contains(i) ? Cost(i) : Choices()[i];
        Apply(i, cost);
    }

    // Replay the whole draft even when a newly revealed chest puts its tail over budget.
    internal bool RestoreMove(int i, bool paid)
    {
        bool flight = !Choices(Math.Max(2, Left)).TryGetValue(i, out int cost);
        Apply(i, paid ? 0 : flight ? Cost(i) : cost);
        return flight && !paid;
    }

    void Apply(int i, int cost)
    {
        if (cost == 2 && IsRescue(i)) Rescued = true;
        Left -= cost;
        Path.Add(i);
    }
}

public sealed class Route(Board board)
{
    public List<int> Cells { get; } = [];
    public Board Preview { get; private set; } = board.Draft();
    public HashSet<int> Paid { get; } = [];
    public List<int> Remaining { get; } = [];
    public bool OverBudget => Preview.Left < 0 || Cells.Count > 0 && Paid.Contains(Cells[^1]) && Preview.Left == 0;
    public int Used { get; private set; }
    public bool AtRescue => Preview.Choices().Any(pair => pair.Value == 2 && Preview.IsRescue(pair.Key));
    public void Reset(int count = 0)
    {
        Cells.RemoveRange(count, Cells.Count - count);
        Paid.IntersectWith(Cells);
        Preview = board.Draft();
        Used = 0;
        Remaining.Clear();
        foreach (int i in Cells)
        {
            if (Preview.RestoreMove(i, Paid.Contains(i))) Used++;
            Remaining.Add(Preview.Left);
        }
    }
    public bool IsTransferExit(int i)
    {
        int index = Cells.IndexOf(i);
        return index >= 0 && board.Links.TryGetValue(index == 0 ? board.Position : Cells[index - 1], out int exit) && exit == i;
    }
    public bool SwitchFare(int exit)
    {
        if (!IsTransferExit(exit)) return false;
        if (Paid.Contains(exit))
        {
            // Even a free final hop needs one step left to enter the gate.
            if (Preview.Left < 2 || Preview.Left == 2 && Paid.Contains(Cells[^1]) && Cells[^1] != exit) return false;
            Paid.Remove(exit);
        }
        else Paid.Add(exit);
        Reset(Cells.Count);
        return true;
    }
    public bool Drag(int i, int boots = 0, bool pay = false)
    {
        if (i == Preview.Position) return false;
        var moves = Preview.Choices();
        if (i == Board.Center && AtRescue) return false;
        if (i == board.Position) { Reset(); return true; }
        int index = Cells.IndexOf(i);
        if (index >= 0) { Reset(index + 1); return true; }
        if (pay && i >= 0 && i == Preview.GoldExit)
        {
            Preview.Move(i, pay: true);
            Paid.Add(i);
            Cells.Add(i);
            Remaining.Add(Preview.Left);
            return true;
        }
        bool fly = !moves.ContainsKey(i);
        if (fly && (Used >= boots || !Preview.Flights().Contains(i))) return false;
        Preview.Move(i, fly);
        Cells.Add(i);
        Remaining.Add(Preview.Left);
        if (fly) Used++;
        return true;
    }
    public void Advance(int i, bool pay = false)
    {
        if (Cells.Count > 0 && Cells[0] == i && Paid.Contains(i) == pay) Cells.RemoveAt(0);
        else Cells.Clear();
        Reset(Cells.Count);
    }
}
