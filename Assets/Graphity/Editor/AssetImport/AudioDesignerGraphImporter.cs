using System.IO;
using System.Linq;
using Graphity;
using Unity.Graphity.Editor.Model;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// <summary>
    /// Turns the editor-only .dsp graph into a GraphityAudioGraph (an IAudioGenerator) and makes
    /// it the asset's main object. Double-clicking still opens the graph editor; dragging the
    /// asset onto an AudioSource's Generator field plays it.
    /// Bump the version number whenever DspNodeDesc or the compile logic changes.
    /// </summary>
    [ScriptedImporter(24, AudioDesignerGraph.AssetExtension)]
    internal class AudioDesignerGraphImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            var runtime = ScriptableObject.CreateInstance<GraphityAudioGraph>();
            runtime.name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            runtime.SetAssetGuid(AssetDatabase.AssetPathToGUID(ctx.assetPath));

            var graph = GraphDatabase.LoadGraphForImporter<AudioDesignerGraph>(ctx.assetPath);
            if (graph == null)
            {
                ctx.LogImportError($"Failed to load audio graph: {ctx.assetPath}");
            }
            else
            {
                var output = graph.GetNodes().OfType<AudioOutputNode>().FirstOrDefault();
                if (output != null)
                {
                    var compiler = new AudioGraphCompiler(ctx);
                    compiler.CompileRoot(output);
                    runtime.SetNodes(compiler.Result);
                    runtime.SetClips(compiler.Clips);
                    runtime.SetMessages(compiler.Messages);
                    runtime.SetRoutes(compiler.Routes, compiler.TriggerRoutes);
                    runtime.SetOnPlayTrigger(compiler.OnPlayTrigger);
                    runtime.SetNodeIds(compiler.NodeIds);
                    runtime.SetTriggers(compiler.TriggerNames, compiler.TriggerNodeIds, compiler.TriggerQuantize, compiler.TriggerKeys);
                    runtime.SetTransport(compiler.Transport);
                }
                // No output node: the asset stays valid but silent. AudioDesignerGraph.OnGraphChanged
                // already shows the error in the editor.
            }

            ctx.AddObjectToAsset("AudioGraph", runtime);
            ctx.SetMainObject(runtime);
        }
    }
}
