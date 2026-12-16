using System;
using System.Linq;
using Unity.GraphToolkit.Editor;
using Unity.GraphToolkit.Graphity.Editor;
using UnityEditor;
using UnityEngine;
using Graphity;

namespace Unity.Graphity.Editor.Model
{
    #region AudioDesignerGraph
    [Graph(AssetExtension)]
    [Serializable]
    internal class AudioDesignerGraph : Graph
    {
        public const string AssetExtension = "dsp";

        // Graph-level tempo, saved in the .dsp with the graph. Edited from the toolbar's BPM slider;
        // quantized triggers snap to it. Plain serialized fields: Graph Toolkit stores this object by SerializeReference.
        [SerializeField] float m_Bpm = 120f;
        [SerializeField] int m_BeatsPerBar = 4;

        public TransportSettings Transport => new TransportSettings { bpm = m_Bpm, beatsPerBar = m_BeatsPerBar }.Sanitized();

        /// Set the tempo. `recordUndo` false lets a slider drag group many changes into one undo step
        /// (the caller wraps the drag in UndoBeginRecordGraph/UndoEndRecordGraph).
        public void SetBpm(float bpm, bool recordUndo = true)
        {
            bpm = Mathf.Clamp(bpm, TransportSettings.k_MinBpm, TransportSettings.k_MaxBpm);
            if (Mathf.Approximately(bpm, m_Bpm)) return;
            if (recordUndo) UndoBeginRecordGraph("Change BPM");
            m_Bpm = bpm;
            if (recordUndo) UndoEndRecordGraph();
            GraphityLiveLink.Push(this); // re-time every playing instance now, on the audio thread
        }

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
