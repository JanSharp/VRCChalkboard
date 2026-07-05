using UnityEditor;
using UnityEngine;

namespace JanSharp
{
    [InitializeOnLoad]
    internal static class ChalkboardOnBuildRegister
    {
        static ChalkboardOnBuildRegister() => JanSharp.OnBuildUtil.RegisterType<Chalkboard>(OnBuild);

        private static bool OnBuild(Chalkboard chalkboard)
        {
            ChalkboardManager chalkboardManager = GameObject.Find("/ChalkboardManager")?.GetComponent<ChalkboardManager>();

            if (chalkboardManager == null)
                Debug.LogError("Chalkboard requires a GameObject that must be at the root of the scene with the "
                    + "exact name 'ChalkboardManager' which has the 'ChalkboardManager' UdonBehaviour.", chalkboard);

            SerializedObject chalkboardProxy = new SerializedObject(chalkboard);

            chalkboardProxy.FindProperty(nameof(Chalkboard.chalkboardManager)).objectReferenceValue = chalkboardManager;
            chalkboardProxy.FindProperty(nameof(Chalkboard.boardId)).intValue
                = chalkboardManager == null ? -1 : ChalkboardManagerOnBuild.GetBoardId(chalkboardManager, chalkboard);

            if (chalkboard.bottomLeft != null && chalkboard.topRight != null && chalkboard.targetRenderer != null)
            {
                Transform boardParent = chalkboard.bottomLeft.parent;
                chalkboardProxy.FindProperty(nameof(Chalkboard.boardParent)).objectReferenceValue = boardParent;
                if (chalkboard.topRight.parent != boardParent)
                    Debug.LogError($"{nameof(Chalkboard.bottomLeft)} and {nameof(Chalkboard.topRight)} must share the same parent", chalkboard);

                Texture2D texture = (Texture2D)chalkboard.targetRenderer.sharedMaterial.mainTexture;
                Vector3 pixelsPerUnit = new Vector3(
                    ((chalkboard.topRight.localPosition.x - chalkboard.bottomLeft.localPosition.x) / texture.width),
                    ((chalkboard.topRight.localPosition.y - chalkboard.bottomLeft.localPosition.y) / texture.height)
                );

                Vector3 lossyScale = boardParent.lossyScale;

                Vector3 indicatorScale = pixelsPerUnit * 1.05f;
                chalkboardProxy.FindProperty(nameof(Chalkboard.indicatorScale)).vector3Value = new Vector3(lossyScale.x * indicatorScale.x, lossyScale.y * indicatorScale.y, 0.001f);
            }

            if (chalkboard.bottomLeft == null || chalkboard.topRight == null || chalkboard.targetRenderer == null)
                Debug.LogError($"{nameof(Chalkboard.bottomLeft)}, {nameof(Chalkboard.topRight)} and {nameof(Chalkboard.targetRenderer)} must all be set.", chalkboard);

            chalkboardProxy.ApplyModifiedProperties();

            return chalkboardManager != null;
        }
    }
}
