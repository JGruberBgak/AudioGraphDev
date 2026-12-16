using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Graphity.Editor.Model;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Key = UnityEngine.InputSystem.Key;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// <summary>
    /// Key Trigger nodes, in the graph window: while the window has focus, pressing a bound key fires that
    /// trigger on everything playing this graph (toolbar preview, Play mode, Scene view audio).
    /// Play mode with the Game view focused is GraphityKeyTriggers' job (Input System), so nothing fires twice.
    ///
    /// Keys only get swallowed when they actually fired something; otherwise Graph Toolkit's shortcuts
    /// (Space for the searcher, F to frame...) work as usual. Typing in a text field never fires.
    /// </summary>
    internal class GraphityKeyboardFire
    {
        readonly Func<AudioDesignerGraph> m_Graph;
        readonly HashSet<KeyCode> m_Held = new(); // key repeat sends KeyDown again; fire on the first only
        VisualElement m_Root;

        public GraphityKeyboardFire(Func<AudioDesignerGraph> graph) => m_Graph = graph;

        public void Attach(VisualElement windowRoot)
        {
            if (windowRoot == m_Root) return;
            Detach();
            m_Root = windowRoot;
            if (m_Root == null) return;
            // Trickle-down: we see the key before Graph Toolkit's shortcut handlers do.
            m_Root.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            m_Root.RegisterCallback<KeyUpEvent>(OnKeyUp, TrickleDown.TrickleDown);
            m_Root.RegisterCallback<FocusOutEvent>(OnFocusOut, TrickleDown.TrickleDown);
        }

        public void Detach()
        {
            if (m_Root == null) return;
            m_Root.UnregisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            m_Root.UnregisterCallback<KeyUpEvent>(OnKeyUp, TrickleDown.TrickleDown);
            m_Root.UnregisterCallback<FocusOutEvent>(OnFocusOut, TrickleDown.TrickleDown);
            m_Root = null;
            m_Held.Clear();
        }

        void OnKeyDown(KeyDownEvent e)
        {
            if (e.keyCode == KeyCode.None || IsTyping(e.target as VisualElement))
                return;
            if (e.actionKey || e.altKey)
                return; // leave Ctrl/Cmd/Alt combos (copy, undo...) to the editor
            if (!m_Held.Add(e.keyCode))
            {
                if (IsBound(e.keyCode)) e.StopPropagation(); // a held bound key shouldn't trigger shortcuts either
                return;
            }

            var graph = m_Graph();
            var key = ToInputSystemKey(e.keyCode);
            if (graph == null || key == Key.None)
                return;

            var fired = 0;
            foreach (var node in graph.GetNodes().OfType<KeyTriggerNode>())
                if (node.KeySetting == key)
                    fired += GraphityLiveLink.FireTrigger(graph, node.ID.ToString());

            if (fired > 0)
                e.StopPropagation();
        }

        void OnKeyUp(KeyUpEvent e) => m_Held.Remove(e.keyCode);
        void OnFocusOut(FocusOutEvent e) => m_Held.Clear(); // a key released elsewhere never sends KeyUp here

        bool IsBound(KeyCode code)
        {
            var key = ToInputSystemKey(code);
            return key != Key.None && (m_Graph()?.GetNodes().OfType<KeyTriggerNode>().Any(n => n.KeySetting == key) ?? false);
        }

        static bool IsTyping(VisualElement target)
        {
            for (var e = target; e != null; e = e.parent)
                if (e.ClassListContains(TextInputBaseField<string>.ussClassName))
                    return true;
            return false;
        }

        /// UI Toolkit reports KeyCode; Key Trigger nodes store Input System's Key. Most names match;
        /// the rest are mapped here. Anything unmapped returns Key.None (ignored).
        /// Careful with ranges: KeyCode runs Alpha0..Alpha9, but Input System's Key runs Digit1..Digit9 then Digit0
        /// (keyboard order), so 0 is mapped on its own. Numpad0..Numpad9 are in order in both.
        internal static Key ToInputSystemKey(KeyCode code)
        {
            switch (code)
            {
                case KeyCode.Alpha0: return Key.Digit0;
                case >= KeyCode.Alpha1 and <= KeyCode.Alpha9: return Key.Digit1 + (code - KeyCode.Alpha1);
                case >= KeyCode.Keypad0 and <= KeyCode.Keypad9: return Key.Numpad0 + (code - KeyCode.Keypad0);
                case KeyCode.Return: return Key.Enter;
                case KeyCode.KeypadEnter: return Key.NumpadEnter;
                case KeyCode.KeypadPlus: return Key.NumpadPlus;
                case KeyCode.KeypadMinus: return Key.NumpadMinus;
                case KeyCode.KeypadMultiply: return Key.NumpadMultiply;
                case KeyCode.KeypadDivide: return Key.NumpadDivide;
                case KeyCode.KeypadPeriod: return Key.NumpadPeriod;
                case KeyCode.KeypadEquals: return Key.NumpadEquals;
                case KeyCode.BackQuote: return Key.Backquote;
                case KeyCode.LeftControl: return Key.LeftCtrl;
                case KeyCode.RightControl: return Key.RightCtrl;
                case KeyCode.LeftCommand: return Key.LeftCommand;
                case KeyCode.RightCommand: return Key.RightCommand;
                case KeyCode.Menu: return Key.ContextMenu;
                case KeyCode.Numlock: return Key.NumLock;
            }
            // Same name in both enums: letters, F1-F12, Space, Escape, Tab, Backspace, arrows, Minus, Equals,
            // LeftBracket, RightBracket, Semicolon, Quote, Comma, Period, Slash, Backslash, Shift/Alt, Home, End...
            return Enum.TryParse(code.ToString(), out Key key) ? key : Key.None;
        }
    }
}
