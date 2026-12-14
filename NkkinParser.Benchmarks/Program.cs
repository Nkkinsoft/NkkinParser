using System;
using System.Linq;
using System.Threading.Tasks;
using BenchmarkDotNet.Running;
using NkkinParser.Benchmarks.Benchmarks;
using NkkinParser.Benchmarks;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args != null && args.Any(a => string.Equals(a, "demo", StringComparison.OrdinalIgnoreCase)))
            {
                await DemoRunner.RunDemoAsync().ConfigureAwait(false);
                return 0;
            }

            if (args != null && args.Length > 0 && args[0] == "alloc")
            {
                RealPageReport.RunAllocations();
                return 0;
            }

            if (args != null && args.Length > 1 && args[0] == "loop")
            {
                RealPageReport.Loop(args[1], args.Length > 2 ? double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 10);
                return 0;
            }

            if (args != null && args.Length > 0 && args[0] == "verify")
            {
                RealPageReport.Verify();
                return 0;
            }

            BenchmarkSwitcher.FromAssembly(typeof(ParsingBenchmark).Assembly).Run(args);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Unhandled error in Program.Main: {ex.GetType()}: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }
}