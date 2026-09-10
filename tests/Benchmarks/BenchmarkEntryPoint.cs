using System.Reflection;
using BenchmarkDotNet.Running;

namespace Benchmarks;

/// <summary>
/// 측정 진입점(X04).
///   dotnet run -c Release 로 tests/Benchmarks 를 실행한다.
///   특정 묶음만 보려면 뒤에 <c>-- --filter *Quoter*</c> 를 붙인다.
/// </summary>
internal static class BenchmarkEntryPoint
{
    private static void Main(string[] args)
        => BenchmarkSwitcher.FromAssembly(Assembly.GetExecutingAssembly()).Run(args);
}
