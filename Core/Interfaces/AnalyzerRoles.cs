namespace LumeLite.Core.Interfaces;

/// <summary>
/// Marker for analyzers whose findings describe a specific log format or domain (for example
/// ConfigMgr task sequences or Intune app deployments). Their related entries count as covered,
/// so generic pattern or repetition findings for the same entries are suppressed.
/// </summary>
public interface ISpecificRecordAnalyzer : IRecordAnalyzer
{
}

/// <summary>
/// Marker for format-neutral pattern or repetition analyzers. A finding is suppressed when all
/// of its linked entries are already covered by a specific analyzer finding.
/// </summary>
public interface IGenericRecordAnalyzer : IRecordAnalyzer
{
}
