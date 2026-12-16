using System;
using Graphity;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.GraphToolkit.Editor;

namespace Unity.GraphToolkit.Graphity.Editor
{
    // Utility nodes indicate execution flow: Almost exclusively about execution and math. 
    // A Utility wire means "Please execute this thing". This is NOT on the audio thread (I think)

    /// What every trigger source shares: a Name game code finds it by, a Quantize grid, and an "On Play"
    /// output. The compiler gives each one an ID and a slice of the routing table (Runtime/Routing.cs), whatever fires it.
    [Serializable]
    internal abstract class TriggerNode : GraphityNode
    {
        internal const string k_Name = "Name";
        internal const string k_Quantize = "Quantize";

        // Game code finds the trigger by this name: graph.FindTrigger("Hit").
        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<string>(k_Name).WithDisplayName("Name");
            // Default grid for this trigger. A TriggerMessage can override it per fire.
            context.AddOption<Quantize>(k_Quantize).WithDisplayName("Quantize")
                .WithTooltip("Wait for the next beat or bar of the graph's transport before firing.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddOutputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("Trigger")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
        }

        internal Quantize QuantizeSetting
        {
            get
            {
                var q = Quantize.None;
                GetNodeOptionByName(k_Quantize)?.TryGetValue(out q);
                return q;
            }
        }
    }

    /// Like MetaSounds' "On Play" graph input: fires once, on the instance's first sample, every time the graph
    /// starts playing (AudioSource.Play, the toolbar preview, entering Play mode with Play On Awake).
    /// Wire it into Play inputs for anything that should start with the sound. Any number per graph; they're one trigger.
    [Serializable]
    internal class OnPlayNode : GraphityNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddOutputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("On Play")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
        }
    }

    /// A trigger fired from code (GraphityAudioGraph.Trigger) or the node's Fire button.
    [Serializable]
    internal class TriggerOutput : TriggerNode { }

    /// A trigger fired by a key: in Play mode and builds (Input System keyboard, see GraphityKeyTriggers),
    /// and in the graph window while the toolbar preview plays. Code and the Fire button still work too.
    [Serializable]
    internal class KeyTriggerNode : TriggerNode
    {
        internal const string k_Key = "Key";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<Key>(k_Key).WithDisplayName("Key")
                .WithTooltip("Fires this trigger when the key goes down. Holding it doesn't repeat.");
            base.OnDefineOptions(context);
        }

        internal Key KeySetting
        {
            get
            {
                var k = Key.None;
                GetNodeOptionByName(k_Key)?.TryGetValue(out k);
                return k;
            }
        }
    }

    /// A node with a value input and output whose type follows each other, like a probe that hands its value on
    /// unchanged: change the type on either side (its dropdown, or a wire that retypes it) and the other follows.
    /// The compiler reads straight through the output to the input (IValuePassThrough). Shared by Debug Log and
    /// TriggerVariable, so the type-sync rules live in one place.
    [Serializable]
    internal abstract class TypedPassThroughNode : GraphityNode, IValuePassThrough
    {
        /// The ID of the value input and of the output that repeats it.
        protected abstract string ValueIn { get; }
        protected abstract string ValueOut { get; }

        // The guard stops the follow-up change from bouncing back; [NonSerialized] because Graph Toolkit serializes node fields.
        [NonSerialized] bool m_SyncingTypes;

        /// Graph Toolkit calls this when a port's type changes: retype the other value port to match.
        protected override void OnPortDataTypeChanged(IPort port, Type oldType, Type newType)
        {
            base.OnPortDataTypeChanged(port, oldType, newType);
            if (m_SyncingTypes || newType == null)
                return;

            var other = port.Direction == PortDirection.Input && port.Name == ValueIn ? GetOutputPortByName(ValueOut)
                      : port.Direction == PortDirection.Output && port.Name == ValueOut ? GetInputPortByName(ValueIn)
                      : null;
            if (other == null || other.DataType == newType)
                return;

            m_SyncingTypes = true;
            try
            {
                if (!other.TrySetDataType(newType))
                    Debug.LogWarning($"Graphity: {GetType().Name} couldn't change its other value port to {newType.Name}.");
            }
            finally { m_SyncingTypes = false; }
        }

        /// Nodes saved before the output existed (or edited elsewhere) may load with the two types apart:
        /// line them up once, input wins. Deferred, because changing ports while the graph loads isn't safe.
        public override void OnEnable()
        {
            base.OnEnable();
            UnityEditor.EditorApplication.delayCall += AlignTypesOnLoad;
        }

        /// The deferred half of OnEnable: gives the output the input's type if they differ.
        void AlignTypesOnLoad()
        {
            if (Graph == null) return; // removed before the deferred call ran
            var input = GetInputPortByName(ValueIn);
            var output = GetOutputPortByName(ValueOut);
            if (input?.DataType == null || output == null || output.DataType == input.DataType)
                return;
            m_SyncingTypes = true;
            try { output.TrySetDataType(input.DataType); }
            finally { m_SyncingTypes = false; }
        }

        /// IValuePassThrough: the value output repeats the value input.
        public IPort PassThroughInput(IPort output) =>
            output?.Name == ValueOut ? GetInputPortByName(ValueIn) : null;
    }

    /// Passes a trigger and a value straight through: Play in -> On Play out on the same frame, and Value in ->
    /// Value out unchanged (bool, int, float or string). It makes no sound and isn't compiled: the routing
    /// table looks through it to whatever fires its Play input (AudioGraphCompiler.CollectPlaySources), and value reads
    /// look through it to its Value input (IValuePassThrough).
    [Serializable]
    internal class TriggerVariable : TypedPassThroughNode
    {
        internal const string k_Value = "Value";
        internal const string k_ValueOut = "ValueOut";

        /// What the Value ports can be. First = default for a new node.
        internal static readonly Type[] k_ValueTypes = { typeof(bool), typeof(int), typeof(float), typeof(string) };

        protected override string ValueIn => k_Value;
        protected override string ValueOut => k_ValueOut;

        /// Builds the trigger input and output and the two Value ports (one type, kept in sync by the base class).
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("Trigger")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            context.AddInputPort(k_Value)
                .WithDataTypes(k_ValueTypes)
                .WithDisplayName("Value")
                .WithTooltip("A bool, int, float or string. Pick the type from the port's dropdown.")
                .Build();

            context.AddOutputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("Trigger")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            context.AddOutputPort(k_ValueOut)
                .WithDataTypes(k_ValueTypes)
                .WithDisplayName("Value")
                .WithTooltip("The same value as the Value input, for wiring on.")
                .Build();
        }
    }

    /// Merges triggers: its one Trigger output fires whenever any of its Trigger inputs does (Trigger Count of them).
    /// It isn't compiled: the routing table looks through it, so a node wired to its output gets one route from each
    /// source wired into its inputs (AudioGraphCompiler.CollectPlaySources). The same source wired into two inputs
    /// counts once.
    [Serializable]
    internal class TriggerAny : GraphityNode
    {
        const string k_TriggerCount = "Trigger Count";
        const int k_MaxTriggers = 16;

        /// The Trigger Count option: how many trigger inputs to build. Delayed, so typing "12" doesn't build 1 port first.
        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<int>(k_TriggerCount).WithDisplayName("Trigger Count").WithDefaultValue(2).Delayed()
                .WithTooltip("How many trigger inputs. The output fires when any of them does.");
        }

        /// The Trigger Count option, kept within 1..16.
        int TriggerCount
        {
            get
            {
                var count = 2;
                GetNodeOptionByName(k_TriggerCount)?.TryGetValue(out count);
                return Mathf.Clamp(count, 1, k_MaxTriggers);
            }
        }

        /// Builds Trigger Count trigger inputs ("Trigger 0", "Trigger 1"...) and the one Trigger output.
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            var count = TriggerCount;
            for (var i = 0; i < count; i++)
                context.AddInputPort<QueueTrigger>($"Trigger {i}")
                    .WithConnectorUI(PortConnectorUI.Arrowhead)
                    .Build();
            context.AddOutputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("Trigger")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
        }
    }

    /// Logs its Message to the Console each time its Play input fires. Fired on the audio thread
    /// (sample-accurate, so quantized and chained triggers log when they really happen); the text itself
    /// is printed on the main thread a moment later, with the frame it fired on.
    [Serializable]
    internal class DebugLogNode : TypedPassThroughNode, IDspNode
    {
        internal const string k_Message = "Message";
        internal const string k_MessageOut = "MessageOut";

        protected override string ValueIn => k_Message;
        protected override string ValueOut => k_MessageOut;

        /// What the Message input can be. Pick one from the port's type dropdown, type a value in, or wire a
        /// constant/variable of that type. First = default, so a new node takes text like before.
        internal static readonly Type[] k_MessageTypes =
        {
            typeof(string), typeof(float), typeof(int), typeof(bool), typeof(double),
            typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Color),
            typeof(AudioGain), typeof(AudioFrequency), typeof(AudioClip),
        };

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("Trigger")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            context.AddInputPort(k_Message)
                .WithDataTypes(k_MessageTypes)
                .WithDisplayName("Message")
                .WithTooltip("Text or a value to print each time Play fires. Values print with their type.")
                .Build();

            // Pass-throughs, so a Debug Log can sit in the middle of a chain like a probe:
            // "On Play" fires on the same frame Play does (routing: this node's Started event);
            // "Message" hands on exactly what came in (the compiler reads straight through it, see IValuePassThrough).
            context.AddOutputPort<QueueTrigger>(Trigger_Port)
                .WithDisplayName("Trigger")
                .WithConnectorUI(PortConnectorUI.Arrowhead)
                .Build();
            context.AddOutputPort(k_MessageOut)
                .WithDataTypes(k_MessageTypes)
                .WithDisplayName("Message")
                .WithTooltip("The same value as the Message input, for wiring on.")
                .Build();
        }

        // Message type sync (input and output always share one type) and the pass-through: TypedPassThroughNode.

        public DspNodeDesc Compile(AudioGraphCompiler c)
        {
            // The value is read here, at compile time (it's a constant, a variable's default, or typed on the port),
            // and stored as text: the audio thread only ever sends back "message N fired at frame F".
            var value = c.ResolveAny(GetInputPortByName(k_Message), out var type);
            return new DspNodeDesc
            {
                op = DspOp.Log,
                inputA = -1,
                inputB = -1,
                resource = c.AddMessage(FormatMessage(value, type)),
            };
        }

        /// Text prints as-is; anything else prints as "value (type)", e.g. "0.5 (float)", "440 Hz (AudioFrequency)".
        internal static string FormatMessage(object value, Type type)
        {
            var typeName = TypeName(type ?? value?.GetType());
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            switch (value)
            {
                case null:
                    return type == null || type == typeof(string) ? "Triggered" : $"null ({typeName})";
                case string s:
                    return string.IsNullOrEmpty(s) ? "Triggered" : s;
                case float f:   return $"{f.ToString("G7", ci)} ({typeName})";
                case double d:  return $"{d.ToString("G15", ci)} ({typeName})";
                case bool b:    return $"{(b ? "true" : "false")} ({typeName})";
                case Vector2 v: return $"{v.ToString("G5")} ({typeName})";
                case Vector3 v: return $"{v.ToString("G5")} ({typeName})";
                case Vector4 v: return $"{v.ToString("G5")} ({typeName})";
                case Color col: return $"#{ColorUtility.ToHtmlStringRGBA(col)} {col.ToString("G3")} ({typeName})";
                case AudioGain g:
                    var db = g.Gain <= 0.0001f ? "-inf" : (20f * Mathf.Log10(g.Gain)).ToString("0.0", ci);
                    return $"{g.Gain.ToString("G5", ci)} ({db} dB) ({typeName})";
                case AudioFrequency fr: return $"{fr.Frequency.ToString("G7", ci)} Hz ({typeName})";
                case UnityEngine.Object o: return o != null ? $"{o.name} ({typeName})" : $"None ({typeName})";
                case IFormattable fmt: return $"{fmt.ToString(null, ci)} ({typeName})";
                default: return $"{value} ({typeName})";
            }
        }

        static string TypeName(Type t)
        {
            if (t == null) return "?";
            if (t == typeof(float)) return "float";
            if (t == typeof(int)) return "int";
            if (t == typeof(bool)) return "bool";
            if (t == typeof(double)) return "double";
            if (t == typeof(string)) return "string";
            return t.Name;
        }
    }
}
