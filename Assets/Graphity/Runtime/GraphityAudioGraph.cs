using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.IntegerTime;
using UnityEngine;
using UnityEngine.Audio;
using static UnityEngine.Audio.ProcessorInstance;

namespace Graphity
{
    // This is a generator. It is the bulk of the complexity. 
    // Currently using audio clips as a nested generator.
    /// <summary>
    /// Claude Summary: The runtime result of importing a .dsp graph. It's the main object of the .dsp asset,
    /// so you can drag the graph asset straight into an AudioSource's Generator field.
    ///
    /// One graph = one generator instance. The whole node graph runs inside a single
    /// Process() call: nodes execute in compiled order, each writing into its own scratch
    /// buffer, and the Output node's buffer is copied into the ChannelBuffer Unity hands us.
    /// </summary>
    public class GraphityAudioGraph : ScriptableObject, IAudioGenerator
    {
        // declarations 
        [SerializeField] List<DspNodeDesc> m_Nodes = new();

        public IReadOnlyList<DspNodeDesc> Nodes => m_Nodes;

        public void SetNodes(List<DspNodeDesc> nodes) => m_Nodes = nodes;

        [SerializeField] List<AudioClip> m_Clips = new();
        public void SetClips(List<AudioClip> clips) => m_Clips = clips;

        public bool isFinite => false; //ClipPlayer != null && ((IAudioGenerator)ClipPlayer).isFinite;
        public bool isRealtime => false;
        public DiscreteTime? length => null;

        // Live-update support. Filled by the importer.
        [SerializeField] string m_AssetGuid;
        [SerializeField] List<string> m_NodeIds = new(); // parallel to m_Nodes

        public void SetAssetGuid(string guid) => m_AssetGuid = guid;
        public void SetNodeIds(List<string> ids) => m_NodeIds = ids;
        public IReadOnlyList<string> NodeIds => m_NodeIds;
        public int FindNode(string nodeId) => m_NodeIds.IndexOf(nodeId);

        /// A playing instance, plus the node IDs it was compiled with (so an editor can map nodes to indices
        /// even after the asset has been re-imported with a different layout).
        public readonly struct LiveInstance
        {
            // ProcessorInstance, not GeneratorInstance: AudioSource.generatorInstance returns this more general
            // type, and there's no conversion back. A GeneratorInstance converts to it implicitly.
            public readonly ProcessorInstance handle;
            public readonly string[] nodeIds;
            public LiveInstance(ProcessorInstance handle, string[] nodeIds) { this.handle = handle; this.nodeIds = nodeIds; }
        }

        // Keyed by asset GUID, not by this object: re-importing replaces the object while instances keep playing.
        static readonly Dictionary<string, List<LiveInstance>> s_Live = new();

        /// Playing instances of the graph with this asset GUID. Destroyed instances are pruned on each call.
        public static IReadOnlyList<LiveInstance> GetLiveInstances(string assetGuid)
        {
            if (string.IsNullOrEmpty(assetGuid) || !s_Live.TryGetValue(assetGuid, out var list))
                return System.Array.Empty<LiveInstance>();

            list.RemoveAll(l => !ControlContext.builtIn.Exists(l.handle));
            return list;
        }

        /// Change a parameter on a playing instance. Main thread only. Returns false if the instance is gone.
        public static bool SetParameter(ProcessorInstance instance, int node, int slot, float value,
                                        float rampSeconds = 0.01f, DiscreteTime? when = null)
        {
            var context = ControlContext.builtIn;
            if (!context.Exists(instance))
                return false;

            var message = new ParamMessage { node = node, slot = slot, value = value, rampSeconds = rampSeconds, when = when };
            context.SendMessage(instance, ref message);
            return true;
        }

        // finally made the instance
        public GeneratorInstance CreateInstance(
            ControlContext context,
            AudioFormat? nestedFormat,
            GeneratorInstance.CreationParameters creationParameters)
        {
            // Allocate on the control side; the audio thread must never allocate.
            var realtime = GraphRealtime.Create(m_Nodes);
            // One child generator per clip node; stored by node index. Same call your ClipPlayerGenerator makes.
            for (var i = 0; i < m_Nodes.Count; i++)
            {
                var n = m_Nodes[i];
                if (n.op == DspOp.ClipPlayer && n.resource >= 0 && n.resource < m_Clips.Count && m_Clips[n.resource] != null)
                    realtime.SetChild(i, m_Clips[n.resource].CreateInstance(context, nestedFormat, creationParameters));
            }
            var instance = context.AllocateGenerator(realtime, new GraphControl(realtime.Children), nestedFormat, creationParameters);

            if (!string.IsNullOrEmpty(m_AssetGuid))
            {
                if (!s_Live.TryGetValue(m_AssetGuid, out var list))
                    s_Live[m_AssetGuid] = list = new List<LiveInstance>();
                list.Add(new LiveInstance(instance, m_NodeIds.ToArray()));
            }

            return instance;
        }

        // this is my control.
        struct GraphControl : GeneratorInstance.IControl<GraphRealtime>
        {
            // Same native memory as GraphRealtime.m_Children (a NativeArray copy shares its buffer).
            // Needed because Update doesn't receive the realtime struct.
            NativeArray<GeneratorInstance> m_Children;

            public GraphControl(NativeArray<GeneratorInstance> children) => m_Children = children;

            static bool IsValid(GeneratorInstance child) => !child.Equals(default(GeneratorInstance));

            public void Configure(
                ControlContext context,
                ref GraphRealtime realtime,
                in AudioFormat format,
                out GeneratorInstance.Setup setup,
                ref GeneratorInstance.Properties properties)
            {
                realtime.sampleRate = format.sampleRate;
                setup = new GeneratorInstance.Setup(format.speakerMode, format.sampleRate);

                /// Notes from Jack: context.Configure 
            
                // Children were configured when CreateInstance made them (with the same format as the graph, so their channel count matches the outer buffer).
                // Re-configuring nested instances is only allowed, and only needed, during a system-wide reset such as a sample rate change.
                if (context.IsSystemWideReconfiguring)
                {
                    for (var i = 0; i < m_Children.Length; i++)
                        if (IsValid(m_Children[i]))
                            context.Configure(m_Children[i], format);
                }
            }

            public void Update(ControlContext context, Pipe pipe)
            {
                for (var i = 0; i < m_Children.Length; i++)
                    if (IsValid(m_Children[i]))
                        context.Update(m_Children[i]);
            }

            public Response OnMessage(ControlContext context, Pipe pipe, Message message)
            {
                if (message.Is<ParamMessage>())
                {
                    pipe.SendData(context, message.Get<ParamMessage>());
                    return Response.Handled;
                }
                /*if (message.Is<TriggerMessage>())
                {

                    // Handle the other message type here
                    return Response.Handled;
                }*/
                return Response.Unhandled;
            }

            public void Dispose(ControlContext context, ref GraphRealtime realtime)
            {
                for (var i = 0; i < m_Children.Length; i++)
                    if (IsValid(m_Children[i]))
                        context.Destroy(m_Children[i]);

                realtime.Dispose(); // also frees m_Children
            }
        }

        /// Current value of one parameter slot, gliding toward target.
        struct ParamRamp
        {
            public float current;
            public float target;
            public float step;     // added per sample while remaining > 0
            public int remaining;  // samples left in the glide
        }

        /// A scheduled change waiting for its frame.
        struct PendingParam
        {
            public int node;
            public int slot;
            public float value;
            public int rampFrames;
            public long whenFrame;
        }


        // This is my realtime.
        [BurstCompile(CompileSynchronously = true)]
        struct GraphRealtime : GeneratorInstance.IRealtime
        {
            // Internal block size. Unity's buffer may be bigger; Process walks it in chunks
            // so scratch memory can be allocated once, up front.
            const int k_BlockSize = 256;
            const float k_TwoPi = 2f * Mathf.PI;
            const int k_MaxChannels = 8; // 7.1

            NativeArray<DspNodeDesc> m_Nodes;
            NativeArray<float> m_Phase;   // per-node oscillator state
            NativeArray<float> m_Buffers; // nodeCount * k_BlockSize, mono, one slice per node
            NativeArray<GeneratorInstance> m_Children; // per node; default unless the node is a ClipPlayer
            NativeArray<float> m_ClipScratch;          // k_MaxChannels * k_BlockSize, multichannel clip audio before downmix
            NativeArray<ParamRamp> m_Ramps;            // nodeCount * k_ParamSlots, live parameter values
            FixedList512Bytes<PendingParam> m_Pending; // scheduled changes, ~20 max; allocation-free
            long m_Position;                           // frames rendered since this instance started (the clock `when` uses)
            const int k_ParamSlots = 2;

            public NativeArray<GeneratorInstance> Children => m_Children;
            public void SetChild(int node, GeneratorInstance child) => m_Children[node] = child;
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
                    m_Children = new NativeArray<GeneratorInstance>(count, Allocator.Persistent),
                    m_ClipScratch = new NativeArray<float>(k_MaxChannels * k_BlockSize, Allocator.Persistent),
                    m_Ramps = new NativeArray<ParamRamp>(count * k_ParamSlots, Allocator.Persistent),
                };
                for (var i = 0; i < count; i++)
                {
                    rt.m_Nodes[i] = nodes[i];
                    rt.m_Ramps[i * k_ParamSlots + 0] = new ParamRamp { current = nodes[i].param0, target = nodes[i].param0 };
                    rt.m_Ramps[i * k_ParamSlots + 1] = new ParamRamp { current = nodes[i].param1, target = nodes[i].param1 };
                }
                return rt;
            }

            public void Dispose()
            {
                if (m_Nodes.IsCreated) m_Nodes.Dispose();
                if (m_Phase.IsCreated) m_Phase.Dispose();
                if (m_Buffers.IsCreated) m_Buffers.Dispose();
                if (m_Children.IsCreated) m_Children.Dispose();
                if (m_ClipScratch.IsCreated) m_ClipScratch.Dispose();
                if (m_Ramps.IsCreated) m_Ramps.Dispose();
            }

            public void Update(UpdatedDataContext context, Pipe pipe)
            {
                foreach (var element in pipe.GetAvailableData(context))
                {
                    if (!element.TryGetData(out ParamMessage msg))
                        continue;
                    if (msg.node < 0 || msg.node >= m_Nodes.Length || msg.slot < 0 || msg.slot >= k_ParamSlots)
                        continue; // stale or bad index: ignore rather than crash the audio thread

                    var rampFrames = (int)(msg.rampSeconds * sampleRate);

                    // Immediate, or the queue is full: start now (this runs between blocks, so "now" = next block start).
                    if (!msg.when.HasValue || m_Pending.Length == m_Pending.Capacity)
                    {
                        StartRamp(msg.node, msg.slot, msg.value, rampFrames);
                        continue;
                    }

                    m_Pending.Add(new PendingParam
                    {
                        node = msg.node, slot = msg.slot, value = msg.value, rampFrames = rampFrames,
                        whenFrame = (long)((double)msg.when.Value * sampleRate),
                    });
                }
            }

            void StartRamp(int node, int slot, float value, int rampFrames)
            {
                var i = node * k_ParamSlots + slot;
                var r = m_Ramps[i];
                r.target = value;
                if (rampFrames <= 0) { r.current = value; r.remaining = 0; }
                else { r.step = (value - r.current) / rampFrames; r.remaining = rampFrames; }
                m_Ramps[i] = r;
            }

            /// The slot's value for this sample, then advance the glide by one sample.
            float Param(int node, int slot)
            {
                var i = node * k_ParamSlots + slot;
                var r = m_Ramps[i];
                var value = r.current;
                if (r.remaining > 0)
                {
                    r.current += r.step;
                    if (--r.remaining == 0) r.current = r.target; // land exactly, no float drift
                    m_Ramps[i] = r;
                }
                return value;
            }

            void ApplyDueParams()
            {
                var i = 0;
                while (i < m_Pending.Length)
                {
                    var p = m_Pending[i];
                    if (p.whenFrame <= m_Position)
                    {
                        StartRamp(p.node, p.slot, p.value, p.rampFrames);
                        m_Pending.RemoveAt(i); // keeps send order for changes due on the same frame
                    }
                    else i++;
                }
            }

            /// Shrink a segment so it ends exactly where the next scheduled change is due.
            int FramesUntilNextParam(int max)
            {
                var frames = max;
                for (var i = 0; i < m_Pending.Length; i++)
                {
                    var offset = m_Pending[i].whenFrame - m_Position;
                    if (offset > 0 && offset < frames) frames = (int)offset;
                }
                return frames;
            }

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
                var channelCount = Mathf.Min(buffer.channelCount, k_MaxChannels);

                var offset = 0;
                while (offset < total)
                {
                    ApplyDueParams();
                    var frames = FramesUntilNextParam(Mathf.Min(k_BlockSize, total - offset));

                    for (var i = 0; i < nodeCount; i++)
                        RunNode(in context, args, channelCount, i, frames);

                    for (var f = 0; f < frames; f++)
                    {
                        var s = m_Buffers[outBase + f];
                        for (var ch = 0; ch < buffer.channelCount; ch++)
                            buffer[ch, offset + f] = s;
                    }

                    offset += frames;
                    m_Position += frames;
                }

                return total;
            }

            float Read(int node, int frame) => node < 0 ? 0f : m_Buffers[node * k_BlockSize + frame];

            void RunNode(in RealtimeContext context, GeneratorInstance.Arguments args, int channelCount, int index, int frames)
            {
                var n = m_Nodes[index];
                var dst = index * k_BlockSize;

                switch (n.op)
                {
                    case DspOp.ClipPlayer:
                    {
                        var child = m_Children[index];
                        if (child.Equals(default(GeneratorInstance)))
                        {
                            for (var f = 0; f < frames; f++) m_Buffers[dst + f] = 0f;
                            break;
                        }

                        var channels = channelCount; // the outer buffer's channel count; the child was configured with the same format
                        var scratch = new ChannelBuffer(m_ClipScratch.AsSpan().Slice(0, channels * frames), channels);
                        scratch.Clear();
                        context.Process(child, scratch, args);   // child writes up to `frames` frames; a finished clip leaves zeros

                        for (var f = 0; f < frames; f++)
                        {
                            var sum = 0f;
                            for (var ch = 0; ch < channels; ch++) sum += scratch[ch, f];
                            m_Buffers[dst + f] = Param(index, 0) * sum / channels;   // downmix to the graph's mono signal
                        }
                        break;
                    }
                    case DspOp.Oscillator:
                    {
                        var phase = m_Phase[index];
                        for (var f = 0; f < frames; f++)
                        {
                            var frequency = Param(index, 0);
                            m_Buffers[dst + f] = Param(index, 1) * Wave(n.waveform, phase);
                            phase += frequency / sampleRate;
                            phase -= Mathf.Floor(phase); // wrap to [0,1), safe for negative freq too
                        }
                        m_Phase[index] = phase;
                        break;
                    }
                    case DspOp.Gain:
                        for (var f = 0; f < frames; f++)
                            m_Buffers[dst + f] = Read(n.inputA, f) * Param(index, 0);
                        break;

                    case DspOp.Mix:
                        for (var f = 0; f < frames; f++)
                            m_Buffers[dst + f] = Read(n.inputA, f) * Param(index, 0) + Read(n.inputB, f) * Param(index, 1);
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
