using System;
using System.Linq;
using Unity.GraphToolkit.Editor;
using Unity.GraphToolkit.Graphity.Editor;
using UnityEditor;

namespace Unity.Graphity.Editor.Model
{
    #region AudioDesignerGraph
    [Graph(AssetExtension)]
    [Serializable]
    internal class AudioDesignerGraph : Graph
    {
        public const string AssetExtension = "dsp";

        [MenuItem("Assets/Create/Graphity/Audio Designer Graph", false)]
        static void CreateAssetFile()
        {
            GraphDatabase.PromptInProjectBrowserToCreateNewAsset<AudioDesignerGraph>();
        }

        /*public override void OnEnable()
        {
            base.OnEnable();
            
            if (GetNodes().OfType<AudioOutputNode>().Count() == 0) //.Any()
            {
                AddNode(new AudioOutputNode());
            }
        }
        */
        public override void OnGraphChanged(GraphLogger infos)
        {
            GraphityLiveLink.Push(this); // no-op unless an instance is playing
            GraphityPreview.OnGraphChanged(this); // restarts the toolbar preview if the wiring changed

            var outputs = GetNodes().OfType<AudioOutputNode>().ToList();

            if (outputs.Count == 0)
            {
                infos.LogError("Add an Audio Output node to hear this graph.");
                return;
            }

            foreach (var extra in outputs.Skip(1))
                infos.LogWarning("Only the first Audio Output node is used.", extra);

            if (!outputs[0].GetInputPortByName(AudioOutputNode.In).IsConnected)
                infos.Log("Connect an audio signal to the output.", outputs[0]);
        }
        
    }
    #endregion AudioDesignerGraph
}
