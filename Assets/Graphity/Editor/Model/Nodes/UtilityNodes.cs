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
        internal const string k_Name = "Name";

        // Game code finds the trigger by this name: graph.FindTrigger("Hit").
        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<string>(k_Name).WithDisplayName("Name");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddOutputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("On Play")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
        }
    }
   
}