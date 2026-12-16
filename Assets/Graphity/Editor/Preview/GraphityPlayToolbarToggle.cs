using System.Linq;
using Graphity;
using Unity.Graphity.Editor.Model;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// Plays the open graph in Edit mode on a hidden AudioSource, like MetaSounds' Play button.
    /// Knob changes reach it through GraphityLiveLink; rewiring restarts it (called from AudioDesignerGraph.OnGraphChanged).
    [InitializeOnLoad]
    internal static class GraphityPreview
    {
        static AudioSource s_Source;
        static AudioDesignerGraph s_Graph;
        static string s_Key; // structure of the playing compile; a different key means restart

        // Main-thread mirror of the preview's transport, for the toolbar readout only. The audio thread's clock
        // (in frames) is the real one; this follows it via dspTime, so it can be a few ms off but never drifts.
        static double s_AnchorDsp;
        static double s_BeatAtAnchor;
        static TransportSettings s_Transport = TransportSettings.Default;

        static GraphityPreview()
        {
            // The hidden object outlives a recompile or entering Play mode, but our reference to it doesn't.
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.playModeStateChanged += s => { if (s == PlayModeStateChange.ExitingEditMode) Stop(); };
        }

        public static bool IsPlaying(AudioDesignerGraph graph) => s_Source != null && graph != null && s_Graph == graph;

        public static void Play(AudioDesignerGraph graph)
        {
            Stop();
            if (graph == null || EditorApplication.isPlaying) return;

            var runtime = ScriptableObject.CreateInstance<GraphityAudioGraph>();
            runtime.hideFlags = HideFlags.HideAndDontSave;
            runtime.SetAssetGuid(AssetDatabase.AssetPathToGUID(GraphDatabase.GetGraphAssetPath(graph))); // so LiveLink finds it
            var c = Compile(graph);
            if (c != null)
            {
                runtime.SetNodes(c.Result); runtime.SetClips(c.Clips); runtime.SetNodeIds(c.NodeIds); runtime.SetMessages(c.Messages); runtime.SetRoutes(c.Routes, c.TriggerRoutes); runtime.SetOnPlayTrigger(c.OnPlayTrigger);
                runtime.SetTriggers(c.TriggerNames, c.TriggerNodeIds, c.TriggerQuantize, c.TriggerKeys);
                runtime.SetTransport(c.Transport);
            }
            s_Transport = c?.Transport ?? TransportSettings.Default;

            s_Graph = graph;
            s_Key = Key(c);
            s_Source = EditorUtility.CreateGameObjectWithHideFlags("Graphity Preview", HideFlags.HideAndDontSave, typeof(AudioSource))
                                    .GetComponent<AudioSource>();
            s_Source.generator = runtime;
            s_Source.Play();
            s_AnchorDsp = AudioSettings.dspTime;
            s_BeatAtAnchor = 0;
        }

        /// Beat position (fractional, beat 0 = start) of the toolbar preview, for display.
        public static bool TryGetBeat(AudioDesignerGraph graph, out double beat, out TransportSettings transport)
        {
            transport = s_Transport;
            beat = 0;
            if (!IsPlaying(graph)) return false;
            beat = s_BeatAtAnchor + System.Math.Max(0, AudioSettings.dspTime - s_AnchorDsp) * s_Transport.bpm / 60.0;
            return true;
        }

        /// Called by GraphityLiveLink after it sends a tempo change: re-anchor the mirror the same way the audio clock does.
        public static void OnTempoChanged(AudioDesignerGraph graph, TransportSettings transport)
        {
            if (!TryGetBeat(graph, out var beat, out var old)) return;
            if (old.bpm == transport.bpm && old.beatsPerBar == transport.beatsPerBar) return;
            s_BeatAtAnchor = beat;
            s_AnchorDsp = AudioSettings.dspTime;
            s_Transport = transport;
        }

        public static void Stop()
        {
            if (s_Source != null)
            {
                Object.DestroyImmediate(s_Source.generator as Object);
                Object.DestroyImmediate(s_Source.gameObject);
            }
            s_Source = null;
            s_Graph = null;
        }

        public static void OnGraphChanged(AudioDesignerGraph graph)
        {
            if (!IsPlaying(graph)) return;
            // Deferred so we don't start audio mid-edit. Value-only changes keep the key, so no restart (LiveLink glides them).
            EditorApplication.delayCall += () => { if (IsPlaying(graph) && Key(Compile(graph)) != s_Key) Play(graph); };
        }

        static AudioGraphCompiler Compile(AudioDesignerGraph graph)
        {
            var output = graph.GetNodes().OfType<AudioOutputNode>().FirstOrDefault();
            if (output == null) return null; // plays silence; OnGraphChanged already reports the missing output
            var c = new AudioGraphCompiler(null);
            c.CompileRoot(output);
            return c;
        }

        static string Key(AudioGraphCompiler c) => c == null ? "" :
            string.Join(";", c.Result.Select((n, i) => $"{c.NodeIds[i]}:{n.op},{n.inputA},{n.inputB},{n.waveform},{n.resource},{n.initialState},{n.loop}")) +
            "|" + string.Join(",", c.Routes.Select(r => $"{r.target}:{r.action}")) +
            "|" + string.Join(",", c.TriggerRoutes.Select(r => $"{r.first}+{r.count}")) + $"|onplay:{c.OnPlayTrigger}" +
            "|" + string.Join(",", c.Clips.Select(clip => clip != null ? clip.GetHashCode() : 0)) +
            "|" + string.Join(",", c.TriggerQuantize) + "|" + string.Join(",", c.TriggerKeys) +
            "|" + string.Join("\u001f", c.Messages); // tempo isn't in the key: it's pushed live
    }

    /// Graph Toolkit can't centre toolbar elements, so this one stays hidden and moves its Play toggle into the
    /// middle of the window's top toolbar strip. "overlay-toolbar__top" is an undocumented Unity overlay class (6000.7);
    /// if it's ever renamed, the toggle just shows as a normal toolbar button.
    [GraphToolbarElement("Graphity/Play", typeof(AudioDesignerGraph))]
    internal class GraphityPlayToolbarToggle : EditorToolbarButton, IAccessContainerWindow
    {
        public EditorWindow containerWindow { get; set; }
        readonly EditorToolbarToggle m_Toggle = new() { text = "Play" };
        readonly VisualElement m_Bar = new();      // what gets centred: Play toggle + transport
        readonly Label m_Position = new("–.–");    // bar.beat of the toolbar preview
        // Minimal tempo control: a hairline slider plus its value. Drag = live re-time of everything playing.
        const float k_SliderMin = 40f, k_SliderMax = 240f;
        readonly Slider m_Bpm = new(k_SliderMin, k_SliderMax)
            { tooltip = "Tempo. Drag, or scroll for ±1 BPM. Quantized triggers snap to it; playing audio follows live." };
        readonly Label m_BpmText = new();
        bool m_Dragging;
        AudioDesignerGraph m_Graph;
        GraphityKeyboardFire m_Keys; // Key Trigger nodes fire from the keyboard while this window has focus

        AudioDesignerGraph Graph => containerWindow is IGraphWindow w ? (object)w.Graph as AudioDesignerGraph : null;

        public GraphityPlayToolbarToggle()
        {
            style.display = DisplayStyle.None;
            m_Keys = new GraphityKeyboardFire(() => m_Graph = Graph ?? m_Graph);
            m_Toggle.RegisterValueChangedCallback(e => { if (e.newValue) GraphityPreview.Play(Graph); else GraphityPreview.Stop(); Refresh(); });
            m_Toggle.schedule.Execute(Refresh).Every(250); // picks up stops from elsewhere (Play mode, recompile, another window)

            m_Bar.style.flexDirection = FlexDirection.Row;
            m_Bar.style.alignItems = Align.Center;
            m_Position.style.minWidth = 44;
            m_Position.style.unityTextAlign = TextAnchor.MiddleCenter;
            m_Position.style.unityFontStyleAndWeight = FontStyle.Bold;
            m_Position.style.marginLeft = 6;
            m_Position.style.borderTopLeftRadius = m_Position.style.borderTopRightRadius =
                m_Position.style.borderBottomLeftRadius = m_Position.style.borderBottomRightRadius = 3;
            StyleBpmSlider();
            m_BpmText.style.minWidth = 52;
            m_BpmText.style.fontSize = 10;
            m_BpmText.style.opacity = 0.8f;
            m_BpmText.style.unityTextAlign = TextAnchor.MiddleLeft;
            m_Bar.Add(m_Toggle);
            m_Bar.Add(m_Position);
            m_Bar.Add(m_Bpm);
            m_Bar.Add(m_BpmText);

            m_Bpm.RegisterValueChangedCallback(e => SetBpm(Mathf.Round(e.newValue)));
            // One undo step per drag. Trickle-down so we see the pointer even though the dragger captures it.
            m_Bpm.RegisterCallback<PointerDownEvent>(_ =>
            {
                if (m_Graph == null) return;
                m_Dragging = true;
                m_Graph.UndoBeginRecordGraph("Change BPM");
            }, TrickleDown.TrickleDown);
            m_Bpm.RegisterCallback<PointerUpEvent>(_ => EndDrag(), TrickleDown.TrickleDown);
            m_Bpm.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag());
            m_Bpm.RegisterCallback<WheelEvent>(e =>
            {
                if (m_Graph == null) return;
                SetBpm(m_Graph.Transport.bpm + (e.delta.y < 0 ? 1f : -1f));
                e.StopPropagation(); // don't zoom the graph
            });
            m_Position.schedule.Execute(RefreshPosition).Every(16); // ~60 fps beat display

            RegisterCallback<AttachToPanelEvent>(_ => EditorApplication.delayCall += Mount);
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                m_Bar.RemoveFromHierarchy();
                m_Keys.Detach();
                var graph = m_Graph; // stop if the window was closed (not just re-docked)
                EditorApplication.delayCall += () => { if (containerWindow == null && GraphityPreview.IsPlaying(graph)) GraphityPreview.Stop(); };
            });
        }

        void Mount()
        {
            if (panel == null) return;
            m_Keys.Attach(containerWindow != null ? containerWindow.rootVisualElement : panel.visualTree);
            var strip = parent;
            while (strip != null && !strip.ClassListContains("overlay-toolbar__top")) strip = strip.parent;
            if (strip == null) { parent?.Add(m_Bar); return; }

            m_Bar.style.position = Position.Absolute;
            m_Bar.style.left = m_Bar.style.top = Length.Percent(50);
            m_Bar.style.translate = new Translate(Length.Percent(-50), Length.Percent(-50));
            strip.Add(m_Bar);
        }

        /// Hairline track, small round thumb, no label: as little toolbar as a tempo control can be.
        /// Styled through BaseSlider's public USS class names, so a Unity theme change can't break it, only restyle it.
        void StyleBpmSlider()
        {
            m_Bpm.style.width = 84;
            m_Bpm.style.marginLeft = 8;
            m_Bpm.style.marginRight = 4;
            m_Bpm.style.alignSelf = Align.Center;

            var tracker = m_Bpm.Q(className: BaseSlider<float>.trackerUssClassName);
            if (tracker != null)
            {
                tracker.style.height = 2;
                tracker.style.marginTop = -1;
                tracker.style.borderTopWidth = tracker.style.borderBottomWidth =
                    tracker.style.borderLeftWidth = tracker.style.borderRightWidth = 0;
                tracker.style.backgroundColor = new Color(1f, 1f, 1f, 0.2f);
            }

            var dragger = m_Bpm.Q(className: BaseSlider<float>.draggerUssClassName);
            if (dragger != null)
            {
                dragger.style.width = dragger.style.height = 8;
                dragger.style.marginTop = -3;
                dragger.style.borderTopLeftRadius = dragger.style.borderTopRightRadius =
                    dragger.style.borderBottomLeftRadius = dragger.style.borderBottomRightRadius = 4;
                dragger.style.borderTopWidth = dragger.style.borderBottomWidth =
                    dragger.style.borderLeftWidth = dragger.style.borderRightWidth = 0;
                dragger.style.backgroundColor = GraphityColors.Tempo;
            }
        }

        void SetBpm(float bpm)
        {
            if (m_Graph == null) return;
            m_Graph.SetBpm(bpm, recordUndo: !m_Dragging); // also pushes it to every playing instance
            m_BpmText.text = $"{m_Graph.Transport.bpm:0} bpm";
        }

        void EndDrag()
        {
            if (!m_Dragging) return;
            m_Dragging = false;
            m_Graph?.UndoEndRecordGraph();
        }

        void RefreshPosition()
        {
            if (!GraphityPreview.TryGetBeat(m_Graph, out var beat, out var t))
            {
                m_Position.text = "–.–";
                m_Position.style.backgroundColor = StyleKeyword.Null;
                return;
            }

            var whole = (long)System.Math.Floor(beat);
            var bar = whole / t.beatsPerBar + 1;
            var beatInBar = whole % t.beatsPerBar + 1;
            m_Position.text = $"{bar}.{beatInBar}";

            // Flash for the first eighth of each beat; brighter on the downbeat.
            var flash = beat - whole < 0.125;
            m_Position.style.backgroundColor = !flash ? (StyleColor)StyleKeyword.Null
                : new StyleColor(beatInBar == 1 ? new Color(1f, 0.55f, 0.1f, 0.9f) : new Color(1f, 1f, 1f, 0.25f));
        }

        void Refresh()
        {
            m_Graph = Graph ?? m_Graph;
            var playing = GraphityPreview.IsPlaying(m_Graph);
            m_Toggle.SetValueWithoutNotify(playing);
            m_Toggle.text = playing ? "Stop" : "Play";
            m_Toggle.SetEnabled(!EditorApplication.isPlaying);

            // Pick up undo/redo and other windows on the same graph.
            var bpm = m_Graph?.Transport.bpm ?? TransportSettings.Default.bpm;
            if (!m_Dragging)
                m_Bpm.SetValueWithoutNotify(bpm);
            m_BpmText.text = $"{bpm:0} bpm";
            m_Bpm.SetEnabled(m_Graph != null);
        }
    }
}
