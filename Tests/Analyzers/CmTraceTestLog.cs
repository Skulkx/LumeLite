namespace LumeLite.Tests.Analyzers;

internal static class CmTraceTestLog
{
    private static readonly DateTime Start = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    public static string Entry(string component, string message, int type = 1,
                               DateTime? at = null, int thread = 1)
    {
        DateTime timestamp = at ?? Start;
        return $"<![LOG[{message}]LOG]!><time=\"{timestamp:HH:mm:ss.fff}+000\" " +
               $"date=\"{timestamp:MM-dd-yyyy}\" component=\"{component}\" context=\"\" " +
               $"type=\"{type}\" thread=\"{thread}\" file=\"x.cpp:1\">\n";
    }
}
