using UnityEditor;
using UnityEngine;

namespace JanSharp
{
    [InitializeOnLoad]
    internal static class ChalkboardOnBuildRegister
    {
        static ChalkboardOnBuildRegister() => OnBuildUtil.RegisterType<Chalkboard>(OnBuild);

        private static bool OnBuild(Chalkboard chalkboard)
        {
            bool success = true;
            SerializedObject so = new SerializedObject(chalkboard);

            if (chalkboard.bottomLeft == null || chalkboard.topRight == null || chalkboard.targetRenderer == null)
            {
                Debug.LogError($"{nameof(Chalkboard.bottomLeft)}, {nameof(Chalkboard.topRight)} and {nameof(Chalkboard.targetRenderer)} must all be set.", chalkboard);
                success = false;
            }
            else
            {
                Transform boardParent = chalkboard.bottomLeft.parent;
                so.FindProperty(nameof(Chalkboard.boardParent)).objectReferenceValue = boardParent;
                if (chalkboard.topRight.parent != boardParent)
                {
                    Debug.LogError($"{nameof(Chalkboard.bottomLeft)} and {nameof(Chalkboard.topRight)} must share the same parent", chalkboard);
                    success = false;
                }

                Texture2D texture = (Texture2D)chalkboard.targetRenderer.sharedMaterial.mainTexture;
                Vector3 pixelsPerUnit = new Vector3(
                    ((chalkboard.topRight.localPosition.x - chalkboard.bottomLeft.localPosition.x) / texture.width),
                    ((chalkboard.topRight.localPosition.y - chalkboard.bottomLeft.localPosition.y) / texture.height)
                );

                Vector3 lossyScale = boardParent.lossyScale;

                Vector3 indicatorScale = pixelsPerUnit * 1.05f;
                so.FindProperty(nameof(Chalkboard.indicatorScale)).vector3Value = new Vector3(lossyScale.x * indicatorScale.x, lossyScale.y * indicatorScale.y, 0.001f);
            }

            so.ApplyModifiedProperties();

            return success;
        }
    }
}
