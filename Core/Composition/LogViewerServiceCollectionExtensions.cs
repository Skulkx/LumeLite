using Microsoft.Extensions.DependencyInjection;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Services;

namespace LumeLite.Core.Composition;

/// <summary>
/// Core services shared by all front-ends. Log format parsers and record analyzers are
/// contributed by plugin assemblies loaded from <c>plugins/</c>; WPF, TUI and PowerShell load
/// the plugins they ship with.
/// </summary>
public static class LogViewerServiceCollectionExtensions
{
    public static IServiceCollection AddLogViewerCore(this IServiceCollection services)
    {
        services.AddSingleton<IParserRegistry>(_ => new ParserRegistry([]));

        // Analyzers are contributed by plugins as factories, because a record analyzer is
        // stateful for one run and must be created fresh per run.
        services.AddSingleton<IAnalyzerRegistry>(_ => new AnalyzerRegistry([]));

        services.AddSingleton<LogService>();
        services.AddSingleton<SearchService>();
        return services;
    }
}
