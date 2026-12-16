using UnityEngine;
using UnityEngine.InputSystem;

namespace Graphity
{
    /// <summary>
    /// Fires Key Trigger nodes from the keyboard in Play mode and in builds. Started on demand the first
    /// time an instance with a keyed trigger is created; lives on a hidden, scene-independent object.
    /// Reads the Input System keyboard, so (by Input System default) the Game view needs focus in the editor.
    /// Fires on the key's down edge only; holding doesn't repeat. Quantize still applies (the audio thread snaps it).
    /// </summary>
    [AddComponentMenu("")] // not something to add by hand
    public class GraphityKeyTriggers : MonoBehaviour
    {
        static GraphityKeyTriggers s_Instance;

        public static void EnsureRunning()
        {
            if (s_Instance != null || !Application.isPlaying)
                return; // edit mode: the graph window's key handler does this job

            var go = new GameObject("Graphity Key Triggers") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<GraphityKeyTriggers>();
        }

        void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null || !keyboard.anyKey.wasPressedThisFrame)
                return; // the common case costs one check per frame

            foreach (var live in GraphityAudioGraph.GetAllLiveInstances())
            {
                var keys = live.triggerKeys;
                for (var id = 0; id < keys.Length; id++)
                {
                    var key = keys[id];
                    if (key != Key.None && keyboard[key].wasPressedThisFrame)
                        GraphityAudioGraph.Trigger(live.handle, id);
                }
            }
        }

        void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
        }
    }
}
