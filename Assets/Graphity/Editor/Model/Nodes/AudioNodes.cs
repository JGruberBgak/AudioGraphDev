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
        const string k_Gain = "Gain";
        const string Out = "Out";
        const string k_Loop = "Loop";


        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<bool>(k_Loop).WithDisplayName("Loop");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<AudioClip>(k_Clip).Build();
            context.AddInputPort<float>(k_Gain).WithDefaultValue(1f).Build();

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
            param0 = c.ResolveFloat(GetInputPortByName(k_Gain)),
        };
        
    }
    
    [Serializable]
    internal class OscillatorNode : Node, IDspNode
    {
        const string k_Waveform = "Waveform";
        const string k_Frequency = "Frequency";
        const string k_Amplitude = "Amplitude";
        //public const string Out = "Out";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            context.AddOption<Waveform>(k_Waveform).WithDisplayName("Waveform");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<float>(k_Frequency).WithDefaultValue(440f).Build();
            context.AddInputPort<float>(k_Amplitude).WithDefaultValue(0.2f).Build();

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
                param0 = c.ResolveFloat(GetInputPortByName(k_Frequency)),
                param1 = c.ResolveFloat(GetInputPortByName(k_Amplitude)),
            };
        }
    }

    [Serializable]
    internal class GainNode : Node, IDspNode
    {
        const string k_In = "In";
        //const string k_Gain = "Gain";

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<AudioSignal>(k_In).Build();
            context.AddInputPort<float>("Gain").WithDefaultValue(1f).Build();
            context.AddOutputPort<AudioSignal>("Out").Build();
        }

        public DspNodeDesc Compile(AudioGraphCompiler c) => new()
        {
            op = DspOp.Gain,
            inputA = c.CompileAudioInput(GetInputPortByName(k_In)),
            inputB = -1,
            param0 = c.ResolveFloat(GetInputPortByName("Gain")),
        };
    }

    [Serializable]
    internal class MixNode : Node, IDspNode
    {
        const string k_A = "A";
        const string k_B = "B";
        const string k_GainA = "Gain A";
        const string k_GainB = "Gain B";

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            context.AddInputPort<AudioSignal>(k_A).Build();
            context.AddInputPort<float>(k_GainA).WithDefaultValue(0.5f).Build();
            context.AddInputPort<AudioSignal>(k_B).Build();
            context.AddInputPort<float>(k_GainB).WithDefaultValue(0.5f).Build();
            context.AddOutputPort<AudioSignal>("Out").Build();
        }

        public DspNodeDesc Compile(AudioGraphCompiler c) => new()
        {
            op = DspOp.Mix,
            inputA = c.CompileAudioInput(GetInputPortByName(k_A)),
            inputB = c.CompileAudioInput(GetInputPortByName(k_B)),
            param0 = c.ResolveFloat(GetInputPortByName(k_GainA)),
            param1 = c.ResolveFloat(GetInputPortByName(k_GainB)),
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
