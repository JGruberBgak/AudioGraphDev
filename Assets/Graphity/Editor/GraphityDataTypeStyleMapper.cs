using Graphity;
using Unity.Graphity.Editor.Model;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;

namespace Unity.GraphToolkit.Graphity.Editor
{
    /// Gives each Graphity value type its own port/wire colour. Colours live in GraphityColors so the dials match.
    [DataTypeStyleMapper(typeof(AudioDesignerGraph))]
    public class GraphityDataTypeStyleMapper : DataTypeStyleMapper
    {
        public GraphityDataTypeStyleMapper()
        {
            //var icon = EditorGUIUtility.IconContent("AudioSource Icon").image as Texture2D;
            //d_Mixer
            Register(typeof(AudioSignal), (EditorGUIUtility.IconContent("AudioSource Gizmo").image as Texture2D), GraphityColors.Signal);
            Register(typeof(AudioClip), (EditorGUIUtility.IconContent("AudioClip On Icon").image as Texture2D), GraphityColors.Clip);

            Register(typeof(AudioGain), (EditorGUIUtility.IconContent("AudioMixerController On Icon").image as Texture2D), GraphityColors.Gain);
            Register(typeof(QueueTrigger), (EditorGUIUtility.IconContent("OnEnterTransition On@64").image as Texture2D), GraphityColors.Trigger);
            Register(typeof(AudioFrequency), (EditorGUIUtility.IconContent("AudioResource On Icon").image as Texture2D), GraphityColors.Frequency);
            //Register(typeof(AudioAmplitude), (EditorGUIUtility.IconContent("AudioMixerController On Icon").image as Texture2D), GraphityColors.Amplitude);
        }
    }
}
