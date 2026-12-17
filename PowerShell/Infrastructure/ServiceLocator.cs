using Microsoft.Extensions.DependencyInjection;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Services;
using LumeLite.Plugins.Parsers;

namespace LumeLite.PowerShell.Infrastructure;

public static class ServiceLocator
{
    private static readonly Lazy<ServiceProvider> _provider = new(BuildProvider);

    private static ServiceProvider BuildProvider()
    {
        var sc = new ServiceCollection();

        // Parsers
        sc.AddSingleton<ILogParser, CmTraceLogParser>();
        sc.AddSingleton<ILogParser, SyslogParser>();
        sc.AddSingleton<ILogParser, JournaldParser>();
        sc.AddSingleton<ILogParser, WindowsEventLogParser>();
        sc.AddSingleton<ILogParser, UniversalTextLogParser>();

        // Registry
        sc.AddSingleton<IParserRegistry>(sp =>
            new ParserRegistry(sp.GetServices<ILogParser>()));
        sc.AddSingleton<IAnalyzerRegistry>(sp =>
            new AnalyzerRegistry(Enumerable.Empty<ILogAnalyzer>()));

        // Services
        sc.AddSingleton<LogService>();
        sc.AddSingleton<ExportService>();

        return sc.BuildServiceProvider();
    }

    public static LogService    GetLogService()    => _provider.Value.GetRequiredService<LogService>();
    public static ExportService GetExportService() => _provider.Value.GetRequiredService<ExportService>();
}
