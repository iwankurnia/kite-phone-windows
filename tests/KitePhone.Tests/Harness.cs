// A small test harness (no packages): every public static void method of a class whose name ends in "Tests" is a
// test. Prints each failure and the count; exits 1 when any failed.
using System.Reflection;

namespace KitePhone.Tests;

internal static class Program
{
    static int Main(string[] args)
    {
        var filter = args.FirstOrDefault();
        int passed = 0, failed = 0;
        var tests = typeof(Program).Assembly.GetTypes()
            .Where(t => t.Name.EndsWith("Tests", StringComparison.Ordinal) && t.Namespace == "KitePhone.Tests")
            .OrderBy(t => t.Name)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 0)
                .Select(m => (t, m)));
        foreach (var (type, method) in tests)
        {
            var name = $"{type.Name}.{method.Name}";
            if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                method.Invoke(null, null);
                passed++;
            }
            catch (TargetInvocationException e)
            {
                failed++;
                Console.WriteLine($"FAIL {name}: {e.InnerException?.Message}");
                var at = e.InnerException?.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Tests.cs") || l.Contains("Tests\\"));
                if (at is not null)
                    Console.WriteLine("    " + at.Trim());
            }
        }
        Temp.CleanUp();
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}

internal sealed class AssertionException(string message) : Exception(message);

internal static class Assert
{
    public static void True(bool condition, string? what = null)
    {
        if (!condition)
            throw new AssertionException(what ?? "expected true");
    }

    public static void False(bool condition, string? what = null) => True(!condition, what ?? "expected false");

    public static void Equal<T>(T expected, T actual, string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"{what ?? "values differ"}: expected <{expected}>, got <{actual}>");
    }

    public static void Seq<T>(IEnumerable<T> expected, IEnumerable<T>? actual, string? what = null)
    {
        var e = expected.ToList();
        var a = actual?.ToList();
        if (a is null || !e.SequenceEqual(a))
            throw new AssertionException($"{what ?? "sequences differ"}: expected [{string.Join(", ", e)}], got [{(a is null ? "null" : string.Join(", ", a))}]");
    }

    public static void Null(object? value, string? what = null) => True(value is null, what ?? $"expected null, got <{value}>");

    public static void NotNull(object? value, string? what = null) => True(value is not null, what ?? "expected a value");

    public static TException Throws<TException>(Action action, string? what = null) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException e)
        {
            return e;
        }
        catch (AggregateException e) when (e.InnerException is TException inner)
        {
            return inner;
        }
        throw new AssertionException(what ?? $"expected {typeof(TException).Name}");
    }

    public static void Contains(string part, string? text, string? what = null) =>
        True(text is not null && text.Contains(part, StringComparison.Ordinal), what ?? $"<{part}> not in <{text}>");
}

/// <summary>Temporary folders for one run, removed at the end.</summary>
internal static class Temp
{
    static readonly string Root = Path.Combine(Path.GetTempPath(), "kitephone-tests-" + Environment.ProcessId);

    public static string Dir()
    {
        var path = Path.Combine(Root, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }

    public static void CleanUp()
    {
        Agent.AgentLog.File = null;
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
