using System.Diagnostics;
using System.Reflection;
using BenchmarkDotNet.Attributes;
using Fizzler.Systems.HtmlAgilityPack;
using NkkinParser.Benchmarks.Benchmarks;

namespace NkkinParser.Benchmarks;

/// <summary>
/// Quick, BenchmarkDotNet-free checks for the real-page benchmarks:
///   "alloc"  - allocated bytes per operation of every RealPage* benchmark, measured with
///              GC.GetAllocatedBytesForCurrentThread (a cross-check of BenchmarkDotNet's MemoryDiagnoser),
///              plus a rough wall-clock median.
///   "verify" - per selector, how many elements each library finds on the corpus, so a reader can see
///              that the libraries do comparable work.
/// </summary>
public static class RealPageReport
{
    public static void RunAllocations(int iterations = 5)
    {
        Console.WriteLine($"Corpus: {RealPageCorpus.Describe()}");
        Console.WriteLine();
        Console.WriteLine("| Benchmark | Median time | Allocated per op |");
        Console.WriteLine("|---|---:|---:|");
        foreach (var type in new[] { typeof(RealPageBenchmark), typeof(RealPageStreamingBenchmark) })
        {
            var instance = Activator.CreateInstance(type)!;
            type.GetMethod("Setup")!.Invoke(instance, null);
            foreach (var method in type.GetMethods().Where(m => m.GetCustomAttribute<BenchmarkAttribute>() != null))
            {
                var run = method.CreateDelegate<Func<int>>(instance);
                for (int i = 0; i < 3; i++) run(); // warm up / tier up
                var times = new double[iterations];
                long bytes = long.MaxValue;
                for (int i = 0; i < iterations; i++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    var sw = Stopwatch.StartNew();
                    run();
                    sw.Stop();
                    bytes = Math.Min(bytes, GC.GetAllocatedBytesForCurrentThread() - before);
                    times[i] = sw.Elapsed.TotalMilliseconds;
                }
                Array.Sort(times);
                Console.WriteLine($"| {method.Name} | {times[iterations / 2]:N1} ms | {bytes / (1024.0 * 1024.0):N2} MB |");
            }
        }
    }

    /// <summary>Runs one RealPage* benchmark method in a loop for a profiler (dotnet-trace, PerfView) to sample.</summary>
    public static void Loop(string methodName, double seconds)
    {
        foreach (var type in new[] { typeof(RealPageBenchmark), typeof(RealPageStreamingBenchmark) })
        {
            var method = type.GetMethod(methodName);
            if (method == null) continue;
            var instance = Activator.CreateInstance(type)!;
            type.GetMethod("Setup")!.Invoke(instance, null);
            var run = method.CreateDelegate<Func<int>>(instance);
            int count = 0;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds) { run(); count++; }
            Console.WriteLine($"{methodName}: {count} runs, {sw.Elapsed.TotalMilliseconds / count:N1} ms each");
            return;
        }
        throw new ArgumentException($"No RealPage benchmark method called {methodName}.");
    }

    public static void Verify()
    {
        var pages = RealPageCorpus.Pages;
        Console.WriteLine($"Corpus: {RealPageCorpus.Describe()}");
        Console.WriteLine();
        Console.WriteLine("| Selector | AngleSharp | HtmlAgilityPack + Fizzler | NkkinParser |");
        Console.WriteLine("|---|---:|---:|---:|");
        var angle = pages.Select(p => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(p.Html)).ToArray();
        var hap = pages.Select(p => { var d = new HtmlAgilityPack.HtmlDocument(); d.LoadHtml(p.Html); return d; }).ToArray();
        var nkkin = pages.Select(p => NkkinParser.HtmlParser.Parse(p.Html)).ToArray();
        foreach (var selector in RealPageCorpus.ScrapingSelectors)
        {
            int a = angle.Sum(d => d.QuerySelectorAll(selector).Length);
            int h = hap.Sum(d => d.DocumentNode.QuerySelectorAll(selector).Count());
            int n = nkkin.Sum(d => d.QuerySelectorAll(selector).Length);
            Console.WriteLine($"| `{selector}` | {a:N0} | {h:N0} | {n:N0} |");
        }
    }
}
