using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// <summary>
    /// A rotary dial drawn with UI Toolkit's Painter2D. Drag up/down to change, Shift for fine
    /// control, double-click to reset, or type an exact value in the box underneath. The box shows and
    /// accepts the formatted value (e.g. "-6.0 dB", "440 Hz"); m_Parse turns typed text back into the real value.
    /// Works in 0..1 internally; the mapping functions turn that into the real value (linear or logarithmic).
    /// </summary>
    internal class AudioKnob : VisualElement
    {
        const float k_DialSize = 44f;
        const float k_StartAngle = 135f; // degrees, clockwise from +X (UI Toolkit's y points down) = bottom-left
        const float k_Sweep = 270f;      // ends bottom-right, passing through the top
        const float k_PixelsForFullRange = 200f;
        const float k_FineScale = 0.1f;

        static readonly Color k_TrackColor = new(1f, 1f, 1f, 0.15f);
        static readonly Color k_DefaultColor = new(0.25f, 0.85f, 0.55f); // same green as AudioSignal wires
        static readonly Color k_DisabledColor = new(0.5f, 0.5f, 0.5f);

        readonly Func<float, float> m_ToValue;      // 0..1 -> value
        readonly Func<float, float> m_ToNormalized; // value -> 0..1
        readonly Func<float, string> m_Format;   // value -> display text
        readonly Func<string, float?> m_Parse;   // typed text -> value, null if it can't be read
        readonly float m_DefaultValue;
        readonly VisualElement m_Dial;
        readonly TextField m_Field; // formatted value, editable; replaces Graph Toolkit's port box

        Color m_Color = k_DefaultColor;
        float m_Normalized;
        bool m_Dragging;
        bool m_Editing; // true while the box has keyboard focus, so outside syncs don't overwrite typing
        float m_LastPointerY;

        public event Action DragStarted;
        public event Action<float> ValueChanged;
        public event Action DragEnded;

        public float Value => m_ToValue(m_Normalized);

        /// Colour of the value arc and pointer, so each kind of value (frequency, gain...) is recognisable.
        public Color Color
        {
            get => m_Color;
            set { m_Color = value; m_Dial.MarkDirtyRepaint(); }
        }

        /// Sets Color and returns this knob, so it can be chained after Linear(...) / Logarithmic(...).
        public AudioKnob WithColor(Color color)
        {
            Color = color;
            return this;
        }

        public static AudioKnob Linear(string title, float min, float max, float defaultValue,
                                       Func<float, string> format, Func<string, float?> parse) =>
            new(title, n => Mathf.Lerp(min, max, n), v => Mathf.InverseLerp(min, max, v), defaultValue, format, parse);

        public static AudioKnob Logarithmic(string title, float min, float max, float defaultValue,
                                            Func<float, string> format, Func<string, float?> parse) =>
            new(title,
                n => min * Mathf.Pow(max / min, n),
                v => Mathf.Log(Mathf.Max(v, min) / min) / Mathf.Log(max / min),
                defaultValue, format, parse);

        AudioKnob(string title, Func<float, float> toValue, Func<float, float> toNormalized, float defaultValue,
                  Func<float, string> format, Func<string, float?> parse)
        {
            m_ToValue = toValue;
            m_ToNormalized = toNormalized;
            m_DefaultValue = defaultValue;
            m_Format = format;
            m_Parse = parse;

            style.alignItems = Align.Center;
            style.paddingTop = 4;
            style.paddingBottom = 4;

            Add(new Label(title) { style = { fontSize = 10, unityTextAlign = TextAnchor.MiddleCenter } });

            m_Dial = new VisualElement { style = { width = k_DialSize, height = k_DialSize } };
            m_Dial.generateVisualContent += DrawDial;
            Add(m_Dial);

            // isDelayed: commit on Enter or when focus leaves, not on every keystroke.
            m_Field = new TextField { isDelayed = true, style = { width = 72, unityTextAlign = TextAnchor.MiddleCenter } };
            m_Field.RegisterValueChangedCallback(evt =>
            {
                var parsed = m_Parse(evt.newValue);
                if (parsed.HasValue) SetFromUser(parsed.Value);
                else m_Field.SetValueWithoutNotify(m_Format(Value)); // unreadable input: put the current value back
            });
            m_Field.RegisterCallback<FocusInEvent>(_ => m_Editing = true);
            m_Field.RegisterCallback<FocusOutEvent>(_ => m_Editing = false);
            // Keep typing inside the box: without this, Backspace/Delete or Ctrl+C/V can bubble up to the
            // graph view and delete or copy the node. Bubble-up runs after the text field has handled the key.
            m_Field.RegisterCallback<KeyDownEvent>(evt => evt.StopPropagation());
            m_Field.RegisterCallback<ValidateCommandEvent>(evt => evt.StopPropagation());
            m_Field.RegisterCallback<ExecuteCommandEvent>(evt => evt.StopPropagation());
            m_Field.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
            Add(m_Field);

            m_Dial.RegisterCallback<PointerDownEvent>(OnPointerDown);
            m_Dial.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            m_Dial.RegisterCallback<PointerUpEvent>(OnPointerUp);
            m_Dial.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag());

            SetValueWithoutNotify(defaultValue);
        }

        /// Update the dial from outside (undo, typing in the number field) without firing events.
        public void SetValueWithoutNotify(float value)
        {
            if (m_Dragging) return; // the user's hand wins while dragging
            m_Normalized = Mathf.Clamp01(m_ToNormalized(value));
            Refresh();
        }

        void Refresh()
        {
            if (!m_Editing)
                m_Field.SetValueWithoutNotify(m_Format(Value));
            m_Dial.MarkDirtyRepaint();
        }

        /// A value typed into the box: same path as a one-step drag (one undo step, pushed to live audio).
        void SetFromUser(float value)
        {
            DragStarted?.Invoke();
            m_Normalized = Mathf.Clamp01(m_ToNormalized(value));
            Refresh();
            m_Field.SetValueWithoutNotify(m_Format(Value)); // reformat, and show the clamped value if out of range
            ValueChanged?.Invoke(Value);
            DragEnded?.Invoke();
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (!enabledInHierarchy || evt.button != 0) return;
            evt.StopPropagation(); // don't let the graph view start dragging the node or a selection box

            if (evt.clickCount == 2)
            {
                DragStarted?.Invoke();
                m_Normalized = Mathf.Clamp01(m_ToNormalized(m_DefaultValue));
                Refresh();
                ValueChanged?.Invoke(Value);
                DragEnded?.Invoke();
                return;
            }

            m_Dragging = true;
            m_LastPointerY = evt.position.y;
            m_Dial.CapturePointer(evt.pointerId);
            DragStarted?.Invoke();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (!m_Dragging || !m_Dial.HasPointerCapture(evt.pointerId)) return;
            evt.StopPropagation();

            var dy = evt.position.y - m_LastPointerY;
            m_LastPointerY = evt.position.y;

            var scale = evt.shiftKey ? k_FineScale : 1f;
            var next = Mathf.Clamp01(m_Normalized - dy / k_PixelsForFullRange * scale); // up = increase
            if (Mathf.Approximately(next, m_Normalized)) return;

            m_Normalized = next;
            Refresh();
            ValueChanged?.Invoke(Value);
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (!m_Dragging) return;
            evt.StopPropagation();
            m_Dial.ReleasePointer(evt.pointerId);
            EndDrag();
        }

        void EndDrag()
        {
            if (!m_Dragging) return;
            m_Dragging = false;
            DragEnded?.Invoke();
        }

        void DrawDial(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var rect = m_Dial.contentRect;
            var center = rect.center;
            var radius = Mathf.Min(rect.width, rect.height) * 0.5f - 4f;
            var end = k_StartAngle + k_Sweep * m_Normalized;

            p.lineCap = LineCap.Round;

            // Background track
            p.lineWidth = 4f;
            p.strokeColor = k_TrackColor;
            p.BeginPath();
            p.Arc(center, radius, k_StartAngle, k_StartAngle + k_Sweep);
            p.Stroke();

            // Value arc
            p.strokeColor = enabledInHierarchy ? m_Color : k_DisabledColor;
            p.BeginPath();
            p.Arc(center, radius, k_StartAngle, end);
            p.Stroke();

            // Pointer line
            var rad = end * Mathf.Deg2Rad;
            p.lineWidth = 2f;
            p.BeginPath();
            p.MoveTo(center);
            p.LineTo(center + new Vector2(Mathf.Cos(rad), Mathf.Sin(rad)) * (radius - 6f));
            p.Stroke();
        }
    }
}
