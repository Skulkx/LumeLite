using System.Globalization;
using System.Text.RegularExpressions;

namespace LumeLite.Plugins.Analyzers;

public enum ExitCodeKind
{
    Unknown,
    Success,
    SuccessRebootRequired,
    MsiFailure,
    WindowsFailure,
    HResultFailure,
    Crash,
    IntuneFailure,
}

/// <summary>What a process exit code or HRESULT means and what to check next.</summary>
public sealed record ExitCodeExplanation(
    uint Code,
    ExitCodeKind Kind,
    bool Succeeded,
    bool RebootRequired,
    string Summary,
    string? Suggestion)
{
    public string HexText => $"0x{Code:X8}";

    /// <summary>Decimal for MSI codes (1603), full hex for HRESULT/Intune codes.</summary>
    public string CodeText => Kind == ExitCodeKind.MsiFailure && Code <= 0xFFFF
        ? Code.ToString(CultureInfo.InvariantCulture)
        : HexText;
}

/// <summary>
/// Decodes process exit codes and HRESULTs from CMTrace logs: MSI codes, HRESULT-wrapped
/// Win32 errors, WinINet network errors, common crash/NTSTATUS codes and the Intune Win32
/// app code 0x87D1041C. Unknown codes are never guessed; they stay <see cref="ExitCodeKind.Unknown"/>.
/// </summary>
public static class ExitCodeDiagnosis
{
    private static readonly Dictionary<uint, ExitCodeExplanation> Known = BuildKnown();

    /// <summary>
    /// Finds the last <c>exit code</c>/<c>return code</c>/<c>error code</c> token in a log
    /// message. Kept separate from <see cref="TryParseToken"/>: only text that explicitly names
    /// a code is treated as one, so arbitrary numbers in a message never become exit codes.
    /// </summary>
    private static readonly Regex CodeInMessage = new(
        @"(?:\b(?:exit|return|error)\s*code\b|\bexit\s+status\b" +
        @"|\bexited?\s+with\s+(?:exit\s+)?code\b|\bcompleted\s+with\s+error\b)" +
        @"\s*(?:(?:is|was|of)\s*)?[:=]?\s*" +
        @"(?<code>0[xX][0-9A-Fa-f]{1,8}|-?\d{1,10})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool TryExtractCode(string message, out uint code)
    {
        bool found = false;
        code = 0;

        foreach (Match match in CodeInMessage.Matches(message))
        {
            if (TryParseToken(match.Groups["code"].ValueSpan, out uint parsed))
            {
                code = parsed;
                found = true;
            }
        }
        return found;
    }

    public static bool TryExtractExplanation(string message, out ExitCodeExplanation explanation)
    {
        if (!TryExtractCode(message, out uint code))
        {
            explanation = null!;
            return false;
        }
        explanation = Interpret(code);
        return true;
    }

    /// <summary>
    /// Parses a single token: hex with <c>0x</c>/<c>0X</c> prefix, a decimal 32-bit unsigned
    /// value, or a negative 32-bit signed value (as logged for HRESULTs). Culture-invariant.
    /// </summary>
    public static bool TryParseToken(ReadOnlySpan<char> token, out uint code)
    {
        code = 0;
        token = token.Trim();
        if (token.IsEmpty) return false;

        if (token.Length > 2 && token[0] == '0' && (token[1] == 'x' || token[1] == 'X'))
        {
            return uint.TryParse(token[2..], NumberStyles.AllowHexSpecifier,
                                  CultureInfo.InvariantCulture, out code);
        }

        if (!long.TryParse(token, NumberStyles.AllowLeadingSign,
                           CultureInfo.InvariantCulture, out long value))
            return false;

        if (value < 0)
        {
            if (value < int.MinValue) return false;
            code = unchecked((uint)(int)value);
            return true;
        }

        if (value > uint.MaxValue) return false;
        code = (uint)value;
        return true;
    }

    public static bool TryInterpretToken(ReadOnlySpan<char> token, out ExitCodeExplanation explanation)
    {
        if (!TryParseToken(token, out uint code))
        {
            explanation = null!;
            return false;
        }
        explanation = Interpret(code);
        return true;
    }

    public static ExitCodeExplanation Interpret(uint code)
    {
        if (Known.TryGetValue(code, out var known)) return known;

        if ((code & 0xFFFF0000) == 0x87D10000)
            return Failure(ExitCodeKind.IntuneFailure, code,
                $"Intune Win32 app error code 0x{code:X8}.",
                "Check the Intune Management Extension logs and the app's detection rule, " +
                "installer exit code and requirement rules.");

        if ((code & 0xFFFF0000) == 0x80070000)
        {
            uint win32 = code & 0xFFFF;
            return Failure(ExitCodeKind.WindowsFailure, code,
                $"Windows error (Win32 code {win32}, HRESULT 0x{code:X8}).",
                $"Look up Win32 error {win32} and check the preceding log lines for the failing API.");
        }

        if (code >= 0xC0000000)
            return Failure(ExitCodeKind.Crash, code,
                $"Process terminated with NTSTATUS/exception code 0x{code:X8}.",
                "Check Windows Error Reporting, the Application event log and crash dumps.");

        if (code >= 0x80000000)
            return Failure(ExitCodeKind.HResultFailure, code,
                $"HRESULT failure 0x{code:X8}.",
                "Look up the HRESULT facility/code and check the preceding log lines for the failing component.");

        return Failure(ExitCodeKind.Unknown, code,
            $"Non-zero exit code {code} (0x{code:X8}) has no built-in meaning.",
            "Check the producing tool's documentation and the surrounding log lines.");
    }

    private static ExitCodeExplanation Failure(ExitCodeKind kind, uint code,
                                               string summary, string? suggestion)
        => new(code, kind, Succeeded: false, RebootRequired: false, summary, suggestion);

    private static ExitCodeExplanation Success(uint code, string summary, string? suggestion = null,
                                               bool rebootRequired = false)
        => new(code, rebootRequired ? ExitCodeKind.SuccessRebootRequired : ExitCodeKind.Success,
               Succeeded: true, RebootRequired: rebootRequired, summary, suggestion);

    private static Dictionary<uint, ExitCodeExplanation> BuildKnown()
    {
        var known = new Dictionary<uint, ExitCodeExplanation>
        {
            // Success
            [0] = Success(0, "The operation completed successfully (exit code 0)."),
            [3010] = Success(3010,
                "Success; a reboot is required to complete the installation (MSI 3010).",
                "Do not treat this as a failure. Schedule the pending reboot and continue.",
                rebootRequired: true),
            [1641] = Success(1641,
                "Success; a reboot was initiated to complete the installation (MSI 1641).",
                "Do not treat this as a failure; wait for the reboot and resume afterwards.",
                rebootRequired: true),

            // Windows Installer
            [1601] = Failure(ExitCodeKind.MsiFailure, 1601,
                "The Windows Installer service could not be accessed (MSI 1601).",
                "Check that the Windows Installer service (msiserver) is running and can be started."),
            [1602] = Failure(ExitCodeKind.MsiFailure, 1602,
                "Installation was cancelled by the user (MSI 1602).",
                "If this was not intentional, check whether the install ran interactively or was " +
                "cancelled by policy; rerun it unattended."),
            [1603] = Failure(ExitCodeKind.MsiFailure, 1603,
                "Fatal error during installation (MSI 1603).",
                "Inspect the matching MSI log (msiexec /l*v) for the first failing custom action " +
                "or return code; verify prerequisites and permissions."),
            [1618] = Failure(ExitCodeKind.MsiFailure, 1618,
                "Another installation is already in progress (MSI 1618).",
                "Wait for the other installation to finish or serialize deployments; retry later."),
            [1619] = Failure(ExitCodeKind.MsiFailure, 1619,
                "The installation package could not be opened (MSI 1619).",
                "Verify the package was fully downloaded, is readable and is a valid MSI."),
            [1620] = Failure(ExitCodeKind.MsiFailure, 1620,
                "The installation package could not be validated (MSI 1620).",
                "Verify package integrity and hash; replace the corrupt package."),
            [1625] = Failure(ExitCodeKind.MsiFailure, 1625,
                "Installation was prohibited by system policy (MSI 1625).",
                "Check DisableMSI, Software Restriction Policies / AppLocker and other installation policies."),
            [1638] = Failure(ExitCodeKind.MsiFailure, 1638,
                "Another version of this product is already installed (MSI 1638).",
                "Remove the existing product or raise the product version so the upgrade can proceed."),
            [1639] = Failure(ExitCodeKind.MsiFailure, 1639,
                "Invalid command line argument (MSI 1639).",
                "Check the installer command line passed by the deployment."),

            // HRESULT-wrapped Win32 errors
            [0x80070002] = Failure(ExitCodeKind.WindowsFailure, 0x80070002,
                "The system cannot find the file specified (0x80070002).",
                "Verify the referenced file or installer exists at the expected path and was downloaded completely."),
            [0x80070003] = Failure(ExitCodeKind.WindowsFailure, 0x80070003,
                "The system cannot find the path specified (0x80070003).",
                "Verify the target directory exists and the deployment creates it before use."),
            [0x80070005] = Failure(ExitCodeKind.WindowsFailure, 0x80070005,
                "Access is denied (0x80070005).",
                "Run under an account with the required permissions; check ACLs on the content, " +
                "install folder and registry keys."),
            [0x8007000E] = Failure(ExitCodeKind.WindowsFailure, 0x8007000E,
                "Not enough memory to complete the operation (E_OUTOFMEMORY, 0x8007000E).",
                "Close memory-heavy processes or increase available memory; check for leaks."),
            [0x80070020] = Failure(ExitCodeKind.WindowsFailure, 0x80070020,
                "The file is in use by another process (0x80070020).",
                "Identify the locking process (for example Resource Monitor) and retry when the file is released."),
            [0x80070032] = Failure(ExitCodeKind.WindowsFailure, 0x80070032,
                "The requested operation is not supported (0x80070032).",
                "Verify the OS version, architecture and installer type support this operation."),
            [0x80070057] = Failure(ExitCodeKind.WindowsFailure, 0x80070057,
                "Invalid parameter (0x80070057).",
                "Check the command line, policy and package arguments for invalid values."),
            [0x80070070] = Failure(ExitCodeKind.WindowsFailure, 0x80070070,
                "There is not enough disk space (0x80070070).",
                "Free space on the target drive (including the content cache) and retry."),
            [0x8007007E] = Failure(ExitCodeKind.WindowsFailure, 0x8007007E,
                "A required module or DLL was not found (0x8007007E).",
                "Verify prerequisites and that all dependent DLLs are present in the expected architecture/path."),
            [0x800704C7] = Failure(ExitCodeKind.WindowsFailure, 0x800704C7,
                "The operation was cancelled (0x800704C7).",
                "If unexpected, check user interaction, shutdown or service stop triggers."),
            [0x80070490] = Failure(ExitCodeKind.WindowsFailure, 0x80070490,
                "Element not found (0x80070490).",
                "Check whether the referenced product, registry key or file exists; verify the prior installation state."),
            [0x80070643] = Failure(ExitCodeKind.WindowsFailure, 0x80070643,
                "Fatal error during installation (0x80070643 wraps MSI 1603).",
                "Inspect the matching MSI log (msiexec /l*v) for the first failing custom action " +
                "or return code; verify prerequisites and permissions."),
            [0x80070652] = Failure(ExitCodeKind.WindowsFailure, 0x80070652,
                "Another installation is already in progress (0x80070652 wraps MSI 1618).",
                "Wait for the other installation to finish or serialize deployments; retry later."),

            // WinINet / network
            [0x80072EE2] = Failure(ExitCodeKind.WindowsFailure, 0x80072EE2,
                "The network operation timed out (0x80072EE2).",
                "Check connectivity, proxy and firewall; increase the timeout if the source is slow."),
            [0x80072EE7] = Failure(ExitCodeKind.WindowsFailure, 0x80072EE7,
                "The server name or address could not be resolved (0x80072EE7).",
                "Check DNS resolution and proxy configuration."),
            [0x80072EFD] = Failure(ExitCodeKind.WindowsFailure, 0x80072EFD,
                "A connection to the server could not be established (0x80072EFD).",
                "Verify the URL/host is reachable from this device; check proxy, firewall and DNS."),
            [0x80072F78] = Failure(ExitCodeKind.WindowsFailure, 0x80072F78,
                "The server returned an invalid or unrecognized response (0x80072F78).",
                "Check the proxy and the server endpoint; inspect the HTTP status in the log."),
            [0x80072F8F] = Failure(ExitCodeKind.WindowsFailure, 0x80072F8F,
                "A security error occurred in the SSL/TLS channel (0x80072F8F).",
                "Check TLS protocols, proxy interception and certificate trust."),

            // Generic COM/HRESULT
            [0x80004001] = Failure(ExitCodeKind.HResultFailure, 0x80004001,
                "Not implemented (E_NOTIMPL, 0x80004001).",
                "The called feature is not supported in this environment or version."),
            [0x80004004] = Failure(ExitCodeKind.HResultFailure, 0x80004004,
                "Operation aborted (E_ABORT, 0x80004004).",
                "Check whether the operation was cancelled, timed out, or stopped by the user/service."),
            [0x80004005] = Failure(ExitCodeKind.HResultFailure, 0x80004005,
                "Unspecified error (E_FAIL, 0x80004005).",
                "Look at the preceding log lines for the specific error; E_FAIL is only the wrapper."),
            [0x80040154] = Failure(ExitCodeKind.HResultFailure, 0x80040154,
                "Class not registered (REGDB_E_CLASSNOTREG, 0x80040154).",
                "Check the installed component/version and whether it is registered for this architecture."),

            // Crash / NTSTATUS / CLR exception codes
            [0xC0000005] = Failure(ExitCodeKind.Crash, 0xC0000005,
                "Access violation (0xC0000005) — the process crashed while reading or writing memory.",
                "Inspect crash dumps/Application event log; check incompatible DLLs or driver/installer bugs."),
            [0xC00000FD] = Failure(ExitCodeKind.Crash, 0xC00000FD,
                "Stack overflow (0xC00000FD).",
                "Check recursive calls or large stack usage in the failing component."),
            [0xC0000135] = Failure(ExitCodeKind.Crash, 0xC0000135,
                "A required DLL was not found (0xC0000135).",
                "Verify prerequisites and that all dependent DLLs are present in the expected architecture/path."),
            [0xC000013A] = Failure(ExitCodeKind.Crash, 0xC000013A,
                "The process was terminated by Ctrl+C / close (0xC000013A).",
                "Check whether a user, service stop or shutdown interrupted the process."),
            [0xC0000142] = Failure(ExitCodeKind.Crash, 0xC0000142,
                "A DLL failed to initialize (0xC0000142).",
                "Check the Application event log for the failing DLL and verify prerequisites/session context."),
            [0xC0000409] = Failure(ExitCodeKind.Crash, 0xC0000409,
                "Stack buffer overrun / fast-fail termination (0xC0000409).",
                "Inspect crash dumps and the Application event log; update the failing component."),
            [0xE0434352] = Failure(ExitCodeKind.Crash, 0xE0434352,
                ".NET exception terminated the process (0xE0434352).",
                "Read the .NET exception details in the Application event log or the nearby log lines."),
            [0xE06D7363] = Failure(ExitCodeKind.Crash, 0xE06D7363,
                "C++ exception terminated the process (0xE06D7363).",
                "Check the Application event log or a dump for the unhandled C++ exception."),

            // Intune Win32 app
            [0x87D1041C] = Failure(ExitCodeKind.IntuneFailure, 0x87D1041C,
                "The application was not detected after installation completed successfully (Intune 0x87D1041C).",
                "The installer succeeded; correct the detection rule (file/registry/MSI/script) so it " +
                "matches what the package actually creates."),
        };
        return known;
    }
}
