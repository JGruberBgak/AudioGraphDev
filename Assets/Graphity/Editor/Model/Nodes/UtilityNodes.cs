using System;
using Graphity;
using UnityEngine;
using Unity.GraphToolkit.Editor;

namespace Unity.GraphToolkit.Graphity.Editor
{
    // Utility nodes indicate execution flow: Almost exclusively about execution and math. 
    // A Utility wire means "Please execute this thing". This is NOT on the audio thread (I think)

    [Serializable]
    internal class TriggerOutput : GraphityNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddOutputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("On Play")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
        }
    }
   
}