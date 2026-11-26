using MachiningMonitor.Contracts;
namespace AnalyzerSimulator;

/// <summary>Preserves Analyzer field selection while sharing change formatting with the device.</summary>
public static class ContextDiagnostics
{

    /// <summary>Returns the existing initial definition or subsequent business-field differences.</summary>
    public static IEnumerable<string> Changes(MachiningContext? previous, MachiningContext current) => MachiningMonitor.Core.ContextLogFormatter.Changes(previous,current);
}
