using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class CmTraceLogClassifierTests
{
    [Theory]
    [InlineData(@"C:\Windows\CCM\Logs\smsts.log", CmTraceLogKind.TaskSequence)]
    [InlineData("smsts-20261221.log", CmTraceLogKind.TaskSequence)]
    [InlineData("SMSTS_old.log", CmTraceLogKind.TaskSequence)]
    [InlineData(@"C:\Windows\CCM\Logs\CcmExec.log", CmTraceLogKind.ConfigMgrClient)]
    [InlineData("CAS.log", CmTraceLogKind.ConfigMgrClient)]
    [InlineData("CAS_20261221.log", CmTraceLogKind.ConfigMgrClient)]
    [InlineData("casino.log", CmTraceLogKind.Other)]
    [InlineData(@"C:\Windows\CCM\Logs\AppEnforce.log", CmTraceLogKind.ConfigMgrClient)]
    [InlineData(@"C:\ProgramData\Microsoft\IntuneManagementExtension\Logs\AppEnforce.log",
               CmTraceLogKind.IntuneManagementExtension)]
    [InlineData(@"C:\ProgramData\Microsoft\IntuneManagementExtension\Logs\IntuneManagementExtension.log",
               CmTraceLogKind.IntuneManagementExtension)]
    [InlineData(@"C:\ProgramData\Microsoft\IntuneManagementExtension\Logs\AppWorkload.log",
               CmTraceLogKind.IntuneManagementExtension)]
    [InlineData("AppWorkload-20261221.log", CmTraceLogKind.IntuneManagementExtension)]
    [InlineData("AppEnforce.log", CmTraceLogKind.Other)]
    [InlineData(@"C:\Temp\unrelated.log", CmTraceLogKind.Other)]
    [InlineData("", CmTraceLogKind.Other)]
    [InlineData(null, CmTraceLogKind.Other)]
    public void ClassifiesKnownCmTraceSources(string? path, CmTraceLogKind expected)
        => Assert.Equal(expected, CmTraceLogClassifier.Classify(path));
}
