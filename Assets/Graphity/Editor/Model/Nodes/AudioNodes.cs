using System;
using Graphity;
using UnityEngine;
using Unity.GraphToolkit.Editor;

namespace Unity.GraphToolkit.Graphity.Editor
{
    // Audio nodes are pure dataflow: no execution ports. An AudioSignal wire means
    // "this buffer feeds that one", evaluated every audio block.

    [Serializable]
    internal class ClipPlayerNode : Node, IDspNode
    {
        const string k_Clip = "Clip";
        internal const string k_Gain = "Gain";
        const string Out = "Out";
        const string k_Loop = "Loop";


        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<bool>(k_Loop).WithDisplayName("Loop");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<AudioClip>(k_Clip).Build();
            context.AddInputPort<AudioGain>(k_Gain).WithDefaultValue(new AudioGain { Gain = 1f }).Build();

            // The custom-typed output: only AudioSignal inputs will accept this wire.
            context.AddOutputPort<AudioSignal>(Out).Build(); // polymorphic port for mono and stereo later 
            // context.AddOutputPort(k_OutputName)    
            // .WithDataTypes(typeof(float), typeof(Vector2), typeof(Vector3))    
            // .Build();
        }

        public DspNodeDesc Compile(AudioGraphCompiler c) => new()
        {
            op = DspOp.ClipPlayer,
            inputA = -1,
            inputB = -1,
            resource = c.AddClip(c.ResolveObject<AudioClip>(GetInputPortByName(k_Clip))), //CompileAudioInput(GetInputPortByName(k_Clip))
            param0 = c.Resolve<AudioGain>(GetInputPortByName(k_Gain)).Gain,
        };
        
    }
    
    [Serializable]
    internal class OscillatorNode : Node, IDspNode
    {
        const string k_Waveform = "Waveform";
        internal const string k_Frequency = "Frequency";
        internal const string k_Amplitude = "Amplitude";
        //public const string Out = "Out";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<Waveform>(k_Waveform).WithDisplayName("Waveform");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<AudioFrequency>(k_Frequency).WithDefaultValue(new AudioFrequency { Frequency = 440f }).Build();
            context.AddInputPort<AudioAmplitude>(k_Amplitude).WithDefaultValue(new AudioAmplitude { Amplitude = 0.2f }).Build();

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
                param1 = c.Resolve<AudioAmplitude>(GetInputPortByName(k_Amplitude)).Amplitude,
            };
        }
    }

    [Serializable]
    internal class GainNode : Node, IDspNode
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
    internal class MixNode : Node, IDspNode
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
    internal class AudioOutputNode : Node, IDspNode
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
