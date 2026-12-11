using BenchmarkDotNet.Running;
using Zafiro.DivineBytes.Benchmarks;

var summaries = BenchmarkSwitcher.FromAssembly(typeof(PullVsRx).Assembly).Run(args);

// A benchmark whose setup check throws has no result: the run then fails instead of exiting 0.
return summaries.Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success)) ? 1 : 0;
