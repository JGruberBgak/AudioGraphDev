using System.Linq;
using System.Collections.Generic;
using Graphity;
using Unity.Graphity.Editor.Model;
using Unity.GraphToolkit.Editor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// <summary>
    /// Implemented by every editor node that becomes a DSP operation.
    /// </summary>
    /// A node whose value output just repeats one of its inputs (Debug Log's Message). Value resolution
    /// reads straight through it to whatever feeds that input.
    internal interface IValuePassThrough
    {
        /// The input that `output` repeats, or null if it isn't a pass-through output.
        IPort PassThroughInput(IPort output);
    }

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

        public void CompileRoot(AudioOutputNode output)
        {
            // Tempo is a graph-level setting, edited from the toolbar (GraphityPlayToolbarToggle).
            if (output.Graph is AudioDesignerGraph graph)
            {
                m_Transport = graph.Transport;
                // Debug Log nodes have no audio output, so nothing reaches them from the Output: compile them
                // directly. First, so the Output stays the last node (the runtime relies on that).
                foreach (var log in graph.GetNodes().OfType<DebugLogNode>())
                    if (log.GetInputPortByName(GraphityNode.Trigger_Port)?.IsConnected ?? false) // unwired = never fires
                        CompileNode(log);
            }
            CompileNode(output);
            BuildRoutes();
        }

        TransportSettings m_Transport = TransportSettings.Default;
        public TransportSettings Transport => m_Transport;

        /// Returns the buffer index of whatever is wired into this AudioSignal input, or -1 for silence.
        public int CompileAudioInput(IPort input)
        {
            var source = input?.FirstConnectedPort;
            return source == null ? -1 : CompileNode(source.GetNode());
        }

        readonly List<string> m_Messages = new();
        public List<string> Messages => m_Messages;
        public int AddMessage(string message)
        {
            var i = m_Messages.IndexOf(message); // identical texts share one entry
            if (i < 0) { i = m_Messages.Count; m_Messages.Add(message); }
            return i;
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

        const int k_MaxPassThroughDepth = 16; // guards a loop of pass-through wires

        /// The input a pass-through node repeats on the output `source`, or null.
        IPort PassThroughOf(IPort source, int depth)
        {
            if (source?.GetNode() is not IValuePassThrough p) return null;
            if (depth >= k_MaxPassThroughDepth)
            {
                m_Ctx?.LogImportError("Value wires loop back through pass-through nodes; using default.");
                return null;
            }
            return p.PassThroughInput(source);
        }

        public T ResolveObject<T>(IPort port, int depth = 0) where T : UnityEngine.Object
        {
            var source = port.FirstConnectedPort;
            switch (source?.GetNode())
            {
                case IConstantNode c: c.TryGetValue(out T cv); return cv;
                case IVariableNode v: v.Variable.TryGetDefaultValue(out T vv); return vv;
                case null: port.TryGetValue(out T embedded); return embedded;
                case IValuePassThrough:
                    var through = PassThroughOf(source, depth);
                    return through != null ? ResolveObject<T>(through, depth + 1) : null;
                default: return null;
            }
        }
        
        /// Reads a value input of any type (float, AudioGain, AudioFrequency...): the connected
        /// constant/variable, or the inline value on the port.
        public T Resolve<T>(IPort port, int depth = 0)
        {
            var source = port.FirstConnectedPort;
            switch (source?.GetNode())
            {
                case IValuePassThrough:
                    var through = PassThroughOf(source, depth);
                    return through != null ? Resolve<T>(through, depth + 1) : default;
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

        static readonly System.Reflection.MethodInfo s_PortTryGetValue = GenericTryGet(typeof(IPort), nameof(IPort.TryGetValue));
        static readonly System.Reflection.MethodInfo s_ConstantTryGetValue = GenericTryGet(typeof(IConstantNode), nameof(IConstantNode.TryGetValue));
        static readonly System.Reflection.MethodInfo s_VariableTryGetDefault = GenericTryGet(typeof(IVariable), nameof(IVariable.TryGetDefaultValue));

        /// The `bool Name<T>(out T)` method on an interface, found by shape so a future overload can't make it ambiguous.
        static System.Reflection.MethodInfo GenericTryGet(System.Type owner, string name)
        {
            foreach (var m in owner.GetMethods())
                if (m.Name == name && m.IsGenericMethodDefinition && m.GetParameters().Length == 1 && m.GetParameters()[0].IsOut)
                    return m;
            return null;
        }

        /// Resolve for a port whose type is only known at edit time (a multi-type port): reads the connected
        /// constant/variable, or the value typed on the port, as whatever type it currently is. `type` = that type.
        public object ResolveAny(IPort port, out System.Type type, int depth = 0)
        {
            type = null;
            if (port == null) return null;

            var source = port.FirstConnectedPort;
            switch (source?.GetNode())
            {
                case IValuePassThrough:
                    var through = PassThroughOf(source, depth);
                    return through != null ? ResolveAny(through, out type, depth + 1) : null;
                case IConstantNode c:
                    type = c.DataType;
                    return Invoke(s_ConstantTryGetValue, c, type);
                case IVariableNode v:
                    type = v.Variable.DataType;
                    return Invoke(s_VariableTryGetDefault, v.Variable, type);
                case null:
                    type = port.DataType;
                    return Invoke(s_PortTryGetValue, port, type);
                default:
                    m_Ctx?.LogImportWarning($"Port '{port.Name}' is connected to a node that can't provide a constant value; printing nothing.");
                    return null;
            }

            // TryGetValue<T>(out T) with T picked at runtime: the out value comes back in args[0].
            static object Invoke(System.Reflection.MethodInfo generic, object target, System.Type t)
            {
                if (generic == null || t == null) return null;
                var args = new object[1];
                var ok = (bool)generic.MakeGenericMethod(t).Invoke(target, args);
                return ok ? args[0] : null;
            }
        }

        // ---- Triggers and routing (see Runtime/Routing.cs) ----
        // Each trigger node (TriggerOutput, KeyTriggerNode) reaching a compiled node's Play input gets an ID.
        // Every Play wire becomes a Route on its source: a trigger, or another compiled node's "On Play" (Started).
        // Nodes that aren't compiled (no audio path to the Output) can't emit at runtime, so a wire through one
        // is followed back to whatever starts it.
        const int k_MaxTriggers = 64; // the realtime keeps per-trigger quantize in a fixed-size list
        readonly Dictionary<object, int> m_TriggerIds = new();
        readonly List<string> m_TriggerNames = new();
        public List<string> TriggerNames => m_TriggerNames;
        readonly List<string> m_TriggerNodeIds = new(); // parallel: editor node ID of each trigger node
        public List<string> TriggerNodeIds => m_TriggerNodeIds;
        readonly List<Quantize> m_TriggerQuantize = new(); // parallel: each trigger's default grid
        public List<Quantize> TriggerQuantize => m_TriggerQuantize;
        readonly List<Key> m_TriggerKeys = new(); // parallel: the key that fires it, Key.None for code/button only
        public List<Key> TriggerKeys => m_TriggerKeys;

        readonly List<Route> m_Routes = new();
        public List<Route> Routes => m_Routes;
        readonly List<RouteRange> m_TriggerRoutes = new(); // parallel to the trigger lists
        public List<RouteRange> TriggerRoutes => m_TriggerRoutes;

        /// What starts a node: a trigger, another compiled node's Started event, or nothing (it plays from frame 0).
        readonly struct PlaySource
        {
            public readonly int trigger; // >= 0: trigger ID
            public readonly int node;    // >= 0: compiled node index
            PlaySource(int trigger, int node) { this.trigger = trigger; this.node = node; }
            public static PlaySource None => new(-1, -1);
            public static PlaySource Trigger(int id) => new(id, -1);
            public static PlaySource Node(int index) => new(-1, index);
        }

        PlaySource PlaySourceOf(Node node, int depth = 0)
        {
            if (depth > 32)
            {
                m_Ctx?.LogImportError($"Trigger wires loop back on themselves at {node.GetType().Name}.");
                return PlaySource.None;
            }

            // One wire per Play input for now (FirstConnectedPort); a route list per source has room for more.
            var source = node.GetInputPortByName(GraphityNode.Trigger_Port)?.FirstConnectedPort?.GetNode();
            switch (source)
            {
                case TriggerNode t: // TriggerOutput or KeyTriggerNode
                    var id = TriggerIdOf(t);
                    return id < 0 ? PlaySource.None : PlaySource.Trigger(id);
                case OnPlayNode:
                    var onPlay = OnPlayTriggerId();
                    return onPlay < 0 ? PlaySource.None : PlaySource.Trigger(onPlay);
                case GraphityNode upstream when m_Indices.TryGetValue(upstream, out var index) && index >= 0:
                    return PlaySource.Node(index);
                case GraphityNode upstream:
                    return PlaySourceOf(upstream, depth + 1); // not compiled: it starts when its own source does
                default:
                    return PlaySource.None; // nothing wired: always on
            }
        }

        /// Fills initialState / onStarted on every compiled node, and the trigger route ranges.
        void BuildRoutes()
        {
            var objects = new object[m_Nodes.Count];
            foreach (var pair in m_Indices)
                if (pair.Value >= 0) objects[pair.Value] = pair.Key;

            var byTrigger = new Dictionary<int, List<Route>>();
            var byNode = new Dictionary<int, List<Route>>();
            for (var i = 0; i < m_Nodes.Count; i++)
            {
                var source = objects[i] is Node node ? PlaySourceOf(node) : PlaySource.None;
                var wired = source.trigger >= 0 || source.node >= 0;
                var desc = m_Nodes[i];
                // Nothing wired into Play: playing from frame 0. Wired: Idle until its trigger or source starts it.
                desc.initialState = wired ? NodeState.Idle : NodeState.Playing;
                m_Nodes[i] = desc;

                var route = new Route { target = i, action = NodeAction.Start };
                if (source.trigger >= 0) Add(byTrigger, source.trigger, route);
                else if (source.node >= 0) Add(byNode, source.node, route);
            }

            // Flatten into one list, a contiguous range per source.
            for (var t = 0; t < m_TriggerNames.Count; t++)
                m_TriggerRoutes.Add(Append(byTrigger, t));
            for (var n = 0; n < m_Nodes.Count; n++)
            {
                var desc = m_Nodes[n];
                desc.onStarted = Append(byNode, n);
                m_Nodes[n] = desc;
            }

            static void Add(Dictionary<int, List<Route>> map, int key, Route route)
            {
                if (!map.TryGetValue(key, out var list)) map[key] = list = new List<Route>();
                list.Add(route);
            }
        }

        RouteRange Append(Dictionary<int, List<Route>> map, int key)
        {
            if (!map.TryGetValue(key, out var list)) return RouteRange.Empty;
            var range = new RouteRange { first = m_Routes.Count, count = list.Count };
            m_Routes.AddRange(list);
            return range;
        }

        /// The trigger every On Play node shares; the realtime fires it on frame 0. -1 if no On Play node is wired.
        public int OnPlayTrigger { get; private set; } = -1;
        const string k_OnPlayKey = "OnPlay"; // trigger key and "node ID" (there's one On Play trigger, not one per node)

        int OnPlayTriggerId()
        {
            if (OnPlayTrigger < 0)
                OnPlayTrigger = AddTrigger(k_OnPlayKey, "On Play", k_OnPlayKey, Quantize.None, Key.None);
            return OnPlayTrigger;
        }

        int TriggerIdOf(TriggerNode t)
        {
            if (m_TriggerIds.TryGetValue(t, out var id))
                return id;

            string name = null;
            t.GetNodeOptionByName(TriggerNode.k_Name)?.TryGetValue(out name);
            var key = t is KeyTriggerNode k ? k.KeySetting : Key.None;
            if (string.IsNullOrEmpty(name) && key != Key.None)
                name = $"Key {key}"; // so FindTrigger("Key Space") works without naming it
            return AddTrigger(t, name, t.ID.ToString(), t.QuantizeSetting, key);
        }

        int AddTrigger(object key, string name, string nodeId, Quantize quantize, Key keyboardKey)
        {
            if (m_TriggerNames.Count >= k_MaxTriggers)
            {
                m_Ctx?.LogImportError($"More than {k_MaxTriggers} triggers in one graph; extra ones are ignored.");
                return -1;
            }

            var id = m_TriggerNames.Count;
            m_TriggerNames.Add(string.IsNullOrEmpty(name) ? $"Trigger {id}" : name);
            m_TriggerNodeIds.Add(nodeId);
            m_TriggerQuantize.Add(quantize);
            m_TriggerKeys.Add(keyboardKey);
            m_TriggerIds[key] = id;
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
            m_InProgress.Remove(node);

            var index = m_Nodes.Count;
            m_Nodes.Add(desc);
            m_NodeIds.Add(node is Node n ? n.ID.ToString() : string.Empty);
            m_Indices[node] = index;
            return index;
        }
    }
}
