using System;
using Unity.GraphToolkit.Editor;

namespace Graphity
{
    [Serializable]
    internal abstract class GraphityNode : Node
    {
        public const string Trigger_Port = "TriggerPort";

        protected void AddInputOutputExecutionPorts(IPortDefinitionContext context)
        {
            context.AddInputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("Play")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            /*context.AddInputPort(EXECUTION_PORT_DEFAULT_NAME)
                .WithDisplayName("Stop")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            */

            context.AddOutputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("On Play")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            /*context.AddOutputPort(EXECUTION_PORT_DEFAULT_NAME)
                .WithDisplayName("On Stop")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            context.AddOutputPort(EXECUTION_PORT_DEFAULT_NAME)
                .WithDisplayName("On Loop")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            */
        }
    }
}