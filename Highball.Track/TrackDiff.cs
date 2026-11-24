using System.Globalization;
using System.Text.RegularExpressions;

namespace Highball.Track;

/// Two TrackCanon texts compared: record by record (a line, a switch, a bridge, a tile...), each line's words exactly and its
/// numbers within a millimetre (the texts are rounded to the millimetre, so 0.001 apart is anything up to 1.5 mm).
public static partial class TrackDiff
{
    [GeneratedRegex(@"-?\d+(\.\d+)?")]
    private static partial Regex Number();

    private const double Tolerance = 0.0011;

    public static int Compare(string a, string b)
    {
        var (left, right) = (Records(a), Records(b));
        var (same, near, off, missing, extra) = (0, 0, 0, 0, 0);
        var worst = new Dictionary<string, (double By, string Key)>();
        var shown = new List<string>();
        foreach (var (key, lines) in left)
        {
            if (!right.TryGetValue(key, out var other))
            {
                missing++;
                if (shown.Count < 30)
                    shown.Add($"only in {Path.GetFileName(a)}: {Cut(lines[0])}");
                continue;
            }

            var result = Same(lines, other, worst, key);
            if (result == 0)
                same++;
            else if (result == 1)
                near++;
            else
            {
                off++;
                if (shown.Count < 30)
                    shown.Add($"differs: {key}\n      {Path.GetFileName(a)}: {Cut(FirstDiffering(lines, other).A)}\n      {Path.GetFileName(b)}: {Cut(FirstDiffering(lines, other).B)}");
            }
        }

        foreach (var (key, lines) in right)
            if (!left.ContainsKey(key))
            {
                extra++;
                if (shown.Count < 30)
                    shown.Add($"only in {Path.GetFileName(b)}: {Cut(lines[0])}");
            }

        Console.WriteLine($"Compared {left.Count:N0} records with {right.Count:N0}: {same:N0} identical, {near:N0} within 1 mm, {off:N0} further apart, " +
                          $"{missing:N0} only in the first, {extra:N0} only in the second");
        foreach (var (kind, (by, key)) in worst.OrderBy(w => w.Key))
            Console.WriteLine($"  {kind}: most apart {by.ToString("0.000", CultureInfo.InvariantCulture)} ({key})");
        foreach (var line in shown)
            Console.WriteLine($"  {line}");
        return off + missing + extra == 0 ? 0 : 2;
    }

    /// Each record (a line not indented, and the indented lines after it) by a key: its first two words, and how many before it
    /// had the same.
    private static Dictionary<string, List<string>> Records(string path)
    {
        var records = new Dictionary<string, List<string>>();
        var seen = new Dictionary<string, int>();
        List<string>? current = null;
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith(' ') && current is not null)
            {
                current.Add(line);
                continue;
            }

            var words = line.Split(' ');
            var head = words.Length > 1 ? $"{words[0]} {words[1]}" : words[0];
            var n = seen[head] = seen.GetValueOrDefault(head) + 1;
            records[n == 1 ? head : $"{head} #{n}"] = current = [line];
        }

        return records;
    }

    /// 0 identical, 1 within the tolerance, 2 not.
    private static int Same(List<string> a, List<string> b, Dictionary<string, (double, string)> worst, string key)
    {
        if (a.Count != b.Count)
            return 2;
        var result = 0;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] == b[i])
                continue;
            if (Near(a[i], b[i]) is not { } by)
                return 2;
            result = 1;
            var kind = a[i].TrimStart().Split(' ')[0];
            if (!worst.TryGetValue(kind, out var had) || by > had.Item1)
                worst[kind] = (by, key);
        }

        return result;
    }

    /// How far apart two lines' numbers are at most, if their words are the same and none's out by more than the tolerance (or
    /// any integer at all).
    private static double? Near(string a, string b)
    {
        var (ma, mb) = (Number().Matches(a), Number().Matches(b));
        if (ma.Count != mb.Count || Number().Replace(a, "#") != Number().Replace(b, "#"))
            return null;
        var most = 0.0;
        for (var i = 0; i < ma.Count; i++)
        {
            if (ma[i].Value == mb[i].Value)
                continue;
            if (!ma[i].Value.Contains('.') || !mb[i].Value.Contains('.'))
                return null;
            var by = Math.Abs(double.Parse(ma[i].Value, CultureInfo.InvariantCulture) - double.Parse(mb[i].Value, CultureInfo.InvariantCulture));
            if (by > Tolerance)
                return null;
            most = Math.Max(most, by);
        }

        return most;
    }

    /// How far apart two records' numbers are at most (lines of them, a line each), if their words are the same; null if they aren't.
    public static double? Apart(string a, string b)
    {
        var (la, lb) = (a.Split('\n'), b.Split('\n'));
        if (la.Length != lb.Length)
            return null;
        var most = 0.0;
        for (var l = 0; l < la.Length; l++)
        {
            var (ma, mb) = (Number().Matches(la[l]), Number().Matches(lb[l]));
            if (ma.Count != mb.Count || Number().Replace(la[l], "#") != Number().Replace(lb[l], "#"))
                return null;
            for (var i = 0; i < ma.Count; i++)
                most = Math.Max(most, Math.Abs(double.Parse(ma[i].Value, CultureInfo.InvariantCulture) - double.Parse(mb[i].Value, CultureInfo.InvariantCulture)));
        }

        return most;
    }

    private static (string A, string B) FirstDiffering(List<string> a, List<string> b)
    {
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            if (a[i] != b[i] && Near(a[i], b[i]) is null)
                return (a[i], b[i]);
        return a.Count != b.Count ? ($"({a.Count} lines)", $"({b.Count} lines)") : (a[0], b[0]);
    }

    private static string Cut(string line) => line.Length > 240 ? line[..240] + "..." : line;
}
