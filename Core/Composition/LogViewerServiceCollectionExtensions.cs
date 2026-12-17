using Microsoft.Extensions.DependencyInjection;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Services;

namespace LumeLite.Core.Composition;

/// <summary>
/// Core services shared by all front-ends. Log format parsers are contributed by plugin
/// assemblies loaded from <c>plugins/</c>; WPF, TUI and PowerShell load the parser plugins
/// they ship with.
/// </summary>
public static class LogViewerServiceCollectionExtensions
{
    public static IServiceCollection AddLogViewerCore(this IServiceCollection services)
    {
        services.AddSingleton<IParserRegistry>(_ => new ParserRegistry([]));

        // Analyzers are factories because a record analyzer is stateful for one run.
        services.AddSingleton<IAnalyzerRegistry>(_ => new AnalyzerRegistry(
            [],
            [
                () => new KnownErrorPatternAnalyzer(),
                () => new RepeatedMessageAnalyzer(),
                () => new LogProfileAnalyzer(),
                () => new AndroidStabilityAnalyzer(),
                () => new AndroidPerformanceAnalyzer(),
                () => new AndroidSecurityAnalyzer(),
                () => new AndroidResourceHealthAnalyzer(),
                () => new AndroidBatteryAnalyzer(),
            ]));

        services.AddSingleton<LogService>();
        services.AddSingleton<SearchService>();
        return services;
    }
}
