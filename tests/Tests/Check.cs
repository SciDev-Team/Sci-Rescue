using System.Diagnostics;

namespace SciRescue.Tests;

static class Check
{
    static int _failed, _passed;

    public static int Failed => _failed;

    public static void Group(string name, Action body)
    {
        var clock = Stopwatch.StartNew();
        Console.WriteLine(name);
        try { body(); }
        catch (Exception e) { That(false, "threw " + e); }
        Console.WriteLine($"  {clock.ElapsedMilliseconds} ms");
    }

    public static void That(bool ok, string what)
    {
        if (ok) { _passed++; return; }
        _failed++;
        Console.WriteLine("  FAIL  " + what);
    }

    public static void Same<T>(T expected, T actual, string what) => That(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: expected {expected}, got {actual}");

    public static int Summary()
    {
        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }
}
