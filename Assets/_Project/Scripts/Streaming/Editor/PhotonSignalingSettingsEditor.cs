using Unity.RenderStreaming.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace LiveStock.Streaming.Editor
{
    /// <summary>
    /// Inspector for <see cref="PhotonSignalingSettings"/> in the Render Streaming
    /// settings asset. Render Streaming's drawer needs one editor per settings type,
    /// and it also adds "Photon" to the Signaling Type dropdown.
    /// </summary>
    [CustomSignalingSettingsEditor(typeof(PhotonSignalingSettings), "Photon")]
    internal class PhotonSignalingSettingsEditor : ISignalingSettingEditor
    {
        public VisualElement CreateInspectorGUI(SerializedProperty property)
        {
            var root = new VisualElement();
            root.Add(new PropertyField(property.FindPropertyRelative("m_appId"), "Photon App Id (Realtime)"));
            root.Add(new PropertyField(property.FindPropertyRelative("m_region"), "Region"));
            root.Add(new PropertyField(property.FindPropertyRelative("m_appVersion"), "App Version"));
            root.Add(new PropertyField(property.FindPropertyRelative("m_roomName"), "Room Name (empty = Fusion session)"));
            root.Add(new PropertyField(property.FindPropertyRelative("m_viewerUrl"), "Viewer Url"));
            root.Add(new PropertyField(property.FindPropertyRelative("m_iceServers"), "ICE Servers"));
            return root;
        }
    }
}
