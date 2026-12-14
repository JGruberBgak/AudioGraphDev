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
            if (c != null) { runtime.SetNodes(c.Result); runtime.SetClips(c.Clips); runtime.SetNodeIds(c.NodeIds); runtime.SetTriggers(c.TriggerNames, c.TriggerNodeIds); }

            s_Graph = graph;
            s_Key = Key(c);
            s_Source = EditorUtility.CreateGameObjectWithHideFlags("Graphity Preview", HideFlags.HideAndDontSave, typeof(AudioSource))
                                    .GetComponent<AudioSource>();
            s_Source.generator = runtime;
            s_Source.Play();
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
            string.Join(";", c.Result.Select((n, i) => $"{c.NodeIds[i]}:{n.op},{n.inputA},{n.inputB},{n.waveform},{n.resource},{n.startMask}")) +
            "|" + string.Join(",", c.Clips.Select(clip => clip != null ? clip.GetHashCode() : 0));
    }

    /// Graph Toolkit can't centre toolbar elements, so this one stays hidden and moves its Play toggle into the
    /// middle of the window's top toolbar strip. "overlay-toolbar__top" is an undocumented Unity overlay class (6000.7);
    /// if it's ever renamed, the toggle just shows as a normal toolbar button.
    [GraphToolbarElement("Graphity/Play", typeof(AudioDesignerGraph))]
    internal class GraphityPlayToolbarToggle : EditorToolbarButton, IAccessContainerWindow
    {
        public EditorWindow containerWindow { get; set; }
        readonly EditorToolbarToggle m_Toggle = new() { text = "Play" };
        AudioDesignerGraph m_Graph;

        AudioDesignerGraph Graph => containerWindow is IGraphWindow w ? (object)w.Graph as AudioDesignerGraph : null;

        public GraphityPlayToolbarToggle()
        {
            style.display = DisplayStyle.None;
            m_Toggle.RegisterValueChangedCallback(e => { if (e.newValue) GraphityPreview.Play(Graph); else GraphityPreview.Stop(); Refresh(); });
            m_Toggle.schedule.Execute(Refresh).Every(250); // picks up stops from elsewhere (Play mode, recompile, another window)

            RegisterCallback<AttachToPanelEvent>(_ => EditorApplication.delayCall += Mount);
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                m_Toggle.RemoveFromHierarchy();
                var graph = m_Graph; // stop if the window was closed (not just re-docked)
                EditorApplication.delayCall += () => { if (containerWindow == null && GraphityPreview.IsPlaying(graph)) GraphityPreview.Stop(); };
            });
        }

        void Mount()
        {
            if (panel == null) return;
            var strip = parent;
            while (strip != null && !strip.ClassListContains("overlay-toolbar__top")) strip = strip.parent;
            if (strip == null) { parent?.Add(m_Toggle); return; }

            m_Toggle.style.position = Position.Absolute;
            m_Toggle.style.left = m_Toggle.style.top = Length.Percent(50);
            m_Toggle.style.translate = new Translate(Length.Percent(-50), Length.Percent(-50));
            strip.Add(m_Toggle);
        }

        void Refresh()
        {
            m_Graph = Graph ?? m_Graph;
            var playing = GraphityPreview.IsPlaying(m_Graph);
            m_Toggle.SetValueWithoutNotify(playing);
            m_Toggle.text = playing ? "Stop" : "Play";
            m_Toggle.SetEnabled(!EditorApplication.isPlaying);
        }
    }
}
