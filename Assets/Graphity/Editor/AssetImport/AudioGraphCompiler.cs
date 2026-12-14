using System.Collections.Generic;
using Graphity;
using Unity.GraphToolkit.Editor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// <summary>
    /// Implemented by every editor node that becomes a DSP operation.
    /// </summary>
    internal interface IDspNode
    {
        /// Build this node's descriptor. Call compiler.CompileAudioInput on your AudioSignal
        /// inputs first; that compiles upstream nodes and returns their buffer index.
        DspNodeDesc Compile(AudioGraphCompiler compiler);
    }

    /// <summary>
    /// Walks the editor graph backwards from the Output node (depth-first, post-order), which
    /// yields a list where every node appears after its inputs. Each node's position in that
    /// list is also the index of its scratch buffer at runtime. A node feeding several
    /// inputs is compiled once and its buffer is shared.
    /// </summary>
    internal class AudioGraphCompiler
    {
        readonly AssetImportContext m_Ctx;
        readonly List<DspNodeDesc> m_Nodes = new();
        readonly List<string> m_NodeIds = new(); // parallel to m_Nodes: editor node ID of each compiled node
        readonly Dictionary<object, int> m_Indices = new();
        readonly HashSet<object> m_InProgress = new(); // wtf is this? I know its to prevent feedback loops during compilation but huh?

        public AudioGraphCompiler(AssetImportContext ctx) => m_Ctx = ctx;

        public List<DspNodeDesc> Result => m_Nodes;
        public List<string> NodeIds => m_NodeIds;

        public void CompileRoot(AudioOutputNode output) => CompileNode(output);

        /// Returns the buffer index of whatever is wired into this AudioSignal input, or -1 for silence.
        public int CompileAudioInput(IPort input)
        {
            var source = input?.FirstConnectedPort;
            return source == null ? -1 : CompileNode(source.GetNode());
        }

        readonly List<AudioClip> m_Clips = new();
        public List<AudioClip> Clips => m_Clips;
        public int AddClip(AudioClip clip)
        {
            if (clip == null) return -1;
            var i = m_Clips.IndexOf(clip);          // two nodes using the same clip share one entry
            if (i < 0) { i = m_Clips.Count; m_Clips.Add(clip); }
            return i;
        }

        public T ResolveObject<T>(IPort port) where T : UnityEngine.Object
        {
            switch (port.FirstConnectedPort?.GetNode())
            {
                case IConstantNode c: c.TryGetValue(out T cv); return cv;
                case IVariableNode v: v.Variable.TryGetDefaultValue(out T vv); return vv;
                case null: port.TryGetValue(out T embedded); return embedded;
                default: return null;
            }
        }
        
        /// Reads a value input of any type (float, AudioGain, AudioFrequency...): the connected
        /// constant/variable, or the inline value on the port.
        public T Resolve<T>(IPort port)
        {
            var source = port.FirstConnectedPort;
            switch (source?.GetNode())
            {
                case IConstantNode c:
                    c.TryGetValue(out T cv);
                    return cv;
                case IVariableNode v:
                    v.Variable.TryGetDefaultValue(out T vv);
                    return vv;
                case null:
                    port.TryGetValue(out T embedded);
                    return embedded;
                default:
                    m_Ctx?.LogImportWarning($"Port '{port.Name}' is connected to a node that can't provide a constant {typeof(T).Name}; using default.");
                    return default;
            }
        }

        public float ResolveFloat(IPort port) => Resolve<float>(port);

        // ---- Triggers ----
        // Each TriggerOutput node reached from a Play input gets an ID (its bit in DspNodeDesc.startMask).
        // "On Play" outputs of other nodes are resolved here at compile time: a node wired to A's On Play
        // gets A's mask, so both start on the same frame with no work on the audio thread.
        const int k_MaxTriggers = 64;
        readonly Dictionary<object, int> m_TriggerIds = new();
        readonly List<string> m_TriggerNames = new();
        public List<string> TriggerNames => m_TriggerNames;
        readonly List<string> m_TriggerNodeIds = new(); // parallel: editor node ID of each TriggerOutput
        public List<string> TriggerNodeIds => m_TriggerNodeIds;

        ulong StartMaskOf(Node node, int depth = 0)
        {
            if (depth > 32)
            {
                m_Ctx?.LogImportError($"Trigger wires loop back on themselves at {node.GetType().Name}.");
                return 0UL;
            }

            // One wire per Play input for now (FirstConnectedPort); the mask is ready for more.
            var source = node.GetInputPortByName(GraphityNode.Trigger_Port)?.FirstConnectedPort?.GetNode();
            switch (source)
            {
                case TriggerOutput t:
                    var id = TriggerIdOf(t);
                    return id < 0 ? 0UL : 1UL << id;
                case GraphityNode upstream:
                    return StartMaskOf(upstream, depth + 1);
                default:
                    return 0UL; // nothing wired: always on
            }
        }

        int TriggerIdOf(TriggerOutput t)
        {
            if (m_TriggerIds.TryGetValue(t, out var id))
                return id;
            if (m_TriggerNames.Count >= k_MaxTriggers)
            {
                m_Ctx?.LogImportError($"More than {k_MaxTriggers} triggers in one graph; extra ones are ignored.");
                return -1;
            }

            string name = null;
            t.GetNodeOptionByName(TriggerOutput.k_Name)?.TryGetValue(out name);
            id = m_TriggerNames.Count;
            m_TriggerNames.Add(string.IsNullOrEmpty(name) ? $"Trigger {id}" : name);
            m_TriggerNodeIds.Add(t.ID.ToString());
            m_TriggerIds[t] = id;
            return id;
        }

        /// <summary>
        /// sumarizes nodes as an integer index as is used by inputA, inputB, param0, param1, resource, op, and waveform.
        /// </summary>
        int CompileNode(object node)
        {
            if (m_Indices.TryGetValue(node, out var existing))
                return existing;

            if (node is not IDspNode dsp)
            {
                m_Ctx?.LogImportWarning($"{node.GetType().Name} is wired into an audio input but isn't a DSP node; treating as silence.");
                return -1;
            }

            if (!m_InProgress.Add(node))
            {
                // Feedback needs a one-block delay node; plain cycles aren't allowed.
                m_Ctx?.LogImportError($"Cycle detected at {node.GetType().Name}. Audio feedback needs a delay node.");
                return -1;
            }

            var desc = dsp.Compile(this); // compiles inputs first
            desc.startMask = node is Node trig ? StartMaskOf(trig) : 0UL;
            m_InProgress.Remove(node);

            var index = m_Nodes.Count;
            m_Nodes.Add(desc);
            m_NodeIds.Add(node is Node n ? n.ID.ToString() : string.Empty);
            m_Indices[node] = index;
            return index;
        }
    }
}
