// A minimal stand-in for xunit so the test suite runs with no NuGet packages (the build sandbox this was
// developed in cannot reach nuget.org). The tests use real xunit syntax: to switch, delete the Harness
// folder, add the xunit + Xunit.SkippableFact + Microsoft.NET.Test.Sdk packages and change OutputType to Library.
using System.Collections;
using System.Reflection;

namespace Xunit;

[AttributeUsage(AttributeTargets.Method)]
public class FactAttribute : Attribute { }

/// <summary>A test that runs once for each <see cref="InlineDataAttribute"/> row.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TheoryAttribute : FactAttribute { }

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class InlineDataAttribute : Attribute
{
    public InlineDataAttribute(params object?[] data) { Data = data; }
    public object?[] Data { get; }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class SkippableFactAttribute : FactAttribute { }

public sealed class SkipException : Exception
{
    public SkipException(string reason) : base(reason) { }
}

public static class Skip
{
    public static void If(bool condition, string reason = "") { if (condition) throw new SkipException(reason); }
    public static void IfNot(bool condition, string reason = "") { if (!condition) throw new SkipException(reason); }
}

public sealed class XunitException : Exception
{
    public XunitException(string message) : base(message) { }
}

public static class Assert
{
    public static void Same(object? expected, object? actual) { if (!ReferenceEquals(expected, actual)) throw new XunitException("Expected the same object instance."); }
    public static void All<T>(IEnumerable<T> items, Action<T> check) { foreach (var i in items) check(i); }
    public static void InRange(double actual, double low, double high)
    {
        if (actual < low || actual > high) throw new XunitException($"Assert.InRange failed.\n  Range: {low} - {high}\n  Actual: {actual}");
    }

    public static void True(bool condition, string? message = null)
    { if (!condition) throw new XunitException(message ?? "Assert.True failed."); }

    public static void False(bool condition, string? message = null)
    { if (condition) throw new XunitException(message ?? "Assert.False failed."); }

    public static void Equal<T>(T expected, T actual)
    {
        // Like real xunit: collections (other than strings) are compared element by element.
        if (expected is IEnumerable e && actual is IEnumerable a && expected is not string)
        {
            if (!e.Cast<object?>().SequenceEqual(a.Cast<object?>()))
                throw new XunitException($"Assert.Equal (sequence) failed.\n  Expected: {Show(expected)}\n  Actual:   {Show(actual)}");
            return;
        }
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new XunitException($"Assert.Equal failed.\n  Expected: {Show(expected)}\n  Actual:   {Show(actual)}");
    }

    public static void Equal(double expected, double actual, double tolerance)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new XunitException($"Assert.Equal failed (tolerance {tolerance}).\n  Expected: {expected}\n  Actual:   {actual}");
    }

    public static void Equal<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        var e = expected.ToList(); var a = actual.ToList();
        if (!e.SequenceEqual(a))
            throw new XunitException($"Assert.Equal (sequence) failed.\n  Expected: {Show(e)}\n  Actual:   {Show(a)}");
    }

    public static void NotEqual<T>(T notExpected, T actual)
    {
        if (EqualityComparer<T>.Default.Equals(notExpected, actual))
            throw new XunitException($"Assert.NotEqual failed. Value: {Show(actual)}");
    }

    public static void Null(object? value)
    { if (value is not null) throw new XunitException($"Assert.Null failed. Value: {Show(value)}"); }

    public static T NotNull<T>(T? value) where T : class
    { if (value is null) throw new XunitException("Assert.NotNull failed."); return value; }

    public static void Contains(string expectedSubstring, string? actual)
    {
        if (actual is null || !actual.Contains(expectedSubstring, StringComparison.Ordinal))
            throw new XunitException($"Assert.Contains failed.\n  Looking for: {expectedSubstring}\n  In:          {actual}");
    }

    public static void DoesNotContain(string unexpectedSubstring, string? actual)
    {
        if (actual is not null && actual.Contains(unexpectedSubstring, StringComparison.Ordinal))
            throw new XunitException($"Assert.DoesNotContain failed.\n  Unexpected: {unexpectedSubstring}\n  In:         {actual}");
    }

    public static void Contains<T>(T expected, IEnumerable<T> collection)
    {
        if (!collection.Contains(expected))
            throw new XunitException($"Assert.Contains failed.\n  Looking for: {Show(expected)}\n  In: {Show(collection)}");
    }

    public static void Contains<T>(IEnumerable<T> collection, Func<T, bool> predicate)
    {
        var list = collection.ToList();
        if (!list.Any(predicate))
            throw new XunitException($"Assert.Contains (predicate) failed. Collection: {Show(list)}");
    }

    public static void DoesNotContain<T>(T unexpected, IEnumerable<T> collection)
    {
        if (collection.Contains(unexpected))
            throw new XunitException($"Assert.DoesNotContain failed. Unexpected: {Show(unexpected)}");
    }

    public static void DoesNotContain<T>(IEnumerable<T> collection, Func<T, bool> predicate)
    {
        var list = collection.ToList();
        if (list.Any(predicate))
            throw new XunitException($"Assert.DoesNotContain (predicate) failed. Collection: {Show(list)}");
    }

    public static void Empty(IEnumerable collection)
    {
        if (collection.Cast<object?>().Any()) throw new XunitException($"Assert.Empty failed. Contents: {Show(collection)}");
    }

    public static void NotEmpty(IEnumerable collection)
    {
        if (!collection.Cast<object?>().Any()) throw new XunitException("Assert.NotEmpty failed.");
    }

    public static T Single<T>(IEnumerable<T> collection)
    {
        var list = collection.ToList();
        if (list.Count != 1) throw new XunitException($"Assert.Single failed: {list.Count} items. {Show(list)}");
        return list[0];
    }

    public static T Single<T>(IEnumerable<T> collection, Func<T, bool> predicate) =>
        Single(collection.Where(predicate));

    public static void StartsWith(string expectedPrefix, string? actual)
    {
        if (actual is null || !actual.StartsWith(expectedPrefix, StringComparison.Ordinal))
            throw new XunitException($"Assert.StartsWith failed.\n  Expected prefix: {expectedPrefix}\n  Actual: {actual}");
    }

    public static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T ex) { return ex; }
        catch (Exception ex) { throw new XunitException($"Assert.Throws<{typeof(T).Name}> failed: threw {ex.GetType().Name}: {ex.Message}"); }
        throw new XunitException($"Assert.Throws<{typeof(T).Name}> failed: nothing was thrown.");
    }

    private static string Show(object? o) => o switch
    {
        null => "(null)",
        string s => $"\"{s}\"",
        IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Select(Show)) + "]",
        _ => o.ToString() ?? "(null)",
    };
}

public static class MiniRunner
{
    private static object?[] ConvertArgs(MethodInfo method, object?[] args)
    {
        var parameters = method.GetParameters();
        var converted = new object?[args.Length];
        for (var i = 0; i < args.Length; i++)
            converted[i] = args[i] is null || i >= parameters.Length || parameters[i].ParameterType.IsInstanceOfType(args[i])
                ? args[i] : Convert.ChangeType(args[i], parameters[i].ParameterType, System.Globalization.CultureInfo.InvariantCulture);
        return converted;
    }

    public static int Run(Assembly assembly, string? filter)
    {
        int passed = 0, failed = 0, skipped = 0;
        var failures = new List<string>();

        var methods = assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.IsPublic)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.GetCustomAttribute<FactAttribute>() is not null)
                .SelectMany(m => m.GetCustomAttributes<InlineDataAttribute>().Any()
                    ? m.GetCustomAttributes<InlineDataAttribute>().Select(d => (Type: t, Method: m, Args: (object?[]?)d.Data))
                    : new[] { (Type: t, Method: m, Args: (object?[]?)null) }))
            .Where(x => filter is null || $"{x.Type.Name}.{x.Method.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Type.Name).ThenBy(x => x.Method.Name)
            .ToList();

        foreach (var (type, method, args) in methods)
        {
            var name = $"{type.Name}.{method.Name}" + (args is null ? "" : "(" + string.Join(", ", args.Select(a => a is string ? $"\"{a}\"" : Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture))) + ")");
            try
            {
                var instance = Activator.CreateInstance(type);
                var result = method.Invoke(instance, args is null ? null : ConvertArgs(method, args));
                if (result is Task task) task.GetAwaiter().GetResult();
                passed++;
                Console.WriteLine($"  PASS  {name}");
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException { InnerException: { } i } ? i : ex;
                if (inner is AggregateException { InnerException: { } ai }) inner = ai;
                if (inner is SkipException skip)
                {
                    skipped++;
                    Console.WriteLine($"  SKIP  {name}  ({skip.Message})");
                }
                else
                {
                    failed++;
                    Console.WriteLine($"  FAIL  {name}");
                    failures.Add($"{name}\n{inner.GetType().Name}: {inner.Message}\n{inner.StackTrace}");
                }
            }
        }

        Console.WriteLine();
        foreach (var f in failures) { Console.WriteLine("---- " + f); Console.WriteLine(); }
        Console.WriteLine($"Passed: {passed}   Failed: {failed}   Skipped: {skipped}   Total: {methods.Count}");
        return failed == 0 ? 0 : 1;
    }
}
