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

            if (chalkboard.bottomLeft == null || chalkboard.topRight == null || chalkboard.material == null)
            {
                Debug.LogError($"{nameof(Chalkboard.bottomLeft)}, {nameof(Chalkboard.topRight)} and {nameof(Chalkboard.material)} must all be set.", chalkboard);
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

                Texture2D texture = (Texture2D)chalkboard.material.mainTexture;
                Vector3 pixelsPerUnit = new Vector3(
                    ((chalkboard.topRight.localPosition.x - chalkboard.bottomLeft.localPosition.x) / texture.width),
                    ((chalkboard.topRight.localPosition.y - chalkboard.bottomLeft.localPosition.y) / texture.height)
                );

                Vector3 lossyScale = boardParent.lossyScale;

                Vector3 chalkScale = pixelsPerUnit * 5.75f;
                so.FindProperty(nameof(Chalkboard.chalkScale)).vector3Value = new Vector3(lossyScale.x * chalkScale.x, lossyScale.y * chalkScale.y, 0.01f);
                Vector3 spongeScale = pixelsPerUnit * 41f;
                so.FindProperty(nameof(Chalkboard.spongeScale)).vector3Value = new Vector3(lossyScale.x * spongeScale.x, lossyScale.y * spongeScale.y, 0.01f);
            }

            so.ApplyModifiedProperties();

            return success;
        }
    }
}
