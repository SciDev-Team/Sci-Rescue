using SciRescue.Engine.IO;

namespace SciRescue.Tests;

static class CoreTests
{
    public static void CoverageMap()
    {
        var random = new Random(3);
        for (var round = 0; round < 300; round++)
        {
            const int size = 200;
            var plain = new Coverage[size];
            var map = new ReadMap(size);
            for (var i = 0; i < 60; i++)
            {
                int a = random.Next(size), b = random.Next(a, size + 1);
                var state = (Coverage)random.Next(4);
                Array.Fill(plain, state, a, b - a);
                map.Set(a, b, state);
            }
            var rebuilt = new Coverage[size];
            long last = 0;
            foreach (var s in map.Snapshot())
            {
                Check.That(s.Start >= last && s.End > s.Start, "spans are sorted and not empty");
                Array.Fill(rebuilt, s.State, (int)s.Start, (int)s.Length);
                last = s.End;
            }
            Check.That(plain.SequenceEqual(rebuilt), $"round {round} content");
            foreach (var state in Enum.GetValues<Coverage>()) Check.Same(plain.Count(p => p == state), (int)map.Total(state), $"round {round} total {state}");
            for (var i = 0; i < 40; i++)
            {
                int a = random.Next(size), b = random.Next(a, size) + 1;
                Check.Same(plain[a..b].All(p => p == Coverage.Read), map.IsRead(a, b), $"IsRead {a}..{b}");
                foreach (var want in new[] { Coverage.Unread, Coverage.Read, Coverage.Bad })
                {
                    var at = Array.FindIndex(plain, a, b - a, p => p == want);
                    var next = map.Next(a, b, want);
                    Check.Same(at, next is { } n ? (int)n.Start : -1, $"Next {want} in {a}..{b}");
                    if (next is { } hit) Check.That(plain[(int)hit.Start..(int)hit.End].All(p => p == want), $"Next {want} range is uniform");
                }
            }
        }
    }
}
