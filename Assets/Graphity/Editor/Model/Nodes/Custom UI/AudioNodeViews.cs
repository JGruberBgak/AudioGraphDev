using System.Collections;
using Unity.Graphity.Editor.Model;
using Unity.GraphToolkit.Editor;
using System;
using System.Globalization;
using Graphity;
using UnityEngine;
using UnityEngine.UIElements;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// Connects an AudioKnob to a value input port. Generic over the port's type: read/write convert
    /// between the port's struct (AudioGain, AudioFrequency...) and the knob's float.
    internal static class KnobBinding
    {
        const long k_SyncIntervalMs = 200;

        // One colour per kind of value, used by every dial that shows it.
        public static readonly Color FrequencyColor = GraphityColors.Frequency; // same as the port colour
        public static readonly Color GainColor      = GraphityColors.Gain;

        public static AudioKnob BindFrequency(Node node, string portName, AudioKnob knob) =>
            Bind(node, portName, knob, (AudioFrequency f) => f.Frequency, v => new AudioFrequency { Frequency = v });

        public static AudioKnob BindGain(Node node, string portName, AudioKnob knob) =>
            Bind(node, portName, knob, (AudioGain g) => g.Gain, v => new AudioGain { Gain = v });

        public static AudioKnob Bind<T>(Node node, string portName, AudioKnob knob, Func<T, float> read, Func<float, T> write)
        {
            // One undo step per drag: start recording on pointer down, finish on pointer up.
            knob.DragStarted += () => node.Graph.UndoBeginRecordGraph($"Change {portName}");
            knob.ValueChanged += value =>
            {
                node.GetInputPortByName(portName).TrySetValue(write(value));
                // Push straight to playing instances (Play mode or Scene view audio), so it's heard
                // while dragging even if Graph Toolkit only reports the change on release.
                if (node.Graph is AudioDesignerGraph graph)
                    GraphityLiveLink.Push(graph);
            };
            knob.DragEnded += () => node.Graph.UndoEndRecordGraph();

            // Pick up changes made elsewhere: undo/redo, typing in the number field, wiring the port.
            // UI Toolkit pauses scheduled items while the element isn't on screen.
            knob.schedule.Execute(() => Sync(node, portName, knob, read)).Every(k_SyncIntervalMs);
            Sync(node, portName, knob, read);
            return knob;
        }

        static void Sync<T>(Node node, string portName, AudioKnob knob, Func<T, float> read)
        {
            var port = node.GetInputPortByName(portName);
            if (port == null) return;

            knob.SetEnabled(!port.IsConnected); // a connected port has no value of its own
            if (port.TryGetValue(out T value))
                knob.SetValueWithoutNotify(read(value));

            HideBuiltInField(knob, port);
        }

        /// Hides Graph Toolkit's own number box for this port; the knob's box replaces it.
        /// UNDOCUMENTED: relies on Graph Toolkit 0.6.7's node layout (found by dumping the UI tree):
        ///   node element (class "ge-node")
        ///     PortImp (class "ge-port")
        ///       ... Label name="label" text=<port display name>
        ///       VisualElement name="constant-editor"  <- holds the FloatField; this is what gets hidden
        /// Re-applied on every sync because Graph Toolkit can rebuild port UI. If an update changes the layout,
        /// nothing breaks: the built-in box just shows again.
        static void HideBuiltInField(VisualElement knob, IPort port)
        {
            var nodeElement = knob.parent;
            while (nodeElement != null && !nodeElement.ClassListContains("ge-node"))
                nodeElement = nodeElement.parent;
            if (nodeElement == null)
                return; // not attached yet; the next sync will catch it

            nodeElement.Query<VisualElement>(className: "ge-port").ForEach(portElement =>
            {
                var label = portElement.Q<Label>("label");
                if (label == null || label.text != port.DisplayName)
                    return;

                var editor = portElement.Q<VisualElement>("constant-editor");
                if (editor != null && editor.resolvedStyle.display != DisplayStyle.None)
                    editor.style.display = DisplayStyle.None;
            });
        }

        public static string Hz(float v) => v >= 1000f ? $"{v / 1000f:0.00} kHz" : $"{v:0} Hz";
        public static string Db(float v) => v <= 0.0001f ? "-inf dB" : $"{20f * Mathf.Log10(v):0.0} dB";

        /// "440", "440 Hz", "1.2k", "1.2 kHz" -> Hz.
        public static float? ParseHz(string text)
        {
            var t = text.Trim().ToLowerInvariant().Replace("hz", "").Trim();
            var scale = 1f;
            if (t.EndsWith("k")) { scale = 1000f; t = t.Substring(0, t.Length - 1).Trim(); }
            return float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v * scale : null;
        }

        /// "-6", "-6 dB", "-inf" -> linear gain (dB -> 10^(dB/20)).
        public static float? ParseDb(string text)
        {
            var t = text.Trim().ToLowerInvariant().Replace("db", "").Trim();
            if (t is "-inf" or "inf" or "-infinity") return 0f;
            return float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var db)
                ? Mathf.Pow(10f, db / 20f)
                : null;
        }
    }

    internal class OscillatorNodeView : NodeView<OscillatorNode>
    {

        AudioKnob m_Frequency;

        public override void OnViewBuilt()
        {
            m_Frequency = KnobBinding.BindFrequency(Node, OscillatorNode.k_Frequency,
                AudioKnob.Logarithmic("Frequency", 20f, 20000f, 440f, KnobBinding.Hz, KnobBinding.ParseHz).WithColor(KnobBinding.FrequencyColor));
            View.Root.Add(m_Frequency);
        }

        public override void OnCullingChanged(bool cullingEnabled)
        {
            if (!cullingEnabled && m_Frequency != null)
                View.Root.Add(m_Frequency);
        }
    }

    internal class MixNodeView : NodeView<MixNode>
    {
        VisualElement m_Row; // both dials side by side

        public override void OnViewBuilt()
        {
            m_Row = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceAround } };
            m_Row.Add(KnobBinding.BindGain(Node, MixNode.k_GainA, AudioKnob.Linear("Gain A", 0f, 2f, 0.5f, KnobBinding.Db, KnobBinding.ParseDb).WithColor(KnobBinding.GainColor)));
            m_Row.Add(KnobBinding.BindGain(Node, MixNode.k_GainB, AudioKnob.Linear("Gain B", 0f, 2f, 0.5f, KnobBinding.Db, KnobBinding.ParseDb).WithColor(KnobBinding.GainColor)));
            View.Root.Add(m_Row);
        }

        public override void OnCullingChanged(bool cullingEnabled)
        {
            if (!cullingEnabled && m_Row != null)
                View.Root.Add(m_Row);
        }
    }

    /// A Fire button on the trigger node: fires it on whatever is playing this graph
    /// (the toolbar preview, Play mode, or Scene view audio).
    internal class TriggerOutputNodeView : NodeView<TriggerOutput>
    {
        Button m_Fire;

        public override void OnViewBuilt()
        {
            m_Fire = new Button(Fire) { text = "\u25B6 Fire", tooltip = "Fire this trigger on the playing graph" };
            View.Root.Add(m_Fire);
        }

        void Fire()
        {
            if (Node.Graph is not AudioDesignerGraph graph)
                return;
            if (GraphityLiveLink.FireTrigger(graph, Node.ID.ToString()) == 0)
                Debug.Log("Graphity: nothing to fire. Press Play in the graph toolbar (or enter Play mode), " +
                          "and wire this trigger into a node's Play input.");
        }

        public override void OnCullingChanged(bool cullingEnabled)
        {
            if (!cullingEnabled && m_Fire != null)
                View.Root.Add(m_Fire);
        }
    }

    /// Same Fire button as TriggerOutput, plus a line saying which key fires it.
    internal class KeyTriggerNodeView : NodeView<KeyTriggerNode>
    {
        VisualElement m_Box;
        Label m_Hint;

        public override void OnViewBuilt()
        {
            m_Box = new VisualElement();
            m_Hint = new Label { style = { unityTextAlign = TextAnchor.MiddleCenter, fontSize = 10, opacity = 0.75f } };
            m_Box.Add(m_Hint);
            m_Box.Add(new Button(Fire) { text = "\u25B6 Fire", tooltip = "Fire this trigger on the playing graph" });
            View.Root.Add(m_Box);

            m_Hint.schedule.Execute(RefreshHint).Every(250); // follows the Key option as it's changed
            RefreshHint();
        }

        void RefreshHint()
        {
            var key = Node.KeySetting;
            m_Hint.text = key == UnityEngine.InputSystem.Key.None ? "Pick a Key" : $"\u2328 {key}";
        }

        void Fire()
        {
            if (Node.Graph is not AudioDesignerGraph graph)
                return;
            if (GraphityLiveLink.FireTrigger(graph, Node.ID.ToString()) == 0)
                Debug.Log("Graphity: nothing to fire. Press Play in the graph toolbar (or enter Play mode), " +
                          "and wire this trigger into a node's Play input.");
        }

        public override void OnCullingChanged(bool cullingEnabled)
        {
            if (!cullingEnabled && m_Box != null)
                View.Root.Add(m_Box);
        }
    }

    /// Shows the Clip Player's Fade In / Fade Out inputs only while they do something: when Loop is ticked, or wired
    /// (a wired Loop may be on at runtime). A fade input with a wire into it always stays, so the wire has an end.
    internal class ClipPlayerNodeView : NodeView<ClipPlayerNode>
    {
        const long k_SyncIntervalMs = 200; // same polling as the knobs: Graph Toolkit gives views no port-value event

        public override void OnViewBuilt()
        {
            // Follows the Loop box as it's ticked, undone or wired. Paused by UI Toolkit while the node is off screen.
            View.Root.schedule.Execute(SyncFades).Every(k_SyncIntervalMs);
            SyncFades();
        }

        /// Shows or hides the two fade rows to match the Loop input.
        void SyncFades()
        {
            var loop = Node.GetInputPortByName(ClipPlayerNode.k_Loop);
            if (loop == null) return;
            var on = loop.IsConnected || (loop.TryGetValue(out bool ticked) && ticked);
            SetPortVisible(ClipPlayerNode.k_FadeIn, on);
            SetPortVisible(ClipPlayerNode.k_FadeOut, on);
        }

        /// Hides or shows one input port's whole row (connector, label and field), unless a wire is plugged into it.
        /// UNDOCUMENTED: finds the row the same way KnobBinding.HideBuiltInField does (Graph Toolkit 0.6.7 layout:
        /// "ge-node" > "ge-port" with a Label named "label" holding the port's display name). Re-applied on every sync,
        /// since Graph Toolkit can rebuild port UI; if the layout changes, the rows simply stay visible.
        void SetPortVisible(string portName, bool visible)
        {
            var port = Node.GetInputPortByName(portName);
            if (port == null) return;
            var display = visible || port.IsConnected ? DisplayStyle.Flex : DisplayStyle.None;

            VisualElement nodeElement = View.Root;
            while (nodeElement != null && !nodeElement.ClassListContains("ge-node"))
                nodeElement = nodeElement.parent;
            if (nodeElement == null)
                return; // not attached yet; the next sync will catch it

            nodeElement.Query<VisualElement>(className: "ge-port").ForEach(portElement =>
            {
                var label = portElement.Q<Label>("label");
                if (label != null && label.text == port.DisplayName)
                    portElement.style.display = display;
            });
        }
    }

    internal class GainNodeView : NodeView<GainNode>
    {
        AudioKnob m_Gain;

        public override void OnViewBuilt()
        {
            m_Gain = KnobBinding.BindGain(Node, GainNode.k_Gain,
                AudioKnob.Linear("Gain", 0f, 2f, 1f, KnobBinding.Db, KnobBinding.ParseDb).WithColor(KnobBinding.GainColor));
            View.Root.Add(m_Gain);
        }

        public override void OnCullingChanged(bool cullingEnabled)
        {
            if (!cullingEnabled && m_Gain != null)
                View.Root.Add(m_Gain);
        }
    }
}
