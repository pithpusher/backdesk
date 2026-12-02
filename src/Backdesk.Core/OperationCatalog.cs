using Backdesk.Core.Ops;

namespace Backdesk.Core;

/// <summary>Builds the single operation table. All behavior reachable from the CLI or MCP lives here.</summary>
internal static class OperationCatalog
{
    public static OperationTable Build(Broker broker)
    {
        var table = new OperationTable();
        var runner = new ActionRunner(broker);
        SessionOps.Register(table, broker, runner);
        ObserveOps.Register(table, broker, runner);
        InputOps.Register(table, broker, runner);
        HumanOps.Register(table, broker);
        WorkflowOps.Register(table, broker);
        return table;
    }
}
