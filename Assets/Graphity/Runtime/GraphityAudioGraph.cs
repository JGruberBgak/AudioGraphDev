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
            var realtime = GraphRealtime.Create(m_Nodes, m_Clips.Count, m_Transport, m_TriggerQuantize, m_Routes, m_TriggerRoutes, m_OnPlayTrigger);
            // k_ClipVoices child generators per entry of m_Clips (a "clip slot"); each Clip Player owns a contiguous run
            // of slots, one per clip in its list (DspNodeDesc.resource .. resource + clipCount - 1).
            // Children must be created as *nested* (a non-null format), or they become root processors of their own:
            // the graph then can't ControlContext.Update them ("called on a root processor"). When this graph is
            // itself a root (on an AudioSource), nestedFormat is null, so use the output's format instead.
            var childFormat = nestedFormat ?? new AudioFormat(AudioSettings.GetConfiguration());
            for (var slot = 0; slot < m_Clips.Count; slot++)
            {
                var clip = m_Clips[slot];
                if (clip == null)
                    continue; // an empty entry in a node's clip list: selecting it plays silence
                var clipFormat = ClipFormat(clip, childFormat);
                realtime.SetClipChannels(slot, clipFormat.channelCount);
                // The clip's last sample, in seconds (read here because AudioClip is main-thread only): where every pass
                // ends, one-shot or looping. Not the very end: Unity finishes a clip generator for good once it plays its
                // last frame, and then ignores every seek, so the copy could never be rewound.
                var stopAt = clip.frequency > 0 && clip.samples > 1 ? (clip.samples - 1) / (double)clip.frequency : 0.0;
                realtime.SetStopSeconds(slot, stopAt);
                // k_ClipVoices copies of the clip: one plays, one or more may be fading out, the rest wait at 0 so a
                // retrigger or a loop can switch to one on the exact frame (see GraphRealtime.SwitchVoice).
                for (var v = 0; v < k_ClipVoices; v++)
                    realtime.SetChild(slot, v, clip.CreateInstance(context, clipFormat, creationParameters));
            }
            var logTable = 0;
            if (m_Nodes.Exists(n => n.op == DspOp.Log))
            {
                logTable = s_NextLogTable++;
                s_LogTables[logTable] = new LogTable { graph = name, messages = m_Messages.ToArray(), sampleRate = AudioSettings.outputSampleRate };
            }
            var instance = context.AllocateGenerator(realtime, new GraphControl(realtime.Children, realtime.AtStart, realtime.SeekDone, logTable), nestedFormat, creationParameters);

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

        /// The format a clip's generator renders in. A mono clip gets a mono format at the graph's sample rate, so
        /// Unity never has to spread it across the output's speakers; RunNode copies its one channel to both sides
        /// itself. Anything else keeps the graph's own format.
        static AudioFormat ClipFormat(AudioClip clip, AudioFormat graphFormat) =>
            clip.channels == 1
                ? new AudioFormat(AudioSpeakerMode.Mono, graphFormat.sampleRate, graphFormat.bufferFrameCount)
                : graphFormat;

        /// Generators per clip slot (per clip in a Clip Player's list). Unity's clip generator ignores seeks sent from the audio thread, so neither a
        /// retrigger nor a loop can rewind the playing copy on the exact frame; they switch to another copy that already
        /// sits at 0 instead, while the old one fades out. Four, so fades can overlap and retriggers can come faster than
        /// the control thread (~10-20 ms) rewinds the copies they leave.
        const int k_ClipVoices = 4;

        /// Seeks a clip copy that has finished fading out (or was cut) back to its first sample, then marks it as
        /// ready (`atStart`), so the audio thread may switch to it on a later retrigger or loop. Sent from the control
        /// thread, which Unity's clip generator does listen to; the copy isn't playing, so the seek is waiting for it
        /// when it next plays.
        static void RewindVoice(ControlContext context, GeneratorInstance voice, NativeArray<bool> atStart, int child)
        {
            var seek = new SeekMessage(DiscreteTime.Zero, null);
            context.SendMessage(voice, ref seek);
            atStart[child] = true;
        }

        /// Seek to Metric: jumps a waiting clip copy to `seconds` into its clip, then records `ticket` in `seekDone` so
        /// the audio thread knows this seek has been sent and may start the copy. Sent from the control thread, like
        /// RewindVoice, because the clip generator ignores seeks from the audio thread.
        static void SeekVoice(ControlContext context, GeneratorInstance voice, NativeArray<int> seekDone, int child, double seconds, int ticket)
        {
            var seek = new SeekMessage(new DiscreteTime(seconds), null);
            context.SendMessage(voice, ref seek);
            seekDone[child] = ticket;
        }

        // this is my control.
        struct GraphControl : GeneratorInstance.IControl<GraphRealtime>
        {
            // Same native memory as GraphRealtime.m_Children (a NativeArray copy shares its buffer).
            // Needed because Update doesn't receive the realtime struct.
            NativeArray<GeneratorInstance> m_Children;
            NativeArray<bool> m_AtStart; // same memory as GraphRealtime.m_AtStart: RewindVoice marks rewound copies here
            NativeArray<int> m_SeekDone; // same memory as GraphRealtime.m_SeekDone: SeekVoice records sent seeks here
            readonly int m_LogTable; // key into s_LogTables, 0 = this graph has no Log nodes

            public GraphControl(NativeArray<GeneratorInstance> children, NativeArray<bool> atStart, NativeArray<int> seekDone, int logTable)
            {
                m_Children = children;
                m_AtStart = atStart;
                m_SeekDone = seekDone;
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
            
                // Children were configured when CreateInstance made them (in the graph's format, or mono for mono clips; see ClipFormat).
                // Re-configuring nested instances is only allowed, and only needed, during a system-wide reset such as a sample rate change.
                if (context.IsSystemWideReconfiguring)
                {
                    for (var i = 0; i < m_Children.Length; i++)
                        if (IsValid(m_Children[i]))
                            context.Configure(m_Children[i], realtime.ClipChannels(i / k_ClipVoices) == 1 // i / k_ClipVoices = its clip slot
                                ? new AudioFormat(AudioSpeakerMode.Mono, format.sampleRate, format.bufferFrameCount)
                                : format); // keep mono clips mono, as ClipFormat made them
                }
            }

            public void Update(ControlContext context, Pipe pipe)
            {
                // Log nodes that fired on the audio thread since last time. First, so a failing child update
                // below can never swallow them.
                foreach (var element in pipe.GetAvailableData(context))
                {
                    if (element.TryGetData(out LogEvent e))
                        Log(m_LogTable, e);
                    else if (element.TryGetData(out ClipRewind rewind))
                    {
                        if (rewind.child >= 0 && rewind.child < m_Children.Length && IsValid(m_Children[rewind.child]))
                            RewindVoice(context, m_Children[rewind.child], m_AtStart, rewind.child);
                    }
                    else if (element.TryGetData(out ClipSeek seek))
                    {
                        if (seek.child >= 0 && seek.child < m_Children.Length && IsValid(m_Children[seek.child]))
                            SeekVoice(context, m_Children[seek.child], m_SeekDone, seek.child, seek.seconds, seek.ticket);
                    }
                }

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

        /// Audio thread -> control thread: this clip copy stopped playing (its fade-out ended, or it was cut); seek it
        /// back to 0 (RewindVoice) so it can play again.
        struct ClipRewind
        {
            public int child; // index into the children (clip slot * k_ClipVoices + voice)
        }

        /// Audio thread -> control thread: Seek to Metric wants this clip copy at `seconds` into its clip (SeekVoice).
        struct ClipSeek
        {
            public int child;      // index into the children (clip slot * k_ClipVoices + voice)
            public int ticket;     // echoed into m_SeekDone once sent, so the audio thread can tell this seek from an older one
            public double seconds; // position in the clip
        }

        /// The audio thread's bookkeeping for one clip copy (one per child generator).
        struct ClipCopy
        {
            public bool armed;      // Seek to Metric: seeked (or being seeked) mid-clip, waiting silently for startFrame
            public long startFrame; // armed: the instance frame it takes over on
            public int ticket;      // armed: the ClipSeek it waits for (m_SeekDone[child] == ticket once it was sent)
            public bool fadingOut; // a copy that was switched away from and is still fading out
            public long played;    // frames played since its first sample
            public int fade;       // frames into its current fade: the fade-in while playing, the fade-out while fadingOut
            public int fadeLength; // that fade's length in frames; 0 = none (a first start plays at full level)
            public float startLevel; // fadingOut: the level it fades down from (it may still have been fading in)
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
            const int k_Stereo = 2;      // every node's signal is left + right

            NativeArray<DspNodeDesc> m_Nodes;
            NativeArray<float> m_Phase;   // per-node oscillator state
            NativeArray<float> m_Buffers; // nodeCount * k_Stereo * k_BlockSize: per node a left slice, then a right slice (see Slice)
            NativeArray<GeneratorInstance> m_Children; // k_ClipVoices per clip slot (slot * k_ClipVoices + voice); default for an empty slot
            NativeArray<float> m_ClipScratch;          // k_MaxChannels * k_BlockSize, multichannel clip audio before it is split into left/right
            NativeArray<ParamRamp> m_Ramps;            // nodeCount * k_ParamSlots, live parameter values
            FixedList512Bytes<PendingParam> m_Pending; // scheduled changes, ~20 max; allocation-free
            NativeArray<NodeState> m_State;            // per node; Idle = silent until a route starts it
            NativeArray<bool> m_Restart;               // per node; a clip retriggered since its last segment (see SwitchVoice)
            NativeArray<int> m_Active;                 // per clip node: the child (copy) that's playing, -1 = the node has no clips
            NativeArray<bool> m_AtStart;               // per clip copy (like m_Children): sits at its first sample. Fresh copies do;
                                                       // MixCopy clears it, the control thread's RewindVoice sets it again
            NativeArray<ClipCopy> m_Copies;            // per clip copy (like m_Children): its play position and fade
            FixedList128Bytes<ClipRewind> m_Rewinds;   // copies to rewind, waiting to be sent out (~31 max)
            NativeArray<int> m_SeekDone;               // per clip copy: ticket of the last ClipSeek the control thread sent (SeekVoice)
            NativeArray<int> m_Armed;                  // per node: Seek to Metric copy waiting for its start frame, -1 = none
            FixedList512Bytes<ClipSeek> m_Seeks;       // Seek to Metric seeks waiting to be sent out (~31 max)
            int m_NextTicket;                          // last ClipSeek ticket handed out
            int m_MetricLead;                          // frames from a Seek to Metric trigger to its clip coming in (0 = not set yet)
            NativeArray<double> m_StopSeconds;         // per clip slot: the clip's last sample in seconds (where a pass ends), 0 = unknown/empty
            NativeArray<int> m_ClipChannels;           // per clip slot: channels its generators render (1 for mono clips), 0 = empty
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
            public NativeArray<bool> AtStart => m_AtStart;
            public NativeArray<int> SeekDone => m_SeekDone;
            public void SetChild(int slot, int voice, GeneratorInstance child) => m_Children[slot * k_ClipVoices + voice] = child;
            public void SetStopSeconds(int slot, double seconds) => m_StopSeconds[slot] = seconds;
            public void SetClipChannels(int slot, int channels) => m_ClipChannels[slot] = channels;
            public int ClipChannels(int slot) => m_ClipChannels[slot];
            internal float sampleRate;

            public bool isFinite => false;
            public bool isRealtime => false;
            public DiscreteTime? length => null;

            /// `clipSlots` = the asset's clip list length: every Clip Player's clips, one slot each.
            public static GraphRealtime Create(List<DspNodeDesc> nodes, int clipSlots, TransportSettings transport, List<Quantize> quantize,
                                               List<Route> routes, List<RouteRange> triggerRoutes, int onPlayTrigger)
            {
                var count = nodes?.Count ?? 0;
                transport = transport.Sanitized();
                var rt = new GraphRealtime
                {
                    m_Bpm = transport.bpm,
                    m_BeatsPerBar = transport.beatsPerBar,
                    m_OnPlayTrigger = onPlayTrigger,
                    // Beat 0 is frame 0: the grid starts with the instance.
                    m_Nodes = new NativeArray<DspNodeDesc>(count, Allocator.Persistent),
                    m_Phase = new NativeArray<float>(count, Allocator.Persistent),
                    m_Buffers = new NativeArray<float>(count * k_Stereo * k_BlockSize, Allocator.Persistent),
                    m_Children = new NativeArray<GeneratorInstance>(clipSlots * k_ClipVoices, Allocator.Persistent),
                    m_ClipScratch = new NativeArray<float>(k_MaxChannels * k_BlockSize, Allocator.Persistent),
                    m_Ramps = new NativeArray<ParamRamp>(count * k_ParamSlots, Allocator.Persistent),
                    m_State = new NativeArray<NodeState>(count, Allocator.Persistent),
                    m_Restart = new NativeArray<bool>(count, Allocator.Persistent),
                    m_Active = new NativeArray<int>(count, Allocator.Persistent),
                    m_AtStart = new NativeArray<bool>(clipSlots * k_ClipVoices, Allocator.Persistent),
                    m_SeekDone = new NativeArray<int>(clipSlots * k_ClipVoices, Allocator.Persistent),
                    m_Armed = new NativeArray<int>(count, Allocator.Persistent),
                    m_StopSeconds = new NativeArray<double>(clipSlots, Allocator.Persistent),
                    m_Copies = new NativeArray<ClipCopy>(clipSlots * k_ClipVoices, Allocator.Persistent),
                    m_ClipChannels = new NativeArray<int>(clipSlots, Allocator.Persistent),
                    m_Routes = new NativeArray<Route>(routes?.Count ?? 0, Allocator.Persistent),
                    m_TriggerRoutes = new NativeArray<RouteRange>(triggerRoutes?.Count ?? 0, Allocator.Persistent),
                    m_Work = new NativeArray<int>(count, Allocator.Persistent),
                    m_Stamp = new NativeArray<int>(count, Allocator.Persistent),
                };
                for (var c = 0; c < rt.m_AtStart.Length; c++) rt.m_AtStart[c] = true; // every copy starts at 0
                for (var r = 0; r < rt.m_Routes.Length; r++) rt.m_Routes[r] = routes[r];
                for (var t = 0; t < rt.m_TriggerRoutes.Length; t++) rt.m_TriggerRoutes[t] = triggerRoutes[t];
                for (var i = 0; i < count; i++)
                {
                    rt.m_Nodes[i] = nodes[i];
                    rt.m_State[i] = nodes[i].initialState;
                    rt.m_Armed[i] = -1;
                    // A Clip Player starts on copy 0 of the clip its Index picks; -1 if it has no clips.
                    var first = FirstSlot(nodes[i], clipSlots);
                    rt.m_Active[i] = first < 0 ? -1 : (first + Wrap(nodes[i].clipIndex, ClipCount(nodes[i]))) * k_ClipVoices;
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
                if (m_Children.IsCreated) m_Children.Dispose();
                if (m_ClipScratch.IsCreated) m_ClipScratch.Dispose();
                if (m_Ramps.IsCreated) m_Ramps.Dispose();
                if (m_State.IsCreated) m_State.Dispose();
                if (m_Restart.IsCreated) m_Restart.Dispose();
                if (m_Active.IsCreated) m_Active.Dispose();
                if (m_AtStart.IsCreated) m_AtStart.Dispose();
                if (m_SeekDone.IsCreated) m_SeekDone.Dispose();
                if (m_Armed.IsCreated) m_Armed.Dispose();
                if (m_StopSeconds.IsCreated) m_StopSeconds.Dispose();
                if (m_Copies.IsCreated) m_Copies.Dispose();
                if (m_ClipChannels.IsCreated) m_ClipChannels.Dispose();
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
                    if (TrySetClipSetting(msg))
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

            /// A ClipPlayer's Fade In, Fade Out, Loop or Index changed: store it in its node, where RunNode reads it at the
            /// next play, retrigger or loop point. No glide and no restart: the playing pass carries on. Turning Loop on
            /// after a one-shot already ended leaves it ended (Idle) instead of starting a new pass; Play starts it again.
            /// Returns false for any other slot.
            bool TrySetClipSetting(in ParamMessage msg)
            {
                if (msg.slot != ParamMessage.FadeInSlot && msg.slot != ParamMessage.FadeOutSlot &&
                    msg.slot != ParamMessage.LoopSlot && msg.slot != ParamMessage.IndexSlot &&
                    msg.slot != ParamMessage.SeekToMetricSlot)
                    return false;
                if (msg.node < 0 || msg.node >= m_Nodes.Length || m_Nodes[msg.node].op != DspOp.ClipPlayer)
                    return true; // stale or bad index: ignore rather than crash the audio thread
                var n = m_Nodes[msg.node];
                if (msg.slot == ParamMessage.FadeInSlot) n.fadeIn = Mathf.Max(0f, msg.value);
                else if (msg.slot == ParamMessage.FadeOutSlot) n.fadeOut = Mathf.Max(0f, msg.value);
                else if (msg.slot == ParamMessage.IndexSlot) n.clipIndex = (int)System.Math.Round(msg.value);
                else if (msg.slot == ParamMessage.SeekToMetricSlot) n.seekToMetric = msg.value != 0f;
                else
                {
                    var loop = msg.value != 0f;
                    var active = m_Active[msg.node];
                    if (loop && !n.loop && active >= 0 && m_State[msg.node] == NodeState.Playing)
                    {
                        var stopAt = StopFrames(active / k_ClipVoices);
                        if (stopAt > 0 && m_Copies[active].played >= stopAt)
                            m_State[msg.node] = NodeState.Idle;
                    }
                    n.loop = loop;
                }
                m_Nodes[msg.node] = n;
                return true;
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
                            if (route.setsIndex && m_Nodes[n].op == DspOp.ClipPlayer)
                            {
                                // The TriggerVariable this start came through picks the clip; RunNode reads it on this frame.
                                var desc = m_Nodes[n];
                                desc.clipIndex = route.index;
                                m_Nodes[n] = desc;
                            }
                            if (m_Stamp[n] == m_DispatchId) break; // already started this dispatch
                            m_Stamp[n] = m_DispatchId;
                            m_Work[tail++] = n;                    // tail <= node count: one entry per node
                            break;
                    }
                }
            }

            /// NodeAction.Start: (re)start from this frame. An oscillator goes back to phase 0, a clip to its first
            /// sample (even mid-play, or after it ended: RunNode switches it to its waiting copy), a Log node logs.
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
                for (var i = 0; i < m_Rewinds.Length; i++)
                    pipe.SendData(context, m_Rewinds[i]);
                m_Rewinds.Clear();
                for (var i = 0; i < m_Seeks.Length; i++) // after the rewinds: a copy retired and re-armed seeks last
                    pipe.SendData(context, m_Seeks[i]);
                m_Seeks.Clear();

                return total;
            }

            /// Where one channel (0 = left, 1 = right) of a node's signal starts in m_Buffers.
            static int Slice(int node, int channel) => (node * k_Stereo + channel) * k_BlockSize;

            /// One sample of an input node's left or right channel; silence when nothing is wired (node < 0).
            float Read(int node, int channel, int frame) => node < 0 ? 0f : m_Buffers[Slice(node, channel) + frame];

            /// Fills both channels of a node's signal with zeros for this segment.
            void Silence(int node, int frames)
            {
                for (var ch = 0; ch < k_Stereo; ch++)
                {
                    var start = Slice(node, ch);
                    for (var f = 0; f < frames; f++) m_Buffers[start + f] = 0f;
                }
            }

            /// Copies the Output node's stereo signal into Unity's buffer. Stereo or more: left to channel 0, right to
            /// channel 1, any surround channels silent. A mono output gets the average of the two.
            void WriteOutput(ChannelBuffer buffer, int output, int offset, int frames)
            {
                var left = Slice(output, 0);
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

            /// Play, retrigger or loop: the playing copy starts fading out (or stops at once, if there is no fade-out, it
            /// never played, or it has already ended) and a copy of the clip in `slot` that sits at its first sample
            /// (m_AtStart) takes over on this exact frame, fading in if it replaces something that played. `slot` may be a
            /// different clip of the node's list (its Index changed). Only if no copy of that clip is free and rewound
            /// (more retriggers than copies within ~20 ms) does it take one anyway; that copy may start mid-clip, or jump
            /// to 0 a moment later when its rewind lands.
            void SwitchVoice(int node, int slot, int fadeIn, int fadeOut)
            {
                var current = m_Active[node];
                var played = Release(current, fadeOut);

                // A free copy of the clip waiting at 0; else any free copy of it; else one of them anyway (cutting its fade-out).
                var first = slot * k_ClipVoices;
                var next = FreeCopy(slot, current, atStartOnly: false);
                if (next < 0)
                    next = first + (current >= first && current < first + k_ClipVoices ? (current - first + 1) % k_ClipVoices : 0);

                m_Copies[next] = new ClipCopy { fadeLength = played ? fadeIn : 0 };
                m_Active[node] = next;
            }

            /// Lets go of the copy that was playing (-1 = none): it fades out over `fadeOut` frames, or is retired at once
            /// if there's no fade-out, it never played, or it already reached its end. Returns whether it had played, so the
            /// copy taking over knows to fade in.
            bool Release(int current, int fadeOut)
            {
                if (current < 0)
                    return false;
                var old = m_Copies[current];
                var played = !m_AtStart[current];
                var oldStop = StopFrames(current / k_ClipVoices);
                if (fadeOut > 0 && played && !(oldStop > 0 && old.played >= oldStop))
                {
                    old.startLevel = Level(old);
                    old.fadingOut = true;
                    old.fade = 0;
                    old.fadeLength = fadeOut;
                    m_Copies[current] = old;
                }
                else
                    Retire(current);
                return played;
            }

            /// A copy of the clip in `slot` that's free to start: not `exclude`, not fading out, not armed. First pass only
            /// takes copies sitting at 0 (m_AtStart); the second, unless `atStartOnly`, any free one. -1 if there's none.
            int FreeCopy(int slot, int exclude, bool atStartOnly)
            {
                var first = slot * k_ClipVoices;
                for (var pass = 0; pass < (atStartOnly ? 1 : 2); pass++)
                    for (var v = 0; v < k_ClipVoices; v++)
                    {
                        var child = first + v;
                        var c = m_Copies[child];
                        if (child != exclude && !c.fadingOut && !c.armed && (pass == 1 || m_AtStart[child]))
                            return child;
                    }
                return -1;
            }

            // ---- Seek to Metric ----
            // The clip should sound as if it had started on beat 0 and kept looping since. Unity's clip generator only
            // takes seeks from the control thread, which runs some milliseconds behind, so a trigger picks a copy, works out
            // where the clip will be `m_MetricLead` frames from now, sends that seek, and starts the copy on that frame.
            // The old pass keeps playing until then.

            const float k_MetricLeadSeconds = 0.05f; // first guess at the control thread's delay; doubles when a seek is late
            const float k_MetricLeadMaxSeconds = 0.5f;
            const float k_DeclickSeconds = 0.003f;   // fade-in for a pass that starts mid-clip with Loop off (no Fade In then)

            /// Where the clip in `slot` is on `frame` if it started on beat 0 and looped ever since: the transport's beat
            /// position, in frames at the current tempo, modulo the clip's length. In output frames, like ClipCopy.played.
            long MetricOffset(int slot, long frame)
            {
                var length = StopFrames(slot);
                if (length <= 0) return 0;
                var into = (long)System.Math.Floor(BeatAt(frame) * FramesPerBeat);
                return ((into % length) + length) % length;
            }

            /// Play or retrigger with Seek to Metric on: drops any copy still waiting from an earlier trigger, parks the
            /// current copy if it never played (it stays at 0 for later), and arms a free copy of `slot` (ArmCopy). With no
            /// copy at 0 free right now, it falls back to a plain start from the clip's beginning.
            void ArmMetric(int node, int slot, int fadeIn, int fadeOut)
            {
                CancelArmed(node);
                var current = m_Active[node];
                if (current >= 0 && m_AtStart[current])
                {
                    m_Copies[current] = default;
                    m_Active[node] = current = -1; // unplayed: nothing to fade, and it mustn't start from 0 while we wait
                }
                var child = FreeCopy(slot, current, atStartOnly: true); // only rewound copies: a pending rewind would undo the seek
                if (child < 0)
                {
                    SwitchVoice(node, slot, fadeIn, fadeOut);
                    return;
                }
                if (m_MetricLead <= 0)
                    m_MetricLead = (int)(k_MetricLeadSeconds * sampleRate);
                ArmCopy(node, child, m_Position);
            }

            /// Sends the seek for an armed copy: it will start `m_MetricLead` frames after `now`, at the clip position
            /// MetricOffset gives for that frame. A new ticket each time, so a late confirmation of an older seek can't count.
            void ArmCopy(int node, int child, long now)
            {
                var start = now + m_MetricLead;
                var offset = MetricOffset(child / k_ClipVoices, start);
                m_NextTicket = m_NextTicket == int.MaxValue ? 1 : m_NextTicket + 1;
                m_Copies[child] = new ClipCopy { armed = true, startFrame = start, ticket = m_NextTicket, played = offset };
                m_AtStart[child] = false; // off 0 once the seek lands; retiring it rewinds it
                m_Armed[node] = child;
                if (m_Seeks.Length < m_Seeks.Capacity)
                    m_Seeks.Add(new ClipSeek { child = child, ticket = m_NextTicket, seconds = offset / (double)sampleRate });
            }

            /// Drops a node's armed copy, if any: it never sounded, so it's just rewound for later use.
            void CancelArmed(int node)
            {
                var armed = m_Armed[node];
                if (armed < 0) return;
                m_Armed[node] = -1;
                Retire(armed);
            }

            /// The armed copy's start frame has come. If its seek was sent, it takes over on this frame: the old pass
            /// fades out (Release) and it fades in (Fade In with Loop on, else a 3 ms declick when it starts mid-clip). If
            /// the seek hasn't gone out yet, the lead was too short: double it and re-arm further ahead, keeping the beat.
            void StartArmed(int node, long now, int fadeIn, int fadeOut, bool loop)
            {
                var child = m_Armed[node];
                var copy = m_Copies[child];
                if (m_SeekDone[child] != copy.ticket)
                {
                    m_MetricLead = Mathf.Min(m_MetricLead * 2, (int)(k_MetricLeadMaxSeconds * sampleRate));
                    ArmCopy(node, child, now);
                    return;
                }
                var played = Release(m_Active[node], fadeOut);
                copy.armed = false;
                copy.fade = 0;
                copy.fadeLength = loop ? (played || copy.played > 0 ? fadeIn : 0)
                                       : (copy.played > 0 ? FadeFrames(k_DeclickSeconds) : 0);
                m_Copies[child] = copy;
                m_Active[node] = child;
                m_Armed[node] = -1;
            }

            /// The clip slot a Clip Player's Index picks right now: wraps around its list (-1 and N-1 are both the last).
            int SlotFor(int node)
            {
                var n = m_Nodes[node];
                return n.resource + Wrap(n.clipIndex, ClipCount(n));
            }

            /// A Clip Player's first clip slot, or -1 if it has none (or isn't a Clip Player).
            static int FirstSlot(in DspNodeDesc n, int clipSlots) =>
                n.op == DspOp.ClipPlayer && n.resource >= 0 && n.resource + ClipCount(n) <= clipSlots ? n.resource : -1;

            /// How many clips a Clip Player holds. Assets compiled before clip lists had one.
            static int ClipCount(in DspNodeDesc n) => System.Math.Max(1, n.clipCount);

            /// `i` wrapped into 0..count-1, negatives included.
            static int Wrap(int i, int count) => ((i % count) + count) % count;

            /// Takes a clip copy out of play and asks the control thread to rewind it to 0 (ClipRewind -> RewindVoice).
            void Retire(int child)
            {
                m_Copies[child] = default;
                // A Seek to Metric seek for it that hasn't gone out yet would land after the rewind and leave it mid-clip.
                for (var i = m_Seeks.Length - 1; i >= 0; i--)
                    if (m_Seeks[i].child == child) m_Seeks.RemoveAt(i);
                if (m_Rewinds.Length < m_Rewinds.Capacity)
                    m_Rewinds.Add(new ClipRewind { child = child });
            }

            /// A clip copy's fade level right now: rising 0 -> 1 over its fade-in, or falling from `startLevel` to 0 over its
            /// fade-out. Linear, so a crossfade of two copies of the same audio keeps its level.
            static float Level(in ClipCopy copy)
            {
                var t = copy.fadeLength > 0 ? Mathf.Min(1f, copy.fade / (float)copy.fadeLength) : 1f;
                return copy.fadingOut ? copy.startLevel * (1f - t) : t;
            }

            /// A clip slot's last sample in output frames: where every pass ends (a one-shot stops, a loop has faded out).
            /// 0 = unknown or an empty slot.
            long StopFrames(int slot) => (long)System.Math.Round(m_StopSeconds[slot] * sampleRate);

            /// A Fade In / Fade Out length from the node's inputs (stored in seconds), in output frames.
            int FadeFrames(float seconds) => (int)System.Math.Round(Mathf.Max(0f, seconds) * sampleRate);

            /// Plays `frames` frames of one clip copy and adds them, scaled by its fade level, into the node's left and
            /// right signal starting at `offset`. The playing copy (`active`) runs until its clip's last sample; a fading
            /// copy until its fade-out ends, and is then retired (rewound by the control thread). Other copies are skipped.
            /// `channelCount` is the output's, used for clips that aren't mono.
            void MixCopy(in RealtimeContext context, GeneratorInstance.Arguments args, int node, int child, bool active,
                         int offset, int frames, int channelCount)
            {
                var copy = m_Copies[child];
                if (!active && !copy.fadingOut)
                    return;

                var slot = child / k_ClipVoices;
                var stopAt = StopFrames(slot);
                // Never the clip's last sample: Unity would finish the copy for good (see CreateInstance).
                long limit = m_Children[child].Equals(default(GeneratorInstance)) ? 0 : frames; // empty slot: silence
                if (stopAt > 0) limit = System.Math.Min(limit, stopAt - copy.played);
                if (copy.fadingOut) limit = System.Math.Min(limit, copy.fadeLength - copy.fade);
                var playable = (int)System.Math.Max(0, limit);

                if (playable > 0)
                {
                    // Mono clips render one channel (see ClipFormat); others the output's channel count.
                    var channels = Mathf.Min(m_ClipChannels[slot] > 0 ? m_ClipChannels[slot] : channelCount, k_MaxChannels);
                    var scratch = new ChannelBuffer(m_ClipScratch.AsSpan().Slice(0, channels * playable), channels);
                    scratch.Clear();
                    var result = context.Process(m_Children[child], scratch, args); // writes up to the buffer's frames
                    m_AtStart[child] = false; // moved off 0: it must be rewound before it can start a pass again
                    copy.played += result.processedFrames;

                    // A stereo clip arrives as channels 0 (left) and 1 (right). A mono clip (or a mono output) has only
                    // channel 0: it feeds both sides.
                    var clipRight = channels > 1 ? 1 : 0;
                    var left = Slice(node, 0) + offset;
                    var right = Slice(node, 1) + offset;
                    for (var f = 0; f < playable; f++)
                    {
                        var level = Level(copy);
                        m_Buffers[left + f] += level * scratch[0, f];
                        m_Buffers[right + f] += level * scratch[clipRight, f];
                        if (copy.fade < copy.fadeLength) copy.fade++;
                    }
                }

                if (copy.fadingOut && (copy.fade >= copy.fadeLength || (stopAt > 0 && copy.played >= stopAt)))
                    Retire(child);
                else
                    m_Copies[child] = copy;
            }

            void RunNode(in RealtimeContext context, GeneratorInstance.Arguments args, int channelCount, int index, int frames)
            {
                var n = m_Nodes[index];
                var left = Slice(index, 0);
                var right = Slice(index, 1);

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
                        Silence(index, frames); // the copies below add themselves in
                        if (FirstSlot(n, m_StopSeconds.Length) < 0)
                            break; // no clips

                        // Crossfades only when Loop is on; a one-shot retrigger cuts straight to the new pass.
                        var fadeIn = n.loop ? FadeFrames(n.fadeIn) : 0;
                        var fadeOut = n.loop ? FadeFrames(n.fadeOut) : 0;

                        // Play or retrigger: start the clip Index picks now. A copy that has played is mid-clip, and Unity
                        // ignores a seek from this thread, so switch to a copy sitting at 0. The trigger split the segment
                        // here, so it lands on the exact frame.
                        // Seek to Metric instead arms a copy that comes in a moment later at the transport's position.
                        if (m_Restart[index])
                        {
                            m_Restart[index] = false;
                            var want = SlotFor(index);
                            if (n.seekToMetric && StopFrames(want) > 0)
                                ArmMetric(index, want, fadeIn, fadeOut);
                            else
                            {
                                CancelArmed(index); // a plain start replaces a Seek to Metric start still waiting to come in
                                if (m_Active[index] < 0 || m_Active[index] / k_ClipVoices != want || !m_AtStart[m_Active[index]])
                                    SwitchVoice(index, want, fadeIn, fadeOut);
                            }
                        }

                        for (var done = 0; done < frames;)
                        {
                            var chunk = frames - done;
                            // Seek to Metric: the armed copy comes in on its start frame; split the block there.
                            if (m_Armed[index] >= 0)
                            {
                                var now = m_Position + done;
                                var startFrame = m_Copies[m_Armed[index]].startFrame;
                                if (now >= startFrame)
                                    StartArmed(index, now, fadeIn, fadeOut, n.loop);
                                if (m_Armed[index] >= 0)
                                    chunk = (int)System.Math.Min(chunk, m_Copies[m_Armed[index]].startFrame - now);
                            }
                            // Loop: Fade Out frames before the playing copy's last sample, the clip Index picks now starts
                            // from 0 (fading in) and the old pass fades out, reaching silence exactly at its end. Split the
                            // block there.
                            if (n.loop && m_Active[index] >= 0)
                            {
                                var stopAt = StopFrames(m_Active[index] / k_ClipVoices);
                                if (stopAt > 0)
                                {
                                    var untilLoop = stopAt - System.Math.Min(fadeOut, stopAt / 2) - m_Copies[m_Active[index]].played;
                                    if (untilLoop <= 0)
                                    {
                                        SwitchVoice(index, SlotFor(index), fadeIn, (int)System.Math.Min(fadeOut, stopAt / 2));
                                        var nextStop = StopFrames(m_Active[index] / k_ClipVoices);
                                        untilLoop = nextStop > 0 ? nextStop - System.Math.Min(fadeOut, nextStop / 2) : chunk;
                                    }
                                    chunk = (int)System.Math.Min(chunk, System.Math.Max(1, untilLoop)); // a pass must play before it fades
                                }
                            }
                            var firstChild = n.resource * k_ClipVoices;
                            var lastChild = (n.resource + ClipCount(n)) * k_ClipVoices;
                            for (var child = firstChild; child < lastChild; child++)
                                MixCopy(in context, args, index, child, child == m_Active[index], done, chunk, channelCount);
                            done += chunk;
                        }

                        for (var f = 0; f < frames; f++)
                        {
                            var gain = Param(index, 0); // once per frame: Param advances its glide on every call
                            m_Buffers[left + f] *= gain;
                            m_Buffers[right + f] *= gain;
                        }
                        break;
                    }
                    case DspOp.Oscillator:
                    {
                        var phase = m_Phase[index];
                        for (var f = 0; f < frames; f++)
                        {
                            var frequency = Param(index, 0);
                            var sample = Param(index, 1) * Wave(n.waveform, phase);
                            m_Buffers[left + f] = sample;  // centred: the same on both sides
                            m_Buffers[right + f] = sample;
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
                            m_Buffers[right + f] = Read(n.inputA, 1, f) * gain;
                        }
                        break;

                    case DspOp.Mix:
                        for (var f = 0; f < frames; f++)
                        {
                            var gainA = Param(index, 0);
                            var gainB = Param(index, 1);
                            m_Buffers[left + f] = Read(n.inputA, 0, f) * gainA + Read(n.inputB, 0, f) * gainB;
                            m_Buffers[right + f] = Read(n.inputA, 1, f) * gainA + Read(n.inputB, 1, f) * gainB;
                        }
                        break;

                    case DspOp.Output:
                        for (var f = 0; f < frames; f++)
                        {
                            m_Buffers[left + f] = Read(n.inputA, 0, f);
                            m_Buffers[right + f] = Read(n.inputA, 1, f);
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
