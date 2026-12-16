using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.IntegerTime;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.InputSystem;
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

        // Debug Log node texts; a Log node's DspNodeDesc.resource indexes this.
        [SerializeField] List<string> m_Messages = new();
        public void SetMessages(List<string> messages) => m_Messages = messages ?? new List<string>();

        // ---- Debug Log plumbing ----
        // The audio thread can't log, so a firing Log node sends a LogEvent through the Pipe to GraphControl,
        // whose Update runs on the control (main) thread and looks the text up here. A table per instance,
        // because GraphControl is a struct that only holds plain data.
        struct LogTable { public string graph; public string[] messages; public float sampleRate; }
        static readonly Dictionary<int, LogTable> s_LogTables = new();
        static int s_NextLogTable = 1;

        static void Log(int table, in LogEvent e)
        {
            if (!s_LogTables.TryGetValue(table, out var t) || e.message < 0 || e.message >= t.messages.Length)
                return;
            var seconds = t.sampleRate > 0f ? e.frame / (double)t.sampleRate : 0.0;
            Debug.Log($"[Graphity] {t.messages[e.message]}   ({t.graph}, frame {e.frame}, {seconds:0.000}s)");
        }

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

        // Trigger routing (see Routing.cs), filled by the importer: every Play wire as a Route, grouped by source.
        [SerializeField] List<Route> m_Routes = new();
        [SerializeField] List<RouteRange> m_TriggerRoutes = new(); // per trigger ID: its slice of m_Routes
        public void SetRoutes(List<Route> routes, List<RouteRange> triggerRoutes)
        {
            m_Routes = routes ?? new List<Route>();
            m_TriggerRoutes = triggerRoutes ?? new List<RouteRange>();
        }

        // On Play node(s): this trigger fires on every instance's first frame. -1 = no On Play node wired.
        [SerializeField] int m_OnPlayTrigger = -1;
        public void SetOnPlayTrigger(int trigger) => m_OnPlayTrigger = trigger;

        // Trigger names by ID, filled by the importer. A trigger ID indexes m_TriggerRoutes.
        [SerializeField] List<string> m_TriggerNames = new();
        [SerializeField] List<string> m_TriggerNodeIds = new(); // parallel: editor node ID of each TriggerOutput
        [SerializeField] List<Quantize> m_TriggerQuantize = new(); // parallel: each trigger's default grid
        [SerializeField] List<Key> m_TriggerKeys = new();          // parallel: key that fires it (Key Trigger nodes), else None
        public void SetTriggers(List<string> names, List<string> nodeIds, List<Quantize> quantize = null, List<Key> keys = null)
        {
            m_TriggerNames = names;
            m_TriggerNodeIds = nodeIds;
            m_TriggerQuantize = quantize ?? new List<Quantize>();
            m_TriggerKeys = keys ?? new List<Key>();
        }
        public IReadOnlyList<Key> TriggerKeys => m_TriggerKeys;
        public IReadOnlyList<string> TriggerNames => m_TriggerNames;
        public IReadOnlyList<string> TriggerNodeIds => m_TriggerNodeIds;
        public IReadOnlyList<Quantize> TriggerQuantize => m_TriggerQuantize;
        /// Trigger ID for a TriggerOutput node's Name, or -1.
        public int FindTrigger(string name) => m_TriggerNames.IndexOf(name);

        // Transport: the tempo quantized triggers snap to. Set from the graph toolbar's BPM slider.
        [SerializeField] TransportSettings m_Transport = TransportSettings.Default;
        public void SetTransport(TransportSettings settings) => m_Transport = settings.Sanitized();
        public TransportSettings Transport => m_Transport;

        /// A playing instance, plus the node IDs it was compiled with (so an editor can map nodes to indices
        /// even after the asset has been re-imported with a different layout).
        public readonly struct LiveInstance
        {
            // ProcessorInstance, not GeneratorInstance: AudioSource.generatorInstance returns this more general
            // type, and there's no conversion back. A GeneratorInstance converts to it implicitly.
            public readonly ProcessorInstance handle;
            public readonly string[] nodeIds;
            public readonly string[] triggerNodeIds; // index = trigger ID, so an editor button can find its trigger
            public readonly Key[] triggerKeys;       // index = trigger ID; Key.None = not keyboard-fired
            public LiveInstance(ProcessorInstance handle, string[] nodeIds, string[] triggerNodeIds = null, Key[] triggerKeys = null)
            {
                this.handle = handle;
                this.nodeIds = nodeIds;
                this.triggerNodeIds = triggerNodeIds ?? System.Array.Empty<string>();
                this.triggerKeys = triggerKeys ?? System.Array.Empty<Key>();
            }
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

        static readonly List<LiveInstance> s_AllLive = new();

        /// Every playing instance of every graph (pruned of destroyed ones). The returned list is reused: don't keep it.
        public static IReadOnlyList<LiveInstance> GetAllLiveInstances()
        {
            s_AllLive.Clear();
            foreach (var guid in s_Live.Keys)
                s_AllLive.AddRange(GetLiveInstances(guid));
            return s_AllLive;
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

        /// Fire a trigger on a playing instance, sample-accurately at `when` (this instance's playback time),
        /// or at the start of the next block if null. `quantize` null = the Trigger node's own setting;
        /// Beat/Bar delays it to the next beat/bar of the instance's transport. Main thread only.
        /// Returns false if the instance is gone.
        public static bool Trigger(ProcessorInstance instance, int trigger, DiscreteTime? when = null, Quantize? quantize = null)
        {
            var context = ControlContext.builtIn;
            if (trigger < 0 || !context.Exists(instance))
                return false;

            var message = new TriggerMessage { trigger = trigger, when = when, quantize = quantize };
            context.SendMessage(instance, ref message);
            return true;
        }

        /// Change a playing instance's tempo and/or meter (<= 0 keeps the current value), on the audio thread:
        /// at `when` (this instance's playback time, to the sample), or from the next block if null.
        /// Main thread only. Returns false if the instance is gone.
        public static bool SetTempo(ProcessorInstance instance, float bpm, int beatsPerBar = 0, DiscreteTime? when = null)
        {
            var context = ControlContext.builtIn;
            if (!context.Exists(instance))
                return false;

            var message = new TransportMessage { bpm = bpm, beatsPerBar = beatsPerBar, when = when };
            context.SendMessage(instance, ref message);
            return true;
        }

        public GeneratorInstance CreateInstance(
            ControlContext context,
            AudioFormat? nestedFormat,
            GeneratorInstance.CreationParameters creationParameters)
        {
            // Allocate on the control side; the audio thread must never allocate.
            var realtime = GraphRealtime.Create(m_Nodes, ChannelCounts(), m_Transport, m_TriggerQuantize, m_Routes, m_TriggerRoutes, m_OnPlayTrigger);
            // One child generator per clip node; stored by node index.
            // Children must be created as *nested* (a non-null format), or they become root processors of their own:
            // the graph then can't ControlContext.Update them ("called on a root processor"). When this graph is
            // itself a root (on an AudioSource), nestedFormat is null, so use the output's format instead.
            var childFormat = nestedFormat ?? new AudioFormat(AudioSettings.GetConfiguration());
            for (var i = 0; i < m_Nodes.Count; i++)
            {
                var n = m_Nodes[i];
                if (n.op == DspOp.ClipPlayer && n.resource >= 0 && n.resource < m_Clips.Count && m_Clips[n.resource] != null)
                    realtime.SetChild(i, m_Clips[n.resource].CreateInstance(context, childFormat, creationParameters));
            }
            var logTable = 0;
            if (m_Nodes.Exists(n => n.op == DspOp.Log))
            {
                logTable = s_NextLogTable++;
                s_LogTables[logTable] = new LogTable { graph = name, messages = m_Messages.ToArray(), sampleRate = AudioSettings.outputSampleRate };
            }
            var instance = context.AllocateGenerator(realtime, new GraphControl(realtime.Children, logTable), nestedFormat, creationParameters);

            if (!string.IsNullOrEmpty(m_AssetGuid))
            {
                if (!s_Live.TryGetValue(m_AssetGuid, out var list))
                    s_Live[m_AssetGuid] = list = new List<LiveInstance>();
                list.Add(new LiveInstance(instance, m_NodeIds.ToArray(), m_TriggerNodeIds.ToArray(), m_TriggerKeys.ToArray()));
                if (m_TriggerKeys.Exists(k => k != Key.None))
                    GraphityKeyTriggers.EnsureRunning();
            }

            return instance;
        }

        /// How many channels (1 = mono, 2 = stereo) each node's signal has. A clip node takes its clip's own channel
        /// count (AudioClip.channels; anything past stereo is treated as stereo). Gain and Output take their input's,
        /// Mix the wider of its two inputs. Oscillators, Log nodes and anything with nothing wired in are mono.
        /// Inputs always come before the nodes that read them, so one pass in order is enough.
        int[] ChannelCounts()
        {
            var counts = new int[m_Nodes.Count];
            for (var i = 0; i < counts.Length; i++)
            {
                var n = m_Nodes[i];
                counts[i] = n.op switch
                {
                    DspOp.ClipPlayer => n.resource >= 0 && n.resource < m_Clips.Count && m_Clips[n.resource] != null
                        ? Mathf.Clamp(m_Clips[n.resource].channels, 1, 2) : 1,
                    DspOp.Gain or DspOp.Output => n.inputA >= 0 ? counts[n.inputA] : 1,
                    DspOp.Mix => Mathf.Max(n.inputA >= 0 ? counts[n.inputA] : 1, n.inputB >= 0 ? counts[n.inputB] : 1),
                    _ => 1,
                };
            }
            return counts;
        }

        // this is my control.
        struct GraphControl : GeneratorInstance.IControl<GraphRealtime>
        {
            // Same native memory as GraphRealtime.m_Children (a NativeArray copy shares its buffer).
            // Needed because Update doesn't receive the realtime struct.
            NativeArray<GeneratorInstance> m_Children;
            readonly int m_LogTable; // key into s_LogTables, 0 = this graph has no Log nodes

            public GraphControl(NativeArray<GeneratorInstance> children, int logTable)
            {
                m_Children = children;
                m_LogTable = logTable;
            }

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
                // Log nodes that fired on the audio thread since last time. First, so a failing child update
                // below can never swallow them.
                foreach (var element in pipe.GetAvailableData(context))
                    if (element.TryGetData(out LogEvent e))
                        Log(m_LogTable, e);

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
                if (message.Is<TriggerMessage>())
                {
                    pipe.SendData(context, message.Get<TriggerMessage>());
                    return Response.Handled;
                }
                if (message.Is<TransportMessage>())
                {
                    pipe.SendData(context, message.Get<TransportMessage>());
                    return Response.Handled;
                }
                return Response.Unhandled;
            }

            public void Dispose(ControlContext context, ref GraphRealtime realtime)
            {
                for (var i = 0; i < m_Children.Length; i++)
                    if (IsValid(m_Children[i]))
                        context.Destroy(m_Children[i]);

                realtime.Dispose(); // also frees m_Children
                if (m_LogTable != 0) s_LogTables.Remove(m_LogTable);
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


        /// Audio thread -> control thread: a Log node fired on this frame.
        struct LogEvent
        {
            public int message; // index into m_Messages
            public long frame;  // this instance's playback position when it fired
        }

        /// A tempo change waiting for its frame.
        struct PendingTempo
        {
            public long whenFrame;
            public float bpm;
            public int beatsPerBar;
        }

        // This is my realtime.
        /// A trigger waiting for its frame. Quantized ones wait for a beat index instead, so a tempo
        /// change after scheduling still lands them on the beat.
        struct PendingTrigger
        {
            public int trigger;
            public long whenFrame; // used when beat < 0
            public long beat;      // transport beat to fire on, or -1
        }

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
            NativeArray<float> m_Buffers; // per node, one k_BlockSize slice per channel: mono nodes 1, stereo nodes 2 (see Slice)
            NativeArray<int> m_Channels;  // per node: 1 = mono, 2 = stereo
            NativeArray<int> m_Offsets;   // per node: where its first slice starts in m_Buffers
            NativeArray<GeneratorInstance> m_Children; // per node; default unless the node is a ClipPlayer
            NativeArray<float> m_ClipScratch;          // 2 * k_MaxChannels * k_BlockSize: multichannel clip audio before it is split into left/right,
                                                       // then room for a looping clip's wrapped-around tail
            NativeArray<ParamRamp> m_Ramps;            // nodeCount * k_ParamSlots, live parameter values
            FixedList512Bytes<PendingParam> m_Pending; // scheduled changes, ~20 max; allocation-free
            NativeArray<NodeState> m_State;            // per node; Idle = silent until a route starts it
            NativeArray<bool> m_Restart;               // per node; a clip that must seek to its start before its next frame
            NativeArray<Route> m_Routes;               // every route, grouped by source (Routing.cs)
            NativeArray<RouteRange> m_TriggerRoutes;   // per trigger ID: its routes
            NativeArray<int> m_Work;                   // per node: Dispatch's queue of nodes to start
            NativeArray<int> m_Stamp;                  // per node: the dispatch that last started it (each node starts once per dispatch)
            int m_DispatchId;
            bool m_EmittedInitialStarts;               // frame 0's events (On Play, nodes that play from the start) are out
            int m_OnPlayTrigger;                       // fired on frame 0; -1 = none
            FixedList512Bytes<PendingTrigger> m_PendingTriggers; // scheduled triggers, ~30 max; allocation-free
            long m_Position;                           // frames rendered since this instance started (the clock `when` uses)
            const int k_ParamSlots = 2;
            const int k_MaxTriggers = 64;

            // ---- Transport: a silent metronome counted in frames ----
            // Beat position is linear between tempo changes: beat(frame) = m_BeatAtOrigin + (frame - m_TempoOrigin) / framesPerBeat.
            // A tempo change moves the origin to the current frame, so the beat position never jumps.
            double m_Bpm;
            int m_BeatsPerBar;
            long m_TempoOrigin;   // frame of the last tempo change (0 at start)
            double m_BeatAtOrigin; // beat position at m_TempoOrigin
            FixedList128Bytes<byte> m_Quantize; // per trigger ID: its default Quantize
            FixedList512Bytes<LogEvent> m_LogEvents;      // fired Log nodes waiting to be sent out, ~31 per block
            FixedList128Bytes<PendingTempo> m_PendingTempo; // scheduled tempo changes, ~7 max; allocation-free

            public NativeArray<GeneratorInstance> Children => m_Children;
            public void SetChild(int node, GeneratorInstance child) => m_Children[node] = child;
            internal float sampleRate;

            public bool isFinite => false;
            public bool isRealtime => false;
            public DiscreteTime? length => null;

            public static GraphRealtime Create(List<DspNodeDesc> nodes, int[] channels, TransportSettings transport, List<Quantize> quantize,
                                               List<Route> routes, List<RouteRange> triggerRoutes, int onPlayTrigger)
            {
                var count = nodes?.Count ?? 0;
                var totalChannels = 0;
                for (var i = 0; i < count; i++) totalChannels += channels[i];
                transport = transport.Sanitized();
                var rt = new GraphRealtime
                {
                    m_Bpm = transport.bpm,
                    m_BeatsPerBar = transport.beatsPerBar,
                    m_OnPlayTrigger = onPlayTrigger,
                    // Beat 0 is frame 0: the grid starts with the instance.
                    m_Nodes = new NativeArray<DspNodeDesc>(count, Allocator.Persistent),
                    m_Phase = new NativeArray<float>(count, Allocator.Persistent),
                    m_Buffers = new NativeArray<float>(totalChannels * k_BlockSize, Allocator.Persistent),
                    m_Channels = new NativeArray<int>(count, Allocator.Persistent),
                    m_Offsets = new NativeArray<int>(count, Allocator.Persistent),
                    m_Children = new NativeArray<GeneratorInstance>(count, Allocator.Persistent),
                    m_ClipScratch = new NativeArray<float>(2 * k_MaxChannels * k_BlockSize, Allocator.Persistent),
                    m_Ramps = new NativeArray<ParamRamp>(count * k_ParamSlots, Allocator.Persistent),
                    m_State = new NativeArray<NodeState>(count, Allocator.Persistent),
                    m_Restart = new NativeArray<bool>(count, Allocator.Persistent),
                    m_Routes = new NativeArray<Route>(routes?.Count ?? 0, Allocator.Persistent),
                    m_TriggerRoutes = new NativeArray<RouteRange>(triggerRoutes?.Count ?? 0, Allocator.Persistent),
                    m_Work = new NativeArray<int>(count, Allocator.Persistent),
                    m_Stamp = new NativeArray<int>(count, Allocator.Persistent),
                };
                for (var r = 0; r < rt.m_Routes.Length; r++) rt.m_Routes[r] = routes[r];
                for (var t = 0; t < rt.m_TriggerRoutes.Length; t++) rt.m_TriggerRoutes[t] = triggerRoutes[t];
                var offset = 0;
                for (var i = 0; i < count; i++)
                {
                    rt.m_Channels[i] = channels[i];
                    rt.m_Offsets[i] = offset;
                    offset += channels[i] * k_BlockSize;
                    rt.m_Nodes[i] = nodes[i];
                    rt.m_State[i] = nodes[i].initialState;
                    rt.m_Ramps[i * k_ParamSlots + 0] = new ParamRamp { current = nodes[i].param0, target = nodes[i].param0 };
                    rt.m_Ramps[i * k_ParamSlots + 1] = new ParamRamp { current = nodes[i].param1, target = nodes[i].param1 };
                }
                if (quantize != null)
                    for (var t = 0; t < quantize.Count && t < k_MaxTriggers; t++)
                        rt.m_Quantize.Add((byte)quantize[t]);
                return rt;
            }

            public void Dispose()
            {
                if (m_Nodes.IsCreated) m_Nodes.Dispose();
                if (m_Phase.IsCreated) m_Phase.Dispose();
                if (m_Buffers.IsCreated) m_Buffers.Dispose();
                if (m_Channels.IsCreated) m_Channels.Dispose();
                if (m_Offsets.IsCreated) m_Offsets.Dispose();
                if (m_Children.IsCreated) m_Children.Dispose();
                if (m_ClipScratch.IsCreated) m_ClipScratch.Dispose();
                if (m_Ramps.IsCreated) m_Ramps.Dispose();
                if (m_State.IsCreated) m_State.Dispose();
                if (m_Restart.IsCreated) m_Restart.Dispose();
                if (m_Routes.IsCreated) m_Routes.Dispose();
                if (m_TriggerRoutes.IsCreated) m_TriggerRoutes.Dispose();
                if (m_Work.IsCreated) m_Work.Dispose();
                if (m_Stamp.IsCreated) m_Stamp.Dispose();
            }

            public void Update(UpdatedDataContext context, Pipe pipe)
            {
                foreach (var element in pipe.GetAvailableData(context))
                {
                    if (element.TryGetData(out TransportMessage tempo))
                    {
                        // Immediate, or the queue is full: apply now (this runs between blocks, so "now" = next block start).
                        if (!tempo.when.HasValue || sampleRate <= 0f || m_PendingTempo.Length == m_PendingTempo.Capacity)
                            SetTempo(tempo.bpm, tempo.beatsPerBar);
                        else
                            m_PendingTempo.Add(new PendingTempo
                            {
                                whenFrame = (long)((double)tempo.when.Value * sampleRate),
                                bpm = tempo.bpm,
                                beatsPerBar = tempo.beatsPerBar,
                            });
                        continue;
                    }

                    if (element.TryGetData(out TriggerMessage trig))
                    {
                        if (trig.trigger < 0 || trig.trigger >= k_MaxTriggers)
                            continue;
                        ScheduleTrigger(trig);
                        continue;
                    }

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

            // ---- Routing (Routing.cs) ----

            /// A trigger fired: run its routes, on the first frame of the current segment.
            void Fire(int trigger)
            {
                if (trigger >= 0 && trigger < m_TriggerRoutes.Length)
                    Dispatch(m_TriggerRoutes[trigger]);
            }

            /// Runs a source's routes, then the routes of every event those actions raise, all on this frame.
            /// Breadth-first over a preallocated queue; each node starts at most once per dispatch, which also
            /// stops a loop of On Play wires from spinning forever.
            void Dispatch(RouteRange range)
            {
                m_DispatchId++;
                var head = 0;
                var tail = 0;
                Enqueue(range, ref tail);
                while (head < tail)
                {
                    var n = m_Work[head++];
                    StartNode(n);
                    Enqueue(m_Nodes[n].onStarted, ref tail); // NodeEvent.Started: "On Play" listeners start too
                }
            }

            void Enqueue(RouteRange range, ref int tail)
            {
                var end = range.first + range.count;
                for (var i = range.first; i < end && i < m_Routes.Length; i++)
                {
                    var route = m_Routes[i];
                    var n = route.target;
                    if (n < 0 || n >= m_Nodes.Length) continue;
                    switch (route.action)
                    {
                        case NodeAction.Start:
                            if (m_Stamp[n] == m_DispatchId) break; // already started this dispatch
                            m_Stamp[n] = m_DispatchId;
                            m_Work[tail++] = n;                    // tail <= node count: one entry per node
                            break;
                    }
                }
            }

            /// NodeAction.Start: (re)start from this frame. An oscillator goes back to phase 0, a clip to its first
            /// sample (even mid-play, or after it ended), a Log node logs.
            void StartNode(int n)
            {
                m_State[n] = NodeState.Playing;
                m_Phase[n] = 0f;
                var op = m_Nodes[n].op;
                m_Restart[n] = op == DspOp.ClipPlayer;
                if (op == DspOp.Log && m_LogEvents.Length < m_LogEvents.Capacity)
                    m_LogEvents.Add(new LogEvent { message = m_Nodes[n].resource, frame = m_Position });
            }

            // ---- Transport ----

            double FramesPerBeat => sampleRate * 60.0 / m_Bpm;

            /// Beat position (fractional) at a frame.
            double BeatAt(long frame) => m_BeatAtOrigin + (frame - m_TempoOrigin) / FramesPerBeat;

            /// The frame beat `beat` falls on, rounded to the nearest sample.
            long BeatFrame(long beat) => m_TempoOrigin + (long)System.Math.Floor((beat - m_BeatAtOrigin) * FramesPerBeat + 0.5);

            /// First beat (or bar downbeat) that falls on or after `frame`.
            long NextGridBeat(long frame, Quantize grid)
            {
                var beat = (long)System.Math.Ceiling(BeatAt(frame) - 1e-9);
                while (BeatFrame(beat) < frame) beat++;           // rounding guard
                if (grid == Quantize.Bar)
                {
                    var rem = beat % m_BeatsPerBar;
                    if (rem != 0) beat += m_BeatsPerBar - rem;
                }
                return beat;
            }

            /// Re-time the clock from the current frame. Called between segments, so m_Position is exact.
            void SetTempo(float newBpm, int beatsPerBar)
            {
                var bpm = newBpm > 0f ? Mathf.Clamp(newBpm, TransportSettings.k_MinBpm, TransportSettings.k_MaxBpm) : m_Bpm;
                if (beatsPerBar > 0) m_BeatsPerBar = beatsPerBar;
                if (bpm == m_Bpm || sampleRate <= 0f) { m_Bpm = bpm; return; }

                // Re-anchor at the current frame: same beat position, new speed from here on.
                m_BeatAtOrigin = BeatAt(m_Position);
                m_TempoOrigin = m_Position;
                m_Bpm = bpm;
            }

            void ScheduleTrigger(in TriggerMessage trig)
            {
                var grid = trig.quantize ?? (trig.trigger < m_Quantize.Length ? (Quantize)m_Quantize[trig.trigger] : Quantize.None);
                var full = m_PendingTriggers.Length == m_PendingTriggers.Capacity;

                // Unquantized and immediate, or no room to wait / no clock yet: fire at the start of the next block.
                if (full || sampleRate <= 0f || (grid == Quantize.None && !trig.when.HasValue))
                {
                    Fire(trig.trigger);
                    return;
                }

                var from = trig.when.HasValue ? (long)((double)trig.when.Value * sampleRate) : m_Position;
                if (from < m_Position) from = m_Position;

                m_PendingTriggers.Add(grid == Quantize.None
                    ? new PendingTrigger { trigger = trig.trigger, whenFrame = from, beat = -1 }
                    : new PendingTrigger { trigger = trig.trigger, beat = NextGridBeat(from, grid) });
            }

            void ApplyDueTempo()
            {
                var i = 0;
                while (i < m_PendingTempo.Length)
                {
                    var t = m_PendingTempo[i];
                    if (t.whenFrame <= m_Position)
                    {
                        SetTempo(t.bpm, t.beatsPerBar);
                        m_PendingTempo.RemoveAt(i); // keeps send order for changes due on the same frame
                    }
                    else i++;
                }
            }

            long DueFrame(in PendingTrigger t) => t.beat >= 0 ? BeatFrame(t.beat) : t.whenFrame;

            void ApplyDueTriggers()
            {
                var i = 0;
                while (i < m_PendingTriggers.Length)
                {
                    var t = m_PendingTriggers[i];
                    if (DueFrame(t) <= m_Position)
                    {
                        Fire(t.trigger); // a time already past fires at the start of this segment
                        m_PendingTriggers.RemoveAt(i);
                    }
                    else i++;
                }
            }

            /// Shrink a segment so it ends exactly where the next scheduled change, trigger or tempo change is due.
            int FramesUntilNextEvent(int max)
            {
                var frames = max;
                for (var i = 0; i < m_Pending.Length; i++)
                {
                    var offset = m_Pending[i].whenFrame - m_Position;
                    if (offset > 0 && offset < frames) frames = (int)offset;
                }
                for (var i = 0; i < m_PendingTriggers.Length; i++)
                {
                    var offset = DueFrame(m_PendingTriggers[i]) - m_Position;
                    if (offset > 0 && offset < frames) frames = (int)offset;
                }
                for (var i = 0; i < m_PendingTempo.Length; i++)
                {
                    var offset = m_PendingTempo[i].whenFrame - m_Position;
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

                // Frame 0: the On Play node fires, and nodes that play from the start emit Started (their own
                // "On Play" listeners start with them). Both land on the instance's very first sample.
                if (!m_EmittedInitialStarts)
                {
                    m_EmittedInitialStarts = true;
                    if (m_OnPlayTrigger >= 0)
                        Fire(m_OnPlayTrigger);
                    for (var n = 0; n < nodeCount; n++)
                        if (m_Nodes[n].initialState == NodeState.Playing && m_Nodes[n].onStarted.count > 0)
                            Dispatch(m_Nodes[n].onStarted);
                }

                var output = nodeCount - 1; // Output node is always last
                var channelCount = Mathf.Min(buffer.channelCount, k_MaxChannels);

                var offset = 0;
                while (offset < total)
                {
                    ApplyDueParams();
                    ApplyDueTempo();   // before triggers, so a trigger due on the same frame snaps to the new tempo
                    ApplyDueTriggers();
                    var frames = FramesUntilNextEvent(Mathf.Min(k_BlockSize, total - offset));

                    for (var i = 0; i < nodeCount; i++)
                        RunNode(in context, args, channelCount, i, frames);

                    WriteOutput(buffer, output, offset, frames);

                    offset += frames;
                    m_Position += frames;
                }

                // Hand fired Log nodes to the control side (GraphControl.Update logs them on the main thread).
                for (var i = 0; i < m_LogEvents.Length; i++)
                    pipe.SendData(context, m_LogEvents[i]);
                m_LogEvents.Clear();

                return total;
            }

            /// Where one channel (0 = left/mono, 1 = right) of a node's signal starts in m_Buffers.
            int Slice(int node, int channel) => m_Offsets[node] + channel * k_BlockSize;

            /// One sample of an input node's channel; silence when nothing is wired (node < 0). Reading the right channel
            /// of a mono node gives its only channel, so a mono input feeds both sides of a stereo node.
            float Read(int node, int channel, int frame) =>
                node < 0 ? 0f : m_Buffers[Slice(node, Mathf.Min(channel, m_Channels[node] - 1)) + frame];

            /// Fills every channel of a node's signal with zeros for this segment.
            void Silence(int node, int frames)
            {
                for (var ch = 0; ch < m_Channels[node]; ch++)
                {
                    var start = Slice(node, ch);
                    for (var f = 0; f < frames; f++) m_Buffers[start + f] = 0f;
                }
            }

            /// Copies the Output node's signal into Unity's buffer. A mono graph goes to every speaker, as before.
            /// A stereo graph: left to channel 0, right to channel 1, any surround channels silent; a mono device
            /// gets the average of the two.
            void WriteOutput(ChannelBuffer buffer, int output, int offset, int frames)
            {
                var left = Slice(output, 0);
                if (m_Channels[output] == 1)
                {
                    for (var f = 0; f < frames; f++)
                        for (var ch = 0; ch < buffer.channelCount; ch++)
                            buffer[ch, offset + f] = m_Buffers[left + f];
                    return;
                }

                var right = Slice(output, 1);
                for (var f = 0; f < frames; f++)
                {
                    var l = m_Buffers[left + f];
                    var r = m_Buffers[right + f];
                    if (buffer.channelCount == 1)
                    {
                        buffer[0, offset + f] = 0.5f * (l + r);
                        continue;
                    }
                    buffer[0, offset + f] = l;
                    buffer[1, offset + f] = r;
                    for (var ch = 2; ch < buffer.channelCount; ch++)
                        buffer[ch, offset + f] = 0f;
                }
            }

            /// A looping clip ran out partway through this segment, after `written` frames. Seeks it back to its start
            /// and renders the rest of the segment from there into the second half of m_ClipScratch, copying it in after
            /// what's already in `scratch`, so the loop point has no gap. Repeats if the clip is shorter than a segment.
            void LoopClip(in RealtimeContext context, GeneratorInstance child, ChannelBuffer scratch,
                          GeneratorInstance.Arguments args, int channels, int frames, int written)
            {
                const int k_MaxWraps = 8; // enough for a clip down to 1/8 of a segment (32 samples); a shorter one leaves a gap rather than spinning
                for (var wrap = 0; wrap < k_MaxWraps; wrap++)
                {
                    var seek = new SeekMessage(DiscreteTime.Zero, null);
                    context.SendMessage(child, ref seek);  // handled immediately on this thread, like the retrigger seek
                    if (written >= frames)
                        return;                            // ended exactly on the segment's last frame: the next one starts at 0

                    var rest = frames - written;
                    var tail = new ChannelBuffer(m_ClipScratch.AsSpan().Slice(k_MaxChannels * k_BlockSize, channels * rest), channels);
                    tail.Clear();
                    var result = context.Process(child, tail, args);
                    var got = result.processedFrames;
                    for (var f = 0; f < got; f++)
                        for (var ch = 0; ch < channels; ch++)
                            scratch[ch, written + f] = tail[ch, f];
                    written += got;

                    if (!result.isFinished())
                        return;                            // still playing: this segment is full
                }
            }

            void RunNode(in RealtimeContext context, GeneratorInstance.Arguments args, int channelCount, int index, int frames)
            {
                var n = m_Nodes[index];
                var stereo = m_Channels[index] == 2;
                var left = Slice(index, 0);
                var right = stereo ? Slice(index, 1) : left; // unused by mono nodes

                // Not started yet: silent, and a clip's child isn't processed.
                if (m_State[index] != NodeState.Playing)
                {
                    Silence(index, frames);
                    return;
                }

                switch (n.op)
                {
                    case DspOp.ClipPlayer:
                    {
                        var child = m_Children[index];
                        if (child.Equals(default(GeneratorInstance)))
                        {
                            Silence(index, frames);
                            break;
                        }

                        // Retrigger: seek the clip back to its start. RealtimeContext.SendMessage is handled immediately
                        // on this thread, before the Process below, so the restart lands on this segment's first frame.
                        if (m_Restart[index])
                        {
                            var seek = new SeekMessage(DiscreteTime.Zero, null);
                            context.SendMessage(child, ref seek);
                            m_Restart[index] = false;
                        }

                        var channels = channelCount; // the outer buffer's channel count; the child was configured with the same format
                        var scratch = new ChannelBuffer(m_ClipScratch.AsSpan().Slice(0, channels * frames), channels);
                        scratch.Clear();
                        var result = context.Process(child, scratch, args); // child writes up to `frames` frames; a finished clip leaves zeros
                        if (n.loop && result.isFinished())
                            LoopClip(in context, child, scratch, args, channels, frames, result.processedFrames);

                        // The child renders in the output's format, not the clip's. A stereo clip arrives as channels 0 (left)
                        // and 1 (right); on a mono device both sides come from channel 0. A mono clip arrives spread over the
                        // output's channels, so it's averaged back into one, as the old mono graph did.
                        var clipRight = channels > 1 ? 1 : 0;
                        for (var f = 0; f < frames; f++)
                        {
                            var gain = Param(index, 0); // once per frame: Param advances its glide on every call
                            if (stereo)
                            {
                                m_Buffers[left + f] = gain * scratch[0, f];
                                m_Buffers[right + f] = gain * scratch[clipRight, f];
                                continue;
                            }
                            var sum = 0f;
                            for (var ch = 0; ch < channels; ch++) sum += scratch[ch, f];
                            m_Buffers[left + f] = gain * sum / channels;
                        }
                        break;
                    }
                    case DspOp.Oscillator:
                    {
                        var phase = m_Phase[index];
                        for (var f = 0; f < frames; f++)
                        {
                            var frequency = Param(index, 0);
                            m_Buffers[left + f] = Param(index, 1) * Wave(n.waveform, phase); // always mono
                            phase += frequency / sampleRate;
                            phase -= Mathf.Floor(phase); // wrap to [0,1), safe for negative freq too
                        }
                        m_Phase[index] = phase;
                        break;
                    }
                    case DspOp.Gain:
                        for (var f = 0; f < frames; f++)
                        {
                            var gain = Param(index, 0);
                            m_Buffers[left + f] = Read(n.inputA, 0, f) * gain;
                            if (stereo) m_Buffers[right + f] = Read(n.inputA, 1, f) * gain;
                        }
                        break;

                    case DspOp.Mix:
                        for (var f = 0; f < frames; f++)
                        {
                            var gainA = Param(index, 0);
                            var gainB = Param(index, 1);
                            m_Buffers[left + f] = Read(n.inputA, 0, f) * gainA + Read(n.inputB, 0, f) * gainB;
                            if (stereo) m_Buffers[right + f] = Read(n.inputA, 1, f) * gainA + Read(n.inputB, 1, f) * gainB;
                        }
                        break;

                    case DspOp.Output:
                        for (var f = 0; f < frames; f++)
                        {
                            m_Buffers[left + f] = Read(n.inputA, 0, f);
                            if (stereo) m_Buffers[right + f] = Read(n.inputA, 1, f);
                        }
                        break;

                    case DspOp.Log: // no sound; its work happens in Fire
                        Silence(index, frames);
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
