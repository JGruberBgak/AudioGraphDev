using System;
using Graphity;
using UnityEngine;
using Unity.GraphToolkit.Editor;

namespace Unity.GraphToolkit.Graphity.Editor
{
    // Audio nodes are pure dataflow: no execution ports. An AudioSignal wire means
    // "this buffer feeds that one", evaluated every audio block.

    [Serializable]
    internal class ClipPlayerNode : GraphityNode, IDspNode
    {
        const string k_Clip = "Clip";              // the first clip's port; later ones are "Clip 1", "Clip 2"...
        const string k_ClipCount = "Clip Count";
        internal const string k_Index = "Index"; // internal: the compiler matches TriggerVariables wired into it
        const int k_MaxClips = 64;
        const string Out = "Out";
        internal const string k_Loop = "Loop";       // internal: ClipPlayerNodeView shows the fades only while it's on
        const string k_SeekToMetric = "Seek to Metric";
        internal const string k_FadeIn = "Fade In";
        internal const string k_FadeOut = "Fade Out";

        /// The Clip Count option: how many clip inputs the node has. Delayed, so typing "12" doesn't build 1 port first.
        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<int>(k_ClipCount).WithDisplayName("Clip Count").WithDefaultValue(1).Delayed()
                .WithTooltip("How many clips this node holds. Index picks the one that plays.");
        }

        /// How many clip inputs to build: the Clip Count option, kept within 1..64.
        int ClipCount
        {
            get
            {
                var count = 1;
                GetNodeOptionByName(k_ClipCount)?.TryGetValue(out count);
                return Mathf.Clamp(count, 1, k_MaxClips);
            }
        }

        /// The port ID of clip `i`. The first keeps the old "Clip" ID, so graphs made before clip lists keep their clip.
        static string ClipPortName(int i) => i == 0 ? k_Clip : $"{k_Clip} {i}";

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddInputOutputExecutionPorts(context);
            var count = ClipCount;
            for (var i = 0; i < count; i++)
                context.AddInputPort<AudioClip>(ClipPortName(i)).WithDisplayName(count == 1 ? k_Clip : $"{k_Clip} {i}").Build();
            // Which clip plays: read when the clip starts (Play, retrigger, or a loop's next pass), so changing it never
            // cuts the playing pass. Wraps around the list. Only shown when there's more than one clip.
            if (count > 1)
                context.AddInputPort<int>(k_Index).WithDefaultValue(0)
                    .WithCapacity(PortCapacity.Multi) // any number of wires: each TriggerVariable brings its value with its trigger
                    .WithTooltip("Which clip plays (0 = the first). Read on Play, retrigger and each loop; wraps around the list. " +
                                 "Wire several TriggerVariables in (each also wired toward Play): the one that fired picks the clip.").Build();
            // A value input rather than an option: tick it on the node, or wire a bool constant/variable into it.
            context.AddInputPort<bool>(k_Loop).WithDefaultValue(false).Build();
            // Play/retrigger start the clip where it would be had it started on the transport's beat 0 and looped since.
            context.AddInputPort<bool>(k_SeekToMetric).WithDefaultValue(false)
                .WithTooltip("Start at the clip position that matches the current bar and beat (beats played so far, modulo the clip's length), " +
                             "so it lands in time with the metronome. The clip comes in about 50 ms after its trigger.").Build();
            // Crossfade lengths in ms, used only while Loop is on (by loops and retriggers): the new pass fades in while the old one fades out,
            // so the jump doesn't click. Value inputs like Loop: type them on the node, or wire a float constant/variable.
            context.AddInputPort<float>(k_FadeIn).WithDisplayName("Fade In (ms)").WithDefaultValue(5f)
                .WithTooltip("Milliseconds the new pass takes to rise to full level on a retrigger or loop. Only used while Loop is on.").Build();
            context.AddInputPort<float>(k_FadeOut).WithDisplayName("Fade Out (ms)").WithDefaultValue(5f)
                .WithTooltip("Milliseconds the old pass takes to fall to silence. On a loop it ends exactly at the clip's end. Only used while Loop is on.").Build();

            // The custom-typed output: only AudioSignal inputs will accept this wire.
            context.AddOutputPort<AudioSignal>(Out).Build(); // polymorphic port for mono and stereo later 
            // context.AddOutputPort(k_OutputName)    
            // .WithDataTypes(typeof(float), typeof(Vector2), typeof(Vector3))    
            // .Build();
        }

        /// Flattens the node for the runtime. Its clips go into the asset's clip list as one contiguous run (resource =
        /// the first, clipCount = how many). The Fade In / Fade Out inputs are typed in ms and stored in seconds.
        public DspNodeDesc Compile(AudioGraphCompiler c)
        {
            var count = ClipCount;
            var clips = new AudioClip[count];
            for (var i = 0; i < count; i++)
                clips[i] = c.ResolveObject<AudioClip>(GetInputPortByName(ClipPortName(i)));
            var index = GetInputPortByName(k_Index);
            return new DspNodeDesc
            {
                op = DspOp.ClipPlayer,
                inputA = -1,
                inputB = -1,
                resource = c.AddClips(clips),
                clipCount = count,
                clipIndex = index != null ? c.Resolve<int>(index) : 0, // typed, or a wired int constant/variable
                param0 = -1, //c.Resolve<AudioGain>(GetInputPortByName(k_Gain)).Gain,
                param1 = -1,
                loop = c.Resolve<bool>(GetInputPortByName(k_Loop)), // the ticked box, or a wired bool constant/variable
                seekToMetric = c.Resolve<bool>(GetInputPortByName(k_SeekToMetric)),
                fadeIn = Mathf.Max(0f, c.Resolve<float>(GetInputPortByName(k_FadeIn))) / 1000f,
                fadeOut = Mathf.Max(0f, c.Resolve<float>(GetInputPortByName(k_FadeOut))) / 1000f,
            };
        }
        
    }
    
    [Serializable]
    internal class OscillatorNode : GraphityNode, IDspNode
    {
        const string k_Waveform = "Waveform";
        internal const string k_Frequency = "Frequency";


        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<Waveform>(k_Waveform).WithDisplayName("Waveform");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddInputOutputExecutionPorts(context);
            context.AddInputPort<AudioFrequency>(k_Frequency).WithDefaultValue(new AudioFrequency { Frequency = 440f }).Build();
            context.AddOutputPort<AudioSignal>("Out").Build();
        }

        public DspNodeDesc Compile(AudioGraphCompiler c)
        {
            GetNodeOptionByName(k_Waveform).TryGetValue<Waveform>(out var wave);
            return new DspNodeDesc
            {
                op = DspOp.Oscillator,
                inputA = -1,
                inputB = -1,
                waveform = wave,
                param0 = c.Resolve<AudioFrequency>(GetInputPortByName(k_Frequency)).Frequency,
                param1 = -1,
            };
        }
    }

    [Serializable]
    internal class GainNode : GraphityNode, IDspNode
    {
        const string k_In = "In";
        internal const string k_Gain = "Gain";

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<AudioSignal>(k_In).Build();
            context.AddInputPort<AudioGain>(k_Gain).WithDefaultValue(new AudioGain { Gain = 1f }).Build();
            context.AddOutputPort<AudioSignal>("Out").Build();
        }

        public DspNodeDesc Compile(AudioGraphCompiler c) => new()
        {
            op = DspOp.Gain,
            inputA = c.CompileAudioInput(GetInputPortByName(k_In)),
            inputB = -1,
            param0 = c.Resolve<AudioGain>(GetInputPortByName(k_Gain)).Gain,
        };
    }

    [Serializable]
    internal class MixNode : GraphityNode, IDspNode
    {
        const string k_A = "A";
        const string k_B = "B";
        internal const string k_GainA = "Gain A";
        internal const string k_GainB = "Gain B";

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<AudioSignal>(k_A).Build();
            context.AddInputPort<AudioGain>(k_GainA).WithDefaultValue(new AudioGain { Gain = 0.5f }).Build();
            context.AddInputPort<AudioSignal>(k_B).Build();
            context.AddInputPort<AudioGain>(k_GainB).WithDefaultValue(new AudioGain { Gain = 0.5f }).Build();
            context.AddOutputPort<AudioSignal>("Out").Build();
        }

        public DspNodeDesc Compile(AudioGraphCompiler c) => new()
        {
            op = DspOp.Mix,
            inputA = c.CompileAudioInput(GetInputPortByName(k_A)),
            inputB = c.CompileAudioInput(GetInputPortByName(k_B)),
            param0 = c.Resolve<AudioGain>(GetInputPortByName(k_GainA)).Gain,
            param1 = c.Resolve<AudioGain>(GetInputPortByName(k_GainB)).Gain,
        };
    }

    /// <summary>
    /// The graph's sink, like MetaSounds' "Out Mono". It has an AudioSignal input and no output;
    /// whatever reaches it is what the AudioSource plays. Exactly one per graph.
    /// </summary>
    [Serializable]
    internal class AudioOutputNode : GraphityNode, IDspNode
    {
        public const string In = "In";

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<AudioSignal>(In).Build();
        }

        public DspNodeDesc Compile(AudioGraphCompiler c) => new()
        {
            op = DspOp.Output,
            inputA = c.CompileAudioInput(GetInputPortByName(In)),
            inputB = -1,
        };
    }
}
