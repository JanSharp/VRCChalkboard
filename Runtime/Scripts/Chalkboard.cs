using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDKBase;

namespace JanSharp
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class Chalkboard : LockstepGameState
    {
        [Tooltip("Best to capitalize each word and include the word 'Chalkboard'")]
        public string uniqueDisplayName = "Unnamed Chalkboard";
        public override string GameStateInternalName => $"jansharp.chalkboard-{uniqueDisplayName.ToLower().Replace(' ', '-')}";
        public override string GameStateDisplayName => uniqueDisplayName;
        public override bool GameStateSupportsImportExport => false;
        public override uint GameStateDataVersion => 0u;
        public override uint GameStateLowestSupportedDataVersion => 0u;
        public override LockstepGameStateOptionsUI ExportUI => null;
        public override LockstepGameStateOptionsUI ImportUI => null;

        public Transform bottomLeft;
        public Transform topRight;
        public Renderer targetRenderer;
        public Renderer dummyRenderer;
        public Slider progressBar;
        public string texturePropertyName = "_MainTex";
        public Material blitMaterial;

        private int showPointerPropId;
        private int pointerLocationAndRadiusPropId;
        private int pointerColorPropId;
        private int texturePropId;
        private int colorPropId;
        private int radiusPropId;
        private int fromToPropId;
        private int controlPointsPropId;
        private int fromToArrayPropId;

        private Texture blankTexture;
        private RenderTexture tempTexture;
        private RenderTexture activeTexture;
        private MaterialPropertyBlock mpb;
        private Vector4[] fromToBatch = new Vector4[32];
        [System.NonSerialized] public float xAspectRatio;
        [System.NonSerialized] public float yAspectRatio;
        [System.NonSerialized] public float resolution;

        [HideInInspector] public uint boardId;
        [HideInInspector] public Transform boardParent;
        [HideInInspector][SingletonReference] public ChalkboardManager chalkboardManager;

        private Chalk chalkForDrawing = null;

        #region GameState
        private Chalk activeChalk = null;
        private Vector2Int[] allActions = new Vector2Int[64];
        private int allActionsCount = 0;
        #endregion

        /// <summary>
        /// <para>An action with x == 0 means it is special. y also being 0 in that case indicates a line
        /// termination. y non zero indicates a switch to a chalk.</para>
        /// <para>y being 0 while x is non zero could technically be used as a regular point action, however
        /// for consistency y == 0 is never used as a coordinate.</para>
        /// </summary>
        private const int SpecialX = 0;
        private const int LineTerminationY = 0;
        private const int ChalkIdOffsetY = 1;
        /// <summary>
        /// <para>Dividing by this value to convert synced values into 0-1 range is never actually going to
        /// reach 1. However since x and y 0 is special, well, y 0 is also never going to get reached. So it is
        /// almost consistent, it is just x which could be 0.</para>
        /// <para>The benefit to dividing by <see cref="SyncedResolution"/> rather than
        /// <see cref="HighestSyncedCoordinate"/> is that steps will actually be aligned with pixels if we
        /// assume the texture to be powers of two, which is likely.</para>
        /// <para>Also note that with the <see cref="pixelCenterShift"/>, dividing by
        /// <see cref="HighestSyncedCoordinate"/> could exceed 1.</para>
        /// </summary>
        public const float SyncedResolution = 1 << 16;
        public const float LowestSyncedCoordinate = 1f; // 0 is special.
        public const float HighestSyncedCoordinate = SyncedResolution - 1f;
        private Vector2 pixelCenterShift = new Vector2(0.5f, 0.5f);

#if UNITY_EDITOR && !COMPILER_UDONSHARP
        private void Reset()
        {
            // Runtime/Materials/ChalkboardBlit.mat
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath("820cf1b2fb12ef97d87a2ce6b7288e63");
            blitMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(path);
        }
#endif

        private void Start()
        {
            showPointerPropId = VRCShader.PropertyToID("_ShowPointer");
            pointerLocationAndRadiusPropId = VRCShader.PropertyToID("_PointerLocationAndRadius");
            pointerColorPropId = VRCShader.PropertyToID("_PointerColor");
            texturePropId = VRCShader.PropertyToID(texturePropertyName);
            colorPropId = VRCShader.PropertyToID("_Color");
            radiusPropId = VRCShader.PropertyToID("_Radius");
            fromToPropId = VRCShader.PropertyToID("_FromTo");
            controlPointsPropId = VRCShader.PropertyToID("_ControlPoints");
            fromToArrayPropId = VRCShader.PropertyToID("_FromToArray");

            blankTexture = targetRenderer.sharedMaterial.GetTexture(texturePropId);
            int width = blankTexture.width;
            int height = blankTexture.height;
            xAspectRatio = Mathf.Min(1f, width / (float)height) / SyncedResolution;
            yAspectRatio = Mathf.Min(1f, height / (float)width) / SyncedResolution;
            resolution = System.Math.Max(width, height);
            // https://creators.vrchat.com/worlds/udon/vrc-graphics/
            // Meta Quest Exceptions
            // VRCGraphics.Blit will not work on the Quest GPU unless you:
            // Add ZTest Always to the shader OR Turn off the depth on the target RenderTexture.
            // Failing to do so will cause the operation to fail.
            //
            // I am going to assume that depth 0 means turning off depth,
            // but the shader also has ZTest Always so it doesn't really matter.
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            tempTexture = new RenderTexture(width, height, depth: 0);
            sw.Stop();
            Debug.Log($"<dlt> creating render texture: width: {width}, height: {height}, ms: {sw.Elapsed.TotalMilliseconds:f3}");
            sw.Restart();
            activeTexture = new RenderTexture(width, height, depth: 0);
            sw.Stop();
            Debug.Log($"<dlt> creating render texture: width: {width}, height: {height}, ms: {sw.Elapsed.TotalMilliseconds:f3}");

            dummyRenderer.sharedMaterial = blitMaterial;
            blitMaterial = dummyRenderer.material; // Create a new instance of the material.
            Destroy(dummyRenderer.gameObject);
            blitMaterial.SetTexture("_BlankTex", blankTexture);

            mpb = new MaterialPropertyBlock();
            mpb.SetTexture(texturePropId, activeTexture);
            targetRenderer.SetPropertyBlock(mpb);

            ClearBlit();
        }

        // public Material waterBlit;
        // public Transform visualization;

        // private RenderTexture source;
        // private RenderTexture destination;
        // private Texture2D cpuTexture;

        // private void Start2()
        // {
        //     // waterBlit = new Material(waterBlit);
        //     source = new RenderTexture(1, 1, 0);
        //     destination = new RenderTexture(1, 1, 0);
        //     cpuTexture = new Texture2D(1, 1);
        // }

        // private void Update2()
        // {
        //     waterBlit.SetVector("_PositionToCheck", transform.position);
        //     VRCGraphics.Blit(source, destination, waterBlit);
        //     // RenderTexture.active = destination;
        //     cpuTexture.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
        //     Color color = cpuTexture.GetPixel(0, 0);
        //     Vector3 position = transform.position;
        //     position.y = (color.r - 0.5f) * 10f;
        //     visualization.position = position;
        // }

        public void HidePointer()
        {
            mpb.SetInteger(showPointerPropId, 0);
            targetRenderer.SetPropertyBlock(mpb);
        }

        public void ShowPointer(Chalk chalk, Vector2Int point)
        {
            mpb.SetInteger(showPointerPropId, 1);
            Vector4 locationAndRadius = (Vector4)GetPointForBlit(point);
            locationAndRadius.z = chalk.radius;
            mpb.SetVector(pointerLocationAndRadiusPropId, locationAndRadius);
            mpb.SetColor(pointerColorPropId, chalk.color);
            targetRenderer.SetPropertyBlock(mpb);
        }

        private void ClearBlit()
        {
            VRCGraphics.Blit(blankTexture, activeTexture, blitMaterial, pass: 0);
        }

        private void DrawPointBlit(Vector2 point)
        {
            blitMaterial.SetVector(fromToPropId, point);
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 1);
            SwapRenderTextures();
        }

        private void ErasePointBlit(Vector2 point)
        {
            blitMaterial.SetVector(fromToPropId, point);
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 2);
            SwapRenderTextures();
        }

        private void DrawLineBlit(Vector2 from, Vector2 to)
        {
            blitMaterial.SetVector(fromToPropId, new Vector4(from.x, from.y, to.x, to.y));
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 3);
            SwapRenderTextures();
        }

        private void EraseLineBlit(Vector2 from, Vector2 to)
        {
            blitMaterial.SetVector(fromToPropId, new Vector4(from.x, from.y, to.x, to.y));
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 4);
            SwapRenderTextures();
        }

        private void DrawCatmullRomCurveBlit(Vector2 prev, Vector2 from, Vector2 to, Vector2 next)
        {
            blitMaterial.SetVector(fromToPropId, new Vector4(from.x, from.y, to.x, to.y));
            blitMaterial.SetVector(controlPointsPropId, new Vector4(prev.x, prev.y, next.x, next.y));
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 5);
            SwapRenderTextures();
        }

        private void EraseCatmullRomCurveBlit(Vector2 prev, Vector2 from, Vector2 to, Vector2 next)
        {
            blitMaterial.SetVector(fromToPropId, new Vector4(from.x, from.y, to.x, to.y));
            blitMaterial.SetVector(controlPointsPropId, new Vector4(prev.x, prev.y, next.x, next.y));
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 6);
            SwapRenderTextures();
        }

        private void SwapRenderTextures()
        {
            RenderTexture swap = tempTexture;
            tempTexture = activeTexture;
            activeTexture = swap;
            mpb.SetTexture(texturePropId, activeTexture);
            targetRenderer.SetPropertyBlock(mpb);
        }

        private Vector2 GetPointForBlit(Vector2Int point)
        {
            return ((Vector2)point + pixelCenterShift) / SyncedResolution;
        }

        [System.Obsolete("Use " + nameof(SendClearBoardIA) + " instead.")]
        public void Clear() => SendClearBoardIA(); // Kept for any buttons/interacts which sent a custom event using "Clear".

        public void SendClearBoardIA()
        {
            lockstep.SendInputAction(clearBoardIAId);
        }

        [HideInInspector][SerializeField] private uint clearBoardIAId;
        [LockstepInputAction(nameof(clearBoardIAId))]
        public void OnClearBoardIA()
        {
            ClearBlit();
            activeChalk = null;
            allActions = new Vector2Int[64]; // To free up that tiny amount of memory.
            allActionsCount = 0;
            if (progressBar != null)
                progressBar.gameObject.SetActive(false);
        }

        public void DrawPoint(Chalk chalk, Vector2Int point)
        {
            SetDrawingChalk(chalk);
            if (chalk.isEraser)
                ErasePointBlit(GetPointForBlit(point));
            else
                DrawPointBlit(GetPointForBlit(point));
        }

        public void DrawLine(Chalk chalk, Vector2Int from, Vector2Int to)
        {
            SetDrawingChalk(chalk);
            if (chalk.isEraser)
                EraseLineBlit(GetPointForBlit(from), GetPointForBlit(to));
            else
                DrawLineBlit(GetPointForBlit(from), GetPointForBlit(to));
        }

        public void DrawCatmullRomCurve(Chalk chalk, Vector2Int prev, Vector2Int from, Vector2Int to, Vector2Int next)
        {
            SetDrawingChalk(chalk);
            if (chalk.isEraser)
                EraseCatmullRomCurveBlit(GetPointForBlit(prev), GetPointForBlit(from), GetPointForBlit(to), GetPointForBlit(next));
            else
                DrawCatmullRomCurveBlit(GetPointForBlit(prev), GetPointForBlit(from), GetPointForBlit(to), GetPointForBlit(next));
        }

        private void SetDrawingChalk(Chalk chalk)
        {
            if (chalkForDrawing == chalk)
                return;
            chalkForDrawing = chalk;
            // I would expect it to be more efficient to avoid making calls to change material properties.
            // I'd imagine that has to send data from the CPU to the GPU, and that bandwidth is a precious resource.
            blitMaterial.SetColor(colorPropId, chalk.color);
            blitMaterial.SetFloat(radiusPropId, chalk.radius);
        }

        public void RecordPointInGS(Chalk chalk, Vector2Int point)
        {
            UseChalkInGS(chalk);
            ArrList.Add(ref allActions, ref allActionsCount, point);
        }

        public void RecordLineTerminationInGS(Chalk chalk)
        {
            UseChalkInGS(chalk);
            ArrList.Add(ref allActions, ref allActionsCount, new Vector2Int(SpecialX, LineTerminationY));
        }

        private void UseChalkInGS(Chalk chalk)
        {
            if (activeChalk == chalk)
                return;
            activeChalk = chalk;
            ArrList.Add(ref allActions, ref allActionsCount, new Vector2Int(SpecialX, (int)chalk.chalkId + ChalkIdOffsetY));
        }

        private void WritePoint(Vector2Int point)
        {
            lockstep.WriteUShort((ushort)point.x);
            lockstep.WriteUShort((ushort)point.y);
        }

        private Vector2Int ReadPoint()
        {
            return new Vector2Int(lockstep.ReadUShort(), lockstep.ReadUShort());
        }

        public override void SerializeGameState(bool isExport, LockstepGameStateOptionsData exportOptions)
        {
            // TODO: Measure, spread out across frames if needed.
            lockstep.WriteSmallUInt((uint)allActionsCount);
            for (int i = 0; i < allActionsCount; i++)
                WritePoint(allActions[i]);
        }

        public override string DeserializeGameState(bool isImport, uint importedDataVersion, LockstepGameStateOptionsData importOptions)
        {
            // TODO: Measure, spread out across frames if needed. Very most likely needed.
            allActionsCount = (int)lockstep.ReadSmallUInt();
            ArrList.EnsureCapacity(ref allActions, allActionsCount);
            for (int i = 0; i < allActionsCount; i++)
            {
                Vector2Int point = ReadPoint();
                allActions[i] = point;
                if (point.x != SpecialX)
                    activeChalk.DrawToPointInGS(point);
                else if (point.y == LineTerminationY)
                    activeChalk.TerminateLineInGS();
                else
                {
                    activeChalk = chalkboardManager.chalks[point.y - ChalkIdOffsetY];
                    activeChalk.SetDeserializingForBoard(this);
                }
            }
            foreach (Chalk chalk in chalkboardManager.chalks)
                chalk.StopDeserializingForBoard();
            return null;
        }
    }
}
