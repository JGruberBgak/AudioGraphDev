using System;
using System.Collections.Generic;
using System.Linq;
using Graphity;
using Unity.Graphity.Editor.Model;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// <summary>
    /// Pushes parameter values from an open graph to every playing instance of it.
    /// Works in Play mode and with Scene view audio on (AudioSource needs Play On Awake).
    /// Only values: added/removed nodes and rewiring take effect on the next Play().
    /// </summary>
    internal static class GraphityLiveLink
    {
        const float k_EditorRampSeconds = 0.01f; // 10 ms glide, enough to hide zipper noise

        /// Every playing instance of this graph: the toolbar preview, Play mode, or Scene view audio.
        static IReadOnlyList<GraphityAudioGraph.LiveInstance> GetLive(AudioDesignerGraph graph)
        {
            var path = GraphDatabase.GetGraphAssetPath(graph);
            if (string.IsNullOrEmpty(path))
                return System.Array.Empty<GraphityAudioGraph.LiveInstance>();

            var live = GraphityAudioGraph.GetLiveInstances(AssetDatabase.AssetPathToGUID(path));
            return live.Count > 0 ? live : FindPlayingSources(path);
        }

        /// Fires the trigger that came from this TriggerOutput node on every playing instance.
        /// Matched by node ID, because trigger IDs can differ between instances compiled at different times.
        /// Returns how many instances it reached.
        public static int FireTrigger(AudioDesignerGraph graph, string triggerNodeId)
        {
            var fired = 0;
            foreach (var instance in GetLive(graph))
            {
                var id = Array.IndexOf(instance.triggerNodeIds, triggerNodeId);
                if (id >= 0 && GraphityAudioGraph.Trigger(instance.handle, id))
                    fired++;
            }
            return fired;
        }

        public static void Push(AudioDesignerGraph graph)
        {
            var live = GetLive(graph);
            if (live.Count == 0)
                return;

            var output = graph.GetNodes().OfType<AudioOutputNode>().FirstOrDefault();
            if (output == null)
                return;

            // Same compile the importer does, but in memory. Reading the graph is allowed in OnGraphChanged.
            var compiler = new AudioGraphCompiler(null);
            compiler.CompileRoot(output);

            foreach (var instance in live)
            {
                for (var i = 0; i < compiler.Result.Count; i++)
                {
                    // Match by editor node ID: the playing instance was compiled at Play time,
                    // so indices may differ from today's compile if nodes were added since.
                    var index = Array.IndexOf(instance.nodeIds, compiler.NodeIds[i]);
                    if (index < 0)
                        continue; // node didn't exist when this instance started

                    var desc = compiler.Result[i];
                    GraphityAudioGraph.SetParameter(instance.handle, index, 0, desc.param0, k_EditorRampSeconds);
                    GraphityAudioGraph.SetParameter(instance.handle, index, 1, desc.param1, k_EditorRampSeconds);
                    if (desc.op == DspOp.ClipPlayer)
                    {
                        // Settings, not levels: no glide. Used from the clip's next retrigger or loop point; never a restart.
                        GraphityAudioGraph.SetParameter(instance.handle, index, ParamMessage.FadeInSlot, desc.fadeIn, 0f);
                        GraphityAudioGraph.SetParameter(instance.handle, index, ParamMessage.FadeOutSlot, desc.fadeOut, 0f);
                        GraphityAudioGraph.SetParameter(instance.handle, index, ParamMessage.LoopSlot, desc.loop ? 1f : 0f, 0f);
                        GraphityAudioGraph.SetParameter(instance.handle, index, ParamMessage.IndexSlot, desc.clipIndex, 0f);
                        GraphityAudioGraph.SetParameter(instance.handle, index, ParamMessage.SeekToMetricSlot, desc.seekToMetric ? 1f : 0f, 0f);
                    }
                }
                // Tempo glides nowhere: the clock re-anchors on the next block, keeping its beat position.
                GraphityAudioGraph.SetTempo(instance.handle, compiler.Transport.bpm, compiler.Transport.beatsPerBar);
            }
            GraphityPreview.OnTempoChanged(graph, compiler.Transport);
        }

        /// Fallback when the registry is empty (e.g. after a script recompile wiped it while Scene view
        /// audio kept playing): look for AudioSources in open scenes that are playing this graph.
        static IReadOnlyList<GraphityAudioGraph.LiveInstance> FindPlayingSources(string path)
        {
            var result = new List<GraphityAudioGraph.LiveInstance>();
            if (AssetDatabase.LoadMainAssetAtPath(path) is not GraphityAudioGraph asset)
                return result;

            var context = ControlContext.builtIn;
            foreach (var source in UnityEngine.Object.FindObjectsByType<AudioSource>())
            {
                if (!ReferenceEquals(source.generator, asset))
                    continue;

                var handle = source.generatorInstance;
                if (context.Exists(handle))
                    result.Add(new GraphityAudioGraph.LiveInstance(handle, asset.NodeIds.ToArray(), asset.TriggerNodeIds.ToArray(), asset.TriggerKeys.ToArray()));
            }
            return result;
        }
    }
}
