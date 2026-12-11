```

BenchmarkDotNet v0.14.0, Pop!_OS 24.04 LTS
AMD Ryzen 9 9950X3D, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.201
  [Host]   : .NET 8.0.25 (8.0.2526.11203), X64 RyuJIT AVX-512F+CD+BW+DQ+VL+VBMI
  ShortRun : .NET 8.0.25 (8.0.2526.11203), X64 RyuJIT AVX-512F+CD+BW+DQ+VL+VBMI

Job=ShortRun  IterationCount=3  LaunchCount=1  
WarmupCount=3  

```
| Method                                                 | TotalSizeMB | ChunkSize | SourceKind | UseNullScheduler | Mean      | Error      | StdDev    | Ratio | RatioSD | Gen0      | Gen1     | Gen2     | Allocated | Alloc Ratio |
|------------------------------------------------------- |------------ |---------- |----------- |----------------- |----------:|-----------:|----------:|------:|--------:|----------:|---------:|---------:|----------:|------------:|
| **&#39;IByteSource.WriteTo (Task&lt;Result&gt;)&#39;**                   | **100**         | **65536**     | **ByteSource** | **False**            | **222.39 ms** | **478.304 ms** | **26.217 ms** | **12.85** |    **1.87** | **2000.0000** | **333.3333** |        **-** | **201.84 MB** |        **2.02** |
| &#39;IObservable&lt;byte[]&gt;.WriteTo + Combine (final Result)&#39; | 100         | 65536     | ByteSource | False            |  18.75 ms |  23.784 ms |  1.304 ms |  1.08 |    0.13 |  531.2500 | 500.0000 | 500.0000 | 101.81 MB |        1.02 |
| &#39;Pull: Run(Sink.To) over the pre-split chunks&#39;         | 100         | 65536     | ByteSource | False            |  15.52 ms |   5.947 ms |  0.326 ms |  0.90 |    0.09 |  937.5000 | 937.5000 | 937.5000 |    100 MB |        1.00 |
| &#39;Baseline direct WriteAsync loop&#39;                      | 100         | 65536     | ByteSource | False            |  17.48 ms |  39.949 ms |  2.190 ms |  1.01 |    0.15 |  875.0000 | 875.0000 | 875.0000 |    100 MB |        1.00 |
|                                                        |             |           |            |                  |           |            |           |       |         |           |          |          |           |             |
| **&#39;IByteSource.WriteTo (Task&lt;Result&gt;)&#39;**                   | **100**         | **65536**     | **Observable** | **False**            |  **17.23 ms** |  **13.883 ms** |  **0.761 ms** |  **1.12** |    **0.14** |  **812.5000** | **781.2500** | **781.2500** | **101.75 MB** |        **1.02** |
| &#39;IObservable&lt;byte[]&gt;.WriteTo + Combine (final Result)&#39; | 100         | 65536     | Observable | False            |  24.40 ms |  33.856 ms |  1.856 ms |  1.59 |    0.21 |  406.2500 | 375.0000 | 375.0000 | 101.81 MB |        1.02 |
| &#39;Pull: Run(Sink.To) over the pre-split chunks&#39;         | 100         | 65536     | Observable | False            |  19.40 ms |   8.615 ms |  0.472 ms |  1.26 |    0.15 |  875.0000 | 875.0000 | 875.0000 |    100 MB |        1.00 |
| &#39;Baseline direct WriteAsync loop&#39;                      | 100         | 65536     | Observable | False            |  15.54 ms |  37.081 ms |  2.033 ms |  1.01 |    0.16 |  875.0000 | 875.0000 | 875.0000 |    100 MB |        1.00 |
|                                                        |             |           |            |                  |           |            |           |       |         |           |          |          |           |             |
| **&#39;IByteSource.WriteTo (Task&lt;Result&gt;)&#39;**                   | **100**         | **1048576**   | **ByteSource** | **False**            | **223.16 ms** | **126.839 ms** |  **6.952 ms** |  **9.73** |    **0.92** |         **-** |        **-** |        **-** | **201.12 MB** |        **2.01** |
| &#39;IObservable&lt;byte[]&gt;.WriteTo + Combine (final Result)&#39; | 100         | 1048576   | ByteSource | False            |  23.52 ms |  52.896 ms |  2.899 ms |  1.02 |    0.14 |  125.0000 | 125.0000 | 125.0000 | 100.12 MB |        1.00 |
| &#39;Pull: Run(Sink.To) over the pre-split chunks&#39;         | 100         | 1048576   | ByteSource | False            |  25.06 ms |  10.005 ms |  0.548 ms |  1.09 |    0.10 |  125.0000 | 125.0000 | 125.0000 |    100 MB |        1.00 |
| &#39;Baseline direct WriteAsync loop&#39;                      | 100         | 1048576   | ByteSource | False            |  23.13 ms |  46.597 ms |  2.554 ms |  1.01 |    0.13 |  125.0000 | 125.0000 | 125.0000 |    100 MB |        1.00 |
|                                                        |             |           |            |                  |           |            |           |       |         |           |          |          |           |             |
| **&#39;IByteSource.WriteTo (Task&lt;Result&gt;)&#39;**                   | **100**         | **1048576**   | **Observable** | **False**            |  **24.60 ms** |  **39.960 ms** |  **2.190 ms** |  **0.88** |    **0.09** |  **125.0000** | **125.0000** | **125.0000** | **100.12 MB** |        **1.00** |
| &#39;IObservable&lt;byte[]&gt;.WriteTo + Combine (final Result)&#39; | 100         | 1048576   | Observable | False            |  22.79 ms |  38.937 ms |  2.134 ms |  0.82 |    0.08 |  125.0000 | 125.0000 | 125.0000 | 100.12 MB |        1.00 |
| &#39;Pull: Run(Sink.To) over the pre-split chunks&#39;         | 100         | 1048576   | Observable | False            |  25.39 ms |  11.570 ms |  0.634 ms |  0.91 |    0.06 |  125.0000 | 125.0000 | 125.0000 |    100 MB |        1.00 |
| &#39;Baseline direct WriteAsync loop&#39;                      | 100         | 1048576   | Observable | False            |  27.89 ms |  33.062 ms |  1.812 ms |  1.00 |    0.08 |  125.0000 | 125.0000 | 125.0000 |    100 MB |        1.00 |
