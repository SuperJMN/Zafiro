using BenchmarkDotNet.Running;
using Zafiro.DivineBytes.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(PullVsRx).Assembly).Run(args);
