using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.IntegerTime;
using UnityEngine;
using UnityEngine.Audio;
using static UnityEngine.Audio.ProcessorInstance;

namespace Graphity
{
    /// <summary>
    /// The runtime result of importing a .dsp graph. It's the main object of the .dsp asset,
    /// so you can drag the graph asset straight into an AudioSource's Generator field.
    ///
    /// One graph = one generator instance. The whole node graph runs inside a single
    /// Process() call: nodes execute in compiled order, each writing into its own scratch
    /// buffer, and the Output node's buffer is copied into the ChannelBuffer Unity hands us.
    /// </summary>
    public class GraphityAudioGraph : ScriptableObject, IAudioGenerator
    {
        [SerializeField] List<DspNodeDesc> m_Nodes = new();

        public IReadOnlyList<DspNodeDesc> Nodes => m_Nodes;

        public void SetNodes(List<DspNodeDesc> nodes) => m_Nodes = nodes;

        public bool isFinite => false; //ClipPlayer != null && ((IAudioGenerator)ClipPlayer).isFinite;
        public bool isRealtime => false;
        public DiscreteTime? length => null;

        public GeneratorInstance CreateInstance(
            ControlContext context,
            AudioFormat? nestedFormat,
            GeneratorInstance.CreationParameters creationParameters)
        {
            // Allocate on the control side; the audio thread must never allocate.
            var realtime = GraphRealtime.Create(m_Nodes);
            return context.AllocateGenerator(realtime, new GraphControl(), nestedFormat, creationParameters);
        }

        struct GraphControl : GeneratorInstance.IControl<GraphRealtime>
        {
            public void Configure(
                ControlContext context,
                ref GraphRealtime realtime,
                in AudioFormat format,
                out GeneratorInstance.Setup setup,
                ref GeneratorInstance.Properties properties)
            {
                realtime.sampleRate = format.sampleRate;
                setup = new GeneratorInstance.Setup(format.speakerMode, format.sampleRate);
            }

            public void Update(ControlContext context, Pipe pipe) { } //this may cause an issue

            public Response OnMessage(ControlContext context, Pipe pipe, Message message) => Response.Unhandled;

            public void Dispose(ControlContext context, ref GraphRealtime realtime) => realtime.Dispose();
        }

        [BurstCompile(CompileSynchronously = true)]
        struct GraphRealtime : GeneratorInstance.IRealtime
        {
            // Internal block size. Unity's buffer may be bigger; Process walks it in chunks
            // so scratch memory can be allocated once, up front.
            const int k_BlockSize = 256;
            const float k_TwoPi = 2f * Mathf.PI;

            NativeArray<DspNodeDesc> m_Nodes;
            NativeArray<float> m_Phase;   // per-node oscillator state
            NativeArray<float> m_Buffers; // nodeCount * k_BlockSize, mono, one slice per node
            internal float sampleRate;

            public bool isFinite => false;
            public bool isRealtime => false;
            public DiscreteTime? length => null;

            public static GraphRealtime Create(List<DspNodeDesc> nodes)
            {
                var count = nodes?.Count ?? 0;
                var rt = new GraphRealtime
                {
                    m_Nodes = new NativeArray<DspNodeDesc>(count, Allocator.Persistent),
                    m_Phase = new NativeArray<float>(count, Allocator.Persistent),
                    m_Buffers = new NativeArray<float>(count * k_BlockSize, Allocator.Persistent),
                };
                for (var i = 0; i < count; i++)
                    rt.m_Nodes[i] = nodes[i];
                return rt;
            }

            public void Dispose()
            {
                if (m_Nodes.IsCreated) m_Nodes.Dispose();
                if (m_Phase.IsCreated) m_Phase.Dispose();
                if (m_Buffers.IsCreated) m_Buffers.Dispose();
            }

            public void Update(UpdatedDataContext context, Pipe pipe) { }

            public GeneratorInstance.Result Process(
                in RealtimeContext context,
                Pipe pipe,
                ChannelBuffer buffer,
                GeneratorInstance.Arguments args)
            {
                var total = buffer.frameCount;
                var nodeCount = m_Nodes.Length;

                if (nodeCount == 0 || sampleRate <= 0f)
                {
                    buffer.Clear();
                    return total;
                }

                var outBase = (nodeCount - 1) * k_BlockSize; // Output node is always last

                for (var offset = 0; offset < total; offset += k_BlockSize)
                {
                    var frames = Mathf.Min(k_BlockSize, total - offset);

                    for (var i = 0; i < nodeCount; i++)
                        RunNode(i, frames);

                    for (var f = 0; f < frames; f++)
                    {
                        var s = m_Buffers[outBase + f];
                        for (var ch = 0; ch < buffer.channelCount; ch++)
                            buffer[ch, offset + f] = s;
                    }
                }

                return total;
            }

            float Read(int node, int frame) => node < 0 ? 0f : m_Buffers[node * k_BlockSize + frame];

            void RunNode(int index, int frames)
            {
                var n = m_Nodes[index];
                var dst = index * k_BlockSize;

                switch (n.op)
                {
                    /*case DspOp.ClipPlayer:
                    {
                        var clip =
                    }
                    */
                    case DspOp.Oscillator:
                    {
                        var phase = m_Phase[index];
                        var inc = n.param0 / sampleRate;
                        for (var f = 0; f < frames; f++)
                        {
                            m_Buffers[dst + f] = n.param1 * Wave(n.waveform, phase);
                            phase += inc;
                            phase -= Mathf.Floor(phase); // wrap to [0,1), safe for negative freq too
                        }
                        m_Phase[index] = phase;
                        break;
                    }
                    case DspOp.Gain:
                        for (var f = 0; f < frames; f++)
                            m_Buffers[dst + f] = Read(n.inputA, f) * n.param0;
                        break;

                    case DspOp.Mix:
                        for (var f = 0; f < frames; f++)
                            m_Buffers[dst + f] = Read(n.inputA, f) * n.param0 + Read(n.inputB, f) * n.param1;
                        break;

                    case DspOp.Output:
                        for (var f = 0; f < frames; f++)
                            m_Buffers[dst + f] = Read(n.inputA, f);
                        break;
                }
            }

            static float Wave(Waveform w, float phase)
            {
                switch (w)
                {
                    case Waveform.Saw: return 2f * phase - 1f;
                    case Waveform.Square: return phase < 0.5f ? 1f : -1f;
                    case Waveform.Triangle: return 1f - 4f * Mathf.Abs(phase - 0.5f);
                    default: return Mathf.Sin(phase * k_TwoPi);
                }
            }
        }
    }
}
